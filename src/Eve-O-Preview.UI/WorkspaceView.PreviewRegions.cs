using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace EveOPreview.UI;

public sealed partial class WorkspaceView
{
    private string? _regionPreviewClient;

    private void BuildRegionPreviewEditor(Panel parent)
    {
        var titles = _snapshot.Clients.Select(client => client.Title)
            .Concat(_snapshot.SavedClientTitles ?? [])
            .Concat((_snapshot.PreviewRegions ?? []).Select(region => region.Title))
            .Where(title => title.StartsWith("EVE - ", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal).OrderBy(title => title, StringComparer.OrdinalIgnoreCase).ToArray();
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Text("Local region preview", 14, _theme.Text, true));
        panel.Children.Add(Text("Show only a selected part of an EVE client in its existing preview. Frames, active highlights and hover zoom are disabled while cropped. Title and overlays can be enabled below; leave them off for clean screenshots.", 12, _theme.Muted));
        var overlays = new CheckBox
        {
            Name = "preview-region-overlays", Content = L("Show title and overlays in cropped preview"),
            IsChecked = _snapshot.ShowOverlaysInRegionPreview, FontSize = 12
        };
        overlays.IsCheckedChanged += async (_, _) =>
        {
            if (_busy) return;
            await Run(new("preview-region-overlays", Value: (overlays.IsChecked == true).ToString()));
        };
        panel.Children.Add(overlays);
        panel.Children.Add(Text("Keep titles, current system, DPS, repairs and damage flashes over the cropped image. Leave this off for clean screenshots for OCR.", 11, _theme.Muted));
        var progress = new CheckBox
        {
            Name = "preview-region-progress", Content = L("Show ratting progress border"),
            IsChecked = _snapshot.EnableRattingProgressFrame, FontSize = 12
        };
        progress.IsCheckedChanged += async (_, _) =>
        {
            if (_busy) return;
            await Run(new("preview-region-progress", Value: (progress.IsChecked == true).ToString()));
        };
        panel.Children.Add(progress);
        panel.Children.Add(Text("Green while NPC ratting damage is recent, red after 30 seconds without activity or immediately after player damage. Leave this off to keep the preview completely clean.", 11, _theme.Muted));
        if (titles.Length == 0)
        {
            panel.Children.Add(Text("Start an EVE client, then return here to select a region.", 12, _theme.Muted));
            parent.Children.Add(Card(panel, new Thickness(14)));
            return;
        }

        string runningDefault = titles.FirstOrDefault(title => _snapshot.Clients.Any(client => client.Title == title)) ?? titles[0];
        string? preferredTitle = _regionPreviewClient;
        string selectedTitle = preferredTitle is not null && titles.Contains(preferredTitle) ? preferredTitle : runningDefault;
        _regionPreviewClient = selectedTitle;
        var picker = new ComboBox
        {
            Name = "preview-region-client", ItemsSource = titles, SelectedItem = selectedTitle,
            HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 32, FontSize = 12
        };
        AutomationProperties.SetName(picker, L("Client for local region preview"));
        var status = Text("", 13, _theme.Text, true);
        status.Name = "preview-region-status";
        var detail = Text("", 11, _theme.Muted);
        detail.Name = "preview-region-detail";
        Button? select = null, full = null;
        void UpdateSelectionState()
        {
            string title = picker.SelectedItem is string chosen ? chosen : selectedTitle;
            _regionPreviewClient = title;
            var region = _snapshot.PreviewRegions?.FirstOrDefault(item => item.Title == title);
            status.Text = region is null
                ? L("Full client")
                : F($"Local region: {region.Width} x {region.Height} px at ({region.X}, {region.Y})");
            detail.Text = region is null
                ? L("This preview currently shows the complete EVE client.")
                : region.Stale
                    ? L("The game client size changed. Select the region again so the preview does not show the wrong area.")
                    : F($"Captured from a {region.ReferenceWidth} x {region.ReferenceHeight} px client. Click the preview to switch characters as usual.");
            detail.Foreground = B(region?.Stale == true ? _theme.Danger : _theme.Muted);
            if (select is not null) select.IsEnabled = !_busy;
            if (full is not null) full.IsEnabled = region is not null && !_busy;
        }
        picker.SelectionChanged += (_, _) => UpdateSelectionState();
        panel.Children.Add(new StackPanel { Spacing = 4, Children = { Text("Character", 11, _theme.Muted), picker } });
        panel.Children.Add(status);
        panel.Children.Add(detail);
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        select = ActionButton("Select region on game window", async () =>
            await Run(new("preview-region-select", picker.SelectedItem is string chosen ? chosen : selectedTitle)), "preview-region-select", true);
        full = ActionButton("Use full client", async () =>
            await Run(new("preview-region-clear", picker.SelectedItem is string chosen ? chosen : selectedTitle)), "preview-region-clear");
        buttons.Children.Add(select);
        buttons.Children.Add(full);
        panel.Children.Add(buttons);
        UpdateSelectionState();
        parent.Children.Add(Card(panel, new Thickness(14)));

        var notes = new StackPanel { Spacing = 7 };
        notes.Children.Add(Text("Using the crop with other software", 13, _theme.Text, true));
        notes.Children.Add(Text("Move or dock the cropped preview to a fixed screen area and read that area from desktop screenshots. DWM preview content may not be visible to direct window-handle capture.", 11, _theme.Muted));
        notes.Children.Add(Text("Keep the EVE client at the same resolution and leave the selected UI panel in place. Background FPS limits still control how quickly the preview updates.", 11, _theme.Muted));
        parent.Children.Add(Card(notes, new Thickness(14)));
    }
}
