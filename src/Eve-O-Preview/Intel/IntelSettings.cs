using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace EveOPreview.Intel;

internal static class Look
{
    internal static IBrush Ink(string hex) => new SolidColorBrush(Color.Parse(hex));
    internal static string Signal(int level) => level switch
    {
        -1=>"#C084FC", 0=>"#56677A", 1=>"#38BDF8", 2=>"#FACC15", 3=>"#FF8A18", 4=>"#FF4343", _=>"#FF1744"
    };
    internal static TextBlock Label(string text,int size=14,string color="#DAE7F5") =>
        new() { Text=text, FontSize=size, Foreground=Ink(color), VerticalAlignment=VerticalAlignment.Center, TextWrapping=TextWrapping.Wrap };
    internal static Button Button(string title,Action click,bool accent=false)
    {
        var b = new Button { Content=title,Background=Ink(accent?"#117A83":"#233547"),Foreground=Brushes.White,
            Padding=new Thickness(13,8),CornerRadius=new CornerRadius(6),Margin=new Thickness(0,2,6,2) };
        b.Click += (_,_)=>click();
        return b;
    }
    internal static WrapPanel Row(params Control[] items)
    {
        var row = new WrapPanel();
        foreach (var item in items) row.Children.Add(item);
        return row;
    }
}

internal sealed class IntelSettings : Window
{
    private readonly TextBlock _status = Look.Label("正在加载本地星图…",14,"#66DFDB");
    private readonly TextBlock _diagnostics = Look.Label("",13,"#A8BACD");
    private readonly TextBlock _pilots = Look.Label("",13);
    private readonly TextBlock _notice = Look.Label("",13,"#FACC15");
    public void Error(string message) { _status.Text=message; _diagnostics.Text="读取失败，正在重试"; _pilots.Text=""; }
    public void Refresh(IntelFrame f)
    {
        _status.Text = f.Status+"   /   "+f.Reports.Length+" 条有效报告";
        _status.Foreground=Look.Ink(f.Healthy?"#66DFDB":"#F6C76F");
        _diagnostics.Text=f.Diagnostics;
        _pilots.Text = f.Pilots.Length==0 ? "等待角色窗口" : string.Join("\n",f.Pilots.Select(p=>
            p.Name+"   ·   "+(p.Active?"刷怪":"非绿框")+"   ·   "+(p.System==""?"未知位置 · "+p.LocationHint:p.System)+
            (f.Threats.GetValueOrDefault(p.System)?.FirstOrDefault() is {} t ? $"   →   {t.Report.System}   {t.Jumps} 跳":"")));
    }

