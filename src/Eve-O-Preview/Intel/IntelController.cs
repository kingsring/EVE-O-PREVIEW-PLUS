using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using EveOPreview.Preview;
using EveOPreview.Services;
using EveOPreview.View;

namespace EveOPreview.Intel;

internal sealed class IntelController : IDisposable
{
    private readonly ThumbnailManager _manager;
    private readonly IntelWorker _worker;
    private readonly IntelOptions _options;
    private readonly string _path;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly HashSet<ThumbnailView> _lit = [];
    private readonly IntelHistory _history;
    private HistoryWindow _analysis;
    private bool _importing;
    private DateTimeOffset _nextImport;
    private string _historySource="";
    private IntelSettings _settings;
    private RadarWindow _radar;
    private RadarPanel _embedded;

    internal Control Workspace(Action focus, Action data)
    {
        var panel=new RadarPanel(_options,Save,Settings,History,ToggleFloating) { Height=570 };
        panel.AttachedToVisualTree+=(_,_)=>{
            _embedded=panel;
            _nextImport=default;
            _timer.Start();
            Tick();
        };
        panel.DetachedFromVisualTree+=(_,_)=>{ if(_embedded==panel) _embedded=null; };
        var actions=Look.Row(Look.Button("独立雷达",()=>Radar(),true),
            Look.Button("频道与预警",Settings),Look.Button("安全分析",History),
            Look.Button("活动窗口标识",focus));
        if(data!=null) actions.Children.Add(Look.Button("数据管理与更新",data));
        return new StackPanel { Spacing=10,Children={actions,panel} };
    }
    private string _lastPilot="";
    private bool _pulse;
    private bool _busy, _disposed, _connected;
    private int _version;
    private string _demo = "", _saveError = "";
    private DateTimeOffset _demoStart, _retry;
    private int _ticks;

    public IntelController(ThumbnailManager manager,string root)
    {
        _manager = manager;
        _path = Path.Combine(root,"Intel.settings.json");
        _worker = new(root);
        _history = new(root);
        try { if (File.Exists(_path)) _options = JsonSerializer.Deserialize<IntelOptions>(File.ReadAllText(_path)); }
        catch (Exception ex) { _saveError = ex.Message; }
        _options ??= new();
        _options.Channel ??= "";
        _options.Center ??= "";
        _options.Radius = Math.Clamp(_options.Radius,3,12);
        _timer.Tick += (_,_) => Tick();
        if (_options.Enabled) _timer.Start();
    }

    private void Save()
    {
        if (_disposed) return;
        _version++;
        _retry = default;
        try
        {
            File.WriteAllText(_path+".tmp",JsonSerializer.Serialize(_options,new JsonSerializerOptions { WriteIndented = true }));
            File.Move(_path+".tmp",_path,true);
            _saveError = "";
        }
        catch (Exception ex) { _saveError = "保存失败 " + ex.Message; }
        _timer.Start();
        Tick();
    }

    private void Simulate(string cmd)
    {
        _version++;
        _demo = cmd == "stop" ? "" : cmd+":"+_version;
        _demoStart = DateTimeOffset.UtcNow;
        _timer.Start();
        Tick();
    }

    public void History()
    {
        if (_analysis==null)
        {
            _analysis=new(RefreshHistory);
            _analysis.Closed+=(_,_)=>_analysis=null;
            _analysis.Show();
        }
        _analysis.WindowState=WindowState.Normal;
        _analysis.Activate();
        RefreshHistory();
    }

    private void RefreshHistory()
    {
        _nextImport=default;
        _timer.Start(); Tick();
    }

