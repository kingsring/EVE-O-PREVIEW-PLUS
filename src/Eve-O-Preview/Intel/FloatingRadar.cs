using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace EveOPreview.Intel;

// Keep the layered window click-through. Only claim right gestures starting on the visible radar.
internal sealed class FloatingRadar : IDisposable
{
    private const uint Styles=0x08000000|0x00080000|0x80|0x20|0x08;
    private readonly DispatcherTimer _timer=new() { Interval=TimeSpan.FromMilliseconds(65) };
    private Point _origin;
    private readonly Size _size;
    private readonly float _dpi;
    private readonly byte _opacity;
    private readonly Dictionary<string,PointF> _points=new();
    private readonly Dictionary<string,Threat> _alerts=new();
    private readonly HashSet<string> _pilots=new();
    private readonly List<(PointF A,PointF B)> _edges=[];
    private IReadOnlyDictionary<string,int> _jumps;
    private string _center="",_hover="",_signature;
    private bool _healthy,_simulation;
    internal nint Handle { get; private set; }
    internal string Hover => _hover;
    internal IReadOnlyDictionary<string,PointF> Points => _points;
    internal event Action<string> Failed;

    internal FloatingRadar(Point position,Size size,double scale,double opacity)
    {
        _origin=position; _size=size; _dpi=(float)scale;
        _opacity=(byte)Math.Round(Math.Clamp(opacity,.45,1)*255);
        Handle=CreateWindowExW(Styles,"STATIC","EVE-O Preview Plus · 浮动雷达",0x80000000,
            position.X,position.Y,size.Width,size.Height,0,0,0,0);
        if(Handle==0) throw new Win32Exception();
        _hookCallback=Hook;
        _hook=SetWindowsHookExW(14,_hookCallback,GetModuleHandleW(null),0);
        if(_hook==0)
        {
            var error=new Win32Exception();
            DestroyWindow(Handle);
            Handle=0;
            throw error;
        }
        _timer.Tick+=(_,_)=>{
            if (Handle==0 || !GetCursorPos(out Point cursor)) return;
            try
            {
                if(_dragging) { Drag(cursor); return; }
                cursor.Offset(-_origin.X,-_origin.Y);
                Inspect(cursor);
                if(Details?.Content is Avalonia.Controls.ScrollViewer view && ++_scrollTicks>38)
                {
                    double limit=view.Extent.Height-view.Viewport.Height;
                    if(limit>1)
                    {
                        if(view.Offset.Y<limit-1) view.Offset=new Avalonia.Vector(0,view.Offset.Y+1.5);
                        else if(_scrollTicks>80+limit/1.5) { view.Offset=default; _scrollTicks=0; }
                    }
                }
            }
            catch(Exception ex) { _timer.Stop(); Failed?.Invoke(ex.Message); }
        };
    }

    internal event Action<Point> Dropped;
    private delegate nint MouseHook(int code,nint message,nint data);
    private readonly MouseHook _hookCallback;
    private nint _hook;
    private bool _claimed,_dragging;
    private Point _offset,_start;
    private nint Hook(int code,nint message,nint data)
    {
        // Keep the low-level callback short. Rendering and saving run after it returns.
        if(code>=0 && (message==0x204 || message==0x205))
        {
            var p=new Point(Marshal.ReadInt32(data),Marshal.ReadInt32(data,4));
            if(RightButton(message==0x204,p)) return 1;
        }
        return CallNextHookEx(0,code,message,data);
    }

    internal bool RightButton(bool down,Point p)
    {
        if(down)
        {
            if(!_timer.IsEnabled || !new Rectangle(_origin,_size).Contains(p)) return false;
            _claimed=true;
        }
        else if(!_claimed) return false;
        else _claimed=false;
        Dispatcher.UIThread.Post(()=>{
            if(Handle==0) return;
            try
            {
                if(down)
                {
                    _start=_origin;
                    _offset=new Point(p.X-_origin.X,p.Y-_origin.Y);
                    _dragging=true;
                    Details?.Close();
                    _hover="";
                    _timer.Interval=TimeSpan.FromMilliseconds(16);
                }
                else if(_dragging)
                {
                    Drag(p);
                    _dragging=false;
                    _timer.Interval=TimeSpan.FromMilliseconds(65);
                    if(_origin!=_start) Dropped?.Invoke(_origin);
                    Inspect(new Point(p.X-_origin.X,p.Y-_origin.Y));
                }
            }
            catch(Exception ex) { Failed?.Invoke(ex.Message); }
        },DispatcherPriority.Input);
        return true;
    }

