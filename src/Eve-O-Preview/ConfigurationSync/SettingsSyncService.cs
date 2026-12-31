using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EveOPreview.UI;

namespace EveOPreview.ConfigurationSync;

internal sealed class SettingsSyncService : ISettingsSync, IDisposable
{
    private sealed record Catalog(List<SyncPlan> Plans, List<SyncJob> Jobs, List<SyncBackup> Backups);
    private readonly string installations, store;
    // A profile-scoped test build must never discover another profile or replay
    // pending jobs from the regular application. No runtime toggle widens this.
    internal static string TestProfile => typeof(SettingsSyncService).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().SingleOrDefault(a => a.Key == "SyncTestProfile")?.Value;
    private readonly string onlyProfile;
    private readonly Func<SyncObservation> observe;
    private readonly Func<long> clock;
    private readonly object gate = new();
    private readonly SyncStability stability = new();
    private readonly Dictionary<SyncRole, SyncFiles> files = [];
    private readonly Timer timer;
    private Catalog data = new([], [], []);
    private volatile bool disposed;
    private volatile bool pending;
    private string warning = "";
    private string CatalogPath => Path.Combine(store, "catalog.json");

    internal SettingsSyncService(string installations, string store, Func<SyncObservation> observe,
        Func<long> clock = null, bool background = true, string onlyProfile = null)
    {
        this.installations = Path.GetFullPath(installations);
        this.store = Path.GetFullPath(store);
        this.onlyProfile = onlyProfile;
        this.observe = observe;
        this.clock = clock ?? (() => Environment.TickCount64);
        if (File.Exists(CatalogPath))
        {
            try
            {
                Load();
                foreach (var job in data.Jobs.ToArray())
                {
                    bool interrupted = false;
                    for (int i = 0; i < job.Targets.Length; i++)
                        if (job.Targets[i].Step == SyncStep.Writing)
                        {
                            interrupted = true;
                            job.Targets[i] = job.Targets[i] with { Step = SyncStep.Failed, Note = "任务意外中断，请核对备份后重试" };
                        }
                    if (interrupted || job.Created.Date < DateTime.Today && job.Targets.Any(t => t.Step == SyncStep.Waiting))
                        Update(job with { Paused = true });
                }
                Save();
            }
            catch { warning = "无法读取同步记录，请检查数据目录。已停止自动同步。"; }
        }
        if (background) timer = new Timer(_ => Pump(), null, 1000, 1000);
    }

    internal void Pump()
    {
        if (!pending || disposed || !Monitor.TryEnter(gate)) return;
        try { if (!disposed && warning == "") Process(Discover()); }
        catch { warning = "后台同步暂停，请检查配置文件和数据目录后重新打开 Preview。"; }
        finally { Monitor.Exit(gate); }
    }

    public void Dispose()
    {
        disposed = true;
        timer?.Dispose();
        lock (gate) { }
    }

    private void Load()
    {
        data = JsonSerializer.Deserialize<Catalog>(SyncFiles.Read(CatalogPath)) ?? throw new InvalidDataException();
    }

    private void Save()
    {
        // A job owns a frozen source only while it may still write or retry.
        // Persist the terminal state before deleting it. Backups have separate IDs.
        var released = data.Jobs.Where(j => j.Captured &&
            j.Targets.All(t => t.Step is SyncStep.Done or SyncStep.Cancelled) && j.Digest.Length != 0).ToArray();
        foreach (var job in released) Update(job with { Digest = "" });
        Directory.CreateDirectory(store);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(data);
        if (json.Length > BlueSettings.Limit) throw new IOException("同步记录过大。");
        SyncFiles.Atomic(CatalogPath, json);
        pending = data.Jobs.Any(j => !j.Paused && j.Targets.Any(t => t.Step == SyncStep.Waiting));
        foreach (var job in released) Drop(job.Id);
    }

