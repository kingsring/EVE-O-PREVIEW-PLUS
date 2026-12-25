using System;
using System.Drawing;
using Avalonia.Controls;
using EveOPreview.Preview;
using EveOPreview.UI;

namespace EveOPreview.View;

public abstract partial class ThumbnailView
{
    private Action _openIntel;
    private string _intelHint;
    private bool _lampHover;
    internal bool GreenFrame => _progressColor == RattingProgress.GreenColor;

    private bool OnLamp(Point p)
    {
        if (_overlay?.Scene.Lamp is not { } lamp) return false;
        int dx = ClientSize.Width - lamp.OffsetX - p.X, dy = ClientSize.Height - lamp.OffsetY - p.Y;
        return dx >= 0 && dy >= 0 && dx <= lamp.Size && dy <= lamp.Size;
    }

    private void SetIntelHover(bool hover)
    {
        if (_lampHover == hover) return;
        _lampHover = hover;
        if (!hover) ToolTip.SetIsOpen(this, false);
        ToolTip.SetTip(this, hover ? _intelHint : null);
        if (hover) ToolTip.SetIsOpen(this, true);
    }

    internal void SetFocusMark(FocusMark mark)
    {
        if (_disposed || _overlay == null || _overlay.Scene.Focus == mark) return;
        bool toggle = (_overlay.Scene.Focus == null) != (mark == null);
        _overlay.SetFocusMark(mark);
        if (toggle && _cleanMode && IsActive && !_progressColor.HasValue && _overlay.Scene.Lamp==null) RefreshOverlay(false);
    }

    internal void SetIntel(IntelLamp lamp, string hint, Action open)
    {
        if (_disposed || _overlay == null) return;
        if (lamp == null) SetIntelHover(false);
        if (_lampHover && _intelHint != hint) ToolTip.SetTip(this, hint);
        _intelHint = hint;
        _openIntel = open;
        bool toggle = (_overlay.Scene.Lamp == null) != (lamp == null);
        _overlay.SetIntelLamp(lamp);
        if (toggle && _cleanMode && !_progressColor.HasValue && IsActive) RefreshAppearance(true);
    }
}
