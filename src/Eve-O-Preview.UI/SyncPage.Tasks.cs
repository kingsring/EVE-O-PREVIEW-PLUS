using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace EveOPreview.UI;

public sealed partial class SyncPage
{

    private static int JobStatus(SyncJob job)
    {
        if (job.Targets.Any(t => t.Step == SyncStep.Waiting)) return job.Paused ? 2 : 1;
        if (job.Targets.Any(t => t.Step == SyncStep.Failed)) return 3;
        return job.Targets.Any(t => t.Step == SyncStep.Cancelled) ? 5 : 4;
    }

    private void BuildTasks(StackPanel panel)
    {
        var filters = new[] { "全部任务状态", "等待中", "已暂停", "有失败", "已完成", "已取消" };
        panel.Children.Add(Columns("*,Auto",Row(10,
            Search("搜索方案、角色或账号", draft.TaskSearch, x => draft.TaskSearch = x, 252),
            Picker("任务状态", filters, draft.Status, i => { draft.Status = i; Render(); }, 148)),
            ButtonOf("＋  新建同步", () => { Choose(null); draft.Tab = 0; Render(); }, "sync-new", true)));

        var cards = Stack(12);
        cards.VerticalAlignment = VerticalAlignment.Top;
        foreach (var job in state.Jobs)
        {
            int status = JobStatus(job);
            if (draft.Status > 0 && draft.Status != status) continue;
            if (!job.Plan.Name.Contains(draft.TaskSearch,StringComparison.OrdinalIgnoreCase)
                && !Matches(job.Plan.Source,draft.TaskSearch) && !job.Targets.Any(t => Matches(t.Role,draft.TaskSearch))) continue;
            int done = job.Targets.Count(t => t.Step == SyncStep.Done);
            int failed = job.Targets.Count(t => t.Step == SyncStep.Failed);
            bool open = draft.Expanded.GetValueOrDefault(job.Id, cards.Children.Count == 0);
            var actions = Row(8);
            if (status is 1 or 2)
            {
                actions.Children.Add(ButtonOf(job.Paused ? "继续任务" : "暂停任务",
                    () => Run(new(job.Paused ? SyncAction.Resume : SyncAction.Pause, job.Id)), "sync-pause"));
                actions.Children.Add(ButtonOf("取消剩余同步", () => Dialog("取消剩余同步",
                    Label("已完成的目标保持不变。"),"确认取消", () => Run(new(SyncAction.Cancel,job.Id)),true),color:theme.Danger));
            }
            actions.Children.Add(ButtonOf(open ? "收起" : "展开", () => { draft.Expanded[job.Id] = !open; Render(); }));
            var plan = job.Plan;
            string caption = job.RestoreId != null ? "从备份恢复" : "来源  " + plan.Source.Name;
            var summary = Stack(5, Columns("*,Auto", Label(plan.Name,16,bold:true),
                Label(filters[status] + $"  {done}/{job.Targets.Length}     ",13,status == 4 ? theme.Positive : status == 3 ? theme.Danger : Amber,true)),
                Muted($"{caption}  ·  {Profile(plan.Source)}  ·  {PartsName(plan.Parts)}  ·  {job.Created:MM-dd HH:mm:ss}"));
            var box = Stack(12,Columns("46,*,Auto",Portrait(plan.Source,40),summary,actions));
            if (open)
            {
                var progress = new ProgressBar { Minimum = 0, Maximum = job.Targets.Length, Value = done, Height = 7,
                    Foreground = Brush("#107C83"), Background = Brush(theme.Border), VerticalAlignment = VerticalAlignment.Center };
                string note = !job.Captured ? "等待来源退出并保存" : failed != 0 ? $"{failed} 项失败" :
                    $"等待 {job.Targets.Count(t => t.Step == SyncStep.Waiting)} 项";
                box.Children.Add(Columns("96,*,Auto",Label($"已完成 {done} / {job.Targets.Length}",bold:true),progress,Muted("    " + note)));
                const string columns = "1.6*,1.05*,1*,1.55*,96";
                box.Children.Add(Inset(Columns(columns,Muted("目标角色 / 账号"),Muted("EVE 配置文件"),
                    Muted("客户端状态"),Muted("同步状态"),Muted("操作")), 5, 7));
                for (int i = 0; i < job.Targets.Length; i++)
                {
                    if (i > 0) box.Children.Add(Rule());
                    box.Children.Add(TargetRow(job, i, columns));
                }
            }
            cards.Children.Add(Card(box,16));
        }
        if (cards.Children.Count == 0) cards.Children.Add(Card(Muted(state.Jobs.Length == 0 ?
            "还没有同步任务。点击「新建同步」选择来源和目标角色。" : "没有符合筛选条件的任务。",14)));
        panel.Children.Add(Scroll(cards,498));
    }

    private Control TargetRow(SyncJob job, int index, string columns)
    {
        var t = job.Targets[index];
        bool done = t.Step == SyncStep.Done;
        string note = t.Step switch
        {
            SyncStep.Waiting when job.Paused => "已暂停",
            SyncStep.Waiting when !job.Captured => "等待来源退出并保存",
            SyncStep.Waiting => t.Note.Length == 0 ? "等待检查" : t.Note,
            SyncStep.Cancelled => "已取消", SyncStep.Writing => "写入中",
            SyncStep.Done => $"✓  已完成   {t.Finished:HH:mm:ss}", _ => t.Note
        };
        var message = Label(note,12.5,done ? theme.Positive : t.Step == SyncStep.Failed ? theme.Danger : Amber);
        ToolTip.SetTip(message,note);
        Control action = Muted("—");
        if (t.Step == SyncStep.Waiting)
            action = ButtonOf("取消同步", () => Run(new(SyncAction.Cancel,job.Id,Target:index)));
        else if (t.Step == SyncStep.Failed)
            action = Row(3,ButtonOf("重试", () => Run(new(SyncAction.Retry,job.Id,Target:index))),
                ButtonOf("×", () => Run(new(SyncAction.Cancel,job.Id,Target:index))));
        else if (t.BackupId is Guid id && state.Backups.Any(b => b.Id == id))
            action = ButtonOf("查看备份", () =>
            {
                draft.SelectedBackup = id;
                draft.BackupSearch = draft.Profile = "";
                draft.Period = 0;
                draft.FullRestore = false;
                draft.Tab = 2;
                offsets.Remove(2);
                Render();
            }, "sync-view-backup",color:theme.Accent);
        return Columns(columns,Identity(t.Role),Label(Profile(t.Role)),Status(Current(t.Role)?.Client ?? SyncClient.Unknown),message,action);
    }
}