    private void Update(SyncJob job) => data.Jobs[data.Jobs.FindIndex(j => j.Id == job.Id)] = job;
    private string Payload(Guid id, bool account) => Path.Combine(store, id.ToString("N") + (account ? ".user" : ".char"));
    private SyncPair ReadPair(Guid id, string digest)
    {
        var pair = new SyncPair(SyncFiles.Read(Payload(id, true)), SyncFiles.Read(Payload(id, false)));
        if (pair.Digest != digest) throw new InvalidDataException("快照校验失败。");
        return pair;
    }

    private void WritePair(Guid id, SyncPair pair)
    {
        Directory.CreateDirectory(store);
        try
        {
            SyncFiles.Atomic(Payload(id, true), pair.User);
            SyncFiles.Atomic(Payload(id, false), pair.Character);
            ReadPair(id, pair.Digest);
        }
        catch
        {
            Drop(id);
            throw;
        }
    }
    private void Drop(Guid id)
    {
        File.Delete(Payload(id, true));
        File.Delete(Payload(id, false));
    }

    private SyncCandidate[] Discover()
    {
        files.Clear();
        var obs = observe();
        long now = clock();
        stability.Observe(obs, now);
        List<SyncCandidate> result = [];
        if (!Directory.Exists(installations)) return [];
        foreach (var install in Directory.EnumerateDirectories(installations).Where(SyncFiles.Ordinary).Order())
        foreach (var folder in Directory.EnumerateDirectories(install, "settings_*")
            .Where(path => onlyProfile == null || Path.GetFileName(path) == "settings_" + onlyProfile)
            .Where(SyncFiles.Ordinary).Order())
        foreach (var who in obs.Known)
        {
            if (who.Account <= 0 || who.Character <= 0 || string.IsNullOrWhiteSpace(who.Name)) continue;
            var role = new SyncRole(Path.GetFileName(install), Path.GetFileName(folder)[9..], who.Name, who.Character, who.Account);
            var pair = new SyncFiles(folder, who.Account, who.Character);
            if (!File.Exists(pair.User) || !File.Exists(pair.Character) || !files.TryAdd(role, pair)) continue;
            try { result.Add(stability.Check(role, obs, pair.User, pair.Character, now)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            { result.Add(new(role, SyncClient.Unknown, DateTime.MinValue, false)); }
        }
        return result.OrderBy(c => c.Role.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Role.Profile).ToArray();
    }

    private SyncCandidate Check(SyncRole role, bool verify)
    {
        var obs = observe();
        long now = clock();
        stability.Observe(obs, now);
        var f = files[role];
        if (!obs.Known.Any(x => x.Account == role.Account && x.Character == role.Character && x.Name == role.Name)
            || !SyncFiles.Ordinary(Path.GetDirectoryName(f.User)) ||
            !SyncFiles.Ordinary(Path.GetDirectoryName(Path.GetDirectoryName(f.User))))
            throw new InvalidDataException("角色或配置路径已变化。");
        return stability.Check(role, obs, f.User, f.Character, now, verify);
    }

    public Task<SyncState> ReadAsync() => Execute(null);
    public Task<SyncState> RunAsync(SyncRequest request) => Execute(request);

    private Task<SyncState> Execute(SyncRequest request) => Task.Run(() =>
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (warning.Length > 0) return new SyncState([], [], [], [], warning);
            var roles = Discover();
            if (request != null)
            {
                try
                {
                    Apply(request);
                    Save();
                    if (request.Action is SyncAction.Start or SyncAction.Restore or SyncAction.Retry or SyncAction.Resume)
                        Process(roles);
                }
                catch
                {
                    if (File.Exists(CatalogPath)) Load();
                    else data = new([], [], []);
                    throw;
                }
            }
            return new SyncState(roles, data.Plans.ToArray(),
                data.Jobs.Select(j => j with { Targets = [.. j.Targets] }).ToArray(), data.Backups.ToArray(), Scope: onlyProfile ?? "");
        }
    });

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    private static bool SameUser(SyncRole x, SyncRole y) =>
        x.Account == y.Account && x.Install == y.Install && x.Profile == y.Profile;