    public IntelSettings(IntelOptions o, Action save, Action radar, Action<string> simulate, Action test)
    {
        RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Dark;
        Title="星系情报预警   /   EVE-O Preview Plus";
        Width=660; Height=770; MinWidth=460; MinHeight=410;
        Background=Look.Ink("#0D1722"); Foreground=Brushes.White;
        var panel = new StackPanel { Spacing=9,Margin=new Thickness(24,18) };
        var changes = new List<Action>();
        CheckBox Toggle(string name,bool initial,Action<bool> set)
        {
            var control = new CheckBox { Content=name, IsChecked=initial,Foreground=Brushes.White,Margin=new Thickness(0,0,16,0) };
            changes.Add(()=>set(control.IsChecked==true));
            return control;
        }
        StackPanel Number(string name,int value,int min,int max,Action<int> set)
        {
            var n = new NumericUpDown { Value=value, Minimum=min, Maximum=max, Width=126, FormatString="0",Increment=1 };
            changes.Add(()=>set(Math.Clamp((int)(n.Value??value),min,max)));
            return new StackPanel { Spacing=4,Margin=new Thickness(0,4,14,4),Children={Look.Label(name,12,"#A8BACD"),n} };
        }
        void Section(string name) => panel.Children.Add(new Border { Padding=new Thickness(0,14,0,2),
            BorderBrush=Look.Ink("#304459"),BorderThickness=new Thickness(0,1,0,0),Child=Look.Label(name,16,"#64DCD7") });
        panel.Children.Add(Look.Label("星系情报预警",24));
        panel.Children.Add(_status);
        panel.Children.Add(new Border { Background=Look.Ink("#152536"),Padding=new Thickness(12,10),
            CornerRadius=new CornerRadius(6),Child=new ScrollViewer { Content=_diagnostics, MaxHeight=210 } });
        panel.Children.Add(new ScrollViewer { Content=_pilots,MaxHeight=112 });
        panel.Children.Add(Look.Row(Toggle("启用频道监控",o.Enabled,v=>o.Enabled=v),Look.Label("预警频道 · 每行一个，自动去重")));
        var channel = new TextBox { Text=o.Channel,AcceptsReturn=true,MinHeight=88,MaxHeight=180,Watermark="输入频道全名，按回车添加下一个频道" };
        panel.Children.Add(channel);
        panel.Children.Add(Look.Label("仅分析本地聊天记录。定位需要开启游戏内本地频道聊天日志，可独立于战斗统计使用。未收到情报不代表安全。",13,"#A8BACD"));
        Section("右下角预警灯");
        panel.Children.Add(Look.Row(Enumerable.Range(0,6).Select(i=>(Control)new Border { Margin=new Thickness(0,0,12,0),
            Child=Look.Label(new[]{"● 待命","● 外围","● 3 跳","● 2 跳","● 相邻","● 本地"}[i],14,Look.Signal(i)) }).ToArray()));
        panel.Children.Add(Look.Row(Toggle("显示跳数",o.ShowJumps,v=>o.ShowJumps=v),Toggle("趋势箭头",o.ShowTrend,v=>o.ShowTrend=v),
            Toggle("高危光晕",o.Glow,v=>o.Glow=v),Toggle("隐藏灰灯",o.HideIdle,v=>o.HideIdle=v)));
        panel.Children.Add(Look.Row(Number("直径 px",o.Size,10,40,v=>o.Size=v),Number("右边距 px",o.OffsetX,0,200,v=>o.OffsetX=v),
            Number("下边距 px",o.OffsetY,0,200,v=>o.OffsetY=v),Number("预警范围 / 跳",o.Radius,3,12,v=>o.Radius=v)));
        Section("语音与时效");
        panel.Children.Add(Look.Row(Toggle("语音提醒",o.Voice,v=>o.Voice=v),Toggle("仅绿框角色播报",o.OnlyActive,v=>o.OnlyActive=v),
            Toggle("播报离开星系",o.ClearVoice,v=>o.ClearVoice=v),Look.Button("试听",test)));
        panel.Children.Add(Look.Row(Number("音量 %",o.Volume,0,100,v=>o.Volume=v),Number("重复秒数 · 0 关闭",o.Cooldown,0,600,v=>o.Cooldown=v),
            Number("轨迹保留秒数",o.TrackSeconds,30,900,v=>o.TrackSeconds=v)));
        panel.Children.Add(Look.Row(Number("普通情报 / 秒",o.Ttl,15,900,v=>o.Ttl=v),Number("5+ 舰队 / 秒",o.FleetTtl,15,900,v=>o.FleetTtl=v),
            Number("10+ 舰队 / 秒",o.LargeTtl,15,900,v=>o.LargeTtl=v)));
        Section("模拟预警");
        panel.Children.Add(Look.Label("模拟会临时替代真实灯光、语音和地图。45 秒后或关闭设置时恢复，频道仍在后台接收。",13,"#F6C76F"));
        var row = new WrapPanel();
        foreach (var (title,cmd) in new[]{("5 跳","5"),("3 跳","3"),("2 跳","2"),("1 跳","1"),("本地","0"),("10+","fleet"),
            ("逐步靠近","approach"),("逐步远离","retreat"),("离开星系","clear"),("退出模拟","stop")})
            row.Children.Add(Look.Button(title,()=>simulate(cmd),cmd=="stop"));
        panel.Children.Add(row);
        void Apply()
        {
            var names=ChannelLogs.Names(channel.Text);
            if (names.Length==0 || names.Any(n=>n.IndexOfAny(System.IO.Path.GetInvalidFileNameChars())>=0))
            { _notice.Text="请填写有效频道名，每行一个"; return; }
            channel.Text=o.Channel=string.Join(Environment.NewLine,names);
            foreach (var apply in changes) apply();
            save();
            _notice.Text=$"已应用 · {names.Length} 个频道";
        }
        var footer = new Border { Padding=new Thickness(20,12),Background=Look.Ink("#152536"),
            Child=Look.Row(Look.Button("应用设置",Apply,true),Look.Button("打开星系雷达",radar),_notice) };
        DockPanel.SetDock(footer,Dock.Bottom);
        Content = new DockPanel { Background=Background,Children={footer,new ScrollViewer { Content=panel }} };
    }
}
