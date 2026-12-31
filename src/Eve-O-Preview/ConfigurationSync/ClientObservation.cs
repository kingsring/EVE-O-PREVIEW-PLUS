using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using EveOPreview.Services;
using EveOPreview.Services.Implementation;
using EveOPreview.UI;

namespace EveOPreview.ConfigurationSync;

internal sealed record SyncIdentity(string Name, long Character, long Account);
internal sealed record SyncSession(int Id, long Started, long Account, string Title);
internal sealed record SyncObservation(SyncIdentity[] Known, SyncSession[] Sessions);

internal static class ClientObservation
{
    // Reconcile discovery with a fresh OS enumeration. The thumbnail list omits
    // clients without a window and may be one refresh behind during logout.
    public static SyncObservation Read(CharacterIdentityCache cache, IProcessMonitor monitor)
    {
        var known = cache.KnownCharacters.Values.Where(x => x.CharacterId > 0 && x.EveUserId > 0)
            .GroupBy(x => x.CharacterId).Where(group => group.Count() == 1).Select(group => group.Single())
            .Select(x => new SyncIdentity(x.Name, x.CharacterId.Value, x.EveUserId.Value)).ToArray();
        var clients = monitor.GetAllProcesses();
        var sessions = new List<SyncSession>();
        foreach (var p in Process.GetProcessesByName("exefile"))
        using (p)
        {
            try
            {
                var title = p.MainWindowTitle;
                var match = clients.FirstOrDefault(x => x.ProcessId == p.Id && x.MainWindowHandle == p.MainWindowHandle
                    && x.IsEveClient && x.Title == title);
                sessions.Add(new(p.Id, p.StartTime.Ticks, match == null ? 0 : cache.GetProcessUserId(match) ?? 0, title));
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                sessions.Add(new(p.Id, 0, 0, ""));
            }
        }
        return new(known, sessions.ToArray());
    }
}

internal sealed class SyncStability
{
    private sealed record Visit(string LastTitle, long Since, bool Entered);
    private readonly Dictionary<(int, long), Visit> visits = [];
    private readonly Dictionary<string, (long Write, long Length, long Changed, string Hash)> files = [];
    private long lastUnknown = -10000;

    internal void Observe(SyncObservation obs, long now)
    {
        foreach (var key in visits.Keys.Where(k => !obs.Sessions.Any(s => (s.Id, s.Started) == k)).ToArray())
        {
            visits.Remove(key);
            lastUnknown = now;
        }
        foreach (var s in obs.Sessions)
        {
            if (s.Account <= 0 || s.Title != "EVE" && !s.Title.StartsWith("EVE - ", StringComparison.Ordinal))
                lastUnknown = now;
            var key = (s.Id, s.Started);
            if (!visits.TryGetValue(key, out var prior) || prior.LastTitle != s.Title)
                visits[key] = new(s.Title, now, prior?.Entered == true || s.Title.StartsWith("EVE - ", StringComparison.Ordinal));
        }
    }

    private bool Stable(string path, long now, bool verify)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length is < 6 or > BlueSettings.Limit) return false;
        var seen = files.TryGetValue(path, out var prev);
        bool same = seen && prev.Length == info.Length && prev.Write == info.LastWriteTimeUtc.Ticks;
        if (same && now - prev.Changed < 3000) return false;
        if (same && !verify && prev.Hash != null) return true;
        string hash = Convert.ToHexString(SHA256.HashData(SyncFiles.Read(path)));
        if (!same || hash != prev.Hash)
        {
            files[path] = (info.LastWriteTimeUtc.Ticks, info.Length, now, hash);
            return false;
        }
        return true;
    }

    public SyncCandidate Check(SyncRole role, SyncObservation obs, string user, string character, long now, bool verify = false)
    {
        var sessions = obs.Sessions.Where(s => s.Account == role.Account || s.Title == "EVE - " + role.Name).ToArray();
        SyncClient state = SyncClient.Unknown;
        if (obs.Sessions.All(s => s.Account > 0) && sessions.Length <= 1)
        {
            if (sessions.Length == 0) state = SyncClient.Closed;
            else if (sessions[0].Account == role.Account)
            {
                var s = sessions[0];
                var visit = visits[(s.Id, s.Started)];
                if (s.Title == "EVE") state = now - visit.Since < 2000 ? SyncClient.Saving :
                    visit.Entered ? SyncClient.Returning : SyncClient.Selecting;
                else if (s.Title.StartsWith("EVE - ", StringComparison.Ordinal)) state = SyncClient.InGame;
            }
        }
        // Account files can still be changing at selection. Layout writes only
        // touch the character file, so an unrelated account save needn't block them.
        var stableChar = Stable(character, now, verify);
        var stableUser = Stable(user, now, verify);
        var stable = now - lastUnknown >= 3000 && stableChar && (state != SyncClient.Closed || stableUser);
        return new(role, state, new[] { File.GetLastWriteTime(user), File.GetLastWriteTime(character) }.Max(), stable);
    }
}