    private void Drag(Point p)=>MoveTo(new Point(p.X-_offset.X,p.Y-_offset.Y));
    internal void MoveTo(Point point)
    {
        if(point==_origin) return;
        if(!SetWindowPos(Handle,0,point.X,point.Y,0,0,0x0001|0x0004|0x0010))
            throw new Win32Exception();
        _origin=point;
    }

    [DllImport("user32.dll",SetLastError=true)] private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll",SetLastError=true)] private static extern nint SetWindowsHookExW(int id,MouseHook callback,nint module,uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook,int code,nint message,nint data);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern nint GetModuleHandleW(string name);

    private bool _inside;
    private HourHeat _heat;
    private Report[] _departed=[];
    private Threat[] _reports=[];
    private int _scrollTicks;
    private PointF _cursor=new(-1,-1);
    internal Avalonia.Controls.Window Details { get; private set; }

    private void UpdateDetails()
    {
        if(Handle==0 || _dragging) return;
        var cursor=Point.Round(_cursor);
        var name=_hover;
        if(!_alerts.ContainsKey(name) && !_departed.Any(r=>r.System==name)) { Details?.Close(); return; }
        _scrollTicks=0;
        var stack=new Avalonia.Controls.StackPanel { Spacing=9,Margin=new Avalonia.Thickness(15) };
        void Add(string text,string color="#DAE9F8",int size=14)
        {
            var label=Look.Label(text,size,color);
            label.TextWrapping=Avalonia.Media.TextWrapping.Wrap;
            label.TextTrimming=Avalonia.Media.TextTrimming.None;
            stack.Children.Add(label);
        }
        Add((_simulation?"模拟 · ":"")+name+"   ·   "+(_jumps[name]==int.MaxValue?"无星门路线":_jumps[name]+" 跳"),"#FF987B",18);
        Add($"情报详情   {DateTime.Now:HH:mm:ss}    ·    本机时间","#A7BED3",12);
        foreach(var t in _reports.Where(t=>t.Report.System==name).OrderByDescending(t=>t.Report.At))
        {
            var r=t.Report;
            Add($"{r.At.LocalDateTime:MM-dd HH:mm:ss}    ·    "+(r.Count>0?$"{r.Count}+ 人":"人数未知")+
                (t.Trend==1?"    ·    正在接近":""),"#FFBF77");
            if(!string.IsNullOrEmpty(r.Target)) Add("目标   "+r.Target);
            Add(r.Display);
            if(t.Trail?.Length>1) Add(string.Join(" → ",t.Trail),"#79DACA",13);
        }
        foreach(var r in _departed.Where(r=>r.System==name))
        {
            Add($"{r.At.LocalDateTime:HH:mm:ss}   已离开该星系 · 去向待确认","#FFC16D");
            Add("上次报告   "+r.Display);
        }
        if(Details!=null)
        {
            Details.Title="敌情详情 · "+name;
            Details.Content=new Avalonia.Controls.ScrollViewer { Content=stack };
            return;
        }
        var window=new Avalonia.Controls.Window {
            Title="敌情详情 · "+name, Topmost=true,ShowInTaskbar=false,ShowActivated=false,
            Width=368,SizeToContent=Avalonia.Controls.SizeToContent.Height,MaxHeight=500,CanResize=false,Background=Look.Ink("#101E2C"),
            Content=new Avalonia.Controls.ScrollViewer { Content=stack },
            WindowStartupLocation=Avalonia.Controls.WindowStartupLocation.Manual
        };
        var screen=window.Screens.ScreenFromPoint(new Avalonia.PixelPoint(_origin.X+cursor.X,_origin.Y+cursor.Y));
        if(screen!=null)
        {
            var area=screen.WorkingArea;
            window.MaxHeight=Math.Min(500,area.Height/screen.Scaling-60);
            int w=(int)(368*screen.Scaling),h=(int)(window.MaxHeight*screen.Scaling)+48;
            int x=_origin.X+_size.Width+8;
            if(x+w>area.Right) x=_origin.X-w-8;
            window.Position=new Avalonia.PixelPoint(Math.Clamp(x,area.X,Math.Max(area.X,area.Right-w)),
                Math.Clamp(_origin.Y,area.Y,Math.Max(area.Y,area.Bottom-h)));
        }
        Details=window;
        window.Closed+=(_,_)=> { if(Details==window) Details=null; };
        window.Show();
    }
    internal void Update(IntelFrame frame,string center,string key,IReadOnlyDictionary<string,Avalonia.Point> layout,
        IReadOnlyDictionary<string,int> jumps,Threat[] threats,HourHeat heat=null)
    {
        _reports=threats;
        _departed=frame.Departed.Where(r=>layout.ContainsKey(r.System)).ToArray();
        var signature=string.Join('|',_departed.Select(r=>r.System+r.At.Ticks+r.Display))+key+"|"+center+"|"+frame.Healthy+"|"+frame.Simulation+"|"+
            string.Join(',',frame.Pilots.Select(p=>p.System))+"|"+
            string.Join(';',threats.Select(t=>$"{t.Report.System}/{t.Jumps}/{t.Level}/{t.Trend}/{t.Report.Count}/{t.Report.At.Ticks}/{t.Report.Display}/{t.Report.Target}/{string.Join(",",t.Trail)}"));
        if((_signature==signature && _heat==heat) || layout.Count==0) return;
        _heat=heat;
        _healthy=frame.Healthy; _simulation=frame.Simulation; _center=center; _jumps=jumps;
        _alerts.Clear(); _points.Clear(); _edges.Clear(); _pilots.Clear();
        foreach(var pilot in frame.Pilots) _pilots.Add(pilot.System);
        foreach(var t in threats) _alerts.TryAdd(t.Report.System,t);
        double left=layout.Values.Min(p=>p.X),top=layout.Values.Min(p=>p.Y);
        double dx=Math.Max(1,layout.Values.Max(p=>p.X)-left),dy=Math.Max(1,layout.Values.Max(p=>p.Y)-top);
        double w=_size.Width/_dpi,h=_size.Height/_dpi-24;
        foreach(var (name,p) in layout)
            _points[name]=new PointF((float)(10+(w-20)*(dx==1?.5:(p.X-left)/dx)),
                (float)(10+(h-20)*(dy==1?.5:(p.Y-top)/dy)));
        foreach(var (a,p) in _points)
        foreach(var b in frame.Map.Neighbors(a))
            if(string.CompareOrdinal(a,b)<0 && _points.TryGetValue(b,out var q)) _edges.Add((p,q));
        Present();
        _signature=signature;
        if(!_timer.IsEnabled)
        {
            ShowWindow(Handle,4);
            _timer.Start();
        }
        Inspect(_cursor);
        UpdateDetails();
    }

