using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace EveOPreview.UI;

public sealed partial class SyncPage
{
    private SyncCandidate? Current(SyncRole? r) => state.Candidates.FirstOrDefault(c => c.Role == r);
    private void Choose(SyncPlan? plan)
    {
        draft.Plan = plan?.Id ?? Guid.Empty;
        draft.Name = plan?.Name ?? "";
        draft.Parts = plan?.Parts ?? SyncParts.Layout | SyncParts.Overview;
        draft.Source = plan?.Source;
        draft.Backup = plan?.Backup ?? true;
        draft.Wait = plan?.WaitForSource ?? false;
        draft.Selected.Clear();
        draft.Preferred.Clear();
        draft.Search = draft.Group = "";
        if (plan != null)
            foreach (var role in plan.Targets)
            {
                draft.Selected.Add(role);
                draft.Preferred[role.Character] = role;
            }
        Render();
    }

    private string Profile(SyncRole role) => state.Candidates.Any(x => x.Role.Install != role.Install)
        ? role.Profile + " · " + role.Install : role.Profile;
    private void BuildSync(StackPanel panel)
    {
        var names = state.Plans.Select(p => p.Name).Prepend("临时同步").ToArray();
        bool saved = draft.Plan != Guid.Empty;
        var selected = Array.FindIndex(state.Plans, x => x.Id == draft.Plan);
        var tools = Row(10, Label("同步方案",13,bold:true),
            Picker("同步方案", names, selected + 1, i => Choose(i == 0 ? null : state.Plans[i - 1]), 202),
            ButtonOf(saved ? "保存修改" : "保存为方案", () => SavePlan(false), "sync-save"));
        if (saved)
        {
            tools.Children.Add(ButtonOf("另存为", () => SavePlan(true)));
            tools.Children.Add(ButtonOf("删除", () => Dialog("删除同步方案", Label(draft.Name), "删除",
                () => Run(new(SyncAction.Remove,draft.Plan)), true), color:theme.Danger));
            tools.Children.Add(ButtonOf("＋ 临时同步", () => Choose(null)));
        }
        panel.Children.Add(Columns("*,Auto",tools,ButtonOf("↻  刷新", () => _ = Reload(null,0))));
        if (state.Candidates.Length == 0)
        {
            panel.Children.Add(Card(Stack(12,Label("未找到已识别的 EVE 角色配置",16,bold:true),
                Muted("请用 Preview 识别已进入游戏的角色。账号和角色 ID 确认后，对应的本地配置会显示在这里。"))));
            return;
        }
        var src = draft.Source;
        var live = Current(src);
        var pick = ButtonOf("", SourceDialog, "sync-source");
        pick.HorizontalAlignment = HorizontalAlignment.Stretch;
        pick.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        pick.Height = 57;
        pick.Background = Brush(theme.Inset);
        pick.Content = src == null ? Label("选择来源角色和配置文件  ▾") :
            Columns("*,Auto,22",Identity(src),Status(live?.Client ?? SyncClient.Unknown),Label("  ▾"));
        var profiles = state.Candidates.Where(c => c.Role.Character == src?.Character).Select(c => c.Role).ToArray();
        var profilePicker = Picker("来源配置",profiles.Select(Profile),Array.IndexOf(profiles,src), i => SetSource(profiles[i]));
        profilePicker.PlaceholderText = "请先选择来源角色";
        profilePicker.IsEnabled = profiles.Length > 0;
        var sourcePanel = Stack(12,Label("来源客户端",15,bold:true),pick,
            Columns("98,*",Muted("EVE 配置文件"), profilePicker),
            Columns("*,Auto",Muted("配置文件最近写入"),Muted(live?.Updated.ToString("MM-dd HH:mm:ss") ?? "未选择")));
        var parts = draft.Parts;
        Control Option(string caption, SyncParts value, string hint)
        {
            var c = Check(caption,parts.HasFlag(value), on =>
            {
                draft.Parts = on ? parts | value : parts & ~value;
                Render();
            });
            c.IsEnabled = parts != SyncParts.All;
            var help = Muted(hint);
            help.Margin = new Thickness(28,0,0,0);
            return Stack(2,c,help);
        }
        var content = Stack(10,Label("同步内容",15,bold:true),
            Option("总览设置",SyncParts.Overview,"标签、过滤预设、列宽和排序"),
            Option("窗口布局",SyncParts.Layout,"窗口位置、尺寸、堆叠和状态"),Rule(),
            Check("全部个人配置",parts == SyncParts.All,on =>
            {
                draft.Parts = on ? SyncParts.All : SyncParts.Overview | SyncParts.Layout;
                Render();
            }));
        var left = Stack(12, Card(sourcePanel,14), Card(content,14));
        var targets = Targets();
        panel.Children.Add(Columns("300,16,*",left,new Border(),targets));
        var count = draft.Selected.Count;
        int ready = draft.Selected.Count(r => Current(r)?.Wait(parts) == "");
        var go = ButtonOf($"⇄  {(saved ? "执行方案" : "开始同步")} ({count})", Begin, "sync-start",true);
        go.Width = 134;
        go.IsEnabled = count > 0 && live != null && parts != 0 && draft.Selected.All(r => Current(r) != null);
        var backup = Check("同步前自动备份",draft.Backup,v => draft.Backup = v);
        var reset = ButtonOf("清空", () => { draft.Selected.Clear(); Render(); });
        string summary = draft.Selected.Any(r => Current(r) == null) ? "目标失效，请清空并重选" :
            count == 0 ? "请选择目标角色" : $"{ready} 个可立即同步  ·  {count - ready} 个需要等待";
        panel.Children.Add(Card(Columns("Auto,*,Auto,12,Auto",backup,
            new Border { Child = Label(summary,13,theme.Muted), HorizontalAlignment = HorizontalAlignment.Center },reset,new Border(),go),11));
    }

