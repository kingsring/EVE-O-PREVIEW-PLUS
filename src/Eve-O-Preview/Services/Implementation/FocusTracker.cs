using System;
using System.IO;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using EveOPreview.Intel;
using EveOPreview.Preview;
using EveOPreview.Services.Interop;
using EveOPreview.View;

namespace EveOPreview.Services;

sealed partial class ThumbnailManager
{
    internal bool StablePreviewOpacity { get; set; } = true;
    internal Action FocusChanged { get; set; }
    internal void RefreshFocus(FocusTracker tracker, nint foreground, long now)
    {
        if (_stopped || _thumbnailViews == null) return;
        ThumbnailView Client(nint id) => _thumbnailViews.TryGetValue(id, out var entry) &&
            entry is ThumbnailView v && !v.IsDisposed && v.Title?.StartsWith("EVE - ", StringComparison.Ordinal)==true ? v : null;
        var current=Client(foreground);
        current=tracker.Observe(current, tracker.Last is { } last && Client(last.Id)==last, now);
        foreach (var entry in _thumbnailViews.Values)
        {
            if (entry is not ThumbnailView v || v.IsDisposed) continue;
            v.SetFocusMark(v.Title?.StartsWith("EVE - ", StringComparison.Ordinal) == true
                ? tracker.Mark(v, current, now) : null);
        }
    }
}

internal sealed class FocusTracker : IDisposable
{
    private sealed record Options(bool Enabled=true, int Style=0, bool Remember=true, bool Flash=true, int Dim=0, bool Smooth=true);
    internal static void Validate(string json) => _=JsonSerializer.Deserialize<Options>(json) ?? throw new InvalidDataException("活动窗口设置无效");
    private readonly DispatcherTimer _timer = new() { Interval=TimeSpan.FromMilliseconds(65) };
    private readonly ThumbnailManager _manager;
    private readonly string _path;
    private Options _options = new();
    private Window _settings;
    private readonly FocusHistory<ThumbnailView> _history=new();
    private FocusMark _recent;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ThumbnailView,FocusFade> _fades=new();
    private bool _animating;
    internal ThumbnailView Last => _history.Last;

    internal FocusTracker(ThumbnailManager manager,string root)
    {
        _manager=manager;
        _path=Path.Combine(root,"Focus.settings.json");
        try
        {
            if (File.Exists(_path)) _options=JsonSerializer.Deserialize<Options>(File.ReadAllText(_path)) ?? new();
        }
        catch(Exception e) { Serilog.Log.Warning(e,"Cannot read focus preferences"); }
        _timer.Tick+=(_,_)=>Refresh();
        _manager.FocusChanged=Refresh;
        Apply(_options);
    }

    private void Refresh()
    {
        _animating=false;
        _manager.RefreshFocus(this,User32NativeMethods.GetForegroundWindow(),Environment.TickCount64);
        var interval=TimeSpan.FromMilliseconds(_animating ? 16 : 40);
        if(_timer.Interval!=interval) _timer.Interval=interval;
    }

    private void Apply(Options settings)
    {
        _options=settings with { Style=Math.Clamp(settings.Style,0,3), Dim=Math.Clamp(settings.Dim,0,70) };
        _manager.StablePreviewOpacity=_options.Smooth;
        _recent=new(_options.Style,1,0);
        _fades.Clear();
        if (_options.Enabled) _timer.Start(); else _timer.Stop();
        Refresh();
    }

    internal ThumbnailView Observe(ThumbnailView current,bool retained,long now) =>
        _history.Observe(current,retained,now,_options.Smooth);

    internal FocusMark Mark(ThumbnailView view,ThumbnailView current,long now)
    {
        if (!_options.Enabled) return null;
        int target=current!=null && view!=current ? _options.Dim : 0;
        var fade=_fades.GetValue(view,static _=>new FocusFade());
        int dim=fade.Sample(target,now,_options.Smooth);
        _animating|=fade.Running;
        int phase=current==null ? (view==Last && _options.Remember ? 1 : 0) : view==current ? 2 : 0;
        int pulse=_options.Smooth && _options.Flash ? 0 : -1;
        if(phase==2 && _options.Flash && _history.Flashing(now))
        {
            if(_options.Smooth) { pulse=_history.Pulse(now); _animating=true; }
            else phase=3;
        }
        if(phase==1 && dim==0) return _recent;
        return fade.Mark(_options.Style,phase,dim,pulse);
    }

