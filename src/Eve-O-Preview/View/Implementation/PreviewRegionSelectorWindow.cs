using System;
using System.Drawing;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using EveOPreview.View.Rendering;
using Brushes = Avalonia.Media.Brushes;
using Color = Avalonia.Media.Color;
using Point = System.Drawing.Point;

namespace EveOPreview.View;

/// <summary>Temporary activating overlay over one EVE client for capturing a source crop rectangle.</summary>
internal sealed class PreviewRegionSelectorWindow : Window, IDisposable
{
    private readonly WindowsPreviewWindowAdapter _native;
    private readonly Rectangle _clientBounds;
    private readonly Action<Rectangle?> _complete;
    private readonly Canvas _surface = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly Border _selection = new()
    {
        IsHitTestVisible = false,
        IsVisible = false,
        BorderBrush = new SolidColorBrush(Color.Parse("#FFFFD400")),
        BorderThickness = new Thickness(3),
        Background = new SolidColorBrush(Color.Parse("#22FFD400"))
    };
    private readonly TextBlock _size = new() { Foreground = Brushes.White, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, MinWidth = 84 };
    private readonly Button _apply;
    private IPointer _pointer;
    private Point _origin, _end;
    private Rectangle? _selected;
    private bool _dragging, _completed, _disposed;