    internal void Inspect(PointF cursor)
    {
        _cursor=cursor;
        string next="";
        float x=cursor.X/_dpi,y=cursor.Y/_dpi;
        bool inside=x>=0 && y>=0 && cursor.X<_size.Width && cursor.Y<_size.Height;
        if(inside)
        {
            float best=49;
            foreach(var (name,p) in _points)
            {
                float delta=(p.X-x)*(p.X-x)+(p.Y-y)*(p.Y-y);
                if(delta<best) { next=name; best=delta; }
            }
        }
        if(next==_hover && inside==_inside) return;
        _inside=inside;
        _hover=next;
        UpdateDetails();
        Present();
    }
    internal void WaitForLocation()
    {
        if(_signature=="waiting") return;
        _signature="waiting";
        _points.Clear(); _edges.Clear(); _alerts.Clear(); _hover="";
        Details?.Close(); Present();
        if(!_timer.IsEnabled) { ShowWindow(Handle,4); _timer.Start(); }
    }

    internal void Fault()
    {
        if (Handle==0 || !_healthy) return;
        _signature=null; _healthy=false; _departed=[]; _alerts.Clear(); Details?.Close(); Present();
    }

    internal Bitmap Draw()
    {
        var bmp=new Bitmap(_size.Width,_size.Height,PixelFormat.Format32bppPArgb);
        using var g=Graphics.FromImage(bmp);
        g.ScaleTransform(_dpi,_dpi);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        float w=_size.Width/_dpi,h=_size.Height/_dpi;
        if(_inside)
        {
            using var back=new SolidBrush(Color.FromArgb(215,7,17,30));
            g.FillRectangle(back,1,1,w-2,h-2);
        }
        using var shadow=new Pen(Color.FromArgb(155,3,10,20),2.2f);
        using var line=new Pen(Color.FromArgb(170,167,203,230),.95f);
        foreach(var (a,b) in _edges) { g.DrawLine(shadow,a,b); g.DrawLine(line,a,b); }
        using var dim=new SolidBrush(Color.FromArgb(215,165,198,222));
        using var ink=new SolidBrush(Color.FromArgb(218,6,15,26));
        using var teal=new SolidBrush(Color.FromArgb(54,247,225));
        using var ring=new Pen(teal,1.5f);
        foreach(var (name,p) in _points)
        {
            float r=_points.Count>65?1.9f:2.8f;
            bool home=name==_center;
            if(home) r=4;
            g.FillEllipse(ink,p.X-r-1,p.Y-r-1,2*r+2,2*r+2);
            using var tint=_heat?.Color(name) is string hex ? new SolidBrush(ColorTranslator.FromHtml(hex)) : null;
            g.FillEllipse(tint??(home?teal:_pilots.Contains(name)?Brushes.White:dim),p.X-r,p.Y-r,2*r,2*r);
            if(!home && tint!=null && _pilots.Contains(name)) g.DrawEllipse(Pens.White,p.X-4,p.Y-4,8,8);
            if(home) g.DrawEllipse(ring,p.X-6,p.Y-6,12,12);
        }
        using var font=new Font("Microsoft YaHei UI",11,FontStyle.Bold,GraphicsUnit.Pixel);
        using var numberFont=new Font("Segoe UI",11,FontStyle.Bold,GraphicsUnit.Pixel);
        using var center=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center };
        var used=new List<RectangleF>();
        using var pending=new Pen(Color.FromArgb(255,193,109),1.6f) { DashStyle=DashStyle.Dash };
        foreach(var r in _departed.DistinctBy(r=>r.System))
            if(!_alerts.ContainsKey(r.System) && _points.TryGetValue(r.System,out var last))
                g.DrawEllipse(pending,last.X-7,last.Y-7,14,14);
        var sorted=_alerts.Values.OrderBy(t=>t.Jumps).ThenByDescending(t=>t.Level).ToArray();
        foreach(var t in sorted)
        {
            if(!_points.TryGetValue(t.Report.System,out var p)) continue;
            using var color=new SolidBrush(ColorTranslator.FromHtml(Look.Signal(t.Level)));
            using var halo=new SolidBrush(Color.FromArgb(90,color.Color));
            g.FillEllipse(halo,p.X-8,p.Y-8,16,16);
            g.FillEllipse(ink,p.X-5,p.Y-5,10,10);
            g.FillEllipse(color,p.X-3.7f,p.Y-3.7f,7.4f,7.4f);
            string text=t.Jumps==int.MaxValue?"–":t.Jumps.ToString();
            foreach(var (ox,oy) in new[]{(6,-8),(-26,-8),(-10,-23),(-10,7)})
            {
                var box=new RectangleF(p.X+ox,p.Y+oy,20,16);
                if(box.Left<0 || box.Right>w || box.Top<0 || box.Bottom>h-23 || used.Any(b=>b.IntersectsWith(box))
                    || _alerts.Keys.Append(_center).Any(k=>_points.TryGetValue(k,out var other)&&box.Contains(other))) continue;
                used.Add(box);
                g.FillRectangle(ink,box);
                g.DrawString(text,numberFont,color,box,center);
                break;
            }
        }
        string badge=_simulation?"模拟  ":"";
        Color signal=teal.Color;
        if(_points.TryGetValue(_hover,out var hovered))
        {
            g.DrawEllipse(Pens.White,hovered.X-6,hovered.Y-6,12,12);
            int d=_jumps[_hover];
            badge+=_hover+"   ·   "+(d==int.MaxValue?"无星门路线":d+" 跳");
            if(_alerts.ContainsKey(_hover)) { signal=Color.Orange; badge+="   敌情"; }
            else if(_departed.Any(r=>r.System==_hover)) { signal=Color.Orange; badge+="  已离开"; }
            string info="暂无当前时段样本";
            if(_heat?.Rows.TryGetValue(_hover,out var risk)==true)
                info=$"{_heat.Hour:00}时  "+(risk.Ranked?$"安全 {risk.Score:F1}   报敌 {risk.Rate:P1}":"样本不足，暂不评分");
            var box=new RectangleF(2,hovered.Y<h/2?h-41:2,w-4,19);
            g.FillRectangle(ink,box);
            using var tone=new SolidBrush(ColorTranslator.FromHtml(_heat?.Color(_hover)??"#D2E4F4"));
            g.DrawString(info,font,tone,box,center);
        }
        else if(_points.Count==0) badge="等待角色定位";
        else if(!_healthy) { badge+="监控未就绪"; signal=Color.Violet; }
        else if(sorted.Length>0)
        {
            var t=sorted[0];
            signal=ColorTranslator.FromHtml(Look.Signal(t.Level));
            badge+=t.Jumps==int.MaxValue?"无星门路线":(t.Trend==1?"↓  ":"")+t.Jumps+" 跳";
            if(sorted.Length>1) badge+="   ·   "+sorted.Length+" 处";
        }
        else if(_departed.Length>0) { badge+="去向待确认"; signal=Color.Orange; }
        if(badge.Length>0)
        {
            float width=Math.Min(w-2,g.MeasureString(badge,font).Width+16);
            var rect=new RectangleF((w-width)/2,h-21,width,20);
            using var fill=new SolidBrush(signal);
            g.FillRectangle(ink,rect);
            g.DrawString(badge,font,fill,rect,center);
        }
        return bmp;
    }

    private void Present()
    {
        using var bmp=Draw();
        Paint(Handle,bmp,_inside?Math.Max(_opacity,(byte)235):_opacity);
    }

    private void Paint(nint handle,Bitmap bmp,byte opacity)
    {
        nint dc=CreateCompatibleDC(0);
        if(dc==0) throw new Win32Exception();
        nint bitmap=0,old=0;
        try
        {
            bitmap=bmp.GetHbitmap(Color.FromArgb(0));
            old=SelectObject(dc,bitmap);
            var origin=_origin; var size=_size; var source=Point.Empty;
            // BLENDFUNCTION uses AC_SRC_OVER, constant opacity, AC_SRC_ALPHA.
            uint blend=0x01000000u|((uint)opacity<<16);
            if(!UpdateLayeredWindow(handle,0,ref origin,ref size,dc,ref source,0,ref blend,2))
                throw new Win32Exception();
        }
        finally
        {
            if(old!=0) SelectObject(dc,old);
            if(bitmap!=0) DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }
    public void Dispose()
    {
        _timer.Stop();
        if(_hook!=0) { UnhookWindowsHookEx(_hook); _hook=0; }
        Details?.Close();
        if(Handle!=0) { DestroyWindow(Handle); Handle=0; }
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    private static extern nint CreateWindowExW(uint ex,string cls,string name,uint style,int x,int y,int w,int h,nint parent,nint menu,nint instance,nint param);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd,int mode);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll",SetLastError=true)] private static extern bool UpdateLayeredWindow(nint hwnd,nint screen,ref Point dst,ref Size size,nint dc,ref Point src,uint key,ref uint blend,uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
}
