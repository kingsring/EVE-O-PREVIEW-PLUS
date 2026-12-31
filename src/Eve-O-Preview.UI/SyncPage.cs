using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using System.Text.Json;

namespace EveOPreview.UI;

public sealed partial class SyncPage : UserControl, IWorkspaceLiveModule, IDisposable
{
    private sealed class Draft
    {
        public int Tab;
        public SyncRole? Source;
        public Guid Plan, SelectedBackup;
        public string Name = "", Search = "", Group = "", TaskSearch = "", BackupSearch = "", Profile = "";
        public int Status, Period;
        public bool Backup = true, Wait, FullRestore, Initialized;
        public SyncParts Parts = SyncParts.Overview | SyncParts.Layout;
        public readonly HashSet<SyncRole> Selected = [];
        public readonly Dictionary<long, SyncRole> Preferred = [];
        public readonly Dictionary<Guid, bool> Expanded = [];
    }

    public static WorkspaceModule CreateModule(ISettingsSync service)
    {
        var state = new Draft();
        return new("SettingsSync", "配置同步", "同步 EVE 总览设置和窗口布局", b => new SyncPage(b, service, state))
        {
            SearchTargets =
            [
                new("Sync", "配置同步", ["同步方案","临时同步","EVE 配置文件","全部个人配置","总览","窗口布局","sync","overview","layout"], () => state.Tab = 0),
                new("Jobs", "同步任务", ["任务","等待","queue","jobs"], () => state.Tab = 1),
                new("Backups", "备份与恢复", ["备份","恢复配置","backup","restore"], () => state.Tab = 2)
            ]
        };
    }

    private readonly IWorkspaceBackend backend;
    private readonly ISettingsSync service;
    private readonly Draft draft;
    private readonly WorkspaceTheme theme;
    private readonly Dictionary<long, Bitmap?> portraits = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private SyncState state = new([], [], [], []);
    private bool disposed, busy, loading = true;
    private string signature = "", error = "";
    private Grid? modal;
    private readonly Grid surface = new();
    private readonly Dictionary<int, Vector> offsets = [];
    private ScrollViewer? list;
    private int listTab;

    private SyncPage(IWorkspaceBackend host, ISettingsSync service, Draft draft)
    {
        backend = host;
        this.service = service;
        this.draft = draft;
        theme = WorkspaceTheme.Get(host.Read().Theme);
        Content = surface;
        Render();
        timer.Tick += Tick;
        timer.Start();
        _ = Reload();
    }

    private void Tick(object? sender, EventArgs args)
    {
        if (IsEffectivelyVisible && modal == null) _ = Reload();
    }
    public void RefreshWorkspace() => _ = Reload();
    public void Dispose()
    {
        disposed = true;
        timer.Stop();
        timer.Tick -= Tick;
        foreach (var img in portraits.Values) img?.Dispose();
    }

    private async Task Reload(SyncRequest? request = null, int? next = null)
    {
        if (busy || disposed || request == null && modal != null) return;
        busy = true;
        try
        {
            var result = request == null ? await service.ReadAsync() : await service.RunAsync(request);
            if (disposed) return;
            var hash = JsonSerializer.Serialize(result);
            bool refresh = loading || next.HasValue || request != null || signature != hash;
            signature = hash;
            state = result;
            if (!draft.Initialized && state.Candidates.Length > 0)
            {
                draft.Initialized = true;
                var first = state.Candidates.OrderBy(c => c.Client != SyncClient.InGame).First().Role;
                if (state.Candidates.Count(c => c.Role.Character == first.Character) == 1) draft.Source = first;
            }
            loading = false;
            if (request != null)
            {
                error = "";
                if (request.Action == SyncAction.Save && result.Plans.Length > 0) Choose(result.Plans[0]);
                if (request.Action == SyncAction.Remove) Choose(null);
                if (request.Action is SyncAction.Start or SyncAction.Restore)
                {
                    draft.Status = 0;
                    draft.TaskSearch = "";
                }
            }
            if (next.HasValue) draft.Tab = next.Value;
            if (modal == null && refresh) Render();
        }
        catch (Exception ex)
        {
            if (disposed) return;
            loading = false;
            error = ex is InvalidDataException ? ex.Message : "操作失败，请检查配置和备份目录是否可用。";
            Render();
        }
        finally { busy = false; }
    }

    // Dispatch mutations even when a background refresh is completing.
    private async void Run(SyncRequest action, int? tab = null)
    {
        if (!IsEnabled) return;
        IsEnabled = false;
        try
        {
            while (busy && !disposed) await Task.Delay(30);
            if (!disposed) await Reload(action, tab);
        }
        finally { IsEnabled = true; }
    }

