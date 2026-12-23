using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using EveOPreview.Services.StaticData;

namespace EveOPreview.Intel;

public sealed class GateMap
{
    private readonly Dictionary<string,string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,SortedSet<string>> _edges = new();
    private readonly Dictionary<(string,int),IReadOnlyDictionary<string,int>> _cache = new();
    private readonly Dictionary<string,int> _membership = new();
    private readonly Dictionary<string,int> _regionIds = new();
    private readonly Dictionary<int,string> _regions = new();
    private readonly Dictionary<string,(double X,double Y)> _positions = new();
    private readonly Dictionary<(string,int),IReadOnlyDictionary<string,int>> _regionScopes = new();
    public IReadOnlyDictionary<int,string> Regions => _regions;
    public int RegionOf(string system) => _regionIds.GetValueOrDefault(system);
    public int FindRegion(string name)
    {
        string query=name?.Trim();
        if (string.IsNullOrEmpty(query)) return 0;
        if (query=="维尔纳") query="维纳尔";
        return _regions.FirstOrDefault(p=>p.Value.Split(" · ").Any(s=>s.Equals(query,StringComparison.OrdinalIgnoreCase))).Key;
    }
    public (double X,double Y) Position(string system) => _positions.GetValueOrDefault(system);
    public IReadOnlyDictionary<string,int> Region(string center,int region)
    {
        lock (_regionScopes)
        {
            if (_regionScopes.TryGetValue((center,region),out var cached)) return cached;
            var d=Distances(center,_edges.Count);
            var members=_regionIds.Where(p=>p.Value==region).ToDictionary(p=>p.Key,p=>d.GetValueOrDefault(p.Key,int.MaxValue));
            if (_regionScopes.Count>=24) _regionScopes.Clear();
            return _regionScopes[(center,region)]=members;
        }
    }
    private readonly Dictionary<int,string> _constellations = new();
    private readonly Dictionary<string,IReadOnlyDictionary<string,int>> _scopes = new();
    public string ConstellationName(string system) => _membership.TryGetValue(system,out var id)
        ? _constellations.GetValueOrDefault(id,id.ToString()) : "";
    public IReadOnlyDictionary<string,int> Constellation(string system)
    {
        lock (_scopes)
        {
            if (_scopes.TryGetValue(system,out var known)) return known;
            if (!_membership.TryGetValue(system,out var id)) return new Dictionary<string,int>{{system,0}};
            var members = _membership.Where(p=>p.Value==id).Select(p=>p.Key).ToHashSet();
            // Allow routes which leave and re-enter a constellation. Display disconnected systems too.
            var d = Distances(system,Math.Max(8,members.Count));
            if (members.Any(s=>!d.ContainsKey(s))) d = Distances(system,_edges.Count);
            if (_scopes.Count>=64) _scopes.Clear();
            return _scopes[system]=members.ToDictionary(s=>s,s=>d.GetValueOrDefault(s,int.MaxValue));
        }
    }
    public IEnumerable<string> Systems => _edges.Keys;
    public string Normalize(string name) => _names.GetValueOrDefault((name ?? "").Trim().TrimEnd('*'), "");
    public IEnumerable<string> Neighbors(string system) => _edges.TryGetValue(system, out var set) ? set : [];
    private void Register(string name)
    {
        _names[name] = name;
        if (!_edges.ContainsKey(name)) _edges[name] = new(StringComparer.Ordinal);
    }
    public GateMap(IEnumerable<(string,string)> edges)
    {
        foreach (var (a,b) in edges)
        {
            Register(a); Register(b);
            _edges[a].Add(b); _edges[b].Add(a);
        }
    }

    public static GateMap Load(string path)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        var names = new Dictionary<int,string>();
        var membership = new Dictionary<string,int>();
        var regionIds = new Dictionary<string,int>();
        var positions = new Dictionary<string,(double X,double Y)>();
        foreach (var doc in StaticDataDatabase.ReadDataset(db, "mapSolarSystems"))
        using (doc)
        {
            var s = doc.RootElement;
            if (s.TryGetProperty("name", out var labels) && labels.TryGetProperty("en",out var en))
            {
                string name=en.GetString();
                names[s.GetProperty("_key").GetInt32()] = name;
                if (s.TryGetProperty("constellationID",out var id)) membership[name]=id.GetInt32();
                if (s.TryGetProperty("regionID",out var region)) regionIds[name]=region.GetInt32();
                if (s.TryGetProperty("position2D",out var point))
                    positions[name]=(point.GetProperty("x").GetDouble(),point.GetProperty("y").GetDouble());
            }
        }
        var edges = new List<(string,string)>();
        foreach (var doc in StaticDataDatabase.ReadDataset(db, "mapStargates"))
        using (doc)
        {
            var gate = doc.RootElement;
            if (names.TryGetValue(gate.GetProperty("solarSystemID").GetInt32(),out var a) &&
                names.TryGetValue(gate.GetProperty("destination").GetProperty("solarSystemID").GetInt32(),out var b))
                edges.Add((a,b));
        }
        if (edges.Count == 0) throw new InvalidDataException("星门数据缺失");
        var map = new GateMap(edges);
        foreach (var name in names.Values) map.Register(name);
        foreach (var (name,id) in membership) map._membership[name]=id;
        foreach (var (name,id) in regionIds) map._regionIds[name]=id;
        foreach (var (name,p) in positions) map._positions[name]=p;
        var populated=regionIds.Values.ToHashSet();
        foreach (var doc in StaticDataDatabase.ReadDataset(db,"mapRegions"))
        using (doc)
        {
            var r=doc.RootElement;
            int id=r.GetProperty("_key").GetInt32();
            if (!populated.Contains(id) || !r.TryGetProperty("name",out var labels) || !labels.TryGetProperty("en",out var en)) continue;
            string english=en.GetString();
            map._regions[id]=labels.TryGetProperty("zh",out var zh) && zh.GetString()!=english
                ? zh.GetString()+" · "+english : english;
        }
        foreach (var doc in StaticDataDatabase.ReadDataset(db,"mapConstellations"))
        using (doc)
        {
            var c=doc.RootElement;
            if (c.TryGetProperty("name",out var label) && label.TryGetProperty("en",out var en))
                map._constellations[c.GetProperty("_key").GetInt32()]=en.GetString();
        }
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT name,MIN(id) FROM system_names GROUP BY name HAVING COUNT(*)=1";
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) if (names.TryGetValue(reader.GetInt32(1), out var canonical))
            map._names.TryAdd(reader.GetString(0),canonical);
        return map;
    }

    public IReadOnlyDictionary<string,int> Distances(string system,int radius)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue((system,radius),out var cached)) return cached;
            var distances = new Dictionary<string,int> { [system] = 0 };
            var queue = new Queue<string>();
            queue.Enqueue(system);
            while (queue.TryDequeue(out var next))
            {
                int d = distances[next]+1;
                if (d > radius) continue;
                foreach (var neighbor in Neighbors(next))
                    if (distances.TryAdd(neighbor,d)) queue.Enqueue(neighbor);
            }
            if (_cache.Count >= 128) _cache.Clear();
            return _cache[(system,radius)] = distances;
        }
    }
}
