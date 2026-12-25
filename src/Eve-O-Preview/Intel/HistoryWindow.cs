using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace EveOPreview.Intel;

internal sealed class HistoryWindow : Window
{
    private readonly TextBlock _region=Look.Label("等待角色位置",14,"#72E2D4");
    private readonly ComboBox _period=new(){Width=108, ItemsSource=new[]{"近 7 天","近 30 天","近 90 天","近 365 天","全部历史"},SelectedIndex=2},
        _start=new(){Width=87,ItemsSource=Enumerable.Range(0,24).Select(i=>$"{i:00}:00").ToArray(),SelectedIndex=0},
        _end=new(){Width=87,ItemsSource=Enumerable.Range(1,24).Select(i=>$"{i:00}:00").ToArray(),SelectedIndex=23};
    private readonly TextBox _filter=new(){Width=146,Watermark="搜索星系"};
    private readonly TextBlock _status=Look.Label("正在读取本地归档…",13,"#ADC2D8");
    private readonly TextBlock _counts=Look.Label("",14,"#72E2D4");
    private readonly TextBlock _detail=Look.Label("",14);
    private readonly StackPanel _hours=new(){Orientation=Orientation.Horizontal,Spacing=3};
    private readonly StackPanel _trend=new(){Orientation=Orientation.Horizontal,Spacing=4};
    private readonly StackPanel _rows=new(){Spacing=3};
    private readonly Button _sort=Look.Button("高分优先",()=>{});
    private readonly ScrollViewer _scroll=new();
    private string _center;
    private bool _reverse;
    private int _revision;
    private HistorySnapshot _data;
    private RiskSummary _summary;
    private string _selection="";
    internal bool Ready => _summary!=null;

    public HistoryWindow(Action reload)
    {
        RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Dark;
        Title="星系安全分析  /  EVE-O Preview Plus";
        Width=956; Height=760; MinWidth=890; MinHeight=560;
        Background=Look.Ink("#0B1521"); Foreground=Brushes.White;
        _scroll.Content=_rows;
        _sort.Click+=(_,_)=>{_reverse=!_reverse; ShowRows();};
        _filter.TextChanged+=(_,_)=>ShowRows();
        foreach(var box in new[]{_period,_start,_end}) box.SelectionChanged+=(_,_)=>Calculate();
        var header=new StackPanel { Spacing=10, Children={
            Look.Row(Look.Label("星系安全分析     ",23),Look.Button("刷新归档",reload),_sort),
            _status,
            Look.Row(_region,Look.Label("    "),_period,Look.Label("    本地时间   "),_start,Look.Label("  至  "),_end,Look.Label("    "),_filter),
            _counts,
            new Border { CornerRadius=new CornerRadius(8),Background=Look.Ink("#142437"),Padding=new Thickness(14,10),
                Child=new StackPanel {Spacing=6,Children={_detail,_hours,
                    Look.Label("上图为全天逐小时报敌率，灰色无样本。下图为所选时段最近 14 个有记录日期，悬停查看报敌段数。",12,"#A9BDD1"),
                    _trend}}},
            new Border {Height=1,Background=Look.Ink("#2B4054")} }};
        var footer=new Expander { Header="统计口径与样本限制  ·  分数越高，历史报敌越少",HorizontalAlignment=HorizontalAlignment.Stretch,
            Content=Look.Label("每 15 分钟为一段，只计本星域有报敌或清场的完整时段。报敌率 = 报敌段数 ÷ 星域活跃段数。\n"+
            "分数 = 100 × [1 − (普通本地段 × 0.8 + 本地 10+ 段 + 仅一跳段 × 0.35) ÷ 活跃段数]。\n"+
            "可比较需本星域至少 24 个活跃段，跨 3 天，且该星系至少有 3 段记录，跨 2 天。\n"+
            "少样本只供参考。无报告不能证明安全，频道覆盖、人口、漏报和重复巡逻都会影响统计。模拟数据不参与。",13,"#B7CADD")};
        DockPanel.SetDock(header,Dock.Top); DockPanel.SetDock(footer,Dock.Bottom);
        Content=new DockPanel { Background=Background,Margin=new Thickness(20,14),Children={header,footer,_scroll} };
        Closed+=(_,_)=>_revision++;
    }

    internal void Unknown()
    {
        _revision++; _data=null; _summary=null; _center="";
        _region.Text="等待角色位置"; _status.Text="未定位角色，暂不分析";
        _counts.Text=_detail.Text="";
        _hours.Children.Clear(); _trend.Children.Clear(); _rows.Children.Clear();
    }

    internal void Error(string status)=>_status.Text=status;
    internal void Update(HistorySnapshot data,string center)
    {
        _status.Text=$"{ChannelLogs.Names(data.Channel).Length} 个频道   ·   {data.Files} 份日志   ·   {data.Updated.LocalDateTime:MM-dd HH:mm} 更新"+
            (data.Skipped>0?$"   ·   {data.Skipped} 份暂不可读":"")+"   ·   频道报告频率，非实际遇敌概率";
        if (_center==center && _data?.Bins==data.Bins && _data.Updated.ToUnixTimeSeconds()/900==data.Updated.ToUnixTimeSeconds()/900) return;
        if (_center!=center)
        {
            _center=center;
            _selection=center;
            _filter.Text="";
            _region.Text=data.Map.Regions[data.Map.RegionOf(center)]+"  ·  "+center;
        }
        _data=data;
        Calculate();
    }

