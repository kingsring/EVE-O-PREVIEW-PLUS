using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using EveOPreview.Configuration.Implementation;
using EveOPreview.Mediator.Messages;
using EveOPreview.UI;

namespace EveOPreview.View;

public sealed partial class WindowsWorkspaceBackend
{
    private PreviewRegionSelectorWindow _previewRegionSelector;

    public IReadOnlyList<PreviewRegionItem> ReadPreviewRegions() => _configuration.PreviewCropRegions
        .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
        .Select(pair =>
        {
            var region = pair.Value;
            bool stale = false;
            if (_thumbnails?.GetClientByTitle(pair.Key) is { } view
                && EveOPreview.Services.Interop.User32NativeMethods.GetClientRect(view.Id, out var client))
                stale = client.Right - client.Left != region.ReferenceWidth || client.Bottom - client.Top != region.ReferenceHeight;
            return new PreviewRegionItem(pair.Key, region.X, region.Y, region.Width, region.Height,
                region.ReferenceWidth, region.ReferenceHeight, stale);
        }).ToArray();

    public void DisposePreviewRegions() => StopPreviewRegionSelection();

    public void StopPreviewRegionSelection()
    {
        var selector = _previewRegionSelector;
        _previewRegionSelector = null;
        if (selector is null) return;
        selector.Complete(null);
        selector.Dispose();
    }

    private async Task<CommandResult> EditPreviewRegionAsync(WorkspaceCommand command)
    {
        if (_preferences.Theme == "Legacy")
            return CommandResult.Error("Local region preview is available in Light and Dark themes.");
        if (command.Action == "preview-region-overlays")
        {
            if (!bool.TryParse(command.Value, out bool visible))
                return CommandResult.Error("Choose On or Off for region preview overlays.");
            bool before = _configuration.ShowOverlaysInRegionPreview;
            _configuration.ShowOverlaysInRegionPreview = visible;
            try { await _mediator.Send(new SaveConfiguration()); }
            catch
            {
                _configuration.ShowOverlaysInRegionPreview = before;
                throw;
            }
            _thumbnails?.ApplyRegionLayout();
            return CommandResult.Ok(visible ? "Region preview overlays shown" : "Region preview overlays hidden");
        }
        if (command.Action == "preview-region-progress")
        {
            if (!bool.TryParse(command.Value, out bool enabled))
                return CommandResult.Error("Choose On or Off for the ratting progress border.");
            bool before = _configuration.EnableRattingProgressFrame;
            _configuration.EnableRattingProgressFrame = enabled;
            try { await _mediator.Send(new SaveConfiguration()); }
            catch
            {
                _configuration.EnableRattingProgressFrame = before;
                throw;
            }
            _thumbnails?.ApplyRegionLayout();
            return CommandResult.Ok(enabled ? "Ratting progress border enabled" : "Ratting progress border disabled");
        }
        if (command.Action == "preview-region-clear")
        {
            if (string.IsNullOrWhiteSpace(command.Target)) return CommandResult.Error("Choose an EVE client.");
            return await ClearPreviewRegionAsync(command.Target);
        }
        if (command.Action == "preview-region-set")
        {
            if (!TryReadInt(command, "X", 0, 32768, out int x)
                || !TryReadInt(command, "Y", 0, 32768, out int y)
                || !TryReadInt(command, "Width", 8, 32768, out int width)
                || !TryReadInt(command, "Height", 8, 32768, out int height)
                || !TryReadInt(command, "ReferenceWidth", 8, 32768, out int referenceWidth)
                || !TryReadInt(command, "ReferenceHeight", 8, 32768, out int referenceHeight))
                return CommandResult.Error("Choose a valid region inside the game client.");
            return await SavePreviewRegionAsync(command.Target, new Rectangle(x, y, width, height), referenceWidth, referenceHeight);
        }
        if (command.Action != "preview-region-select") return CommandResult.Error("Unknown region preview action.");
        return await SelectPreviewRegionAsync(command.Target);
    }