    private void SetSource(SyncRole source)
    {
        if (draft.Source?.Profile != source.Profile || draft.Source.Install != source.Install)
        {
            draft.Selected.Clear();
            draft.Preferred.Clear();
        }
        draft.Source = source;
        draft.Selected.RemoveWhere(r => r.Character == source.Character);
        Render();
    }

    private void SourceDialog()
    {
        var search = new TextBox { Watermark = "搜索角色、配置文件或账号尾号", FontSize = 13 };
        var items = new ListBox { Height = 255 };
        var options = state.Candidates.OrderBy(c => c.Client != SyncClient.InGame).ThenBy(c => c.Role.Name).ToArray();
        void Filter()
        {
            var filtered = options.Where(c => Matches(c.Role,search.Text ?? "")).ToArray();
            items.ItemsSource = filtered.Select(c => new ListBoxItem
            {
                Content = Columns("185,145,Auto",Identity(c.Role),Label(Profile(c.Role)),Status(c.Client)), Tag = c.Role
            }).ToArray();
            items.SelectedIndex = filtered.Length == 1 ? 0 : Array.FindIndex(filtered,x => x.Role == draft.Source);
        }
        search.TextChanged += (_,_) => Filter();
        Filter();
        var confirm = Dialog("选择来源客户端",Stack(8,search,
            Muted("同一角色可能有多套配置，请核对登录器中选择的配置文件。"),items),"选择",() =>
        {
            if (items.SelectedItem is ListBoxItem { Tag: SyncRole selected }) SetSource(selected);
        });
        confirm.IsEnabled = items.SelectedIndex >= 0;
        items.SelectionChanged += (_,_) => confirm.IsEnabled = items.SelectedIndex >= 0;
        search.Focus();
    }

