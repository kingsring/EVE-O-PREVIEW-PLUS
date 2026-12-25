using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace EveOPreview.Intel;

internal sealed class RadarWindow : Window
{
    private readonly IntelOptions _options;
    private readonly Action _save;
    private readonly RadarPanel _panel;
    private IntelFrame _frame;
    internal HourHeat Heat { get=>_panel.Heat; set=>_panel.Heat=value; }
    public void Refresh(IntelFrame frame) => _panel.Refresh(_frame=frame);
    internal FloatingRadar Floating { get; private set; }
    public void Error(string text)
    {
        _panel.Error(text);
        if (Floating!=null) { ShowFull();  }
    }
    internal void ShowFull()
    {
        Floating?.Dispose();
        Floating=null;
        if (!IsVisible) Show();
        WindowState=WindowState.Normal;
        Activate();
        _panel.ResetDrawing();
    }
    internal void ToggleFloating()
    {
        if (Floating!=null) { ShowFull(); return; }
        bool custom=_options.FloatingAnchor==5 && _options.FloatingX.HasValue && _options.FloatingY.HasValue;
        var saved=custom?new PixelPoint(_options.FloatingX.Value,_options.FloatingY.Value):Position;
        var screen=Screens.ScreenFromPoint(saved)??Screens.Primary;
        if (screen==null) return;
        var area=screen.WorkingArea;
        double scale=screen.Scaling;
        int w=(int)Math.Round(Math.Clamp(_options.FloatingWidth,160,420)*scale);
        int h=(int)Math.Round(w*.64+20*scale);
        int gap=(int)(16*scale);
        int anchor=_options.FloatingAnchor;
        int x=anchor is 1 or 3 ? area.Right-w-gap : area.X+gap;
        int y=anchor is 2 or 3 ? area.Bottom-h-gap : area.Y+gap;
        if (anchor==4 || custom)
        {
            x=Math.Clamp(saved.X,area.X,Math.Max(area.X,area.Right-w));
            y=Math.Clamp(saved.Y,area.Y,Math.Max(area.Y,area.Bottom-h));
        }
        try
        {
            Floating=new(new System.Drawing.Point(x,y),new System.Drawing.Size(w,h),scale,_options.RadarOpacity);
            Floating.Failed+=Error;
            Floating.Dropped+=point=>{
                var target=Screens.ScreenFromPoint(new PixelPoint(point.X+w/2,point.Y+h/2))??screen;
                var bounds=target.WorkingArea;
                point.X=Math.Clamp(point.X,bounds.X,Math.Max(bounds.X,bounds.Right-w));
                point.Y=Math.Clamp(point.Y,bounds.Y,Math.Max(bounds.Y,bounds.Bottom-h));
                Floating.MoveTo(point);
                _options.FloatingX=point.X;
                _options.FloatingY=point.Y;
                _options.FloatingAnchor=5;
                _save();
            };
            if (_frame!=null) Refresh(_frame);
            Hide();
            _save();
        }
        catch(Exception ex) { Error(ex.Message); }
    }

    public RadarWindow(IntelOptions options, Action save, Action settings, Action history=null)
    {
        RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Dark;
        _options=options; _save=save;
        Title="星系雷达   /   EVE-O Preview Plus";
        Topmost=options.Topmost; ShowActivated=false;
        Width=Math.Clamp(options.RadarWidth,400,2400); Height=Math.Clamp(options.RadarHeight,300,1600);
        MinWidth=400; MinHeight=300;
        Opacity=Math.Clamp(options.RadarOpacity,.5,1);
        if (options.RadarX is int x && Screens.All.Any(s=>s.WorkingArea.Contains(new PixelPoint(x+40,options.RadarY+10))))
        { WindowStartupLocation=WindowStartupLocation.Manual; Position=new PixelPoint(x,options.RadarY); }
        Closed+=(_,_)=> { Floating?.Dispose(); Floating=null; if (WindowState==WindowState.Normal) {
            options.RadarX=Position.X; options.RadarY=Position.Y; options.RadarWidth=Bounds.Width; options.RadarHeight=Bounds.Height; }
            save(); };
        Background=Look.Ink("#101E2C"); Foreground=Brushes.White;
        Content=_panel=new RadarPanel(options,save,settings,history,ToggleFloating,this);
    }
}

