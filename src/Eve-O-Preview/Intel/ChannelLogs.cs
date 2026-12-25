using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace EveOPreview.Intel;

internal sealed class ChannelLogs : IDisposable
{
    internal static string[] Names(string input) => (input??"").Split(new[]{'\r','\n'},
        StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    // Match the complete channel, including underscores. EVE appends date, time and optional listener ID.
    private static readonly Regex Suffix=new(@"_(?:[0-9]{8}_[0-9]{6}(?:_[0-9]+)?|[0-9]+)\.txt$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static string NameOf(string file)
    {
        var m=Suffix.Match(file);
        return m.Success ? file[..m.Index] : "";
    }
    internal static bool Matches(string file,string name)=>NameOf(file).Equals(name,StringComparison.OrdinalIgnoreCase);
    private readonly Dictionary<string,IntelFeed> _feeds=new(StringComparer.OrdinalIgnoreCase);
    private readonly FileSystemWatcher _watch;
    private readonly ConcurrentDictionary<string,byte> _pending=new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _lost;
    private DateTimeOffset _next;
    internal int Ready { get; private set; }
    internal string Status { get; private set; }
    internal string Diagnostics { get; private set; }

    internal ChannelLogs(string directory,string input,GateMap map)
    {
        foreach(var name in Names(input)) _feeds.Add(name,new(directory,name,map,false));
        _watch=new(directory,"*.txt") { NotifyFilter=NotifyFilters.FileName|NotifyFilters.Size|NotifyFilters.LastWrite };
        _watch.Created+=Changed; _watch.Changed+=Changed; _watch.Renamed+=Changed;
        _watch.Deleted+=(_,_)=>_lost=true;
        _watch.Error+=(_,_)=>_lost=true;
        _watch.EnableRaisingEvents=true;
    }

    private void Changed(object sender,FileSystemEventArgs e)
    {
        if(_feeds.ContainsKey(NameOf(e.Name))) _pending[e.FullPath]=0;
    }

    internal Report[] Poll(DateTimeOffset now)
    {
        ILookup<string,FileInfo> index=null;
        if(_lost || now>=_next)
        {
            _lost=false;
            index=new DirectoryInfo(_watch.Path).EnumerateFiles("*.txt")
                .Select(f=>(File:f,Name:NameOf(f.Name))).Where(x=>_feeds.ContainsKey(x.Name))
                .ToLookup(x=>x.Name,x=>x.File,StringComparer.OrdinalIgnoreCase);
            _next=now.AddMinutes(1);
        }
        foreach(var path in _pending.Keys)
            if(_pending.TryRemove(path,out _) && _feeds.TryGetValue(NameOf(Path.GetFileName(path)),out var target))
                target.Dirty(path);
        var reports=new List<Report>();
        var details=new List<string>();
        Ready=0;
        foreach(var (name,feed) in _feeds)
        {
            try
            {
                reports.AddRange(feed.Poll(now,index?[name]));
                if(feed.Healthy) Ready++;
                details.Add(feed.Status+"\n"+feed.Diagnostics);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {
                details.Add(name+" · 日志暂不可读，正在重试");
                _next=now.AddSeconds(5);
            }
        }
        Status=$"频道就绪 {Ready}/{_feeds.Count}"+(Ready<_feeds.Count?" · 请检查未就绪频道":"");
        Diagnostics=string.Join("\n\n",details);
        return reports.OrderBy(r=>r.At).ToArray();
    }

    public void Dispose()
    {
        _watch.Dispose();
        foreach(var feed in _feeds.Values) feed.Dispose();
    }
}