    private void Render()
    {
        if (disposed || modal != null) return;
        if (list != null) offsets[listTab] = list.Offset;
        list = null;
        var body = new StackPanel { Spacing = 16, MinWidth = 878 };
        string[] pages = ["配置同步","同步任务","备份与恢复"];
        string[] descriptions = ["将来源角色的游戏设置复制到其他角色。","查看各角色的同步进度，管理尚未完成的任务。","选择一份同步前的备份，恢复角色的游戏设置。"];
        if (state.Scope.Length > 0) descriptions[draft.Tab] += "   测试版仅限 " + state.Scope;
        var tabs = Row(2);
        for (int i = 0; i < pages.Length; i++)
        {
            int tab = i;
            var button = ButtonOf(pages[i], () => { draft.Tab = tab; error = ""; Render(); }, "sync-tab-" + i);
            button.Height = 30;
            button.Padding = new Thickness(15, 3);
            button.BorderThickness = new Thickness(0);
            if (tab == draft.Tab) { button.Background = Brush(theme.AccentSurface); button.Foreground = Brush(theme.Accent); }
            tabs.Children.Add(button);
        }
        body.Children.Add(Columns("*,Auto", Stack(4, Label(pages[draft.Tab], 24, bold:true), Muted(descriptions[draft.Tab], 13)),
            Card(tabs, 3, 8)));
        if (error.Length > 0 || state.Warning.Length > 0)
            body.Children.Add(Label(error.Length > 0 ? error : state.Warning, 13, theme.Danger));
        if (loading) body.Children.Add(Muted("正在读取配置…"));
        else if (state.Warning.Length == 0)
        {
            switch (draft.Tab)
            {
                case 0: BuildSync(body); break;
                case 1: BuildTasks(body); break;
                case 2: BuildBackups(body); break;
            }
        }
        surface.Children.Clear();
        surface.Children.Add(body);
        if (list != null && offsets.TryGetValue(listTab, out var offset))
        {
            var target = list;
            Dispatcher.UIThread.Post(() => target.Offset = offset, DispatcherPriority.Loaded);
        }
    }

