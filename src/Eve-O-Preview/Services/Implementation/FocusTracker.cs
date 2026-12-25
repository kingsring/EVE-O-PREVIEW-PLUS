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
    internal void RefreshFocus(FocusTracker tracker, nint foreground, long now)
    {
        if (_stopped || _thumbnailViews == null) return;
        ThumbnailView Client(nint id) => _thumbnailViews.TryGetValue(id, out var entry) &&
            entry is ThumbnailView v && !v.IsDisposed && v.Title?.StartsWith("EVE - ", StringComparison.Ordinal)==true ? v : null;
        var current=Client(foreground);
        tracker.Observe(current, tracker.Last is { } last && Client(last.Id)==last, now);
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
    private sealed record Options(bool Enabled=true, int Style=0, bool Remember=true, bool Flash=true, int Dim=0);
    internal static void Validate(string json) => _=JsonSerializer.Deserialize<Options>(json) ?? throw new InvalidDataException("活动窗口设置无效");
    private readonly DispatcherTimer _timer = new() { Interval=TimeSpan.FromMilliseconds(65) };
    private readonly ThumbnailManager _manager;
    private readonly string _path;
    private Options _options = new();
    private Window _settings;
    private readonly FocusHistory<ThumbnailView> _history=new();
    private FocusMark _bright, _flash, _recent, _dim;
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
        Apply(_options);
    }

    private void Refresh() => _manager.RefreshFocus(this,User32NativeMethods.GetForegroundWindow(),Environment.TickCount64);

    private void Apply(Options settings)
    {
        _options=settings with { Style=Math.Clamp(settings.Style,0,3), Dim=Math.Clamp(settings.Dim,0,70) };
        _bright=new(_options.Style,2,0);
        _flash=new(_options.Style,3,0);
        _recent=new(_options.Style,1,0);
        _dim=_options.Dim>0 ? new(0,0,_options.Dim) : null;
        if (_options.Enabled) _timer.Start(); else _timer.Stop();
        Refresh();
    }

    internal void Observe(ThumbnailView current,bool retained,long now) => _history.Observe(current,retained,now);
    internal FocusMark Mark(ThumbnailView view,ThumbnailView current,long now)
    {
        if (!_options.Enabled) return null;
        if (current==null) return view==Last && _options.Remember ? _recent : null;
        if (view!=current) return _dim;
        return _options.Flash && _history.Flashing(now) ? _flash : _bright;
    }

    public void Settings()
    {
        if (_settings!=null) { _settings.Activate(); return; }
        var enabled=new CheckBox { Content="启用活动窗口标识",IsChecked=_options.Enabled };
        var style=new ComboBox { Width=270,ItemsSource=new[]{"青蓝色四角","顶部短条","四角和顶部短条","独立内边框"},SelectedIndex=_options.Style };
        var remember=new CheckBox { Content="离开游戏时暗色标记最近窗口",IsChecked=_options.Remember };
        var flash=new CheckBox { Content="切换时短暂高亮（350 毫秒）",IsChecked=_options.Flash };
        var dim=new CheckBox { Content="降低其他窗口亮度",IsChecked=_options.Dim>0 };
        var amount=new Slider { Minimum=30,Maximum=95,Value=_options.Dim==0?75:100-_options.Dim,Width=195 };
        var value=Look.Label("");
        void Sync() { amount.IsEnabled=dim.IsChecked==true; value.Text=$"{amount.Value:F0}%"; }
        dim.IsCheckedChanged+=(_,_)=>Sync();
        amount.ValueChanged+=(_,_)=>Sync();
        Sync();
        var status=Look.Label("仅在游戏处于前台时降低其他预览亮度。",13,"#A7C3D9");
        void Save()
        {
            var next=new Options(enabled.IsChecked==true,style.SelectedIndex,remember.IsChecked==true,
                flash.IsChecked==true,dim.IsChecked==true?100-(int)Math.Round(amount.Value):0);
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
                Look.Label("活动窗口标识",21),enabled,style,flash,remember,dim,
                Look.Row(Look.Label("亮度  "),amount,value),status,Look.Button("应用设置",Save,true)
            }}
        };
        _settings.Closed+=(_,_)=>_settings=null;
        _settings.Show();
    }
    public void Dispose() { _timer.Stop(); _settings?.Close(); }
}

internal sealed class FocusHistory<T> where T:class
{
    internal T Last { get; private set; }
    private long _until;
    private bool _active;
    internal bool Flashing(long now) => _active && now<_until;
    internal void Observe(T current,bool retained,long now)
    {
        if (!retained) Last=null;
        if (current!=null)
        {
            if (current!=Last || !_active) _until=now+350;
            Last=current;
        }
        _active=current!=null;
    }
}
