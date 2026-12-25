using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using EveOPreview.Services.Logs;

namespace EveOPreview.Intel;

// Owned by a single serialized background task. No Avalonia objects cross this boundary.
internal sealed class IntelWorker(string root) : IDisposable
{
    private GateMap _map;
    private readonly LocalPositionReader _positions = new();
    private ChannelLogs _feed;
    private IntelAnalysis _live = new(), _demo = new();
    private readonly IntelVoice _voice = new();
    private string _source, _file, _demoId;
    private DateTimeOffset _checkMap;
    private int _step = -1;
    private string[] _path = [];

    internal static string StaticFile(string root)
    {
        var folder = Path.Combine(root, "StaticData");
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "current.json")));
        string file = manifest.RootElement.GetProperty("File").GetString();
        if (string.IsNullOrEmpty(file) || Path.GetFileName(file) != file || !file.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("星图文件名无效");
        return Path.Combine(folder, file);
    }

    internal IntelFrame Read(IntelOptions options, Pilot[] pilots, string logs, string demoId, DateTimeOffset demoStart)
    {
        var now = DateTimeOffset.UtcNow;
        if (_map == null || now >= _checkMap)
        {
            var path = StaticFile(root);
            if (_file != path)
            {
                _map = GateMap.Load(path);
                _file = path;
                Disconnect();
            }
            _checkMap = now.AddMinutes(1);
        }
        string channel = options.Channel.Trim();
        string chat = Path.Combine(EveLogDirectory.Resolve(logs), "Chatlogs");
        var source = chat+"|"+channel;
        if (_feed != null && (!options.Enabled || source != _source)) Disconnect();
        var cleared = new List<string>();
        if (options.Enabled && (demoId.Length==0 || Directory.Exists(chat)))
        {
            _feed ??= new ChannelLogs(chat, channel, _map);
            _source = source;
            foreach (var report in _feed.Poll(now))
            {
                _live.Add(report);
                if (report.Clear && now-report.At < TimeSpan.FromSeconds(30)) cleared.Add(report.System);
            }
        }
        pilots = pilots.Select(p => p with { System = _map.Normalize(p.System) }).ToArray();
        if (demoId.Length==0) _positions.Fill(pilots, chat, _map, now);
        string center = options.ResolveCenter(_map,pilots);
        bool sim = demoId.Length > 0;
        if (sim)
        {
            if (center.Length == 0) center = pilots.FirstOrDefault(p => p.System.Length > 0)?.System ?? "";
            if (center.Length == 0) center = _map.Systems.First();
            if (_demoId != demoId || _path.FirstOrDefault() != center)
            {
                _step = -1;
                _demo = new();
                _path = DemoPath(_map, center);
            }
            pilots = pilots.Select(p => p.System.Length == 0 ? p with { System = center } : p).ToArray();
            if (!pilots.Any(p => p.System == center)) pilots = [.. pilots, new Pilot("模拟", center, true)];
            var cmd = demoId.Split(':')[0];
            int step = Math.Min(_path.Length - 1, Math.Max(0, (int)(now - demoStart).TotalSeconds / 5));
            if (step != _step && (_step < 0 || cmd is "approach" or "retreat"))
            {
                _step = step;
                int index = cmd switch { "approach" => _path.Length - 1 - step, "retreat" => step,
                    "fleet" => 2, _ => int.TryParse(cmd, out int d) ? d : 0 };
                var system = _path[Math.Min(index, _path.Length - 1)];
                if (cmd != "clear") _demo.Add(new(system, now, "模拟 · " + system, "Demo Pilot", cmd == "fleet" ? 10 : 1, false));
            }
        }
        _demoId = demoId;
        var analysis = sim ? _demo : _live;
        var threats = new Dictionary<string,Threat[]>(StringComparer.OrdinalIgnoreCase);
        var reports = analysis.Current(now, options);
        foreach (string system in pilots.Select(p => p.System).Append(center).Where(s => s.Length > 0).Distinct())
            threats[system] = analysis.Evaluate(system, _map, now, options);
        bool healthy = sim || _feed?.Ready > 0;
        var status = sim ? "模拟中 · " + center : _feed?.Status ?? "监控未开启";
        if (!sim && options.Enabled && pilots.Any(p => p.System.Length == 0)) status += " · 部分位置未知，请查看角色定位提示";
        if (sim && demoId.StartsWith("clear:")) cleared.Add(center);
        int region=options.WholeRegion && center.Length>0 ? (_map.Regions.ContainsKey(options.RegionId)?options.RegionId:_map.RegionOf(center)) : 0;
        return new(status, healthy, pilots, reports, threats, _map, sim)
        {
            Departed = analysis.Departed,
            Diagnostics = _feed?.Diagnostics ?? "频道监控未开启",
            DisplayRegion=region,
            RegionReports=region==0 ? [] : analysis.Evaluate(center,_map,now,options,region:region),
            ConstellationReports = options.WholeConstellation && center.Length>0
                ? analysis.Evaluate(center,_map,now,options,true) : [],
            Cleared = threats.Keys.Where(s => cleared.Any(c => _map.Distances(s,options.Radius).ContainsKey(c))).ToArray()
        };
    }

    internal static string[] DemoPath(GateMap map, string center)
    {
        var distances = map.Distances(center, 5);
        var path = new List<string> { distances.OrderByDescending(p => p.Value).First().Key };
        while (path[^1] != center)
        {
            int previous = distances[path[^1]] - 1;
            path.Add(map.Neighbors(path[^1]).First(n => distances.TryGetValue(n, out int d) && d == previous));
        }
        path.Reverse();
        return path.ToArray();
    }

    public void Disconnect()
    {
        _feed?.Dispose();
        _feed = null;
        _live = new();
    }

    public void Notify(IntelFrame frame, IntelOptions options)
    {
        if (frame.Simulation) { options = options.Copy(); options.OnlyActive = false; options.Enabled = true; }
        _voice.Update(frame, options, DateTimeOffset.UtcNow);
    }
    public string VoiceStatus => _voice.Error;
    public void Test(int volume) => _voice.Test(volume);
    public void Dispose() { Disconnect(); _voice.Dispose(); }
}