    private IBrush Brush(string hex) => WorkspaceTheme.Brush(hex);
    private string Amber => theme.Name == "Dark" ? "#F4BE72" : "#996216";
    private TextBlock Label(string text, double size = 13, string? color = null, bool bold = false) =>
        new() { Text = text, FontSize = size, Foreground = Brush(color ?? theme.Text), VerticalAlignment = VerticalAlignment.Center,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, TextTrimming = TextTrimming.CharacterEllipsis };
    private TextBlock Muted(string s, double size = 12) => Label(s, size, theme.Muted);
    private static StackPanel Row(double gap, params Control[] children) => Stack(gap, children, Orientation.Horizontal);
    private static StackPanel Stack(double gap, params Control[] children) => Stack(gap, children, Orientation.Vertical);
    private static StackPanel Stack(double gap, Control[] children, Orientation direction)
    {
        var panel = new StackPanel { Spacing = gap, Orientation = direction, VerticalAlignment = VerticalAlignment.Center };
        foreach (var c in children) panel.Children.Add(c);
        return panel;
    }
    private static Grid Columns(string sizes, params Control[] children)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(sizes) };
        for (int i = 0; i < children.Length; i++) { Grid.SetColumn(children[i], i); grid.Children.Add(children[i]); }
        return grid;
    }
    private Border Card(Control child, double pad = 18, double radius = 12) =>
        new() { Child = child, Background = Brush(theme.Surface), BorderBrush = Brush(theme.Border), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(radius), Padding = new Thickness(pad), VerticalAlignment = VerticalAlignment.Center };
    private Border Rule() => new() { Height = 1, Background = Brush(theme.Border) };
    private Border Inset(Control content, double x, double y, bool selected = false) => new()
    {
        Child = content, Background = Brush(selected ? theme.AccentSurface : theme.Inset), Padding = new Thickness(x,y), CornerRadius = new CornerRadius(7)
    };
    private ScrollViewer Scroll(Control content, double height)
    {
        listTab = draft.Tab;
        return list = new ScrollViewer { Content = content, Height = height, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }
    private Button ButtonOf(string title, Action action, string? name = null, bool primary = false, string? color = null)
    {
        var button = new Button { Content = title, Name = name, FontSize = 12.5, CornerRadius = new CornerRadius(7), Height = 35,
            BorderThickness = new Thickness(1), BorderBrush = Brush(primary ? "#107C83" : theme.Border),
            Background = Brush(primary ? "#107C83" : theme.Surface), Foreground = Brush(primary ? "#FFFFFF" : color ?? theme.Text),
            VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(12,4), HorizontalContentAlignment = HorizontalAlignment.Center };
        button.Click += (_, _) => action();
        return button;
    }
    private ComboBox Picker(string label, IEnumerable<string> choices, int index, Action<int> change, double width = double.NaN)
    {
        var picker = new ComboBox { ItemsSource = choices.ToArray(), SelectedIndex = index, FontSize = 12.5, Width = width,
            Background = Brush(theme.Inset), Foreground = Brush(theme.Text), BorderBrush = Brush(theme.Border), CornerRadius = new CornerRadius(6),
            MinHeight = 32, Height = 35, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(picker, label);
        picker.SelectionChanged += (_, _) => { if (picker.SelectedIndex >= 0 && picker.SelectedIndex != index) change(picker.SelectedIndex); };
        return picker;
    }
    private CheckBox Check(string text, bool value, Action<bool> action, string? name = null)
    {
        var c = new CheckBox { Content = text == "" ? null : text, IsChecked = value, Name = name, MinHeight = 24,
            FontSize = 13, Foreground = Brush(theme.Text), VerticalAlignment = VerticalAlignment.Center };
        c.IsCheckedChanged += (_, _) => action(c.IsChecked == true);
        return c;
    }
    private TextBox Search(string hint, string query, Action<string> change, double width)
    {
        var box = new TextBox { Watermark = hint, Text = query, FontSize = 12, Width = width, Height = 35,
            Background = Brush(theme.Surface), BorderBrush = Brush(theme.Border), CornerRadius = new CornerRadius(6),
            VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, hint);
        box.TextChanged += (_, _) =>
        {
            if (box.Text == query || box.Parent == null || !box.IsFocused) return;
            change(box.Text ?? "");
            Render();
            Dispatcher.UIThread.Post(() =>
            {
                var next = surface.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Watermark == hint);
                if (next != null) { next.Focus(); next.CaretIndex = next.Text?.Length ?? 0; }
            }, DispatcherPriority.Loaded);
        };
        return box;
    }

    private Control Portrait(SyncRole r, double size = 36)
    {
        var initial = Label(r.Name[..1], 13, theme.Accent, true);
        initial.HorizontalAlignment = HorizontalAlignment.Center;
        var view = Inset(initial, 0, 0, true);
        view.Width = view.Height = size;
        view.VerticalAlignment = VerticalAlignment.Center;
        view.CornerRadius = new CornerRadius(size / 2);
        view.ClipToBounds = true;
        if (portraits.TryGetValue(r.Character, out var image))
        {
            if (image != null) view.Child = new Image { Source = image, Stretch = Stretch.UniformToFill };
        }
        else if (backend is IWorkspacePortraitProvider source) _ = LoadPortrait(r.Character, source, view);
        return view;
    }
    private async Task LoadPortrait(long id, IWorkspacePortraitProvider source, Border view)
    {
        try
        {
            var bytes = await source.GetCharacterPortraitAsync(id);
            if (disposed || bytes == null) return;
            if (!portraits.TryGetValue(id, out var bitmap))
                portraits[id] = bitmap = new Bitmap(new MemoryStream(bytes));
            view.Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill };
        }
        catch { /* Offline portraits keep their initials. */ }
    }
    private Control Identity(SyncRole r) => Columns("46,*", Portrait(r), Stack(3,Label(r.Name,13.5,bold:true),Muted(r.AccountLabel)));
    private TextBlock Status(SyncClient state) => Label("●  " + SyncCandidate.ClientName(state), 12.5, state switch
    {
        SyncClient.InGame => theme.Positive, SyncClient.Returning or SyncClient.Selecting => theme.Accent,
        SyncClient.Saving => Amber, _ => theme.Muted
    });
    private static string PartsName(SyncParts parts) => parts switch
    {
        SyncParts.All => "全部个人配置", SyncParts.Layout => "窗口布局", SyncParts.Overview => "总览设置",
        SyncParts.Overview | SyncParts.Layout => "总览设置、窗口布局", _ => "未选择同步内容"
    };
    private static bool Matches(SyncRole r, string q) => r.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
        || r.AccountLabel.Contains(q) || r.Profile.Contains(q, StringComparison.OrdinalIgnoreCase);

    private Button Dialog(string title, Control content, string ok, Action accept, bool danger = false)
    {
        void Close()
        {
            if (modal != null) surface.Children.Remove(modal);
            modal = null;
            surface.Children[0].IsEnabled = true;
        }
        var cancel = ButtonOf("取消", Close, "sync-dismiss");
        var confirm = ButtonOf(ok, () => { Close(); accept(); }, "sync-confirm", !danger, danger ? theme.Danger : null);
        var box = Card(Stack(18, Label(title,19,bold:true), content, Rule(), Columns("*,Auto,10,Auto", new Border(),cancel,new Border(),confirm)),24);
        box.Width = 486;
        box.HorizontalAlignment = HorizontalAlignment.Center;
        surface.Children[0].IsEnabled = false;
        modal = new Grid { Background = new SolidColorBrush(Color.FromArgb(85,20,30,50)), Children = { box } };
        modal.KeyDown += (_,e) => { if (e.Key == Key.Escape) Close(); };
        surface.Children.Add(modal);
        cancel.Focus();
        return confirm;
    }
}
