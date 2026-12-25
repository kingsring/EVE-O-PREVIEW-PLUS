using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using EveOPreview.Intel;
using EveOPreview.Preview;
using EveOPreview.View;

namespace EveOPreview.Services;

sealed partial class ThumbnailManager
{
    internal string IntelLogRoot => _combatLogs?.ReadLogSettings().Directory;
    private readonly Dictionary<int, DateTimeOffset> _sessionStarts = new();

    internal (ThumbnailView View, Pilot Pilot)[] IntelClients()
    {
        var result = new List<(ThumbnailView, Pilot)>();
        if (_stopped || _thumbnailViews == null) return [];
        var live = new HashSet<int>();
        foreach (var view in _thumbnailViews.Values.OfType<ThumbnailView>())
        {
            if (view.IsDisposed || view.Title?.StartsWith("EVE - ", StringComparison.Ordinal) != true) continue;
            var process = _processMonitor.LookupCachedProcessByWindowHandle(view.Id);
            if (process?.IsEveClient != true) continue;
            var name = view.Title[6..];
            live.Add(process.ProcessId);
            if (!_sessionStarts.TryGetValue(process.ProcessId, out var start) || start == DateTimeOffset.MaxValue)
            {
                try
                {
                    using var p = Process.GetProcessById(process.ProcessId);
                    _sessionStarts[process.ProcessId] = start = p.StartTime.ToUniversalTime().AddSeconds(-2);
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                { start = DateTimeOffset.MaxValue; }
            }
            string system = _combatLogs?.ReadLogSettings().Enabled == true
                ? _combatLogs.CurrentSystems.ObservedSince(name, start) : "";
            result.Add((view, new Pilot(name, system, view.GreenFrame) { SessionStart=start }));
        }
        foreach (int id in _sessionStarts.Keys.Where(id => !live.Contains(id)).ToArray()) _sessionStarts.Remove(id);
        return result.ToArray();
    }
}