    public void Settings()
    {
        if (_settings!=null) { _settings.Activate(); return; }
        var enabled=new CheckBox { Content="启用活动窗口标识",IsChecked=_options.Enabled };
        var style=new ComboBox { Width=270,ItemsSource=new[]{"青蓝色四角","顶部短条","四角和顶部短条","独立内边框"},SelectedIndex=_options.Style };
        var remember=new CheckBox { Content="离开游戏时暗色标记最近窗口",IsChecked=_options.Remember };
        var smooth=new CheckBox { Content="流畅模式 · 保持透明度，平滑切换亮度",IsChecked=_options.Smooth };
        var flash=new CheckBox { Content="切换时短暂高亮",IsChecked=_options.Flash };
        var dim=new CheckBox { Content="降低其他窗口亮度",IsChecked=_options.Dim>0 };
        var amount=new Slider { Minimum=30,Maximum=95,Value=_options.Dim==0?75:100-_options.Dim,Width=195 };
        var value=Look.Label("");
        void Sync() { amount.IsEnabled=dim.IsChecked==true; value.Text=$"{amount.Value:F0}%"; }
        dim.IsCheckedChanged+=(_,_)=>Sync();
        amount.ValueChanged+=(_,_)=>Sync();
        Sync();
        var status=Look.Label("流畅模式下高亮柔化为 150 毫秒，关闭可恢复经典悬停效果。",13,"#A7C3D9");
        void Save()
        {
            var next=new Options(enabled.IsChecked==true,style.SelectedIndex,remember.IsChecked==true,
                flash.IsChecked==true,dim.IsChecked==true?100-(int)Math.Round(amount.Value):0,smooth.IsChecked==true);
            try
            {
                File.WriteAllText(_path+".tmp",JsonSerializer.Serialize(next));
                File.Move(_path+".tmp",_path,true);
                Apply(next);
                status.Text="已应用";
            }
            catch(Exception e) { status.Text="保存失败 "+e.Message; }
        }
        _settings=new Window {
            Title="活动窗口标识",Width=390,SizeToContent=SizeToContent.Height,CanResize=false,
            RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Dark,Background=Look.Ink("#101E2C"),
            Content=new StackPanel { Margin=new Avalonia.Thickness(20),Spacing=9,Children={
                Look.Label("活动窗口标识",21),enabled,style,smooth,flash,remember,dim,
                Look.Row(Look.Label("亮度  "),amount,value),status,Look.Button("应用设置",Save,true)
            }}
        };
        _settings.Closed+=(_,_)=>_settings=null;
        _settings.Show();
    }
    public void Dispose() { _manager.FocusChanged=null; _timer.Stop(); _settings?.Close(); }
}

internal sealed class FocusHistory<T> where T:class
{
    internal T Last { get; private set; }
    private long _until;
    private long? _lost;
    private bool _active;
    internal bool Flashing(long now) => _active && now<_until;
    internal int Pulse(long now) => (int)Math.Clamp((_until-now)*100/150,0,100);
    internal T Observe(T current,bool retained,long now,bool smooth=true)
    {
        if(!retained) { Last=null; _lost=null; }
        if(current==null && smooth && retained && _active && now-(_lost??=now)<135)
            return Last;
        _lost=null;
        if(current!=null)
        {
            if(current!=Last || !_active) _until=now+(smooth?150:350);
            Last=current;
        }
        _active=current!=null;
        return current;
    }
}

internal sealed class FocusFade
{
    private int _from,_target=-1;
    private long _start;
    private FocusMark _mark;
    internal bool Running { get; private set; }
    internal int Sample(int target,long now,bool smooth)
    {
        if(!smooth || _target<0)
        {
            _from=_target=target;
            Running=false;
            return target;
        }
        double t=Math.Clamp((now-_start)/110d,0,1);
        int value=(int)Math.Round(_from+(_target-_from)*t*t*(3-2*t));
        if(_target!=target)
        {
            _from=value;
            _target=target;
            _start=now;
        }
        Running=value!=target;
        if(!Running) _from=target;
        return value;
    }
    internal FocusMark Mark(int style,int phase,int dim,int pulse)
    {
        if(phase==0 && dim==0) return _mark=null;
        if(_mark==null || _mark.Style!=style || _mark.Phase!=phase || _mark.Dim!=dim || _mark.Pulse!=pulse)
            _mark=new(style,phase,dim,pulse);
        return _mark;
    }
}
