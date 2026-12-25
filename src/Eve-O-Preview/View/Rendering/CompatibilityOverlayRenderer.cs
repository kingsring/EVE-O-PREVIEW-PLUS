using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using EveOPreview.Preview;

namespace EveOPreview.View.Rendering;

/// <summary>
/// Compatibility presentation uses the same Windows glyph rasterizer as native
/// composition. Changed, cropped glyph assets are retained; tint intensity only
/// changes brush opacity. Title flashes retain the former blended glyph colour
/// without changing its alpha. Avalonia owns the transparent surface and recovery.
/// </summary>
internal sealed class CompatibilityOverlayRenderer : Canvas, IOverlayRenderer
{
    private readonly Border _dim = new() { IsHitTestVisible=false, Background=Brushes.Black };
    private readonly Border _tint = new() { IsHitTestVisible = false };
    private readonly Image _title = new() { IsHitTestVisible = false, Stretch = Stretch.Fill };
    private readonly Image _stats = new() { IsHitTestVisible = false, Stretch = Stretch.Fill };
    private readonly Border _progress = new() { IsHitTestVisible = false, IsVisible = false };
    private readonly Image _lamp = new() { IsHitTestVisible = false, Stretch = Stretch.Fill };
    private readonly Image _focus = new() { IsHitTestVisible = false, Stretch = Stretch.Fill };
    private PreviewRect _focusBounds;
    private PreviewRect _lampBounds;
    private OverlayScene _scene = new();
    private PreviewSize _size;
    private bool _disposed, _initialized;
    private double _scale = 1;
    private TopLevel _topLevel;
    private PreviewRect _titleBounds, _statsBounds;

