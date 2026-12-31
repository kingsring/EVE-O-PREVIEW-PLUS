using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace EveOPreview.UI.Smoke;

internal static partial class Program
{
    private sealed class SyncFixture : ISettingsSync
    {
        private readonly SyncState state;
        public SyncRequest? Last { get; private set; }
        public SyncFixture(bool multiple = false)
        {
            var clients = new[] { SyncClient.InGame, SyncClient.InGame, SyncClient.Closed, SyncClient.Selecting, SyncClient.Returning };
            var roles = clients.Select((_,i) => new SyncRole("test", "Demo", i == 0 ? "Source Pilot" : $"Squadron Pilot 0{i}",100+i,5100+i)).ToArray();
            var now = DateTime.Now;
            var plan = new SyncPlan(Guid.NewGuid(),"日常 · 总览与布局",roles[0],roles[1..],SyncParts.Layout | SyncParts.Overview);
            var backups = new[]{2,4,3,1}.Select((i,n) => new SyncBackup(Guid.NewGuid(),roles[i],roles[0].Name,
                n == 0 ? plan.Name : "临时同步",n == 0 ? now : now.AddDays(-1).AddSeconds(-n),
                n == 0 ? plan.Parts : SyncParts.Layout,90112,"")).ToArray();
            var items = plan.Targets.Select((r,i) => i == 1 ? new SyncTarget(r,SyncStep.Done,Finished:now,BackupId:backups[0].Id) :
                new SyncTarget(r,SyncStep.Waiting,"等待客户端退出")).ToArray();
            var job = new SyncJob(Guid.NewGuid(),plan,now,items,Captured:true);
            var history = new SyncJob(Guid.NewGuid(),plan with { Name = "临时同步",Parts=SyncParts.Layout },now.AddDays(-1),
                plan.Targets.Select(r => new SyncTarget(r,SyncStep.Done,Finished:now.AddDays(-1))).ToArray(),Captured:true);
            var candidates = roles.Select((r,i) => new SyncCandidate(r,clients[i],now,true)).ToArray();
            if (multiple)
                candidates = [.. candidates, .. candidates.Select(c => c with { Role = c.Role with { Profile="第二套" } })];
            state = new(candidates,[plan],[job,history],backups);
        }
        public Task<SyncState> ReadAsync() => Task.FromResult(state);
        public Task<SyncState> RunAsync(SyncRequest request) { Last = request; return ReadAsync(); }
    }

    private static int CheckSync(string output)
    {
        foreach (var theme in new[]{"Light","Dark"})
        {
            var backend = new SmokeBackend();
            backend.CompletePortrait();
            backend.ExecuteAsync(new("language",Value:"zh-Hans")).GetAwaiter().GetResult();
            backend.ExecuteAsync(new("theme",Value:theme)).GetAwaiter().GetResult();
            var fixture = new SyncFixture();
            using var view = new WorkspaceView(backend,[SyncPage.CreateModule(fixture)]);
            var window = new Window { Width = 1180, Height = 800, Content = view };
            window.Show(); view.Navigate("SettingsSync"); Flush();
            void Shot(string part)
            {
                Flush();
                Capture(window,Path.Combine(output,theme.ToLowerInvariant()+"-"+part+".png"));
            }
            Require(!FindControl<Button>(view,"sync-start").IsEnabled,"Must select targets");
            FindControl<CheckBox>(view,"sync-all").IsChecked = true; Flush();
            Shot("sync");
            Click(view,"sync-save"); Click(view,"sync-dismiss");
            Click(view,"sync-start"); Shot("confirm"); Click(view,"sync-dismiss");
            Require(fixture.Last == null,"Dismissed confirmation submitted a command");
            Click(view,"sync-start"); Click(view,"sync-confirm");
            Require(fixture.Last is {Action:SyncAction.Start,Plan.Targets.Length:4,Plan.Backup:true},"Wrong plan or target count");
            Shot("tasks");
            Click(view,"sync-pause");
            Require(fixture.Last?.Action == SyncAction.Pause,"Pause command");
            Click(view,"sync-view-backup"); Shot("backups");
            Click(view,"sync-restore"); Click(view,"sync-confirm");
            Require(fixture.Last is {Action:SyncAction.Restore,Full:false},"Default restoration must be scoped");
            Click(view,"sync-tab-2");
            view.GetVisualDescendants().OfType<RadioButton>().Last(x => x.Content as string == "恢复全部个人配置").IsChecked = true;
            Click(view,"sync-restore"); Click(view,"sync-confirm");
            Require(fixture.Last is {Action:SyncAction.Restore,Full:true},"Full restoration command");
            Click(view,"sync-tab-0"); Click(view,"sync-source"); Click(view,"sync-dismiss");
            window.Close();

            var multi = new SyncFixture(true);
            using var multiView = new WorkspaceView(backend,[SyncPage.CreateModule(multi)]);
            var multiWindow = new Window { Width = 1180, Height = 800, Content = multiView };
            multiWindow.Show(); multiView.Navigate("SettingsSync"); Flush();
            Require(!FindControl<CheckBox>(multiView,"sync-all").IsEnabled,"Missing source should block targets");
            Click(multiView,"sync-source");
            Require(!FindControl<Button>(multiView,"sync-confirm").IsEnabled,"Ambiguous source preselected");
            var list = multiView.GetVisualDescendants().OfType<ListBox>().Single(l => l.Items.Count == 10);
            list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item =>
                item.Tag is SyncRole { Character:100, Profile:"第二套" });
            Flush();
            Click(multiView,"sync-confirm");
            FindControl<CheckBox>(multiView,"sync-all").IsChecked = true; Flush();
            Click(multiView,"sync-start"); Click(multiView,"sync-confirm");
            Require(multi.Last?.Plan is { Source.Profile:"第二套", Targets.Length:4 } p &&
                p.Targets.All(t=>t.Profile == "第二套"),"Targets must default to the explicitly selected profile");
            multiWindow.Close();
        }
        Console.WriteLine("PASS sync workspace controls and render, both themes");
        return 0;
    }
}
