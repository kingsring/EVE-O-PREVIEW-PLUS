namespace EveOPreview.UI;

[Flags]
public enum SyncParts { Overview = 1, Layout = 2, All = 4 }

public sealed record SyncRole(string Install, string Profile, string Name, long Character, long Account)
{
    public string AccountLabel => "账号 ···" + (Account % 10000).ToString("D4");
    public override string ToString() => Name;
}

public enum SyncClient { Unknown, Closed, InGame, Selecting, Returning, Saving }
public sealed record SyncCandidate(SyncRole Role, SyncClient Client, DateTime Updated, bool Stable)
{
    public static string ClientName(SyncClient state) => state switch
    {
        SyncClient.Closed => "已关闭", SyncClient.InGame => "游戏中", SyncClient.Selecting => "角色选择",
        SyncClient.Returning => "已返回选角", SyncClient.Saving => "等待保存", _ => "状态未知"
    };

    public string Wait(SyncParts parts)
    {
        if (Client == SyncClient.Unknown) return "等待确认身份";
        if (Client != SyncClient.Closed && parts != SyncParts.Layout) return "等待客户端退出";
        if (Client == SyncClient.InGame) return "等待角色注销";
        if (!Stable || Client == SyncClient.Saving) return "等待配置保存";
        return "";
    }
}

public sealed record SyncPlan(Guid Id, string Name, SyncRole Source, SyncRole[] Targets, SyncParts Parts,
    bool Backup = true, bool WaitForSource = false);
public enum SyncStep { Waiting, Writing, Done, Failed, Cancelled }
public sealed record SyncTarget(SyncRole Role, SyncStep Step = SyncStep.Waiting, string Note = "", DateTime? Finished = null, Guid? BackupId = null);
public sealed record SyncJob(Guid Id, SyncPlan Plan, DateTime Created, SyncTarget[] Targets,
    bool Paused = false, bool Captured = false, Guid? RestoreId = null, string Digest = "");
public sealed record SyncBackup(Guid Id, SyncRole Role, string Source, string Plan, DateTime Created, SyncParts Parts, long Bytes, string Digest);
public sealed record SyncState(SyncCandidate[] Candidates, SyncPlan[] Plans, SyncJob[] Jobs, SyncBackup[] Backups,
    string Warning = "", string Scope = "");
public enum SyncAction { Save, Remove, Start, Pause, Resume, Cancel, Retry, Restore, Delete, Clean, OpenFolder }
public sealed record SyncRequest(SyncAction Action, Guid Id = default, SyncPlan? Plan = null, int Target = -1, bool Full = false);

public interface ISettingsSync
{
    Task<SyncState> ReadAsync();
    Task<SyncState> RunAsync(SyncRequest request);
}
