using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using EveOPreview.UI;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using EveOPreview.Intel;

namespace EveOPreview;

internal sealed class UpdateMonitor : IDisposable
{
    internal sealed record State(bool Enabled=true, DateTimeOffset? Checked=null, ReleaseUpdate Release=null);
    private readonly string _file;
    private readonly CancellationTokenSource _stop=new();
    private readonly DispatcherTimer _timer=new();
    private readonly Func<CancellationToken,Task<ReleaseUpdate>> _check;
    private State _state=new();
    private bool _busy;
    private string _error="";
    internal event Action Changed;
    internal bool Newer => _state.Release?.Newer==true;
    internal string Status => _busy?"检查中…":Newer?"v"+_state.Release.Target.ToString(3)+" 可用":
        _error!=""?"检查失败 · 重试":!_state.Enabled?"自动检查已关闭":
        _state.Release==null?"等待检查":_state.Release.Target==null?"查看发行页":"已是最新版本";

    internal UpdateMonitor(string root,Func<CancellationToken,Task<ReleaseUpdate>> check=null)
    {
        _file=Path.Combine(root,"update-check.json");
        _check=check??ReleaseUpdate.Check;
        try
        {
            if(File.Exists(_file)) _state=JsonSerializer.Deserialize<State>(File.ReadAllText(_file))??new();
            if(_state.Release?.Tag==null) _state=new(_state.Enabled);
        }
        catch(Exception) { _state=new(); }
        _timer.Tick+=(_,_)=>Schedule();
    }

    internal void Start()
    {
        if(_state.Enabled) Arm(TimeSpan.FromSeconds(5));
    }

    private void Arm(TimeSpan delay)
    {
        _timer.Stop();
        if(!_state.Enabled || _stop.IsCancellationRequested) return;
        _timer.Interval=delay;
        _timer.Start();
    }

    internal static TimeSpan Remaining(DateTimeOffset? last,DateTimeOffset now) =>
        last is {} time && time<=now && now-time<TimeSpan.FromDays(1) ? TimeSpan.FromDays(1)-(now-time) : TimeSpan.Zero;

    private void Schedule()
    {
        var wait=Remaining(_state.Checked,DateTimeOffset.UtcNow);
        if(wait>TimeSpan.Zero) Arm(wait);
        else _=Refresh();
    }

    private void Save(State next)
    {
        UserStore.Atomic(_file,JsonSerializer.Serialize(next));
        _state=next;
    }

    internal async Task Refresh()
    {
        if(_busy || _stop.IsCancellationRequested) return;
        _timer.Stop();
        _busy=true;
        _error="";
        Changed?.Invoke();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var release=await _check(timeout.Token);
            if(!_stop.IsCancellationRequested) Save(new(_state.Enabled,DateTimeOffset.UtcNow,release));
        }
        catch(Exception e) { _error="检查失败，原版本可继续使用。"+e.Message; }
        finally
        {
            _busy=false;
            if(!_stop.IsCancellationRequested)
            {
                Arm(_error==""?TimeSpan.FromHours(24):TimeSpan.FromHours(1));
                Changed?.Invoke();
            }
        }
    }

    internal static string PlainNotes(string raw)
    {
        var text=Regex.Replace(raw,@"(?m)^#{1,6} +","").Replace("**","").Replace("\x60","");
        return Regex.Replace(text,@"\[([^\]\r\n]+)\]\(https?://[^)\r\n]+\)","$1",RegexOptions.NonBacktracking);
    }

    internal Control Page(WorkspaceTheme theme, Action<ReleaseUpdate> install)
    {
        var title=Look.Label("",18,theme.Accent);
        var detail=Look.Label("",13,theme.Muted);
        var notes=new SelectableTextBlock { Foreground=Look.Ink(theme.Text),TextWrapping=TextWrapping.Wrap };
        var auto=new CheckBox { Name="auto-check",Content="启动时及每 24 小时自动检查更新",Foreground=Look.Ink(theme.Text),IsChecked=_state.Enabled };
        var check=Look.Button("立即检查",()=>_=Refresh(),true);
        check.Name="check-now";
        var download=Look.Button("下载并更新",()=>install(_state.Release),true);
        var link=Look.Button("GitHub 发行页",()=>{
            try { Process.Start(new ProcessStartInfo(ReleaseUpdate.Releases){UseShellExecute=true}); }
            catch(Exception ex) { detail.Text=ex.Message; }
        });
        void Render()
        {
            title.Text="当前版本  v"+UserStore.Version.ToString(3)+"    ·    "+Status;
            check.IsEnabled=!_busy;
            download.IsVisible=Newer;
            download.IsEnabled=Newer && !_busy;
            detail.Text=(_state.Checked is {} time?"上次成功检查  "+time.ToLocalTime().ToString("yyyy-MM-dd HH:mm"):"尚未成功检查")+
                (_error==""?"":"\n"+_error);
            notes.Text=_state.Release is {} release ? release.Tag+"\n\n"+PlainNotes(release.Notes) : "检查后在这里显示 GitHub 发布说明。";
        }
        auto.IsCheckedChanged+=(_,_)=>{
            if(auto.IsChecked==_state.Enabled) return;
            try
            {
                Save(_state with {Enabled=auto.IsChecked==true});
                _timer.Stop();
                if(_state.Enabled) Schedule();
            }
            catch(Exception ex) { auto.IsChecked=_state.Enabled; _error=ex.Message; }
            Changed?.Invoke();
        };
        var page=new Border { Padding=new Thickness(20),CornerRadius=new CornerRadius(10),Background=Look.Ink(theme.Surface),BorderThickness=new Thickness(1),BorderBrush=Look.Ink(theme.Border),
            Child=new StackPanel { Spacing=12,Children={title,detail,auto,Look.Row(check,download,link),
                Look.Label("仅检查正式版，不会自动下载或退出游戏。确认更新前请保存设置，安装时会校验文件并备份配置。",13,theme.Muted),
                Look.Label("发布说明",16,theme.Text),notes} } };
        page.AttachedToVisualTree+=(_,_)=>{ Changed+=Render; Render(); };
        page.DetachedFromVisualTree+=(_,_)=>Changed-=Render;
        Render();
        return page;
    }
    public void Dispose()
    {
        _timer.Stop();
        _stop.Cancel();
        _stop.Dispose();
    }
}
