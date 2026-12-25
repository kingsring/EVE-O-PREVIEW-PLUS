using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using EveOPreview.Preview;
using EveOPreview.Services;
using EveOPreview.Tests.Infrastructure;
using EveOPreview.View;
using EveOPreview.View.Rendering;
using Xunit;

namespace EveOPreview.Tests.Checks;

public sealed partial class ThumbnailZOrderTests
{
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint hwnd, uint msg, nint w, nint l);

    private static void CheckStableSwitches(IThumbnailManager manager, Func<int> requests)
    {
        var views = manager.GetAllKnownClients().Values.Cast<LiveThumbnailView>().OrderBy(v => v.Title).ToArray();
        var overlayField = typeof(ThumbnailView).GetField("_overlay", BindingFlags.NonPublic | BindingFlags.Instance);
        ThumbnailOverlay Overlay(LiveThumbnailView v) => (ThumbnailOverlay)overlayField.GetValue(v);
        void Tick() => Call(manager, "RefreshThumbnails");
        void Click(LiveThumbnailView view)
        {
            SendMessageW(view.Handle, 0x201, 1, 0x000C000C);
            SendMessageW(view.Handle, 0x202, 0, 0x000C000C);
            Assert.Equal(view.Id, Native.GetActiveWindow());
            Assert.Equal(view.Id, manager.GetActiveClient().Id);
        }

        int moves = 0, raises = 0;
        void Raised() => raises++;
        nint Observe(nint hwnd, uint msg, nint w, nint l, ref bool handled)
        {
            if (msg == 0x0047) moves++; // WM_WINDOWPOSCHANGED, including transient z-order changes
            return 0;
        }
        try
        {
            Assert.Equal(3, views.Length);
            var host = (ThumbnailManager)manager;
            using var tracker = new FocusTracker(host, System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N")));
            ((Avalonia.Threading.DispatcherTimer)typeof(FocusTracker).GetField("_timer", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(tracker)).Stop();
            host.FocusChanged = () => host.RefreshFocus(tracker, Native.GetActiveWindow(), Environment.TickCount64);
            Tick();
            for (int i = 0; i < views.Length; i++)
            {
                var v = views[i];
                v.SetFrames(false);
                v.SetOverlayRenderer(OverlayRendererKind.NativeComposition);
                v.ThumbnailSize = new Size(220, 130);
                v.ThumbnailLocation = new Point(10 + 310 * i, 30);
                Click(v);
                Tick();
            }
            var a = views[0];
            var b = views[1];
            var c = views[2];
            var lamp = new IntelLamp(2, 3, 1, 12, 2, 2, true, true, true, false);
            a.SetProgressFrame(0xff00ff00);
            b.SetProgressFrame(0xffff0000);
            c.SetIntel(lamp, "test", null);
            Click(b);
            Tick(); Tick();
            TestAvalonia.Pump();
            foreach (var v in views)
            {
                Win32Properties.AddWndProcHookCallback(v, Observe);
                Win32Properties.AddWndProcHookCallback(Overlay(v), Observe);
            }
            ThumbnailView.ZOrderChanged += Raised;
            int before = requests();
            for (int i = 0; i < 10; i++)
            {
                Click(b);
                Tick(); Tick();
                TestAvalonia.Pump();
            }
            Console.WriteLine($"Repeat x10: activations={requests()-before}, raises={raises}, position messages={moves}");
            Assert.Equal(before, requests());
            Assert.Equal(0, raises);
            Assert.Equal(0, moves);

            for (int i = 0; i < 10; i++)
            {
                var target = views[i % 2];
                Click(target);
                Tick(); Tick();
                TestAvalonia.Pump();
                Assert.NotNull(Overlay(target).Scene.Focus);
                Assert.Equal(0xff00ff00u, Overlay(a).Scene.ProgressBorder.Color);
                Assert.Equal(0xffff0000u, Overlay(b).Scene.ProgressBorder.Color);
                Assert.Equal(lamp, Overlay(c).Scene.Lamp);
            }
            Console.WriteLine($"Switch x10: activations={requests()-before}, raises={raises}, position messages={moves}");
            Assert.Equal(10, requests() - before);
            Assert.Equal(0, raises);
            Assert.Equal(0, moves);

            // A stale cache after Alt+Tab must not suppress the next click.
            Native.SetActiveWindow(c.Id);
            Click(b);
            Assert.Equal(11, requests() - before);
            Tick();
            // A single externally hidden label must not disturb neighbouring previews.
            Native.ShowWindow(c.OverlayHandle, 0);
            Assert.False(Native.IsWindowVisible(c.OverlayHandle));
            raises = 0;
            Tick();
            Assert.True(Native.IsWindowVisible(c.OverlayHandle));
            Assert.Equal(1, raises);
            Tick();
            Assert.Equal(1, raises);

            // Windows can demote other owned windows too. Repair exactly the damaged pairs.
            Assert.All(views, v => Assert.True(Topmost(v.Handle) && Topmost(v.OverlayHandle)));
            Assert.True(Native.SetWindowPos(c.Handle, new IntPtr(-2), 0, 0, 0, 0, 0x13));
            int damaged = views.Count(v => !Topmost(v.Handle) || !Topmost(v.OverlayHandle));
            Assert.True(damaged > 0);
            raises = 0;
            Tick();
            Assert.All(views, v => Assert.True(Topmost(v.Handle) && Topmost(v.OverlayHandle)));
            Assert.Equal(damaged, raises);
            Tick();
            Assert.Equal(damaged, raises);
            Console.WriteLine($"Topmost recovery: damaged={damaged}, repairs={raises}");

            // Overlapping pairs must still honor MRU immediately, without a second scheduled raise.
            b.ThumbnailLocation = a.ThumbnailLocation;
            b.RefreshAppearance();
            Click(b);
            raises = 0;
            Click(a);
            Assert.True(IsAbove(a.Handle, b.OverlayHandle));
            Assert.True(IsAbove(a.OverlayHandle, a.Handle));
            Tick(); Tick();
            Assert.Equal(1, raises);
        }
        finally
        {
            ThumbnailView.ZOrderChanged -= Raised;
            foreach (var v in views) v.Dispose();
        }
    }
}
