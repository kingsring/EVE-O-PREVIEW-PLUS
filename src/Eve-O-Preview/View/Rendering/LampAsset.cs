using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using EveOPreview.Preview;

namespace EveOPreview.View.Rendering;

internal static class LampAsset
{
    internal static OverlaySceneRasterizer.Asset Draw(IntelLamp lamp, PreviewSize size)
    {
        if (lamp == null || size.Width < 10 || size.Height < 10) return null;
        int d = lamp.Size, pad = 5;
        string label = lamp.Level < 0 ? "!" : lamp.Level > 0 && lamp.ShowJumps
            ? (lamp.ShowTrend ? lamp.Trend switch { 1 => "↓", -1 => "↑", _ => "" } : "") + lamp.Jumps : "";
        int x = label == "" ? pad : pad + d * (label.Length + 1) * 2 / 3;
        var bitmap = new Bitmap(x + d + pad, d + 2 * pad, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var color = Color.FromArgb(lamp.Level switch
        {
            -1 => 0xC084FC, 0 => 0x343A40, 1 => 0x38BDF8, 2 => 0xFACC15, 3 => 0xFF8A18,
            4 => 0xFF3030, _ => 0xFF1744
        } | unchecked((int)0xff000000));
        if (lamp.Glow && lamp.Level >= 3)
        {
            using var halo = new SolidBrush(Color.FromArgb(lamp.Pulse ? 140 : 50, color));
            g.FillEllipse(halo, x-4, 1, d+8, d+8);
        }
        using var dark = new SolidBrush(Color.FromArgb(210, 8, 13, 22));
        if (label.Length > 0)
        {
            g.FillRectangle(dark, 1, pad-1, x+d/2, d+2);
            using var font = new Font("Segoe UI", d*.80f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(label, font, Brushes.White, new RectangleF(0,0,x,bitmap.Height), format);
        }
        g.FillEllipse(dark,x-2,pad-2,d+4,d+4);
        using var fill = new SolidBrush(Color.FromArgb(lamp.Pulse ? 155 : 255, color));
        g.FillEllipse(fill,x,pad,d,d);
        if (lamp.Level != 0) g.DrawEllipse(Pens.White,x,pad,d,d);
        if (lamp.Level == 5)
        {
            g.DrawEllipse(Pens.Red,x-3,pad-3,d+6,d+6);
            g.FillEllipse(Brushes.White,x+d/3,pad+d/3,d/3,d/3);
        }
        return new(bitmap, size.Width-lamp.OffsetX-x-d, size.Height-lamp.OffsetY-pad-d);
    }
}