    private async Task<CommandResult> SelectPreviewRegionAsync(string title)
    {
        if (_previewRegionSelector is not null) return CommandResult.Error("Finish the current region selection first.");
        var view = _thumbnails?.GetClientByTitle(title);
        if (view is null || view.Id == IntPtr.Zero) return CommandResult.Error("Start the EVE client before selecting a region.");
        bool minimized = EveOPreview.Services.Interop.User32NativeMethods.IsIconic(view.Id);
        var clientHandle = view.Id;
        var windowManager = view.WindowManager;
        windowManager.ActivateWindow(clientHandle);
        if (minimized) await Task.Delay(250);
        if (!PreviewRegionSelectorWindow.TryGetClientScreenBounds(view.Id, out var bounds))
            return CommandResult.Error("Restore the EVE client before selecting a region.");

        Rectangle? existing = _configuration.GetPreviewCropRegion(title) is { } crop
            ? new Rectangle(crop.X, crop.Y, crop.Width, crop.Height) : null;
        var completion = new TaskCompletionSource<Rectangle?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var localization = new WorkspaceLocalization(_preferences.UiLanguage);
        var selector = new PreviewRegionSelectorWindow(title, bounds, existing, localization.Get,
            result => completion.TrySetResult(result));
        _previewRegionSelector = selector;
        try { selector.Show(); }
        catch
        {
            if (ReferenceEquals(_previewRegionSelector, selector)) _previewRegionSelector = null;
            selector.Dispose();
            throw;
        }
        var selected = await completion.Task;
        bool completedByUser = ReferenceEquals(_previewRegionSelector, selector);
        if (completedByUser) _previewRegionSelector = null;
        selector.Dispose();
        // The selector activates itself above the game. Return activation to the
        // target client so closing it cannot leave the centered workspace as the
        // active hit target over the game.
        if (completedByUser) windowManager.ActivateWindow(clientHandle);
        if (selected is null) return CommandResult.Cancelled("Region selection cancelled");
        return await SavePreviewRegionAsync(title, selected.Value, bounds.Width, bounds.Height);
    }

    private async Task<CommandResult> SavePreviewRegionAsync(string title, Rectangle region, int referenceWidth, int referenceHeight)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > 106 || !title.StartsWith("EVE - ", StringComparison.Ordinal))
            return CommandResult.Error("Choose an EVE client before saving a region.");
        if (referenceWidth is < 8 or > 32768 || referenceHeight is < 8 or > 32768
            || region.Width < 8 || region.Height < 8 || region.X < 0 || region.Y < 0
            || region.X + region.Width > referenceWidth || region.Y + region.Height > referenceHeight)
            return CommandResult.Error("Select a region at least 8 by 8 pixels inside the game client.");

        var beforeCrops = _configuration.PreviewCropRegions;
        var beforeSizes = _configuration.PerClientThumbnailSizes;
        bool beforeAspect = _configuration.MaintainThumbnailAspectRatio;
        var crops = new Dictionary<string, ThumbnailCropRegion>(beforeCrops, StringComparer.Ordinal)
        {
            [title] = new()
            {
                X = region.X, Y = region.Y, Width = region.Width, Height = region.Height,
                ReferenceWidth = referenceWidth, ReferenceHeight = referenceHeight
            }
        };
        var sizes = new Dictionary<string, Size>(beforeSizes) { [title] = FitRegionPreviewSize(region.Size) };
        _configuration.PreviewCropRegions = crops;
        _configuration.PerClientThumbnailSizes = sizes;
        _configuration.MaintainThumbnailAspectRatio = true;
        try { await _mediator.Send(new SaveConfiguration()); }
        catch
        {
            _configuration.PreviewCropRegions = beforeCrops;
            _configuration.PerClientThumbnailSizes = beforeSizes;
            _configuration.MaintainThumbnailAspectRatio = beforeAspect;
            throw;
        }
        _thumbnails?.ApplyRegionLayout();
        return CommandResult.Ok("Local region preview saved");
    }

    private async Task<CommandResult> ClearPreviewRegionAsync(string title)
    {
        if (!_configuration.PreviewCropRegions.ContainsKey(title)) return CommandResult.Ok("Preview already shows the full client");
        var beforeCrops = _configuration.PreviewCropRegions;
        var beforeSizes = _configuration.PerClientThumbnailSizes;
        var crops = new Dictionary<string, ThumbnailCropRegion>(beforeCrops, StringComparer.Ordinal);
        var sizes = new Dictionary<string, Size>(beforeSizes);
        crops.Remove(title);
        sizes.Remove(title);
        _configuration.PreviewCropRegions = crops;
        _configuration.PerClientThumbnailSizes = sizes;
        try { await _mediator.Send(new SaveConfiguration()); }
        catch
        {
            _configuration.PreviewCropRegions = beforeCrops;
            _configuration.PerClientThumbnailSizes = beforeSizes;
            throw;
        }
        _thumbnails?.ApplyRegionLayout();
        return CommandResult.Ok("Full client preview restored");
    }

    private Size FitRegionPreviewSize(Size source)
    {
        double scale = Math.Min(1, Math.Min(_configuration.ThumbnailMaximumSize.Width / (double)source.Width,
            _configuration.ThumbnailMaximumSize.Height / (double)source.Height));
        return new(Math.Max(1, (int)Math.Round(source.Width * scale)),
            Math.Max(1, (int)Math.Round(source.Height * scale)));
    }

    private static bool TryReadInt(WorkspaceCommand command, string key, int min, int max, out int value)
    {
        value = 0;
        return command.Settings is not null && command.Settings.TryGetValue(key, out var raw)
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
            && value >= min && value <= max;
    }
}
