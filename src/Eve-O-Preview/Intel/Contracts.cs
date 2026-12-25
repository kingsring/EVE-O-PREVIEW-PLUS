using System;
using System.Linq;
using System.Collections.Generic;

namespace EveOPreview.Intel;

public sealed record Report(string System, DateTimeOffset At, string Text, string Target, int Count, bool Clear)
{
    public string Channel { get; init; } = "";
    public string Display => Channel.Length==0 ? Text : $"[{Channel}] {Text}";
}
public sealed record Threat(Report Report, int Jumps, int Level, int Trend, string[] Trail);
public sealed record Pilot(string Name, string System, bool Active)
{
    internal DateTimeOffset? SessionStart { get; init; }
    internal string LocationHint { get; init; } = "";
}
public sealed record IntelFrame(string Status, bool Healthy, Pilot[] Pilots, Report[] Reports,
    Dictionary<string, Threat[]> Threats, GateMap Map, bool Simulation)
{
    public Report[] Departed { get; init; } = [];
    public string[] Cleared { get; init; } = [];
    public string Diagnostics { get; init; } = "";
    public Threat[] ConstellationReports { get; init; } = [];
    public Threat[] RegionReports { get; init; } = [];
    public int DisplayRegion { get; init; }
}

public sealed class IntelOptions
{
    public bool Enabled { get; set; }
    public bool Voice { get; set; } = true;
    public bool OnlyActive { get; set; } = true;
    public bool ShowJumps { get; set; } = true;
    public bool Glow { get; set; } = true;
    public bool ShowTrend { get; set; } = true;
    public bool Topmost { get; set; } = true;
    public bool ClearVoice { get; set; }
    public bool HideIdle { get; set; }
    public int Radius { get; set; } = 5;
    public bool WholeConstellation { get; set; }
    public bool WholeRegion { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public int RegionId { get; set; }
    public int Size { get; set; } = 16;
    public int OffsetX { get; set; } = 8;
    public int OffsetY { get; set; } = 8;
    public int Volume { get; set; } = 85;
    public int Cooldown { get; set; } = 30;
    public int Ttl { get; set; } = 180;
    public int FleetTtl { get; set; } = 300;
    public int LargeTtl { get; set; } = 480;
    public int TrackSeconds { get; set; } = 300;
    public string Channel { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool Pinned { get; set; }
    internal string FollowPilot { get; set; } = "";
    internal string ResolveCenter(GateMap map,Pilot[] pilots)
    {
        var manual=map.Normalize(Center);
        if(manual.Length>0) return manual;
        var selected=pilots.FirstOrDefault(p=>FollowPilot.Length>0 && p.Name==FollowPilot);
        if(selected!=null) return map.Normalize(selected.System);
        return pilots.OrderByDescending(p=>p.Active).Select(p=>map.Normalize(p.System)).FirstOrDefault(s=>s.Length>0) ?? "";
    }
    [System.Text.Json.Serialization.JsonIgnore]
    public string Center { get; set; } = "";
    public int FloatingWidth { get; set; } = 240;
    public int? FloatingX { get; set; }
    public int? FloatingY { get; set; }
    public int FloatingAnchor { get; set; } = 1;
    public double RadarWidth { get; set; } = 650;
    public double RadarHeight { get; set; } = 500;
    public int? RadarX { get; set; }
    public int RadarY { get; set; }
    public double RadarOpacity { get; set; } = .95;
    public bool ListVisible { get; set; } = true;
    public Dictionary<string,Dictionary<string,double[]>> Layouts { get; set; } = new();
    internal IntelOptions Copy() => (IntelOptions)MemberwiseClone();
}
