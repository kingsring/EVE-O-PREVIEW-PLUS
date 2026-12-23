using System;
using System.Collections.Generic;
using System.Linq;

namespace EveOPreview.Intel;

internal sealed record RiskRow(string Name,int Region,int Windows,int Hits,int Nearby,int Fleets,int Mentioned,int Days,
    double? Score,bool Ranked,int[] HourHits)
{
    public double Rate=>Windows==0?0:(double)Hits/Windows;
}
internal sealed record RiskSummary(int Windows,int Days,int[] Hours,RiskRow[] Systems,
    IReadOnlyDictionary<long,DateTime> Selected,IntelBin[] Bins);

internal static class RiskAnalysis
{
    public static bool InRange(int hour,int start,int end) => start==end ||
        (start<end ? hour>=start && hour<end : hour>=start || hour<end);

    // Use the same region-active denominator for all places. Exclude the still-open quarter hour.
    public static RiskSummary Calculate(HistorySnapshot snapshot,int days,int start,int end,int region)
    {
        var now=snapshot.Updated;
        var since=days==0?DateTime.MinValue:now.LocalDateTime.Date.AddDays(1-days);
        var map=snapshot.Map;
        var samples=snapshot.Bins.Where(b=>b.Slot<now.ToUnixTimeSeconds()/900 && b.Local>=since && map.RegionOf(b.System)==region).ToArray();
        var times=samples.Select(b=>b.Slot).Distinct().ToDictionary(t=>t,t=>DateTimeOffset.FromUnixTimeSeconds(t*900).LocalDateTime);
        var hours=new int[24];
        foreach(var date in times.Values) hours[date.Hour]++;
        var selected=times.Where(p=>InRange(p.Value.Hour,start,end)).ToDictionary(p=>p.Key,p=>p.Value);
        int windows=selected.Count,dates=selected.Values.Select(d=>d.Date).Distinct().Count();
        var bySystem=samples.ToLookup(b=>b.System);
        var systems=new List<RiskRow>();
        foreach(string name in map.Systems.Where(n=>map.RegionOf(n)==region))
        {
            var all=bySystem[name].ToArray();
            var seen=all.Where(b=>selected.ContainsKey(b.Slot)).ToArray();
            var hits=seen.Where(b=>b.Enemy).Select(b=>b.Slot).ToHashSet();
            int neighbors=map.Neighbors(name).SelectMany(n=>bySystem[n]).Where(b=>b.Enemy&&selected.ContainsKey(b.Slot)&&!hits.Contains(b.Slot))
                .Select(b=>b.Slot).Distinct().Count();
            int fleet=seen.Count(b=>b.Fleet);
            int dayCount=seen.Select(b=>selected[b.Slot].Date).Distinct().Count();
            // Same-slot reports on several gates contribute at most once. Fleet replaces ordinary local weight.
            double? score=seen.Length==0 ? null : 100*(1-(hits.Count*.8+fleet*.2+neighbors*.35)/windows);
            var hourly=new int[24];
            foreach(var b in all) if(b.Enemy) hourly[times[b.Slot].Hour]++;
            systems.Add(new(name,region,windows,hits.Count,neighbors,fleet,seen.Length,dayCount,score,
                windows>=24 && dates>=3 && dayCount>=2 && seen.Length>=3,hourly));
        }
        return new(windows,dates,hours,
            systems.OrderByDescending(r=>r.Ranked).ThenByDescending(r=>r.Score).ThenBy(r=>r.Name).ToArray(),
            selected,samples.Where(b=>selected.ContainsKey(b.Slot)).ToArray());
    }
}

internal sealed record HourHeat(int Hour, Dictionary<string,RiskRow> Rows)
{
    public static HourHeat Build(HistorySnapshot snapshot,int region)
    {
        int hour=snapshot.Updated.LocalDateTime.Hour;
        var result=RiskAnalysis.Calculate(snapshot,90,hour,hour+1,region);
        return new(hour,result.Systems.ToDictionary(r=>r.Name,r=>r with
        {
            Ranked=result.Windows>=8 && result.Days>=3 && r.Days>=2
        }));
    }

    public string Color(string name)
    {
        if(!Rows.TryGetValue(name,out var row) || !row.Ranked) return null;
        return row.Rate>=.20 ? "#FF5267" : row.Rate>=.10 ? "#EBA946" : "#43CF86";
    }

    public string Hint(string name) => Rows.TryGetValue(name,out var r)
        ? $"历史 {Hour:00}时 {r.Hits}/{r.Windows}"+(r.Ranked?$" {r.Rate:P1}":" 样本少") : "";
}