    private HourHeat _heat;
    private string _heatKey="";
    private async void Import(IntelFrame frame,string logs,string channel)
    {
        if(string.IsNullOrWhiteSpace(channel))
        {
            _heat=null;
            _analysis?.Error("请先在预警设置填写频道名称");
            return;
        }
        if(_importing || (!_options.Enabled && _analysis==null && _radar==null && _embedded==null)) return;
        var map=frame.Map;
        var pilots=frame.Pilots.Where(p=>map.RegionOf(p.System)>0 && p.Name!="模拟");
        var center=frame.Simulation ? "" : _options.ResolveCenter(map,frame.Pilots);
        if(!pilots.Any(p=>p.System==center)) center="";
        int region=map.RegionOf(center);
        var now=DateTimeOffset.UtcNow;
        string source=$"{logs}|{channel}|{center}|{now.LocalDateTime:yyyyMMddHH}";
        if(source!=_historySource) _heat=null;
        if (_historySource==source && now<_nextImport) return;
        _importing=true;
        _historySource=source;
        _nextImport=now.AddMinutes(1);
        try
        {
            var snapshot=await Task.Run(()=>_history.Sync(map,Path.Combine(Services.Logs.EveLogDirectory.Resolve(logs),"Chatlogs"),channel.Trim(),now));
            if(_disposed || _options.Channel!=channel) return;
            if(region==0) { _analysis?.Unknown(); return; }
            _analysis?.Update(snapshot,center);
            if(_radar!=null || _embedded!=null)
            {
                var heat=await Task.Run(()=>HourHeat.Build(snapshot,region));
                if(!_disposed && _options.Channel==channel) { _heat=heat; _heatKey=source; }
            }
        }
        catch(Exception e)
        {
            if(!_disposed) _analysis?.Error("本地归档暂不可用 · "+e.Message);
            Serilog.Log.Warning(e,"Intel history import failed");
        }
        finally { _importing=false; }
    }

    public void Settings()
    {
        if (_settings == null)
        {
            _settings = new(_options,Save,()=>Radar(),Simulate,()=>_worker.Test(_options.Volume));
            _settings.Closed += (_,_) => { _settings = null; if (_demo.Length>0) Simulate("stop"); };
            _settings.Show();
        }
        _settings.WindowState = WindowState.Normal;
        _settings.Activate();
        _timer.Start(); Tick();
    }

    public void ToggleFloating()
    {
        if (_radar==null)
        {
            _nextImport=default;
            _radar=new(_options,Save,Settings,History);
            _radar.Closed+=(_,_)=>_radar=null;
        }
        _radar.ToggleFloating();
        _timer.Start(); Tick();
    }

    public void Radar(string center = "")
    {
        if (center.Length>0) { _options.Center=""; _options.FollowPilot=center; _options.Pinned=true; _options.RegionId=0; Save(); }
        if (_radar == null)
        {
            _nextImport=default;
            _radar = new(_options,Save,Settings,History);
            _radar.Closed += (_,_)=> _radar = null;
            _radar.Show();
        }
        _radar.ShowFull();
        _timer.Start(); Tick();
    }