    public CompatibilityOverlayRenderer()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        Children.Add(_tint); Children.Add(_title); Children.Add(_stats);
        AttachedToVisualTree += (_, _) =>
        {
            _topLevel = TopLevel.GetTopLevel(this);
            if (_topLevel != null) _topLevel.ScalingChanged += ScalingChanged;
            UpdateScale();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_topLevel != null) _topLevel.ScalingChanged -= ScalingChanged;
            _topLevel = null;
        };
    }
    public OverlayCapabilities Capabilities => OverlayCapabilities.Title | OverlayCapabilities.CycleMarker | OverlayCapabilities.Stats;
    public void Resize(PreviewSize size)
    {
        if (_size == size) return;
        _size = size;
        Replace(_focus, ref _focusBounds, FocusAsset.Marker(_scene, size));
        Replace(_lamp, ref _lampBounds, LampAsset.Draw(_scene.Lamp, size));
        UpdateAssets(true, true);
        UpdateScale();
    }
    public void SetScene(OverlayScene scene)
    {
        bool titleChanged = !_initialized || !TitleEquals(_scene, scene)
            || _scene.EffectiveTitleColor != scene.EffectiveTitleColor;
        bool statsChanged = !_initialized || _scene.Font != scene.Font || _scene.StatsStyle != scene.StatsStyle || !_scene.Stats.SequenceEqual(scene.Stats)
            || _scene.Title != scene.Title || _scene.Subtitle != scene.Subtitle || _scene.TitlePosition != scene.TitlePosition
            || _scene.SubtitlePlacement != scene.SubtitlePlacement || _scene.SubtitleFontSize != scene.SubtitleFontSize
            || _scene.ShowTitle != scene.ShowTitle || _scene.CycleSkipped != scene.CycleSkipped;
        if (FocusAsset.Changed(_scene, scene))
        {
            if (_scene.Focus == null) { Children.Insert(0,_dim); Children.Insert(1,_focus); }
            Replace(_focus, ref _focusBounds, FocusAsset.Marker(scene, _size));
            if (scene.Focus == null) { Children.Remove(_focus); Children.Remove(_dim); }
        }
        _dim.Opacity=(scene.Focus?.Dim??0)/100d;
        _focus.Opacity=FocusAsset.Intensity(scene.Focus);
        if (_initialized && _scene.Focus!=scene.Focus && (_scene with { Focus=scene.Focus })==scene)
        {
            _scene=scene;
            PositionDim();
            return;
        }
        if (_scene.Lamp != scene.Lamp)
        {
            if (_scene.Lamp == null) Children.Add(_lamp);
            Replace(_lamp, ref _lampBounds, LampAsset.Draw(scene.Lamp, _size));
            if (scene.Lamp == null) Children.Remove(_lamp);
        }
        _scene = scene;
        _initialized = true;
        UpdateAssets(titleChanged, statsChanged);
        UpdateProgressBorder();
        _title.Opacity = 1;
        _tint.Background = scene.DamageTint is { } color ? new SolidColorBrush(Color.FromUInt32(color)) : null;
        _tint.Opacity = scene.DamageFlashIntensity;
    }
    public void SetOpacity(double opacity) => Opacity = opacity;
    public void SetVisible(bool visible) => IsVisible = visible;
    public void ShowAlert(PreviewAlert alert) { } // Compatibility graphics has no synthetic compositor alerts.
    public void ClearAlerts() { }
    private void ScalingChanged(object sender, EventArgs args) => UpdateScale();
    private void PositionDim()
    {
        if(_scene.Focus==null) return;
        var r=FocusAsset.Bounds(_scene,_size);
        SetLeft(_dim,r.X/_scale); SetTop(_dim,r.Y/_scale);
        _dim.Width=r.Width/_scale; _dim.Height=r.Height/_scale;
    }
    private void UpdateScale()
    {
        _scale = _topLevel?.RenderScaling ?? 1;
        PositionDim();
        Position(_focus, _focusBounds);
        Position(_lamp, _lampBounds);
        Width = Math.Max(0, _size.Width) / _scale;
        Height = Math.Max(0, _size.Height) / _scale;
        // Compatibility selection uses an inset DWM image with its frame on the
        // underlying host. Tint only that image rectangle, preserving every edge.
        var bounds = _scene.AlertBounds ?? new PreviewRect(0, 0, _size.Width, _size.Height);
        int left = Math.Clamp(bounds.X, 0, Math.Max(0, _size.Width));
        int top = Math.Clamp(bounds.Y, 0, Math.Max(0, _size.Height));
        int right = (int)Math.Clamp((long)bounds.X + Math.Max(0, bounds.Width), left, Math.Max(left, _size.Width));
        int bottom = (int)Math.Clamp((long)bounds.Y + Math.Max(0, bounds.Height), top, Math.Max(top, _size.Height));
        SetLeft(_tint, left / _scale); SetTop(_tint, top / _scale);
        _tint.Width = (right - left) / _scale; _tint.Height = (bottom - top) / _scale;
        Position(_title, _titleBounds); Position(_stats, _statsBounds);
        UpdateProgressBorder();
    }
    private void UpdateProgressBorder()
    {
        if (_scene.ProgressBorder is not { } border)
        {
            if (_progress.IsVisible) Children.Remove(_progress);
            _progress.IsVisible = false;
            return;
        }
        if (!_progress.IsVisible) Children.Insert(_scene.Focus == null ? 3 : 5, _progress);
        _progress.IsVisible = true;
        _progress.Width = _size.Width / _scale;
        _progress.Height = _size.Height / _scale;
        _progress.BorderBrush = new SolidColorBrush(Color.FromUInt32(border.Color));
        var inner = border.InnerBounds;
        _progress.BorderThickness = new Thickness(inner.X / _scale, inner.Y / _scale,
            Math.Max(0, _size.Width - inner.X - inner.Width) / _scale,
            Math.Max(0, _size.Height - inner.Y - inner.Height) / _scale);
    }
    private void Position(Image image, PreviewRect bounds)
    {
        SetLeft(image, bounds.X / _scale); SetTop(image, bounds.Y / _scale);
        image.Width = bounds.Width / _scale; image.Height = bounds.Height / _scale;
    }
    private void UpdateAssets(bool titleChanged, bool statsChanged)
    {
        if (_disposed || _size.Width <= 0 || _size.Height <= 0) return;
        if (titleChanged)
        {
            Replace(_title, ref _titleBounds, OverlaySceneRasterizer.RenderAsset(_scene, _size, drawStats: false));
        }
        if (statsChanged) Replace(_stats, ref _statsBounds, OverlaySceneRasterizer.RenderAsset(_scene, _size, drawTitle: false));
        UpdateScale();
    }
    private void Replace(Image image, ref PreviewRect bounds, OverlaySceneRasterizer.Asset replacement)
    {
        // Avalonia owns a pixel copy. Retain only placement after the copy, not
        // a second GDI bitmap for every title and stat block.
        using (replacement)
        {
            var bitmap = replacement == null ? null : WindowsBitmap.Copy(replacement.Bitmap);
            var previous = image.Source as Bitmap;
            image.Source = bitmap;
            previous?.Dispose();
            bounds = replacement == null ? default : new(replacement.X, replacement.Y, replacement.Bitmap.Width, replacement.Bitmap.Height);
            Position(image, bounds);
        }
    }
    private static bool TitleEquals(OverlayScene a, OverlayScene b) => a.Font == b.Font && a.Title == b.Title && a.ShowTitle == b.ShowTitle
        && a.CycleSkipped == b.CycleSkipped && a.MarkerStyle == b.MarkerStyle && a.MarkerColor == b.MarkerColor
        && a.Subtitle == b.Subtitle && a.SubtitleColor == b.SubtitleColor && a.SubtitlePlacement == b.SubtitlePlacement
        && a.SubtitleFontSize == b.SubtitleFontSize && a.TitleColor == b.TitleColor && a.TitlePosition == b.TitlePosition
        && a.StatsStyle == b.StatsStyle && a.Stats.SequenceEqual(b.Stats);
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_topLevel != null) _topLevel.ScalingChanged -= ScalingChanged;
        foreach (var image in new[] { _title, _stats, _lamp, _focus }) { (image.Source as Bitmap)?.Dispose(); image.Source = null; }
    }
}
