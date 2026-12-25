using System;
using System.Drawing;
using System.Drawing.Imaging;
using EveOPreview.Preview;

namespace EveOPreview.View.Rendering;

internal static class FocusAsset
{
    internal static Rectangle Bounds(OverlayScene scene,PreviewSize size)
    {
        var area = new Rectangle(0, 0, size.Width, size.Height);
        foreach (var inset in new[] { scene.ProgressBorder?.InnerBounds, scene.ActiveBorder?.InnerBounds, scene.AlertBounds })
            if (inset is { Width: > 0, Height: > 0 } r)
                area.Intersect(new Rectangle(r.X, r.Y, r.Width, r.Height));
        return area;
    }

    internal static float Intensity(FocusMark mark) =>
        mark is { Phase:2, Pulse:>=0 } ? .85f+.15f*Math.Clamp(mark.Pulse,0,100)/100f : 1f;

    internal static bool Changed(OverlayScene a, OverlayScene b) =>
        a.Focus?.Phase != b.Focus?.Phase || a.Focus?.Style != b.Focus?.Style || b.Focus != null && (a.ProgressBorder != b.ProgressBorder ||
        a.Lamp?.Size != b.Lamp?.Size || a.Lamp?.OffsetX != b.Lamp?.OffsetX || a.Lamp?.OffsetY != b.Lamp?.OffsetY ||
        a.AlertBounds != b.AlertBounds || a.ActiveBorder != b.ActiveBorder);

    internal static OverlaySceneRasterizer.Asset Marker(OverlayScene scene,PreviewSize size) =>
        scene.Focus is { Phase:>0 } ? Draw(scene,size) : null;

    internal static OverlaySceneRasterizer.Asset Draw(OverlayScene scene, PreviewSize size)
    {
        if (scene.Focus is not { } mark || size.Width < 12 || size.Height < 12) return null;
        var area=Bounds(scene,size);
        if (area.Width < 10 || area.Height < 10) return null;
        var bitmap = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bitmap);
        if (mark.Phase == 0)
        {
            g.Clear(Color.FromArgb(mark.Dim * 255 / 100, Color.Black));
            return new(bitmap, area.X, area.Y);
        }
        var reserved = Rectangle.Empty;
        if (scene.Lamp is { } lamp)
        {
            int x = size.Width - area.X - lamp.OffsetX - lamp.Size;
            int y = size.Height - area.Y - lamp.OffsetY - lamp.Size;
            reserved = new Rectangle(x - 4, y - 4, lamp.Size + 8, lamp.Size + 8);
            g.ExcludeClip(reserved);
        }
        int w = area.Width, h = area.Height;
        int gap = Math.Min(4, Math.Min(w,h)/8);
        int len = Math.Min(16, Math.Min(w,h)/3);
        int thickness = Math.Min(len, mark.Phase == 3 ? 5 : 3);
        var color = mark.Phase == 3 ? Color.FromArgb(210,255,255) :
            Color.FromArgb(mark.Phase == 1 ? 110 : 255,0,217,255);
        using var brush = new SolidBrush(color);
        void Bar(int x,int y,int width,int height)
        {
            using var shadow = new SolidBrush(Color.FromArgb(mark.Phase == 1 ? 60 : 160,0,22,34));
            g.FillRectangle(shadow,x-1,y-1,width+2,height+2);
            g.FillRectangle(brush,x,y,width,height);
        }
        if (mark.Style is 0 or 2 or 3)
        {
            int xlen = mark.Style == 3 ? w/2-gap+1 : len;
            int ylen = mark.Style == 3 ? h/2-gap+1 : len;
            foreach (bool left in new[]{true,false})
            foreach (bool top in new[]{true,false})
            {
                int bottom = h-gap;
                if (!left && !top && mark.Style!=3 && reserved.Top>gap+2*len &&
                    reserved.IntersectsWith(new Rectangle(w-gap-len,bottom-len,len,len)))
                    bottom = reserved.Top-2;
                Bar(left?gap:w-gap-xlen,top?gap:bottom-thickness,xlen,thickness);
                Bar(left?gap:w-gap-thickness,top?gap:bottom-ylen,thickness,ylen);
            }
        }
        if (mark.Style is 1 or 2) Bar(w/3,gap,w/3,thickness+1);
        return new(bitmap, area.X, area.Y);
    }
}