    private async void Calculate()
    {
        if(_data==null||_period.SelectedIndex<0) return;
        int id=_data.Map.RegionOf(_center),days=new[]{7,30,90,365,0}[_period.SelectedIndex], start=_start.SelectedIndex,end=_end.SelectedIndex+1;
        int revision=++_revision;
        var snapshot=_data;
        try
        {
            var result=await Task.Run(()=>RiskAnalysis.Calculate(snapshot,days,start,end,id));
            if(revision!=_revision) return;
            _summary=result;
            ShowRows();
        }
        catch(Exception e) { Error("统计失败 · "+e.Message); }
    }

    private void ShowRows()
    {
        if(_summary==null) return;
        _sort.Content=_reverse?"高风险优先":"高分优先";
        var rows=_summary.Systems.Where(r=>r.Name.Contains(_filter.Text?.Trim()??"",StringComparison.OrdinalIgnoreCase));
        if (_reverse) rows=rows.OrderByDescending(r=>r.Ranked).ThenBy(r=>r.Score??101);
        var items=rows.ToArray();
        _counts.Text=$"星域活跃 {_summary.Windows} 段  /  {_summary.Days} 天     ·     {items.Length} 个星系     ·     {items.Count(r=>r.Ranked)} 个样本达标     ·     清场不会删除历史敌情";
        _rows.Children.Clear();
        _scroll.Offset=default;
        _rows.Children.Add(Line(["星系","安全分","报敌率","报敌段","仅一跳段","10+ 段","有记录天数","样本"],true));
        foreach(var row in items)
        {
            var cells=Line([row.Name,row.Score?.ToString("F1")??"—",row.Score.HasValue?row.Rate.ToString("P2"):"—",
                row.Hits.ToString(),row.Nearby.ToString(),row.Fleets.ToString(),
                row.Days.ToString(),row.Ranked?"可比较":row.Score.HasValue?"仅参考":"无记录"],false);
            var button=new Button { Content=cells,Padding=new Thickness(0,5),HorizontalAlignment=HorizontalAlignment.Stretch,
                HorizontalContentAlignment=HorizontalAlignment.Left,Background=Look.Ink(row.Name==_center?"#16404A":"#112030") };
            button.Click+=(_,_)=>Select(row);
            _rows.Children.Add(button);
        }
        if (items.Length==0) { _detail.Text="当前条件没有可显示的记录"; _hours.Children.Clear(); _trend.Children.Clear(); return; }
        Select(items.FirstOrDefault(x=>x.Name==_selection)??items.FirstOrDefault(x=>x.Name==_center)??items[0]);
    }
    private static StackPanel Line(string[] values,bool head)
    {
        var row=new StackPanel { Orientation=Orientation.Horizontal,Margin=new Thickness(8,2) };
        int[] widths=[209,78,95,70,90,70,99,77];
        for(int i=0;i<values.Length;i++)
        {
            var cell=Look.Label(values[i],13,head?"#97AEC6":i==1?"#60DACE":i==7 && values[i]!="可比较"?"#D6B981":"#E0EBF6");
            cell.Width=widths[i]; cell.TextWrapping=TextWrapping.NoWrap; cell.TextTrimming=TextTrimming.CharacterEllipsis;
            row.Children.Add(cell);
        }
        return row;
    }
    private void Select(RiskRow row)
    {
        _selection=row.Name;
        _detail.Text=$"{row.Name}   ·   所选时段报敌 {row.Hits} / {row.Windows}   ·   有记录 {row.Mentioned} 段   ·   "+(row.Mentioned==0?"样本缺失，不能判断安全":"24 小时分布");
        _trend.Children.Clear();
        var enemy=_summary.Bins.Where(b=>b.Enemy && b.System==row.Name)
            .Select(b=>b.Slot).ToHashSet();
        foreach(var day in _summary.Selected.GroupBy(p=>p.Value.Date).OrderBy(g=>g.Key).TakeLast(14))
        {
            int hits=day.Count(p=>enemy.Contains(p.Key)), total=day.Count();
            double rate=(double)hits/total;
            var tile=new Border {Width=54,Height=40,CornerRadius=new CornerRadius(4),
                Background=Look.Ink(hits==0?"#1F5058":rate<.05?"#906C30":rate<.2?"#A44B2D":"#A53044"),
                Child=new TextBlock { Text=$"{day.Key:MM/dd}\n{hits}/{total}",TextAlignment=TextAlignment.Center,
                    FontSize=12,Foreground=Brushes.White,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center }};
            ToolTip.SetTip(tile,$"{day.Key:yyyy-MM-dd}  ·  {hits}/{total}  ·  {rate:P2}");
            _trend.Children.Add(tile);
        }
        _hours.Children.Clear();
        for(int h=0;h<24;h++)
        {
            int total=_summary.Hours[h],hits=row.HourHits[h];
            double rate=total==0?0:(double)hits/total;
            var block=new Border { Width=31,Height=29,CornerRadius=new CornerRadius(4),
                Background=Look.Ink(total==0?"#394757":hits==0?"#1F5058":rate<.05?"#906C30":rate<.2?"#A44B2D":"#A53044"),
                Child=new TextBlock { Text=h.ToString("00"),Foreground=Brushes.White,FontSize=12,
                    VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center }};
            ToolTip.SetTip(block,total==0?"无活跃记录":$"{h:00} 时  ·  {hits}/{total}  ·  {rate:P2}");
            _hours.Children.Add(block);
        }
    }
}
