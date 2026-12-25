using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using EveOPreview.Intel;
using EveOPreview.Preview;
using EveOPreview.Tests.Infrastructure;
using EveOPreview.View;
using EveOPreview.View.Rendering;
using Xunit;

namespace EveOPreview.Tests.Checks;

public sealed class IntelMonitorTests(ITestOutputHelper output)
{
    private static readonly GateMap Map = new([("Home","AA-1"),("AA-1","BB-2"),("BB-2","CC-3"),("CC-3","DD-4"),("DD-4","EE-5"),("AA-1","Branch")]);
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1800000000);
    private static readonly IntelOptions Options = new() { Enabled=true, Channel="TestIntel" };
    [Fact]
    public void ForegroundChangesFlashOnceAndRememberOnlyLiveClients()
    {
        var history=new EveOPreview.Services.FocusHistory<object>();
        object a=new(),b=new();
        history.Observe(a,false,0);
        history.Observe(a,true,300);
        Assert.True(history.Flashing(149));
        Assert.False(history.Flashing(150));
        history.Observe(b,true,400);
        Assert.Same(b,history.Last);
        Assert.True(history.Flashing(401));
        Assert.Same(b,history.Observe(null,true,420));
        Assert.True(history.Flashing(421));
        Assert.Same(b,history.Observe(null,true,554));
        Assert.Null(history.Observe(null,true,555));
        Assert.False(history.Flashing(556));
        Assert.Same(b,history.Last);
        history.Observe(b,true,800);
        Assert.True(history.Flashing(801));
        history.Observe(null,false,900);
        Assert.Null(history.Last);
    }

    [Fact]
    public void SmoothSwitchRetainsUnrelatedDimmingAndReversesWithoutJumping()
    {
        var history=new EveOPreview.Services.FocusHistory<object>();
        object a=new(),b=new();
        history.Observe(a,false,0);
        Assert.Same(a,history.Observe(null,true,170));
        Assert.Same(b,history.Observe(b,true,205));
        Assert.Equal(100,history.Pulse(205));
        Assert.Equal(50,history.Pulse(280));
        Assert.Equal(0,history.Pulse(355));
        var fade=new EveOPreview.Services.FocusFade();
        Assert.Equal(24,fade.Sample(24,0,true));
        var mark=fade.Mark(2,0,24,0);
        Assert.Same(mark,fade.Mark(2,0,fade.Sample(24,170,true),0));
        Assert.Equal(24,fade.Sample(0,205,true));
        Assert.Equal(12,fade.Sample(0,260,true));
        Assert.Equal(12,fade.Sample(24,260,true));
        Assert.Equal(24,fade.Sample(24,370,true));
        Assert.False(fade.Running);
        var scene=new OverlayScene { Focus=new FocusMark(2,2,24,100) };
        Assert.False(FocusAsset.Changed(scene,scene with {Focus=new FocusMark(2,2,12,50)}));
        Assert.False(FocusAsset.Changed(scene,scene with {Focus=new FocusMark(2,2,0)}));
        Assert.True(FocusAsset.Changed(scene,scene with {Focus=null}));
    }

    [Fact]
    public void GatesAndReplay()
    {
        Assert.Equal(5, Map.Distances("Home",5)["EE-5"]);
        Assert.Equal(2,Map.Distances("Home",2)["Branch"]);
        Assert.DoesNotContain("CC-3",Map.Distances("Home",2).Keys);
        Assert.Equal(6,IntelWorker.DemoPath(Map,"Home").Length);
        var a=new IntelAnalysis();
        foreach (var (s,t) in new[]{("AA-1",0),("BB-2",-40),("CC-3",-60)})
            a.Add(new(s,Now.AddSeconds(t),s,"Pilot",1,false));
        var single=Assert.Single(a.Evaluate("Home",Map,Now,Options));
        Assert.Equal(1,single.Trend); Assert.Equal(1,single.Jumps);
        Assert.Equal(-1,Assert.Single(a.Evaluate("EE-5",Map,Now,Options)).Trend);
        a.Add(new("AA-1",Now.AddSeconds(-1),"clr","",0,true));
        Assert.Single(a.Current(Now,Options));
        a.Add(new("AA-1",Now,"clr","",0,true));
        Assert.Empty(a.Evaluate("Home",Map,Now,Options));
    }
    [Theory]
    [InlineData("AA-1*",1)]
    [InlineData("AA-1* 10+海送葬",1)]
    [InlineData("AA-1* BB-2*",2)]
    [InlineData("AA-1* clr",1)]
    [InlineData("AA-1* ?",0)]
    [InlineData("击杀：AA-1",0)]
    [InlineData("频道置顶信息： AA-1",0)]
    public void Parse(string text,int count) => Assert.Equal(count,IntelFeed.Parse(text,Now,Map).Count());

    [Fact]
    public void ReplayAndAppendWithoutDuplicates()
    {
        var dir=Directory.CreateTempSubdirectory("intel-");
        try
        {
            string line=$"\uFEFF[ {DateTimeOffset.UtcNow:yyyy.MM.dd HH:mm:ss} ] sender > ";
            var path=Path.Combine(dir.FullName,Options.Channel+"_1.txt");
            File.WriteAllText(path,line+"AA-1* 10+海送葬\r\n"+line+"BB-2",Encoding.Unicode);
            File.Copy(path,Path.Combine(dir.FullName,Options.Channel+"_2.txt"));
            using var feed=new IntelFeed(dir.FullName,Options.Channel,Map);
            var now=DateTimeOffset.UtcNow;
            Assert.Equal(10,Assert.Single(feed.Poll(now)).Count);
            Assert.Contains("等待新增",feed.Status);
            Assert.Empty(feed.Poll(now));
            File.AppendAllText(path,"* clr\r\n",Encoding.Unicode);
            Assert.True(Assert.Single(feed.Poll(now.AddMinutes(2))).Clear);
            Assert.Contains("已接收新增",feed.Status);
            Assert.Contains("BB-2 · 已离开该星系",feed.Diagnostics);
            Assert.Empty(feed.Poll(now.AddMinutes(3)));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void DepartureKeepsTrailAcrossChannels()
    {
        var a=new IntelAnalysis();
        a.Add(new Report("CC-3",Now.AddSeconds(-40),"CC-3 Pilot","Pilot",0,false){Channel="A"});
        a.Add(new Report("BB-2",Now.AddSeconds(-20),"BB-2 Pilot","Pilot",0,false){Channel="A"});
        a.Add(new Report("BB-2",Now.AddSeconds(-10),"BB-2 clr","",0,true){Channel="A"});
        Assert.Empty(a.Current(Now,Options));
        Assert.Equal("BB-2",Assert.Single(a.Departed).System);
        a.Add(new Report("AA-1",Now,"AA-1 Pilot","Pilot",0,false){Channel="B"});
        var t=Assert.Single(a.Evaluate("Home",Map,Now,Options));
        Assert.Equal(1,t.Trend);
        Assert.Equal(new[]{"CC-3","BB-2","AA-1"},t.Trail);
        Assert.Empty(a.Departed);
    }

    [Fact]
    public void MultipleChannelsShareReportsButClearIndependently()
    {
        var dir=Directory.CreateTempSubdirectory("multi-");
        try
        {
            const string channels=" North \r\nNorth_Intel\nNORTH\n\nMissing ";
            Assert.Equal(3,ChannelLogs.Names(channels).Length);
            var now=DateTimeOffset.UtcNow;
            string Log(string body)=>$"[ {now.UtcDateTime:yyyy.MM.dd HH:mm:ss} ] Pilot > {body}\r\n";
            void Write(string channel,string body)=>File.WriteAllText(Path.Combine(dir.FullName,
                channel+"_20261220_130000_123456.txt"),body,Encoding.Unicode);
            Write("North",Log("AA-1 10+"));
            Write("North_Intel",Log("AA-1 10+")+Log("BB-2"));
            Write("North_Other",Log("CC-3"));
            using var feeds=new ChannelLogs(dir.FullName,channels,Map);
            var reports=feeds.Poll(now);
            Assert.Equal(2,feeds.Ready);
            Assert.Contains("Missing",feeds.Diagnostics);
            Assert.Equal(3,reports.Length);
            var analysis=new IntelAnalysis();
            foreach(var r in reports) analysis.Add(r);
            Assert.Equal(2,analysis.Current(now,Options).Length);
            analysis.Add(new Report("AA-1",now,"clr","",0,true){Channel="North"});
            Assert.Equal("North_Intel",analysis.Current(now,Options).Single(r=>r.System=="AA-1").Channel);
            var history=new IntelHistory(dir.FullName);
            Assert.Equal(2,history.Sync(Map,dir.FullName,channels,now).Bins.Length);
            Assert.Single(history.Sync(Map,dir.FullName,"North",now).Bins);
            Assert.Equal(2,history.Sync(Map,dir.FullName,channels,now).Bins.Length);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ExpiryPauseResumeAndEscalation()
    {
        var a = new IntelAnalysis();
        a.Add(new("CC-3",Now,"CC-3","",0,false));
        IntelFrame Frame(bool active) => new("ok",true,[new("A","Home",active),new("B","Home",active)],a.Current(Now,Options),
            new() { ["Home"]=a.Evaluate("Home",Map,Now,Options) },Map,false);
        using var voice=new IntelVoice();
        Assert.Empty(voice.Next(Frame(false),Options,Now));
        Assert.Contains("3跳",voice.Next(Frame(true),Options,Now));
        Assert.Empty(voice.Next(Frame(true),Options,Now));
        a.Add(new("AA-1",Now,"AA-1","",0,false));
        Assert.Contains("隔壁",voice.Next(Frame(true),Options,Now));
        Assert.Empty(voice.Next(Frame(false),Options,Now));
        Assert.Contains("隔壁",voice.Next(Frame(true),Options,Now));
        Assert.Empty(a.Current(Now.AddSeconds(181),Options));
    }

    [Fact]
    public Task SettingsAndRadar() => PrivateDesktopRunner.RunAsync("intel-monitor",output);

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint WindowFromPoint(System.Drawing.Point p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint hwnd,int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint GetActiveWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd,ref System.Drawing.Point point);

    internal static void Windows()
    {
        var frame = new IntelFrame("模拟",true,[new("A","Home",true)],[],new() {
            ["Home"]=[new(new("AA-1",Now,"AA-1 10+","",10,false),1,4,1,["CC-3","BB-2","AA-1"])]},Map,true);
        var o=new IntelOptions { Center="Home" };
        var settings=new IntelSettings(o,()=>{},()=>{},_=>{},()=>{});
        var radar=new RadarWindow(o,()=>{},()=>{});
        var embedded=new RadarPanel(o,()=>{},()=>{},()=>{},()=>{});
        var host=new Avalonia.Controls.Window { Width=860,Height=570,Content=embedded };
        host.Show();
        embedded.Refresh(frame);
        TestAvalonia.Pump();
        Assert.True(embedded.Bounds.Width>0);
        host.Close();
        settings.Show(); radar.Show();
        settings.Refresh(frame); radar.Refresh(frame); TestAvalonia.Pump();
        if (Environment.GetEnvironmentVariable("EVE_INTEL_SDE_ROOT") is {} root)
        {
            using var worker=new IntelWorker(root);
            o.Center="Jita";
            var combo=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(radar).OfType<Avalonia.Controls.ComboBox>()
                .Single(c=>c.Items.Contains("整个星域"));
            combo.SelectedIndex=1;
            Assert.True(o.WholeConstellation);
            var sample=worker.Read(o,[new Pilot("Pilot",o.Center,true)],"","1:2",DateTimeOffset.UtcNow);
            radar.Refresh(sample); TestAvalonia.Pump();
            Assert.NotEmpty(sample.Map.ConstellationName(o.Center));
            combo.SelectedIndex=2;
            TestAvalonia.Pump();
            var region=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(radar).OfType<Avalonia.Controls.ComboBox>()
                .Single(c=>c.Items.Contains("跟随中心星系"));
            foreach (string name in new[]{"维纳尔","静寂谷"})
            {
                region.SelectedIndex=region.ItemsSource!.Cast<string>().ToList().FindIndex(s=>s.StartsWith(name,StringComparison.Ordinal));
                Assert.Equal(sample.Map.FindRegion(name),o.RegionId);
                var regional=worker.Read(o,[new Pilot("Pilot",o.Center,true)],"","1:2",DateTimeOffset.UtcNow);
                Assert.Equal(o.RegionId,regional.DisplayRegion);
                radar.Refresh(regional); TestAvalonia.Pump();
            }
        }
        Assert.True(settings.IsVisible && radar.IsVisible);
        if (Environment.GetEnvironmentVariable("EVE_INTEL_SCREENSHOTS") is { } captures)
        {
            foreach (var window in new Avalonia.Controls.Window[]{settings,radar})
            {
                var content=(Avalonia.Controls.Control)window.Content!;
                using var picture=new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(
                    (int)content.Bounds.Width,(int)content.Bounds.Height));
                picture.Render(content);
                picture.Save(Path.Combine(captures,window==settings?"intel-settings.png":"intel-radar.png"));
            }
        }
        o.FloatingAnchor=4;
        radar.ToggleFloating(); TestAvalonia.Pump();
        var mini=Assert.IsType<FloatingRadar>(radar.Floating);
        var handle=mini.Handle;
        Assert.False(radar.IsVisible);
        Assert.True(IsWindow(handle));
        Assert.NotEqual(handle,GetActiveWindow());
        Assert.Equal(0x08080028L,GetWindowLongPtrW(handle,-20).ToInt64() & 0x08080028L);
        var targetNode=mini.Points.ContainsKey("Perimeter") ? "Perimeter" : mini.Points.Keys.First();
        var pt=mini.Points[targetNode];
        var pixel=new System.Drawing.PointF((float)(pt.X*radar.RenderScaling),(float)(pt.Y*radar.RenderScaling));
        var screen=System.Drawing.Point.Round(pixel);
        Assert.True(ClientToScreen(handle,ref screen));
        Assert.NotEqual(handle,WindowFromPoint(screen));
        mini.Inspect(pixel);
        Assert.Equal(targetNode,mini.Hover);
        using(var hover=mini.Draw())
        {
            Assert.Equal(0,hover.GetPixel(0,0).A);
            if(Environment.GetEnvironmentVariable("EVE_INTEL_SCREENSHOTS") is {} dir)
                hover.Save(Path.Combine(dir,"floating-hover.png"),System.Drawing.Imaging.ImageFormat.Png);
        }
        mini.Inspect(new System.Drawing.PointF(-10,-10));
        Assert.Empty(mini.Hover);
        using(var plain=mini.Draw())
        {
            Assert.True(plain.GetPixel((int)pixel.X,(int)pixel.Y).A>0);
            if(Environment.GetEnvironmentVariable("EVE_INTEL_SCREENSHOTS") is {} dir)
                plain.Save(Path.Combine(dir,"floating-radar.png"),System.Drawing.Imaging.ImageFormat.Png);
        }
        var layout=new Dictionary<string,Avalonia.Point> { ["Home"]=new(0,0),["AA-1"]=new(10,10) };
        mini.Update(frame,"Home","test",layout,new Dictionary<string,int>{{"Home",0},{"AA-1",1}},frame.Threats["Home"],
            new HourHeat(19,new(){["AA-1"]=new("AA-1",1,40,3,0,0,3,3,94,true,new int[24])}));
        var dot=mini.Points["AA-1"];
        var hit=new System.Drawing.Point((int)(dot.X*radar.RenderScaling),(int)(dot.Y*radar.RenderScaling));
        mini.Inspect(hit);
        Assert.Equal("AA-1",mini.Hover);
        Assert.True(mini.Details?.IsVisible==true,"hover did not open details");
        using(var shown=mini.Draw())
        {
            Assert.True(shown.GetPixel(5,5).A>150);
            if(Environment.GetEnvironmentVariable("EVE_INTEL_SCREENSHOTS") is {} folder)
                shown.Save(Path.Combine(folder,"hover-score.png"),System.Drawing.Imaging.ImageFormat.Png);
        }
        var pos=hit;
        Assert.True(ClientToScreen(handle,ref pos));
        Assert.NotEqual(handle,WindowFromPoint(pos));
        Assert.NotNull(mini.Details);
        mini.Details!.UpdateLayout();
        Assert.Contains("AA-1",mini.Details!.Title);
        Assert.Contains(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(mini.Details).OfType<Avalonia.Controls.TextBlock>(),x=>x.Text=="AA-1 10+");
        mini.Inspect(new System.Drawing.PointF(-10,-10));
        Assert.Null(mini.Details);
        using(var gone=mini.Draw()) Assert.Equal(0,gone.GetPixel(5,5).A);
        var start=new System.Drawing.Point();
        Assert.True(ClientToScreen(handle,ref start));
        Assert.False(mini.RightButton(true,new(start.X-1,start.Y)));
        Assert.False(mini.RightButton(false,start));
        Assert.True(mini.RightButton(true,new(start.X+10,start.Y+10)));
        var area=radar.Screens.ScreenFromPoint(new Avalonia.PixelPoint(start.X,start.Y)).WorkingArea;
        var dest=new System.Drawing.Point(area.X+55,area.Y+65);
        Assert.True(mini.RightButton(false,new(dest.X+10,dest.Y+10)));
        TestAvalonia.Pump();
        var actual=new System.Drawing.Point();
        Assert.True(ClientToScreen(handle,ref actual));
        Assert.Equal(dest,actual);
        Assert.Equal(5,o.FloatingAnchor);
        Assert.Equal(dest.X,o.FloatingX);
        Assert.Equal(dest.Y,o.FloatingY);
        Assert.NotEqual(handle,WindowFromPoint(dest));
        radar.ShowFull(); TestAvalonia.Pump();
        radar.ToggleFloating(); TestAvalonia.Pump();
        actual=default;
        Assert.True(ClientToScreen(radar.Floating.Handle,ref actual));
        Assert.Equal(dest,actual);
        radar.ShowFull(); TestAvalonia.Pump();
        Assert.Null(mini.Details);
        Assert.True(radar.IsVisible);
        Assert.False(IsWindow(handle));
        foreach (var kind in new[]{OverlayRendererKind.Legacy,OverlayRendererKind.NativeComposition})
        {
            using var overlay=new ThumbnailOverlay(null,kind) { Size=new System.Drawing.Size(384,216) };
            overlay.Show();
            var border=new OverlayBorder(0xFF22C55E,new(3,3,378,210));
            overlay.SetProgressBorder(border);
            var lamp=new IntelLamp(4,1,1,16,8,8,true,true,true,false);
            overlay.SetIntelLamp(lamp); TestAvalonia.Pump();
            Assert.Equal(lamp,overlay.Scene.Lamp);
            Assert.Equal(border,overlay.Scene.ProgressBorder);
            using var asset=LampAsset.Draw(lamp,new(384,216));
            Assert.True(asset.Bitmap.GetPixel(asset.Bitmap.Width-13,13).R>200);
            for (int style=0;style<4;style++)
            {
                foreach(int phase in new[]{3,2,1,0})
                {
                    var mark=new FocusMark(style,phase,25);
                    overlay.SetFocusMark(mark);
                    TestAvalonia.Pump();
                    Assert.Equal(mark,overlay.Scene.Focus);
                    Assert.Equal(lamp,overlay.Scene.Lamp);
                    Assert.Equal(border,overlay.Scene.ProgressBorder);
                    using var focus=FocusAsset.Draw(overlay.Scene,new(384,216));
                    Assert.NotNull(focus);
                    if (phase!=0) Assert.Equal(0,focus.Bitmap.GetPixel(372,207).A);
                    Assert.True(focus.Bitmap.GetPixel(style==1?180:5,5).A>0);
                    if (phase!=0 && style is 0 or 2) Assert.True(focus.Bitmap.GetPixel(372,181).A>0);
                    Assert.Equal(phase==0,focus.Bitmap.GetPixel(180,90).A>0);
                }
            }
            foreach(var color in new uint[]{0xFFEF4444,0xFF22C55E})
            {
                var progress=new OverlayBorder(color,border.InnerBounds);
                overlay.SetProgressBorder(progress);
                overlay.SetFocusMark(new FocusMark(2,2,24,100));
                TestAvalonia.Pump();
                var renderer=typeof(ThumbnailOverlay).GetField("_renderer",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).GetValue(overlay) as NativeCompositionOverlayRenderer;
                var uploads=renderer?.SurfaceUploadCount;
                foreach(int dim in new[]{20,12,4,0,4,12,20,24})
                {
                    overlay.SetFocusMark(new FocusMark(2,2,dim,dim*4));
                    TestAvalonia.Pump();
                    Assert.Equal(progress,overlay.Scene.ProgressBorder);
                    Assert.Equal(lamp,overlay.Scene.Lamp);
                    Assert.Equal(kind,overlay.RendererKind);
                    Assert.Equal(dim,overlay.Scene.Focus.Dim);
                    Assert.Equal(uploads,renderer?.SurfaceUploadCount);
                }
            }
            overlay.SetFocusMark(null);
            Assert.Null(overlay.Scene.Focus);
            overlay.SetIntelLamp(null); TestAvalonia.Pump();
            Assert.Equal(border,overlay.Scene.ProgressBorder);
        }
        radar.Close(); settings.Close();
        var uiDir=Directory.CreateTempSubdirectory("startup-ui-");
        try
        {
            var app=Path.Combine(uiDir.FullName,"New");
            var old=Path.Combine(uiDir.FullName,"EVE-O Old");
            Directory.CreateDirectory(app);
            Directory.CreateDirectory(old);
            File.WriteAllText(Path.Combine(old,"Intel.settings.json"),"{}");
            var store=new UserStore(app,uiDir.FullName);
            var first=new DataWindow(store);
            first.Opened+=(_,_)=>Avalonia.Threading.Dispatcher.UIThread.Post(()=>
            {
                var action=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(first)
                    .OfType<Avalonia.Controls.Button>().Single(x=>x.Content?.ToString()=="导入并启动");
                action.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            });
            var timeout=new Avalonia.Threading.DispatcherTimer { Interval=TimeSpan.FromSeconds(10) };
            timeout.Tick+=(_,_)=>first.Close();
            timeout.Start();
            try { first.Bootstrap(uiDir.FullName,null!); } finally { timeout.Stop(); }
            Assert.True(File.Exists(Path.Combine(store.Data,"Intel.settings.json")));
            var manage=new DataWindow(store,()=>{});
            manage.Show(); TestAvalonia.Pump();
            Assert.True(manage.IsVisible);
            manage.Close();
        }
        finally { uiDir.Delete(true); }
    }

    [Fact]
    public void LocalArchivePreservesPastThreatsAndIgnoresReplays()
    {
        var dir=Directory.CreateTempSubdirectory("profile-intel-");
        try
        {
            var p=Path.Combine(dir.FullName,Options.Channel+"_1.txt");
            const string line="[ 2026.01.01 12:01:00 ] Test > AA-1* 10+\r\n";
            File.WriteAllText(p,line+line+"[ 2026.01.01 12:02:00 ] Test > AA-1* clr\r\n",Encoding.Unicode);
            File.Copy(p,Path.Combine(dir.FullName,Options.Channel+"_2.txt"));
            var store=new IntelHistory(dir.FullName);
            var snapshot=store.Sync(Map,dir.FullName,Options.Channel,Now);
            var bin=Assert.Single(snapshot.Bins);
            Assert.True(bin.Enemy && bin.Fleet);
            File.AppendAllText(p,"[ 2026.01.01 12:16:00 ] Test > AA-1* clr\r\n",Encoding.Unicode);
            var loaded=new IntelHistory(dir.FullName).Sync(Map,dir.FullName,Options.Channel,Now);
            Assert.Equal(2,loaded.Bins.Length);
            Assert.False(loaded.Bins.Last().Enemy);
            Assert.True(RiskAnalysis.InRange(23,22,2));
            Assert.True(RiskAnalysis.InRange(1,22,2));
            Assert.False(RiskAnalysis.InRange(2,22,2));
            Assert.Equal(2,RiskAnalysis.Calculate(loaded,0,0,24,0).Windows);
            Assert.Equal(0,RiskAnalysis.Calculate(loaded,7,0,24,0).Windows);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ActiveFleetAndIsolatedSystems()
    {
        var analysis=new IntelAnalysis();
        analysis.Add(new("AA-1",Now,"AA-1 10+","",10,false));
        analysis.Add(new("EE-5",Now,"EE-5","",0,false));
        Assert.Equal(4,analysis.Evaluate("Home",Map,Now,Options)[0].Level);
        Assert.Empty(analysis.Evaluate("Elsewhere",Map,Now,Options));
        Assert.Single(analysis.Current(Now.AddMinutes(4),Options));
        Assert.Empty(analysis.Current(Now.AddMinutes(9),Options));
    }

    [Fact]
    public void LocalLocationsWithoutCombatStatistics()
    {
        if (Environment.GetEnvironmentVariable("EVE_INTEL_SDE_ROOT") is not {} root) return;
        var map=GateMap.Load(IntelWorker.StaticFile(root));
        var dir=Directory.CreateTempSubdirectory("local-location-");
        try
        {
            var reader=new LocalPositionReader();
            var now=DateTimeOffset.UtcNow;
            var start=now.AddMinutes(-1);
            Pilot[] Fresh()=>new[]{"One","Two","Three","Four"}.Select(n=>new Pilot(n,"",false){SessionStart=start}).ToArray();
            string Line(string text,int seconds=0)=>$"[ {now.AddSeconds(seconds).UtcDateTime:yyyy.MM.dd HH:mm:ss} ] {text}\r\n";
            string Write(string file,string pilot,string body)
            {
                var path=Path.Combine(dir.FullName,file+".txt");
                File.WriteAllText(path,$"Channel Name: Local\r\nListener: {pilot}\r\n"+body,Encoding.Unicode);
                return path;
            }
            var first=Write("Local_1","One",Line("EVE System > Channel changed to Local : Jita"));
            Write("本地_2","Two",Line("EVE系统 > 频道更换为本地： Perimeter"));
            Write("Local_3","Three",Line("EVE System > Channel changed to Local : Jita",-120)+Line("Someone > Channel changed to Local : Jita"));
            var pilots=Fresh();
            reader.Fill(pilots,dir.FullName,map,now);
            Assert.Equal("Jita",pilots[0].System);
            Assert.Equal("Perimeter",pilots[1].System);
            Assert.Empty(pilots[2].System);
            Assert.Contains("换区",pilots[2].LocationHint);
            Assert.Contains("匹配",pilots[3].LocationHint);
            File.AppendAllText(first,Line("EVE System > Channel changed to Local : Amarr",1),Encoding.Unicode);
            pilots=Fresh();
            reader.Fill(pilots,dir.FullName,map,now.AddSeconds(2));
            Assert.Equal("Amarr",pilots[0].System);
            Assert.Equal("Perimeter",pilots[1].System);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void OptionalLocalMapValidation()
    {
        if (Environment.GetEnvironmentVariable("EVE_INTEL_SDE_ROOT") is not { } root) return;
        using var worker = new IntelWorker(root);
        var opts = new IntelOptions { Center="2CG-5V",Enabled=false };
        var time=DateTimeOffset.UtcNow;
        var demo = worker.Read(opts,[new Pilot("Pilot","2CG-5V",true)],"","approach:1",time);
        Assert.True(demo.Simulation);
        Assert.Equal(5,Assert.Single(demo.Threats["2CG-5V"]).Jumps);
        var live=worker.Read(opts,[],"","",time);
        Assert.False(live.Simulation);
        Assert.Empty(live.Reports);
        var map = live.Map;
        var follow=System.Text.Json.JsonSerializer.Deserialize<IntelOptions>("{"+"\"Center\":\"2CG-5V\",\"RegionId\":123}")!;
        Assert.Empty(follow.Center);
        Assert.Equal(0,follow.RegionId);
        follow.WholeRegion=true;
        follow.FollowPilot="B";
        Pilot[] multi=[new("A","2CG-5V",true),new("B","Perimeter",false)];
        Assert.Equal("Perimeter",follow.ResolveCenter(map,multi));
        multi[1]=multi[1] with {System="New Caldari"};
        Assert.Equal("New Caldari",follow.ResolveCenter(map,multi));
        multi[1]=multi[1] with {System=""};
        Assert.Empty(follow.ResolveCenter(map,multi));
        Assert.Equal(0,worker.Read(follow,[],"","",time).DisplayRegion);
        Assert.True(map.Systems.Count()>7000);
        Assert.Equal(10000015,map.FindRegion("维尔纳"));
        Assert.Equal(map.FindRegion("Venal"),map.FindRegion("维纳尔"));
        Assert.Equal(10000003,map.FindRegion("静寂谷"));
        foreach(var id in new[]{10000003,10000015})
        {
            var members=map.Region("Jita",id);
            Assert.True(members.Count>20);
            Assert.All(members.Keys,s=>Assert.Equal(id,map.RegionOf(s)));
            var reports=new IntelAnalysis();
            foreach(var s in members.Keys) reports.Add(new(s,time,s,"",0,false));
            var other=map.Region("Jita",id==10000003?10000015:10000003).Keys.First();
            reports.Add(new(other,time,other,"",0,false));
            var regionReports=reports.Evaluate("Jita",map,time,new IntelOptions{Radius=1},region:id);
            Assert.Equal(members.Count,regionReports.Length);
            Assert.DoesNotContain(regionReports,t=>t.Report.System==other);
            output.WriteLine($"{map.Regions[id]} {members.Count}");
        }
        long slot=Now.ToUnixTimeSeconds()/900;
        var fixture=new HistorySnapshot("test",map,[
            new(slot-4,"Jita",true,false),new(slot-4,"Perimeter",true,false),
            new(slot-3,"Perimeter",true,false),new(slot-2,"Jita",true,true),
            new(slot-1,"Jita",false,false),new(slot,"Jita",true,true)],1,0,Now);
        var summary=RiskAnalysis.Calculate(fixture,0,0,24,map.RegionOf("Jita"));
        var local=summary.Systems.Single(r=>r.Name=="Jita");
        Assert.Equal(4,local.Windows);
        Assert.Equal(2,local.Hits);
        Assert.Equal(1,local.Nearby);
        Assert.Equal(1,local.Fleets);
        Assert.Equal(.5,local.Rate);
        Assert.Equal(46.25,local.Score!.Value,3);
        Assert.False(local.Ranked);
        Assert.Null(summary.Systems.Single(r=>r.Name=="New Caldari").Score);
        var hourStart=new DateTimeOffset(DateTime.Today.AddHours(10));
        var hourly=fixture with { Updated=hourStart, Bins=Enumerable.Range(1,8).SelectMany(day=>
        {
            long t=hourStart.AddDays(-day).ToUnixTimeSeconds()/900;
            return new IntelBin[]{new(t,"Jita",true,false),new(t+4,"Jita",false,false),
                new(t+1,map.Systems.First(n=>map.RegionOf(n)==10000015),true,false)};
        }).ToArray() };
        var morning=HourHeat.Build(hourly,map.RegionOf("Jita"));
        Assert.Equal(8,morning.Rows["Jita"].Windows);
        Assert.Equal("#FF5267",morning.Color("Jita"));
        Assert.Null(morning.Color("New Caldari"));
        var later=HourHeat.Build(hourly with { Updated=hourStart.AddHours(1) },map.RegionOf("Jita"));
        Assert.Equal("#43CF86",later.Color("Jita"));
        var group=map.Constellation("Jita");
        Assert.NotEmpty(map.ConstellationName("Jita"));
        Assert.True(group.Count>1);
        var a=new IntelAnalysis();
        foreach(var s in group.Keys) a.Add(new(s,time,s,"",0,false));
        var outside=group.Keys.SelectMany(map.Neighbors).First(s=>!group.ContainsKey(s));
        a.Add(new(outside,time,outside,"",0,false));
        var scope=a.Evaluate("Jita",map,time,new IntelOptions { Radius=1 },true);
        Assert.Equal(group.Count,scope.Length);
        Assert.DoesNotContain(scope,t=>t.Report.System==outside);
        foreach(var system in new[]{"2CG-5V","YMJG-4","Z-8Q65"})
        {
            Assert.Equal(system,map.Normalize(system.ToLowerInvariant()));
            Assert.NotEmpty(map.Neighbors(system));
            Assert.Equal(6,IntelWorker.DemoPath(map,system).Length);
            output.WriteLine($"{system}: {map.Distances(system,5).Count} within five jumps");
        }
    }
}