    public PreviewRegionSelectorWindow(string title, Rectangle clientBounds, Rectangle? initial, Func<string, string> localize,
        Action<Rectangle?> complete)
    {
        _clientBounds = clientBounds;
        _complete = complete;
        _selected = initial is { Width: >= 8, Height: >= 8 } existing
            ? Rectangle.Intersect(new Rectangle(Point.Empty, clientBounds.Size), existing) : null;
        Title = "EVE-O Preview Plus - " + title;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = true;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        _native = new(this, clickThrough: false, activating: true);

        var hint = new TextBlock
        {
            Text = localize("Drag over the game to select the region to show. Enter applies; Esc cancels."),
            Foreground = Brushes.White, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap, MaxWidth = 360
        };
        _apply = ToolbarButton(localize("Use region"), true);
        _apply.IsEnabled = _selected is not null;
        _apply.Click += (_, _) => { if (_selected is { } selected) Complete(selected); };
        var cancel = ToolbarButton(localize("Cancel"), false);
        cancel.Click += (_, _) => Complete(null);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
        row.Children.Add(hint);
        row.Children.Add(_size);
        row.Children.Add(_apply);
        row.Children.Add(cancel);
        var toolbar = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#E610151F")),
            BorderBrush = new SolidColorBrush(Color.Parse("#66708099")),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8),
            Margin = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top, Child = row, IsHitTestVisible = true
        };
        _surface.Children.Add(_selection);
        var root = new Grid { Background = new SolidColorBrush(Color.Parse("#55000000")), ClipToBounds = true };
        root.Children.Add(_surface);
        root.Children.Add(toolbar);
        Content = root;

        _surface.PointerPressed += Pressed;
        _surface.PointerMoved += Moved;
        _surface.PointerReleased += Released;
        _surface.PointerCaptureLost += (_, _) => CancelDrag();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Complete(null); e.Handled = true; }
            else if (e.Key == Key.Enter && _selected is { } selected) { Complete(selected); e.Handled = true; }
        };
        Opened += (_, _) => { ApplyBounds(); Activate(); Focus(); };
        ScalingChanged += (_, _) => { ApplyBounds(); UpdateSelection(); };
        Closed += (_, _) => { if (!_completed) { _completed = true; _complete(null); } };
        UpdateSelection();
    }

    public static bool TryGetClientScreenBounds(IntPtr handle, out Rectangle bounds)
    {
        bounds = default;
        if (handle == IntPtr.Zero || !IsWindow(handle) || IsIconic(handle) || !GetClientRect(handle, out var client))
            return false;
        var origin = new NativePoint();
        if (!ClientToScreen(handle, ref origin)) return false;
        int width = client.Right - client.Left, height = client.Bottom - client.Top;
        if (width < 8 || height < 8) return false;
        bounds = new Rectangle(origin.X, origin.Y, width, height);
        return true;
    }

    private static Button ToolbarButton(string label, bool primary) => new()
    {
        Content = label, FontSize = 12, Padding = new Thickness(10, 5), MinHeight = 28,
        Background = new SolidColorBrush(Color.Parse(primary ? "#2B6F70" : "#283140")),
        Foreground = Brushes.White, BorderBrush = new SolidColorBrush(Color.Parse("#66708099"))
    };

    private void ApplyBounds()
    {
        if (_disposed) return;
        _native.Location = _clientBounds.Location;
        _native.ClientSize = _clientBounds.Size;
    }

    private void Pressed(object sender, PointerPressedEventArgs args)
    {
        if (!args.GetCurrentPoint(_surface).Properties.IsLeftButtonPressed) return;
        _origin = _end = Clamp(ToPhysical(args.GetPosition(_surface)));
        _selected = null;
        _dragging = true;
        _apply.IsEnabled = false;
        _pointer = args.Pointer;
        _pointer.Capture(_surface);
        UpdateSelection();
        args.Handled = true;
    }

    private void Moved(object sender, PointerEventArgs args)
    {
        if (!_dragging || _pointer != args.Pointer) return;
        _end = Clamp(ToPhysical(args.GetPosition(_surface)));
        UpdateSelection();
        args.Handled = true;
    }

    private void Released(object sender, PointerReleasedEventArgs args)
    {
        if (!_dragging || _pointer != args.Pointer || args.InitialPressMouseButton != MouseButton.Left) return;
        _end = Clamp(ToPhysical(args.GetPosition(_surface)));
        _dragging = false;
        var pointer = _pointer;
        _pointer = null;
        pointer.Capture(null);
        var rect = SelectionRect();
        _selected = rect.Width >= 8 && rect.Height >= 8 ? rect : null;
        _apply.IsEnabled = _selected is not null;
        UpdateSelection();
        args.Handled = true;
    }

    private void CancelDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        _pointer = null;
        UpdateSelection();
    }

    private Rectangle SelectionRect()
    {
        int left = Math.Min(_origin.X, _end.X), top = Math.Min(_origin.Y, _end.Y);
        int right = Math.Max(_origin.X, _end.X), bottom = Math.Max(_origin.Y, _end.Y);
        return new Rectangle(left, top, right - left, bottom - top);
    }

    private void UpdateSelection()
    {
        var rect = _dragging ? SelectionRect() : _selected ?? default;
        bool visible = _dragging || _selected is not null;
        _selection.IsVisible = visible && rect.Width > 0 && rect.Height > 0;
        double scale = Math.Max(.01, RenderScaling);
        Canvas.SetLeft(_selection, rect.X / scale);
        Canvas.SetTop(_selection, rect.Y / scale);
        _selection.Width = Math.Max(0, rect.Width) / scale;
        _selection.Height = Math.Max(0, rect.Height) / scale;
        _size.Text = visible && rect.Width > 0 && rect.Height > 0
            ? $"{rect.Width} x {rect.Height} px" : "";
    }

    private Point ToPhysical(Avalonia.Point point) => new(
        (int)Math.Round(point.X * RenderScaling), (int)Math.Round(point.Y * RenderScaling));

    private Point Clamp(Point point) => new(
        Math.Clamp(point.X, 0, _clientBounds.Width), Math.Clamp(point.Y, 0, _clientBounds.Height));

    public void Complete(Rectangle? result)
    {
        if (_completed) return;
        _completed = true;
        if (_pointer is not null) { var pointer = _pointer; _pointer = null; pointer.Capture(null); }
        _complete(result);
        if (!_disposed) Close();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_completed) { _completed = true; _complete(null); }
        _native.Dispose();
        if (IsVisible) Close();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out NativeRect rectangle);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);
}