    private void Validate(SyncPlan plan)
    {
        Require(plan != null && plan.Targets.Length > 0 && plan.Parts is SyncParts.Layout or SyncParts.Overview or
            (SyncParts.Layout | SyncParts.Overview) or SyncParts.All, "请选择同步内容和目标。");
        Require(files.ContainsKey(plan.Source) && plan.Targets.All(files.ContainsKey), "角色或配置已变化，请重新选择。");
        Require(plan.Targets.DistinctBy(t => t.Character).Count() == plan.Targets.Length &&
            !plan.Targets.Any(t => t.Character == plan.Source.Character), "请移除重复目标或来源本身。");
    }

    private void Apply(SyncRequest r)
    {
        var plan = r.Plan;
        switch (r.Action)
        {
            case SyncAction.Save:
                Validate(plan);
                Require(!string.IsNullOrWhiteSpace(plan.Name) && plan.Name.Length <= 64 &&
                    !data.Plans.Any(p => p.Id != plan.Id && string.Equals(p.Name, plan.Name, StringComparison.OrdinalIgnoreCase)),
                    "请输入不重复的方案名称（最多 64 字）。");
                data.Plans.RemoveAll(p => p.Id == plan.Id);
                data.Plans.Insert(0, plan.Id == Guid.Empty ? plan with { Id = Guid.NewGuid() } : plan);
                return;
            case SyncAction.Remove:
                data.Plans.RemoveAll(p => p.Id == r.Id);
                return;
            case SyncAction.Start:
                Validate(plan);
                Start(plan, null);
                return;
            case SyncAction.Restore:
                var b = data.Backups.Single(x => x.Id == r.Id);
                Require(files.ContainsKey(b.Role), "原目标文件已不可用。");
                Start(new(Guid.Empty, "恢复配置", b.Role, [b.Role], r.Full ? SyncParts.All : b.Parts), b);
                return;
            case SyncAction.OpenFolder:
                Directory.CreateDirectory(store);
                ProcessFolder(store);
                return;
            case SyncAction.Delete:
            case SyncAction.Clean:
                var remove = r.Action == SyncAction.Delete ? data.Backups.Where(x => x.Id == r.Id) :
                    data.Backups.GroupBy(x => x.Role).SelectMany(g => g.Skip(10));
                foreach (var backup in remove.ToArray())
                {
                    data.Backups.Remove(backup);
                    Save();
                    Drop(backup.Id);
                }
                return;
        }
        var job = data.Jobs.Single(j => j.Id == r.Id);
        if (r.Action is SyncAction.Pause or SyncAction.Resume)
            Update(job with { Paused = r.Action == SyncAction.Pause });
        else
        {
            for (int i = 0; i < job.Targets.Length; i++)
            {
                if (r.Target >= 0 && r.Target != i) continue;
                var t = job.Targets[i];
                if (r.Action == SyncAction.Cancel && t.Step is SyncStep.Waiting or SyncStep.Failed)
                    job.Targets[i] = t with { Step = SyncStep.Cancelled, Note = "" };
                if (r.Action == SyncAction.Retry && t.Step == SyncStep.Failed)
                {
                    CheckConflict(job.Plan, t.Role, job.Id);
                    job.Targets[i] = new(t.Role);
                }
            }
            if (r.Action == SyncAction.Retry) Update(job with { Paused = false });
        }
    }

