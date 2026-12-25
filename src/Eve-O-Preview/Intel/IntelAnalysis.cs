using System;
using System.Collections.Generic;
using System.Linq;

namespace EveOPreview.Intel;

public sealed class IntelAnalysis
{
    private readonly List<Report> _history = [];
    private readonly Dictionary<(string,string),DateTimeOffset> _cleared = new();
    public void Add(Report report)
    {
        if (report.Clear)
        {
            if (report.At > _cleared.GetValueOrDefault((report.Channel,report.System))) _cleared[(report.Channel,report.System)] = report.At;
            return;
        }
        if (!_history.Contains(report)) _history.Add(report);
    }
    private static int Lifetime(Report r,IntelOptions o) => r.Count switch
    {
        >=20 => Math.Max(600,o.LargeTtl), >=10 => o.LargeTtl, >=5 => o.FleetTtl, _ => o.Ttl
    };
    private static string Key(Report r) => !string.IsNullOrEmpty(r.Target) ? r.Target.ToUpperInvariant() :
        r.Count >= 5 ? "#" + r.Count + ":" + r.Text.Replace(r.System,"",StringComparison.OrdinalIgnoreCase).Trim('*',' ') : "";

    private static (string,string) Identity(Report r) =>
        string.IsNullOrEmpty(r.Target) ? (r.System,Key(r)) : ("",Key(r));

    public Report[] Departed { get; private set; } = [];

    public Report[] Current(DateTimeOffset now,IntelOptions o)
    {
        // Keep the last sighting for route inference even after a local CLR.
        _history.RemoveAll(r => (now-r.At).TotalSeconds > Math.Max(o.TrackSeconds,Lifetime(r,o)));
        var active=new List<Report>();
        var departed=new List<Report>();
        foreach (var group in _history.OrderByDescending(r=>r.At).ThenByDescending(r=>r.Count).GroupBy(Identity))
        {
            var latest=group.First();
            var current=group.TakeWhile(r=>r.System==latest.System).FirstOrDefault(r=>
                (now-r.At).TotalSeconds<=Lifetime(r,o) && r.At>_cleared.GetValueOrDefault((r.Channel,r.System)));
            if (current!=null) active.Add(current);
            else if (_cleared.TryGetValue((latest.Channel,latest.System),out var left) &&
                left>=latest.At && (now-left).TotalSeconds<=o.TrackSeconds)
                departed.Add(latest with { At=left });
        }
        Departed=departed.OrderByDescending(r=>r.At).ToArray();
        return active.OrderByDescending(r=>r.At).ToArray();
    }

    public Threat[] Evaluate(string system,GateMap map,DateTimeOffset now,IntelOptions options,bool constellation=false,int region=0)
    {
        var distances = region!=0 ? map.Region(system,region) : constellation ? map.Constellation(system) : map.Distances(system,options.Radius);
        var result = new List<Threat>();
        foreach (var r in Current(now,options))
        {
            if (!distances.TryGetValue(r.System,out int d)) continue;
            string key = Key(r);
            var trail = new List<string>{ r.System };
            if (key.Length > 0)
            {
                foreach (var prev in _history.Where(x=>x.At<r.At && (now-x.At).TotalSeconds <= options.TrackSeconds && Key(x)==key)
                    .OrderByDescending(x=>x.At))
                {
                    if (prev.System == trail[^1]) continue;
                    if (!map.Neighbors(trail[^1]).Contains(prev.System) || trail.Count >= 8) break;
                    trail.Add(prev.System);
                }
            }
            trail.Reverse();
            int trend = 0;
            if (trail.Count >= 3 && d != int.MaxValue)
            {
                var extended = map.Distances(system,Math.Max(d,options.Radius)+2);
                int previous = extended.GetValueOrDefault(trail[^2],-1), first = extended.GetValueOrDefault(trail[^3],-1);
                if (first > previous && previous > d) trend = 1;
                else if (first >= 0 && first < previous && previous < d) trend = -1;
            }
            int level = Math.Max(1,5-d);
            if (d > 0 && (trend > 0 || r.Count >= 10)) level = Math.Min(4,level+1);
            result.Add(new(r,d,level,trend,trail.ToArray()));
        }
        return result.OrderByDescending(t=>t.Level).ThenBy(t=>t.Jumps).ThenByDescending(t=>t.Report.Count)
            .ThenByDescending(t=>t.Report.At).ToArray();
    }
}
