using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace EveOPreview.UI;

public sealed partial class SyncPage
{

    private void BuildBackups(StackPanel panel)
    {
        string[] profiles = state.Backups.Select(b => b.Role.Profile).Distinct().Order().Prepend("全部 EVE 配置").ToArray();
        int profile = Math.Max(0,Array.IndexOf(profiles,draft.Profile));
        panel.Children.Add(Columns("*,Auto",Row(10,
            Search("搜索角色或账号",draft.BackupSearch, x => draft.BackupSearch = x, 228),
            Picker("EVE 配置",profiles,profile,i => { draft.Profile = i == 0 ? "" : profiles[i]; Render(); },164),
            Picker("备份时间",["全部时间","今天","近 7 天","近 30 天"],draft.Period,i => { draft.Period = i; Render(); },126)),
            ButtonOf("打开备份目录", () => Run(new(SyncAction.OpenFolder)))));
        DateTime since = draft.Period switch { 1 => DateTime.Today, 2 => DateTime.Today.AddDays(-6),
            3 => DateTime.Today.AddDays(-29), _ => DateTime.MinValue };
        var rows = state.Backups.Where(b => Matches(b.Role,draft.BackupSearch) && b.Created >= since
            && (profile == 0 || b.Role.Profile == draft.Profile)).ToArray();
        var active = rows.FirstOrDefault(b => b.Id == draft.SelectedBackup) ?? rows.FirstOrDefault();
        if (draft.SelectedBackup != active?.Id)
        {
            draft.FullRestore = false;
            draft.SelectedBackup = active?.Id ?? Guid.Empty;
        }
        var entries = Stack(6);
        entries.VerticalAlignment = VerticalAlignment.Top;
        DateTime? date = null;
        foreach (var b in rows)
        {
            if (b.Created.Date != date)
            {
                date = b.Created.Date;
                entries.Children.Add(Muted(date == DateTime.Today ? "今天" : date == DateTime.Today.AddDays(-1) ?
                    "昨天" : b.Created.ToString("yyyy-MM-dd")));
            }
            bool selected = b.Id == active?.Id;
            var entry = ButtonOf("", () => { draft.SelectedBackup = b.Id; draft.FullRestore = false; Render(); });
            entry.HorizontalAlignment = HorizontalAlignment.Stretch;
            entry.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            entry.Height = 66;
            entry.Background = Brush(selected ? theme.AccentSurface : theme.Surface);
            entry.BorderThickness = new Thickness(selected ? 3 : 0,0,0,0);
            entry.BorderBrush = Brush(theme.Accent);
            entry.Content = Columns("45,*",Portrait(b.Role),Stack(4,
                Columns("*,Auto",Label(b.Role.Name,13,selected ? theme.Accent : theme.Text,true),Muted(b.Created.ToString("HH:mm:ss"))),
                Muted(Profile(b.Role) + "  ·  " + PartsName(b.Parts))));
            entries.Children.Add(entry);
        }
        if (rows.Length == 0) entries.Children.Add(Muted("暂无符合条件的备份"));
        var clean = ButtonOf("清理历史备份", () => Dialog("清理历史备份",
            Label("按角色和配置保留最近 10 份备份，删除其余备份。\n此操作包含未显示的备份，删除后无法撤销。"),
            "确认清理", () => Run(new(SyncAction.Clean)),true));
        clean.IsEnabled = state.Backups.GroupBy(b => b.Role).Any(g => g.Count() > 10);
        var left = Card(Stack(12,Columns("*,Auto",Label("备份记录",16,bold:true),Muted($"共 {rows.Length} 份  ·  最新优先")),
            Rule(),Scroll(entries,350),Rule(),Columns("*,Auto",Muted($"已用空间  {state.Backups.Sum(b => b.Bytes)/1024d:N0} KB"),clean)),16);
        var right = Card(active == null ? Muted("同步前自动创建的备份会显示在这里。") : BackupDetails(active));
        right.VerticalAlignment = VerticalAlignment.Stretch;
        panel.Children.Add(Columns("42*,16,58*",left,new Border(),right));
    }

    private Control BackupDetails(SyncBackup b)
    {
        var c = Current(b.Role);
        var remove = ButtonOf("删除这份备份", () => Dialog("删除这份备份",
            Label($"{b.Role.Name}  ·  {b.Role.Profile}  ·  {b.Created:yyyy-MM-dd HH:mm:ss}\n删除后无法撤销。"),
            "确认删除", () => Run(new(SyncAction.Delete,b.Id)),true),color:theme.Danger);
        Control Info(string key, string value) => Columns("100,*",Muted(key,13),Label(value));
        var restore = ButtonOf("恢复配置…", () =>
        {
            var parts = draft.FullRestore ? SyncParts.All : b.Parts;
            string wait = c?.Wait(parts) ?? "";
            var info = Label($"恢复范围为{PartsName(parts)}。恢复前自动备份当前配置。" +
                (parts == SyncParts.Layout ? "" : "账号设置会影响同一配置下的其他角色。") +
                (wait.Length == 0 ? "" : "任务将" + wait + "。"));
            info.TextWrapping = TextWrapping.Wrap;
            Dialog("确认恢复配置", Stack(12,Identity(b.Role),Label(Profile(b.Role)),Muted($"{b.Created:yyyy-MM-dd HH:mm:ss}"),info),
                "确认恢复", () => Run(new(SyncAction.Restore,b.Id,Full:parts == SyncParts.All),1));
        }, "sync-restore", true);
        restore.IsEnabled = c != null;
        var range = Stack(4);
        void Option(string name, string note, bool full)
        {
            var rb = new RadioButton { Content = name, IsChecked = full == (draft.FullRestore || b.Parts == SyncParts.All),
                MinHeight = 27, Foreground = Brush(theme.Text), FontSize = 13 };
            rb.IsCheckedChanged += (_,_) => { if (rb.IsChecked == true) draft.FullRestore = full; };
            range.Children.Add(rb);
            var sub = Muted(note);
            sub.Margin = new Thickness(31,0,0,4);
            range.Children.Add(sub);
        }
        if (b.Parts != SyncParts.All)
            Option("仅恢复本次同步的项目","恢复" + PartsName(b.Parts) + "，保留其他设置。",false);
        Option("恢复全部个人配置","用备份覆盖该账号和角色当前的个人设置。",true);
        return Stack(12, Columns("*,Auto",Label("备份详情",16,bold:true),remove),Rule(),
            Columns("*,Auto",Identity(b.Role),Status(c?.Client ?? SyncClient.Unknown)),
            Info("EVE 配置文件",Profile(b.Role)),Info("备份时间",b.Created.ToString("yyyy-MM-dd  HH:mm:ss")),
            Info("同步方案",b.Plan),Info("同步来源",b.Source),Rule(),Label("恢复范围",15,bold:true),range,Rule(),
            Columns("*,Auto",Muted(c == null ? "找不到原角色配置，暂时无法恢复" : "恢复前自动备份当前配置"),restore));
    }
}