internal sealed class RadarPanel : UserControl
{
    internal void ResetDrawing()=>_drawingKey=null;
    private readonly IntelOptions _options;
    private readonly Action _save;
    private readonly TextBlock _status = Look.Label("加载星门网络…",13,"#64DCD7");
    private readonly TextBlock _list = Look.Label("",13);
    private readonly TextBlock _feed = Look.Label("",12,"#ABC1D5");
    private static string Hops(int n) => n==int.MaxValue ? "无星门路线" : $"{n} 跳";
    private readonly TextBlock _hint = Look.Label("",12,"#FACC15");
    private readonly TextBox _system = new() { Width=120,Watermark="中心星系" };
    private readonly Canvas _canvas = new() { Background=Look.Ink("#09131D") };
    private readonly ScrollViewer _scroll;
    private readonly Dictionary<string,Point> _positions = new();
    private readonly Dictionary<string,(Border Node,TextBlock Name)> _nodes = new();
    private readonly List<(string From,string To,Line Line)> _lines = [];
    private readonly List<Control> _arrows = [];
    private readonly List<Control> _labels = [];
    private IntelFrame _frame;
    private string _center="", _key="", _drag;
    private Point _origin, _initial;
    private double _zoom=1;
    private bool _edit;
    private string _drawingKey;
    private bool _fitPending;
    private readonly ComboBox _region = new() { Width=230, Margin=new Thickness(0,2,6,2) };
    private int[] _regionIds=[];
    private readonly Action _syncControls;
    private bool Regional => _frame?.DisplayRegion>0;
    private bool Compact => Regional && _zoom<.62;
    private readonly RadarWindow _window;
    private FloatingRadar Floating => _window?.Floating;
    internal void Error(string text) => _status.Text=text;
    internal RadarPanel(IntelOptions options, Action save, Action settings, Action history, Action toggle, RadarWindow window=null)
    {
        _window=window;
        _options=options;
        _save=save;
        Background=Look.Ink("#101E2C");
        Foreground=Brushes.White;
        _system.Text=options.Center;
        _scroll=new ScrollViewer { Content=_canvas,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        var scope=new ComboBox { ItemsSource=new[]{"按跳数","整个星座","整个星域"},
            SelectedIndex=options.WholeRegion?2:options.WholeConstellation?1:0,Width=116,Margin=new Thickness(0,2,6,2) };
        _region.IsVisible=options.WholeRegion;
        _system.Width=96;
        void Choose()
        {
            if (_frame == null) return;
            string name=_frame.Map.Normalize(_system.Text);
            if (name=="")
            {
                int id=_frame.Map.FindRegion(_system.Text);
                if (id==0) { _hint.Text="找不到星系或星域"; return; }
                _region.SelectedIndex=Array.IndexOf(_regionIds,id);
                scope.SelectedIndex=2;
                _system.Text=_center; _hint.Text="";
                return;
            }
            _hint.Text="";
            if (options.WholeRegion) _region.SelectedIndex=0;
            options.Center=name; _system.Text=name; save();
        }
        _system.KeyDown+=(_,e)=> { if(e.Key==Key.Enter) Choose(); };
        var pin=new CheckBox { Content="置顶",IsVisible=window!=null,IsChecked=options.Topmost,Foreground=Brushes.White };
        pin.IsCheckedChanged+=(_,_)=> { options.Topmost=window.Topmost=pin.IsChecked==true; save(); };
        scope.SelectionChanged+=(_,_)=>{
            options.WholeConstellation=scope.SelectedIndex==1;
            _region.IsVisible=options.WholeRegion=scope.SelectedIndex==2;
            save();
        };
        ToolTip.SetTip(scope,"星域可单独选择。预警灯和语音仍按角色的跳数计算。");
        ToolTip.SetTip(_system,"输入中心星系或中英文星域名，按回车定位");
        int[] widths=[180,240,320,400];
        var sizePicker=new ComboBox { Width=98,ItemsSource=widths.Select(w=>w+" px").ToArray(),
            SelectedIndex=Array.IndexOf(widths,options.FloatingWidth),Margin=new Thickness(0,2,5,2) };
        var corner=new ComboBox { Width=118,ItemsSource=new[]{"左上角","右上角","左下角","右下角","窗口原位","自定义位置"},
            SelectedIndex=Math.Clamp(options.FloatingAnchor,0,5),Margin=new Thickness(0,2,5,2) };
        sizePicker.SelectionChanged+=(_,_)=>{ if(sizePicker.SelectedIndex>=0) { options.FloatingWidth=widths[sizePicker.SelectedIndex]; save(); } };
        corner.SelectionChanged+=(_,_)=>{ options.FloatingAnchor=corner.SelectedIndex; save(); };
        _syncControls=()=>{
            scope.SelectedIndex=options.WholeRegion?2:options.WholeConstellation?1:0;
            sizePicker.SelectedIndex=Array.IndexOf(widths,options.FloatingWidth);
            corner.SelectedIndex=Math.Clamp(options.FloatingAnchor,0,5);
            int index=Array.IndexOf(_regionIds,options.RegionId);
            if(index>=0) _region.SelectedIndex=index;
        };
        var mini=Look.Button("悬浮模式",toggle,true);
        ToolTip.SetTip(mini,"透明置顶，左键穿透，按住右键拖动并松开保存。悬停查看安全分和实时敌情，移开自动隐藏，从托盘切回完整雷达。");
        var top = new StackPanel { Margin=new Thickness(12,8),Spacing=5,Children={
            Look.Row(mini,Look.Button("跟随角色",()=>{
                options.Center=""; options.Pinned=false; options.FollowPilot=""; options.RegionId=0;
                _system.Text=""; _center=""; _hint.Text=""; save();
            }),sizePicker,corner,Look.Label("悬浮时按住右键拖动，松开保存位置",12,"#93AABE")),
            Look.Row(scope,_region,_system,Look.Button("定位",Choose,true),Look.Button("−",()=>Zoom(.8)),Look.Button("+",()=>Zoom(1.25)),
                Look.Button("适配",Fit),Look.Button("居中",FocusCenter),Look.Button("布局",()=>{ _edit=!_edit; _hint.Text=_edit?"拖动节点调整位置，松开自动保存":""; }),
                Look.Button("重排",()=>{options.Layouts.Remove(_key); _key=""; save(); }),
                Look.Button("列表",()=>{ options.ListVisible=!options.ListVisible; save(); }),
                window==null ? new Border { IsVisible=false } : Look.Button("透明度",()=>{ options.RadarOpacity=window.Opacity=window.Opacity<.7?1:window.Opacity-.15; save(); }),
                Look.Button("设置",settings),Look.Button("安全分析",history??(()=>{}),true),pin),_status,_feed,_hint }};
        var bottom=new ScrollViewer { MaxHeight=110,Content=_list,Margin=new Thickness(12,4) };
        DockPanel.SetDock(top,Dock.Top); DockPanel.SetDock(bottom,Dock.Bottom);
        Content=new ThemeVariantScope { RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Dark, Child=new DockPanel { Background=Background,Children={top,bottom,_scroll} } };
    }

    private void Fit()
    {
        if (_positions.Count==0 || _scroll.Bounds.Width<10) return;
        _zoom=Math.Clamp(Math.Min((_scroll.Bounds.Width-18)/(_positions.Values.Max(p=>p.X)+115),
            (_scroll.Bounds.Height-18)/(_positions.Values.Max(p=>p.Y)+85)),Regional?.045:.55,1.2);
        PositionNodes();
        FocusCenter();
        _fitPending=false;
    }

    private void FocusCenter()
    {
        if (!_positions.TryGetValue(_center,out var p)) p=new Point(_canvas.Width/_zoom/2,_canvas.Height/_zoom/2);
        _scroll.Offset=new Vector(Math.Max(0,p.X*_zoom-_scroll.Viewport.Width/2),Math.Max(0,p.Y*_zoom-_scroll.Viewport.Height/2));
    }
    private void Zoom(double scale)
    {
        _fitPending=false;
        _zoom=Math.Clamp(_zoom*scale,Regional?.045:.4,2.5);
        PositionNodes(); Avalonia.Threading.Dispatcher.UIThread.Post(FocusCenter,Avalonia.Threading.DispatcherPriority.Loaded);
    }
    // Start from SDE positions. Separate nearby labels deterministically in units of a node.
    private Dictionary<string,Point> RegionLayout(string[] names)
    {
        Array.Sort(names,StringComparer.Ordinal);
        var coordinates=names.Select(_frame.Map.Position).ToArray();
        double x0=coordinates.Min(p=>p.X), y0=coordinates.Min(p=>p.Y);
        double w=Math.Max(1,coordinates.Max(p=>p.X)-x0), h=Math.Max(1,coordinates.Max(p=>p.Y)-y0);
        double width=Math.Sqrt(names.Length)*1.45, height=width*1.12;
        var points=coordinates.Select(p=>new Point(width*(p.X-x0)/w,height*(1-(p.Y-y0)/h))).ToArray();
        for(int pass=0;pass<80;pass++)
        {
            bool changed=false;
            for(int i=0;i<points.Length;i++)
            for(int j=0;j<i;j++)
            {
                Vector delta=points[i]-points[j];
                double dx=1-Math.Abs(delta.X),dy=1-Math.Abs(delta.Y);
                if(dx<=0 || dy<=0) continue;
                var shift=dx<dy ? new Vector(Math.CopySign(dx*.51,delta.X),0)
                    : new Vector(0,Math.CopySign(dy*.51,delta.Y));
                points[i]+=shift; points[j]-=shift;
                changed=true;
            }
            if(!changed) break;
        }
        double minX=points.Min(p=>p.X),minY=points.Min(p=>p.Y);
        return names.Select((name,i)=>(name,i)).ToDictionary(x=>x.name,x=>
            new Point(95+(points[x.i].X-minX)*116,65+(points[x.i].Y-minY)*58));
    }
    private void LayoutGraph(IReadOnlyDictionary<string,int> distances)
    {
        _positions.Clear(); _nodes.Clear(); _canvas.Children.Clear(); _lines.Clear(); _arrows.Clear(); _labels.Clear();
        var groups=distances.GroupBy(p=>p.Value).OrderBy(g=>g.Key).ToArray();
        int rows=groups.Max(g=>g.Count());
        var local=Regional ? RegionLayout(distances.Keys.ToArray()) : null;
        _options.Layouts.TryGetValue(_key,out var saved);
        foreach(var group in groups)
        {
            int i=0;
            foreach(var pair in group.OrderBy(p=>_frame.Map.Neighbors(p.Key).Where(_positions.ContainsKey)
                .Select(s=>_positions[s].Y).DefaultIfEmpty(0).Average()).ThenBy(p=>p.Key,StringComparer.Ordinal))
            {
                string name=pair.Key;
                var p=local!=null ? local[name] : new Point(95+group.Key*148,75+((rows-group.Count())*.5+i++)*72);
                if (saved!=null && saved.TryGetValue(name,out var xy) && xy.Length==2) p=new Point(xy[0],xy[1]);
                _positions[name]=p;
                var text=Look.Label(name,12);
                text.HorizontalAlignment=HorizontalAlignment.Center;
                var node=new Border { Child=text,Width=104,Height=34,CornerRadius=new CornerRadius(15),BorderThickness=new Thickness(2),
                    Background=Look.Ink("#122435"),BorderBrush=Look.Ink("#506377") };
                node.PointerPressed+=(_,e)=>{
                    if (!_edit) { _system.Text=name; return; }
                    _drag=name; _origin=e.GetPosition(_canvas); _initial=_positions[name]; e.Pointer.Capture(node); };
                node.PointerMoved+=(_,e)=>{
                    if (_drag!=name) return;
                    var delta=e.GetPosition(_canvas)-_origin;
                    _positions[name]=new Point(Math.Max(70,_initial.X+delta.X/_zoom),Math.Max(40,_initial.Y+delta.Y/_zoom));
                    PositionNodes(); };
                node.PointerReleased+=(_,e)=>{
                    if (_drag!=name) return;
                    _drag=null; e.Pointer.Capture(null);
                    _options.Layouts[_key]=_positions.ToDictionary(p=>p.Key,p=>new[]{p.Value.X,p.Value.Y}); _save(); };
                node.PointerCaptureLost+=(_,_)=>_drag=null;
                _nodes[name]=(node,text);
            }
        }
        foreach(var a in _positions.Keys)
        foreach(var b in _frame.Map.Neighbors(a).Where(b=>_positions.ContainsKey(b)&&string.CompareOrdinal(a,b)<0))
        {
            var line=new Line { StrokeThickness=1.5,Stroke=Look.Ink("#36516B"),IsHitTestVisible=false };
            _lines.Add((a,b,line)); _canvas.Children.Add(line);
        }
        foreach(var n in _nodes.Values) _canvas.Children.Add(n.Node);
        PositionNodes();
        _fitPending=true;
        Avalonia.Threading.Dispatcher.UIThread.Post(Fit,Avalonia.Threading.DispatcherPriority.Loaded);
    }
    private void PositionNodes()
    {
        if (_positions.Count==0) return;
        _drawingKey=null;
        _canvas.Width=(_positions.Values.Max(p=>p.X)+130)*_zoom;
        _canvas.Height=(_positions.Values.Max(p=>p.Y)+85)*_zoom;
        foreach(var (name,p) in _positions)
        {
            var (node,label)=_nodes[name];
            node.Width=Compact ? Math.Clamp(35*_zoom,6,14) : 104*_zoom;
            node.Height=Compact ? node.Width : 34*_zoom;
            label.IsVisible=!Compact;
            label.FontSize=12*_zoom;
            Canvas.SetLeft(node,p.X*_zoom-node.Width/2); Canvas.SetTop(node,p.Y*_zoom-node.Height/2);
        }
        foreach(var (a,b,line) in _lines)
        {
            line.StartPoint=_positions[a]*_zoom; line.EndPoint=_positions[b]*_zoom;
        }
    }
    internal HourHeat Heat { get; set; }
    private HourHeat _drawnHeat;
    public void Refresh(IntelFrame frame)
    {
        _frame=frame;
        _syncControls();
        if (_regionIds.Length==0 && frame.Map.Regions.Count>0)
        {
            var regions=frame.Map.Regions.OrderBy(p=>p.Key is 10000003 or 10000015 or 10000010 or 10000029 ? 0:1)
                .ThenBy(p=>p.Value).ToArray();
            _regionIds=[0,..regions.Select(p=>p.Key)];
            _region.ItemsSource=new[]{"跟随中心星系"}.Concat(regions.Select(p=>p.Value)).ToArray();
            _region.SelectedIndex=Math.Max(0,Array.IndexOf(_regionIds,_options.RegionId));
            _region.SelectionChanged+=(_,_)=>{
                if (_region.SelectedIndex<0) return;
                _options.RegionId=_regionIds[_region.SelectedIndex];
                _save();
            };
        }
        string center=_options.ResolveCenter(frame.Map,frame.Pilots);
        if(center=="")
        {
            if(_center!="") _system.Text="";
            _center=_key=_drawingKey="";
            _canvas.Children.Clear(); _positions.Clear(); _nodes.Clear(); _lines.Clear();
            _list.Text=_feed.Text="";
            _status.Text="等待角色定位 · 请检查本地频道日志和预警设置中的定位提示";
            Floating?.WaitForLocation();
            return;
        }
        if (_center!=center) _system.Text=center;
        if (_options.RegionId==0 && _region.SelectedIndex>0) _region.SelectedIndex=0;
        _center=center;
        bool whole=_options.WholeConstellation;
        var distances=Regional ? frame.Map.Region(center,frame.DisplayRegion) : whole ? frame.Map.Constellation(center) : frame.Map.Distances(center,_options.Radius);
        string key=Regional ? "region/"+frame.DisplayRegion : center+"/"+(whole?"constellation":_options.Radius.ToString());
        if (_key!=key) { _key=key; LayoutGraph(distances); }
        if (_fitPending && Floating==null) Fit();
        var threats=Regional ? frame.RegionReports : whole ? frame.ConstellationReports : frame.Threats.GetValueOrDefault(center)??[];
        if (Floating!=null)
        {
            Floating.Update(frame,center,key,_positions,distances,threats,Heat);
            return;
        }
        string range=Regional ? frame.Map.Regions[frame.DisplayRegion] : whole ? "星座 "+frame.Map.ConstellationName(center) : Hops(_options.Radius);
        _status.Text=$"{center}   ·   {range}   /   {distances.Count} 星系   ·   范围内 {threats.Length} 条   /   全频道 {frame.Reports.Length} 条"+(Heat==null?"":$"  ·  近90天 {Heat.Hour:00}时  绿低 橙中 红高");
        _feed.Foreground=Look.Ink(frame.Healthy?"#A8BACD":"#F6C76F");
        var departed=frame.Departed.Where(r=>distances.ContainsKey(r.System)).ToArray();
        _feed.Text=frame.Status+(departed.Length>0?$"   ·   {departed.Length} 条去向待确认":"");
        ToolTip.SetTip(_feed,frame.Diagnostics);
        _list.IsVisible=_options.ListVisible;
        _list.Text=string.Join("\n",threats.Take(30).Select(t=>
            $"{Hops(t.Jumps)}   {t.Report.System}   {(t.Trend==1?"↓ 靠近":t.Trend==-1?"↑ 远离":"")}  {Math.Max(0,(int)(DateTimeOffset.UtcNow-t.Report.At).TotalSeconds)} 秒前    {t.Report.Display}"));
        foreach(var r in departed.Take(12))
            _list.Text+=$"\n{r.At.LocalDateTime:HH:mm:ss}  已离开 {r.System} · 去向待确认  {r.Display}";
        string drawingKey = string.Join('|',departed.Select(r=>r.System+r.At.Ticks+r.Display))+center+";"+string.Join('|',frame.Pilots.Select(p=>p.System))+";"+
            string.Join('|',threats.Select(t=>$"{t.Level}/{t.Report.Display}/{string.Join(',',t.Trail)}"));
        if (drawingKey==_drawingKey && Heat==_drawnHeat) return;
        _drawnHeat=Heat;
        _drawingKey=drawingKey;
        foreach(var (name,(node,text)) in _nodes)
        {
            var t=threats.FirstOrDefault(t=>t.Report.System==name);
            var own=frame.Pilots.Count(p=>p.System==name);
            var marker=own==0?"":$" ×{own}";
            text.Text=name+marker+(t?.Report.Count>0?$" {t.Report.Count}+":"");
            text.Foreground=Look.Ink(name==center?"#62F6EA":own>0?"#FFFFFF":"#B6CDE0");
            var left=departed.FirstOrDefault(r=>r.System==name);
            node.BorderBrush=Look.Ink(t!=null?Look.Signal(t.Level):left!=null?"#FFC16D":name==center?"#2DD4BF":own>0?"#FFFFFF":"#425975");
            var tint=Heat?.Color(name);
            node.Background=Look.Ink(t==null && tint!=null ? (Compact?tint:"#99"+tint[1..]) : Compact ? (t!=null ? Look.Signal(t.Level) : name==center?"#2DD4BF":own>0?"#FFFFFF":"#385268") :
                t==null?"#122435":t.Level>=4?"#66202B":"#443021");
            ToolTip.SetTip(node,$"{name} · {Hops(distances[name])}  {Heat?.Hint(name)}\n"+(left==null?"":$"已离开该星系 · 去向待确认  {left.Display}\n")+string.Join("\n",threats.Where(a=>a.Report.System==name).Select(a=>a.Report.Display)));
        }
        foreach(var label in _labels) _canvas.Children.Remove(label);
        _labels.Clear();
        if (Compact)
        {
            var used = new List<Rect>();
            foreach(var name in threats.Select(t=>t.Report.System).Prepend(center).Distinct().Where(_positions.ContainsKey).Take(12))
            {
                Point p=_positions[name]*_zoom;
                var tag=new Border { Child=Look.Label(name,11,name==center?"#62F6EA":"#FFE5B7"),Padding=new Thickness(3,1),
                    Background=Look.Ink("#ED09131D"),IsHitTestVisible=false,CornerRadius=new CornerRadius(3) };
                tag.Measure(new Size(180,30));
                var size=tag.DesiredSize;
                foreach(var shift in new[]{new Vector(-size.Width/2,-size.Height-7),new Vector(-size.Width/2,7),
                    new Vector(8,-size.Height/2),new Vector(-size.Width-8,-size.Height/2),
                    new Vector(-size.Width+5,7),new Vector(0,7),new Vector(-size.Width+5,-size.Height-7),new Vector(0,-size.Height-7)})
                {
                    var bounds=new Rect(p+shift,size);
                    if(bounds.X<0 || bounds.Y<0 || bounds.Right>_canvas.Width || bounds.Bottom>_canvas.Height ||
                        used.Any(b=>b.Intersects(bounds)) || _positions.Values.Any(v=>bounds.Inflate(3).Contains(v*_zoom))) continue;
                    used.Add(bounds);
                    Canvas.SetLeft(tag,bounds.X); Canvas.SetTop(tag,bounds.Y);
                    _labels.Add(tag); _canvas.Children.Add(tag);
                    break;
                }
            }
        }
        foreach(var arrow in _arrows) _canvas.Children.Remove(arrow);
        _arrows.Clear();
        foreach(var (a,b,line) in _lines)
        {
            var route=threats.FirstOrDefault(t=>t.Trail.Zip(t.Trail.Skip(1)).Any(p=>p==(a,b)||p==(b,a)));
            line.Stroke=Look.Ink(route==null?"#36516B":"#FF9944");
            if(route==null) continue;
            bool forward=Array.LastIndexOf(route.Trail,a)<Array.LastIndexOf(route.Trail,b);
            var p1=forward?line.StartPoint:line.EndPoint;
            var p2=forward?line.EndPoint:line.StartPoint;
            var arrow=Look.Label(route.Report.Target.Length==0?"⇢":"➤",17,"#FFB05B");
            arrow.IsHitTestVisible=false;
            arrow.RenderTransform=new RotateTransform(Math.Atan2(p2.Y-p1.Y,p2.X-p1.X)*180/Math.PI);
            Canvas.SetLeft(arrow,(p1.X+p2.X)/2-9); Canvas.SetTop(arrow,(p1.Y+p2.Y)/2-11);
            _arrows.Add(arrow); _canvas.Children.Add(arrow);
        }
    }
}