    private async void Tick()
    {
        if (_busy || _disposed || DateTimeOffset.UtcNow < _retry) return;
        _busy = true;
        int version = _version;
        try
        {
            if (_demo.Length>0 && DateTimeOffset.UtcNow-_demoStart > TimeSpan.FromSeconds(45)) _demo = "";
            if (!_options.Enabled && _demo == "" && _settings == null && _radar == null && _analysis == null && _embedded == null)
            {
                Clear();
                if (_connected) _worker.Disconnect();
                _connected = false;
                _timer.Stop();
                return;
            }
            var clients = _manager.IntelClients();
            var pilots = clients.Select(c=>c.Pilot).ToArray();
            var foreground=Services.Interop.User32NativeMethods.GetForegroundWindow();
            var current=clients.FirstOrDefault(c=>c.View.Id==foreground).Pilot;
            if(current!=null) _lastPilot=current.Name;
            if(!_options.Pinned) _options.FollowPilot=_lastPilot;
            var copy = _options.Copy();
            var logs = _manager.IntelLogRoot;
            string demo = _demo;
            var start = _demoStart;
            _connected = true;
            var frame = await Task.Run(()=>_worker.Read(copy,pilots,logs,demo,start));
            if (_disposed || version != _version) return;
            Import(frame,logs,copy.Channel);
            _pulse = !_pulse;
            _worker.Notify(frame,_options);
            if (_worker.VoiceStatus.Length>0) frame = frame with { Status = frame.Status+" · "+_worker.VoiceStatus };
            if (_saveError.Length>0) frame = frame with { Status = _saveError };
            var stale = new HashSet<ThumbnailView>(_lit);
            _ticks++;
            for (int i=0;i<clients.Length;i++)
            {
                var view = clients[i].View;
                if (view.IsDisposed || view.Title != "EVE - "+pilots[i].Name) continue;
                var pilot = frame.Pilots[i];
                var threat = frame.Threats.GetValueOrDefault(pilot.System)?.FirstOrDefault();
                int level = !frame.Healthy || pilot.System.Length == 0 ? -1 : threat?.Level ?? 0;
                if ((!_options.Enabled && !frame.Simulation) || level == 0 && _options.HideIdle) continue;
                stale.Remove(view);
                _lit.Add(view);
                int size = Math.Clamp(_options.Size,10,40);
                int width = view.ClientSize.Width;
                if (width<200) size=Math.Min(size,12);
                else if (width<320) size=Math.Min(size,14);
                if (level==5) size+=3;
                bool pulse = level switch { 3 => _ticks%4<2, >=4 or -1 => _pulse, _=>false };
                var lamp = new IntelLamp(level,threat?.Jumps??0,threat?.Trend??0,size,
                    Math.Clamp(_options.OffsetX,0,Math.Max(0,width-size-2)),
                    Math.Clamp(_options.OffsetY,0,Math.Max(0,view.ClientSize.Height-size-2)),
                    _options.Glow,width>=200 && _options.ShowJumps,width>=240 && _options.ShowTrend,pulse);
                string hint = frame.Status+"\n"+pilot.Name+" · "+(pilot.System.Length>0 ? pilot.System : "位置未知 · "+pilot.LocationHint);
                if (threat != null) hint += $"\n{threat.Report.System} · {threat.Jumps} 跳 · {threat.Report.At.LocalDateTime:HH:mm:ss}\n{threat.Report.Display}";
                else if (level==0) hint += "\n附近暂无有效报告";
                view.SetIntel(lamp,hint+"\nCtrl + 单击打开雷达",()=>Radar(pilot.Name));
            }
            foreach (var old in stale) { old.SetIntel(null,null,null); _lit.Remove(old); }
            _settings?.Refresh(frame);
            if(_embedded!=null)
            {
                _embedded.Heat=!frame.Simulation && _heatKey==_historySource && _heat?.Hour==DateTime.Now.Hour ? _heat:null;
                _embedded.Refresh(frame);
            }
            if(_radar!=null)
            {
                _radar.Heat=!frame.Simulation && _heatKey==_historySource && _heat?.Hour==DateTime.Now.Hour ? _heat:null;
                _radar.Refresh(frame);
            }
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            _worker.Disconnect();
            Clear();
            _retry = DateTimeOffset.UtcNow.AddSeconds(5);
            Serilog.Log.Warning(ex,"Intel monitor unavailable");
            string error = "监控异常 · "+ex.Message;
            foreach (var (view,_) in _manager.IntelClients())
                if (_options.Enabled) { _lit.Add(view); view.SetIntel(new(-1,0,0,16,8,8,false,false,false,false),error,Settings); }
            _analysis?.Error(error);
            _settings?.Error(error);
            _embedded?.Error(error);
            _radar?.Error(error);
        }
        finally
        {
            _busy = false;
            if (_disposed) _worker.Dispose();
        }
    }
    private void Clear()
    {
        foreach (var view in _lit) view.SetIntel(null,null,null);
        _lit.Clear();
    }
    public void Dispose()
    {
        _disposed = true; _timer.Stop(); Clear();
        _demo = "";
        _analysis?.Close(); _settings?.Close(); _radar?.Close();
        if (!_busy) _worker.Dispose();
    }
}
