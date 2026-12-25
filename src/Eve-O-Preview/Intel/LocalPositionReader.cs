using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveOPreview.Services.Logs;

namespace EveOPreview.Intel;

// Runs on the serialized intel worker. Never persist chat or borrow another client's location.
internal sealed class LocalPositionReader
{
    private sealed class Tail
    {
        internal LogCursor Cursor;
        internal LogHeader Header = new();
        internal long Length = -1;
        internal DateTime Written;
        internal DateTimeOffset Time;
        internal string System;
    }

    private readonly Dictionary<string,Tail> _tails = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lazy<EveLogCatalog> _catalog = new(()=>EveLogCatalog.Load());
    private readonly HashSet<string> _empty = new();
    private string _directory;
    private DateTimeOffset _scan, _probe, _earliest;
    private string _error;

    internal void Fill(Pilot[] pilots,string directory,GateMap map,DateTimeOffset now)
    {
        var starts=pilots.Where(p=>p.System=="" && p.SessionStart.HasValue)
            .Select(p=>p.SessionStart.Value).ToArray();
        if (starts.Length==0) return;
        var earliest=starts.Min();
        if (_directory!=directory || earliest<_earliest || _probe<now.AddSeconds(-5))
        {
            _tails.Clear();
            _directory=directory;
            _scan=_probe=default;
        }
        _earliest=earliest;
        if (now>=_probe)
        {
            _probe=now.AddSeconds(1);
            if (now>=_scan) _error=null;
            try
            {
                if (now>=_scan)
                {
                    var files=new DirectoryInfo(directory).EnumerateFiles("*.txt")
                        .Where(f=>EveLogParser.IsLocalFile(f.Name) && f.LastWriteTimeUtc>=earliest.UtcDateTime.AddMinutes(-1))
                        .Select(f=>f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach(var path in _tails.Keys.Except(files,StringComparer.OrdinalIgnoreCase).ToArray()) _tails.Remove(path);
                    foreach(var path in files) _tails.TryAdd(path,new());
                    _scan=now.AddSeconds(10);
                }
                foreach(var (path,tail) in _tails)
                {
                    try { Read(path,tail,now); }
                    catch(Exception e) when(e is IOException or UnauthorizedAccessException)
                    { _error="本地日志暂不可读，正在重试"; _scan=default; }
                }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {
                _tails.Clear();
                _error="无法读取 Chatlogs，请检查 EVE 日志目录及权限";
                _scan=now.AddSeconds(5);
            }
        }
        for(int i=0;i<pilots.Length;i++)
        {
            var p=pilots[i];
            if(p.System!="" || p.SessionStart is not {} start) continue;
            var last=_tails.Values.Where(t=>!t.Header.Ambiguous &&
                string.Equals(t.Header.Listener,p.Name.Trim(),StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(t=>t.Time).FirstOrDefault();
            string hint=start==DateTimeOffset.MaxValue ? "无法确认客户端启动时间" :
                _error ?? (_tails.Count==0 ? "未找到本次本地频道日志，请开启游戏聊天日志" :
                last==null ? "没有匹配该角色的本地日志，请检查角色名与目录" :
                last.Time<start ? "等待本次登录的系统换区消息" : "星图未识别该星系");
            string system=last!=null && last.Time>=start ? map.Normalize(last.System) : "";
            pilots[i]=p with { System=system,LocationHint=system==""?hint:"" };
        }
    }

    private void Read(string path,Tail tail,DateTimeOffset now)
    {
        var file=new FileInfo(path);
        if(file.Length==tail.Length && file.LastWriteTimeUtc==tail.Written) return;
        using var stream=CompleteLogReader.OpenShared(path);
        var identity=CompleteLogReader.Identity(stream);
        LogReadBatch batch;
        do
        {
            batch=CompleteLogReader.Read(stream,identity,tail.Cursor);
            if(tail.Cursor==null || tail.Cursor.Generation!=batch.Cursor.Generation)
            {
                tail.Header=new();
                tail.Time=default;
                tail.System=null;
            }
            foreach(var line in batch.Lines)
            {
                tail.Header=EveLogParser.ReadHeader(tail.Header,line.Text);
                if(!EveLogParser.IsLocalChannel(tail.Header.Channel)) continue;
                var entry=EveLogParser.Parse(line.Text,tail.Header,true,_catalog.Value,_empty);
                if(entry?.SolarSystem==null || entry.Timestamp<tail.Time || entry.Timestamp>now.AddSeconds(30)) continue;
                tail.Time=entry.Timestamp;
                tail.System=entry.SolarSystem;
            }
            tail.Cursor=batch.Cursor;
        } while(batch.More);
        tail.Length=file.Length;
        tail.Written=file.LastWriteTimeUtc;
    }
}