    private static void ProcessFolder(string folder) =>
        System.Diagnostics.Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });

    private void CheckConflict(SyncPlan plan, SyncRole role, Guid except)
    {
        Require(!data.Jobs.Any(j => j.Id != except && j.Targets.Any(t => t.Step == SyncStep.Waiting &&
            (t.Role == role || SameUser(t.Role, role) && j.Plan.Parts != SyncParts.Layout && plan.Parts != SyncParts.Layout))),
            "该目标已有待执行任务，请先取消之前的任务。");
    }

    private void Start(SyncPlan plan, SyncBackup backup)
    {
        foreach (var r in plan.Targets) CheckConflict(plan, r, Guid.Empty);
        var job = new SyncJob(Guid.NewGuid(), plan, DateTime.Now, plan.Targets.Select(t => new SyncTarget(t)).ToArray(),
            RestoreId: backup?.Id);
        if (backup != null)
        {
            var original = ReadPair(backup.Id, backup.Digest);
            original.Verify(plan.Parts);
            WritePair(job.Id, original);
            job = job with { Captured = true, Digest = original.Digest };
        }
        else if (!plan.WaitForSource) job = Capture(job);
        data.Jobs.Insert(0, job);
    }

    private SyncJob Capture(SyncJob job)
    {
        var f = files[job.Plan.Source];
        var pair = f.Load();
        pair.Verify(job.Plan.Parts);
        if (pair.Digest != f.Load().Digest) throw new InvalidDataException("来源正在保存，请稍后重试。");
        WritePair(job.Id, pair);
        return job with { Captured = true, Digest = pair.Digest };
    }

    private void Process(SyncCandidate[] roles)
    {
        var current = roles.ToDictionary(c => c.Role);
        foreach (var job in data.Jobs.Where(j => !j.Paused && j.Targets.Any(t => t.Step == SyncStep.Waiting)).ToArray())
        {
            if (disposed) return;
            if (!job.Captured)
            {
                try
                {
                    Require(current.TryGetValue(job.Plan.Source, out var s), "来源已失效，请重新选择。");
                    if (s.Client != SyncClient.Closed || !s.Stable) continue;
                    var check = Check(s.Role, true);
                    if (check.Client != SyncClient.Closed || !check.Stable) continue;
                    Update(Capture(job));
                }
                catch (Exception ex)
                {
                    for (int i = 0; i < job.Targets.Length; i++)
                        if (job.Targets[i].Step == SyncStep.Waiting)
                            job.Targets[i] = job.Targets[i] with { Step = SyncStep.Failed, Note = Error(ex) };
                }
                Save();
                continue;
            }
            for (int i = 0; i < job.Targets.Length && !disposed; i++)
            {
                var target = job.Targets[i];
                if (target.Step != SyncStep.Waiting) continue;
                try
                {
                    Require(current.TryGetValue(target.Role, out var c), "身份或配置已变化，请检查目标。");
                    string wait = c.Wait(job.Plan.Parts);
                    if (wait.Length != 0)
                    {
                        job.Targets[i] = target with { Note = wait };
                        continue;
                    }
                    if (Check(target.Role, true).Wait(job.Plan.Parts).Length != 0) continue;
                    Transfer(job, i);
                }
                catch (Exception ex)
                {
                    job.Targets[i] = job.Targets[i] with { Step = SyncStep.Failed, Note = Error(ex) };
                }
                Save();
            }
        }
    }

    private static string Error(Exception ex) => ex is InvalidDataException ? ex.Message :
        ex is UnauthorizedAccessException ? "没有文件访问权限" : "文件不可用或校验失败，请检查备份后重试";

    private void Transfer(SyncJob job, int index)
    {
        var t = job.Targets[index];
        var plan = job.Plan;
        var dest = files[t.Role];
        var source = ReadPair(job.Id, job.Digest);
        var previous = dest.Load();
        bool skipUser = job.RestoreId == null && (SameUser(plan.Source, t.Role) ||
            job.Targets.Any(x => x.Step == SyncStep.Done && SameUser(x.Role, t.Role)));
        var result = source.MergeInto(previous, plan.Parts, skipUser);
        if (plan.Backup || job.RestoreId.HasValue)
        {
            var id = Guid.NewGuid();
            WritePair(id, previous);
            data.Backups.Insert(0, new(id, t.Role, plan.Source.Name, plan.Name, DateTime.Now, plan.Parts,
                previous.User.Length + previous.Character.Length, previous.Digest));
            t = t with { BackupId = id };
        }
        // Record intent before touching the first live file. Never automatically
        // replay an interrupted multi-file operation at the next startup.
        job.Targets[index] = t with { Step = SyncStep.Writing };
        Save();
        var ready = Check(t.Role, true);
        Require(ready.Wait(plan.Parts) == "", "客户端状态改变，请检查后重试。");
        dest.Commit(previous, result, () => !disposed && Check(t.Role, false).Client == ready.Client);
        job.Targets[index] = t with { Step = SyncStep.Done, Note = "", Finished = DateTime.Now };
    }
}