    private Control Targets()
    {
        var all = state.Candidates.Select(x => x.Role).Where(r => r.Character != draft.Source?.Character).ToArray();
        var groups = backend.Read().CycleGroups;
        var group = groups.FirstOrDefault(g => g.Name == draft.Group);
        bool Chosen(SyncRole r) => draft.Source != null && (draft.Preferred.GetValueOrDefault(r.Character) == r ||
            r.Install == draft.Source.Install && r.Profile == draft.Source.Profile);
        var visible = all.GroupBy(r => r.Character).Select(g =>
            g.FirstOrDefault(r => r == draft.Preferred.GetValueOrDefault(g.Key)) ??
            g.FirstOrDefault(Chosen) ?? g.First())
            .Where(r => Matches(r,draft.Search) && (group == null || group.Clients.Any(t => t == r.Name || t == "EVE - " + r.Name)))
            .OrderBy(r => r.Name).ToArray();
        var top = Columns("*,Auto,8,Auto",Row(9,Label("目标角色",15,bold:true),Muted($"已选 {draft.Selected.Count} / {all.DistinctBy(r => r.Character).Count()}")),
            Search("搜索角色或账号尾号",draft.Search,v=>draft.Search=v,177),new Border(),
            Picker("轮换组",groups.Select(g => g.Name).Prepend("全部轮换组"),Array.IndexOf(groups.ToArray(),group)+1,
                i=>{ draft.Group = i == 0 ? "" : groups[i-1].Name; Render(); },118));
        var available = visible.Where(Chosen).ToArray();
        var selectAll = Check("",available.Length > 0 && available.All(draft.Selected.Contains), on =>
        {
            foreach (var target in available)
                if (on) draft.Selected.Add(target); else draft.Selected.Remove(target);
            Render();
        }, "sync-all");
        selectAll.IsEnabled = available.Length > 0;
        Avalonia.Automation.AutomationProperties.SetName(selectAll,"选择当前筛选的目标角色");
        const string widths = "32,*,132,96,102";
        var header = Inset(Columns(widths,selectAll,Muted("角色 / 账号"),Muted("EVE 配置文件"),Muted("客户端状态"),Muted("执行时机")),6,6);
        var rows = new StackPanel();
        foreach (var r in visible)
        {
            var check = Check("",draft.Selected.Contains(r),on =>
            {
                if (on) draft.Selected.Add(r); else draft.Selected.Remove(r);
                Render();
            });
            Avalonia.Automation.AutomationProperties.SetName(check,"选择 " + r.Name);
            var choices = all.Where(v => v.Character == r.Character).ToArray();
            bool chosen = Chosen(r);
            check.IsEnabled = chosen;
            var picker = Picker(r.Name+" 的配置文件",choices.Select(Profile),chosen ? Array.IndexOf(choices,r) : -1,i =>
            {
                draft.Preferred[r.Character] = choices[i];
                if (draft.Selected.RemoveWhere(x => x.Character == r.Character) > 0) draft.Selected.Add(choices[i]);
                Render();
            });
            picker.PlaceholderText = "请选择配置";
            picker.IsEnabled = draft.Source != null;
            picker.Margin = new Thickness(0,0,12,0);
            var c = Current(r)!;
            string wait = !chosen ? "未选择配置" : draft.Parts == 0 ? "未选内容" : c.Wait(draft.Parts);
            var when = wait switch { "" => "立即同步", "等待客户端退出" => "退出后同步", "等待角色注销" => "注销后同步", _ => wait };
            var line = Columns(widths,check,Identity(r),picker,Status(c.Client),
                Label((wait == "" ? "✓ " : "◷ ") + when,12.5,wait == "" ? theme.Positive : Amber));
            line.Margin = new Thickness(6,0);
            line.Height = 73;
            rows.Children.Add(line);
            rows.Children.Add(Rule());
        }
        if (visible.Length == 0) rows.Children.Add(Muted("没有符合条件的目标角色。"));
        return Card(Stack(11,top,header,Scroll(rows,298)),14);
    }

    private SyncPlan? Selection()
    {
        if (draft.Source == null || draft.Selected.Count == 0 || draft.Parts == 0)
        {
            error = "请选择来源、同步内容和目标角色。";
            Render();
            return null;
        }
        return new(draft.Plan,draft.Name == "" ? "临时同步" : draft.Name,draft.Source,
            draft.Selected.ToArray(),draft.Parts,draft.Backup,draft.Wait);
    }

    private void SavePlan(bool copy)
    {
        if (Selection() is not { } p) return;
        var name = new TextBox { Text = copy ? draft.Name+" 副本" : draft.Name, MaxLength = 64, Watermark = "输入方案名称" };
        bool delay = draft.Wait;
        var wait = Check("等待来源客户端退出后读取",delay,v => delay = v);
        Dialog("保存同步方案",Stack(10,Label("方案名称"),name,
            Inset(Stack(10,Identity(p.Source),Label(Profile(p.Source)+" · "+PartsName(p.Parts)),
                Muted($"目标角色  {p.Targets.Length} 个")),16,12),wait,Muted("仅保存选择，不执行同步。执行时读取来源配置。")),
            "保存方案",() => Run(new(SyncAction.Save,Plan:p with { Name = name.Text?.Trim() ?? "",
                WaitForSource = delay, Id = copy ? Guid.Empty : p.Id })));
        name.Focus();
    }

    private void Begin()
    {
        if (Selection() is not { } p) return;
        bool wait = p.WaitForSource;
        var message = Label(p.Parts == SyncParts.Layout ? "仅更新角色窗口设置，在线目标需先注销角色。" :
            "包含账号设置，同一配置下该账号的其他角色也可能受影响。在线目标需完全退出客户端。",13,Amber);
        message.TextWrapping = TextWrapping.Wrap;
        var details = new StackPanel { Spacing = 6 };
        foreach (var r in p.Targets)
            details.Children.Add(Columns("*,132,120",Label(r.Name),Muted(Profile(r)),Muted(Current(r)?.Wait(p.Parts) is { Length: > 0 } w ? w : "立即同步")));
        Dialog("确认同步配置",Stack(12,Label($"来源   {p.Source.Name}   ·   {Profile(p.Source)}",14,bold:true),
            Label(PartsName(p.Parts)+"   ·   "+(p.Backup?"自动备份":"不保留备份"),13,p.Backup?theme.Muted:theme.Danger),
            new ScrollViewer { Content = details, MaxHeight = 158 },message,
            Check("等待来源客户端退出后读取",wait,v => wait = v),
            Muted("未勾选时使用当前磁盘快照，可能不含游戏里刚修改的设置。")),
            "确认同步",() => Run(new(SyncAction.Start,Plan:p with { WaitForSource = wait }),1));
    }
}
