using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using EveOPreview.Services.Logs;

namespace EveOPreview.Intel;

public sealed class IntelFeed : IDisposable
{
    private readonly string _dir, _prefix;
    private readonly GateMap _map;
    private readonly FileSystemWatcher _watch;
    private readonly ConcurrentDictionary<string,byte> _dirty = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,LogCursor> _cursors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,DateTimeOffset> _seen = new();
    private DateTimeOffset _rescan, _probe;
    private volatile bool _lost;
    private string _latest;
    private DateTimeOffset _lastMessage, _lastReport, _lastLive;
    private bool _started;
    private string _result = "尚未识别星系", _preview = "";
    private int _messages, _reports, _live;
    public string Diagnostics { get; private set; } = "";
    private static string Stamp(DateTimeOffset t) => t==default ? "暂无" : t.LocalDateTime.ToString("MM-dd HH:mm:ss");
    public bool Healthy { get; private set; }
    public string Status { get; private set; } = "等待日志";

    public IntelFeed(string directory,string channel,GateMap map) : this(directory,channel,map,true) { }
    internal IntelFeed(string directory,string channel,GateMap map,bool watch)
    {
        if (string.IsNullOrWhiteSpace(channel) || channel.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("频道名无效");
        _dir = directory; _prefix = channel + "_"; _map = map;
        if(!watch) return;
        _watch = new(directory,_prefix+"*.txt") { NotifyFilter = NotifyFilters.FileName|NotifyFilters.Size|NotifyFilters.LastWrite };
        _watch.Created += Changed; _watch.Changed += Changed; _watch.Renamed += Changed;
        _watch.Deleted += (_,_) => _lost = true;
        _watch.Error += (_,_) => _lost = true;
        _watch.EnableRaisingEvents = true;
    }

    private void Changed(object sender,FileSystemEventArgs e) => _dirty[e.FullPath] = 0;

    internal void Dirty(string path) => _dirty[path]=0;
    public Report[] Poll(DateTimeOffset now) => Poll(now,null);
    internal Report[] Poll(DateTimeOffset now,IEnumerable<FileInfo> files)
    {
        var cutoff = now.AddMinutes(-15);
        if (files!=null || _watch!=null && (_lost || now >= _rescan))
        {
            _lost = false;
            _rescan = now.AddSeconds(60);
            _latest = null;
            foreach (var f in (files ?? new DirectoryInfo(_dir).EnumerateFiles(_prefix+"*.txt").Where(f=>ChannelLogs.Matches(f.Name,_prefix[..^1]))).OrderByDescending(f=>f.LastWriteTimeUtc))
            {
                if (_latest != null && f.LastWriteTimeUtc < cutoff.UtcDateTime) break;
                _latest ??= f.FullName;
                if (!_cursors.TryGetValue(f.FullName,out var prior) || prior.Offset!=f.Length)
                    _dirty[f.FullName] = 0;
            }
            foreach (var id in _seen.Where(p=>p.Value<cutoff).Select(p=>p.Key).ToArray()) _seen.Remove(id);
            foreach (var path in _cursors.Keys.Where(p=>!File.Exists(p) || File.GetLastWriteTimeUtc(p)<cutoff.UtcDateTime && p!=_latest).ToArray())
                _cursors.Remove(path);
        }
        if (_latest != null && now >= _probe)
        {
            _probe = now.AddSeconds(2);
            var info = new FileInfo(_latest);
            if (!info.Exists) { _lost = true; _latest = null; }
            else if (info.LastWriteTimeUtc >= cutoff.UtcDateTime &&
                (!_cursors.TryGetValue(_latest,out var c) || c.Offset != info.Length)) _dirty[_latest] = 0;
        }
        var reports = new List<Report>();
        foreach (var path in _dirty.Keys.Take(32))
        {
            if (!_dirty.TryRemove(path,out _) || !File.Exists(path)) continue;
            if (_latest==null || File.GetLastWriteTimeUtc(path)>=File.GetLastWriteTimeUtc(_latest)) _latest=path;
            using var stream = CompleteLogReader.OpenShared(path);
            string identity = CompleteLogReader.Identity(stream);
            _cursors.TryGetValue(path,out var cursor);
            if (cursor == null && stream.Length > CompleteLogReader.MaximumBatchBytes)
            {
                int a = stream.ReadByte(), b = stream.ReadByte();
                var encoding = (a,b) switch { (255,254)=>"utf-16",(254,255)=>"utf-16BE", _=>"utf-8" };
                long offset = (stream.Length-CompleteLogReader.MaximumBatchBytes)&~1L;
                cursor = new(identity,0,offset,encoding,CompleteLogReader.ReadAnchor(stream,offset),true);
            }
            var batch = CompleteLogReader.Read(stream,identity,cursor);
            _cursors[path] = batch.Cursor;
            if (batch.More) _dirty[path] = 0;
            foreach (var line in batch.Lines)
            {
                string raw = line.Text.TrimStart('\uFEFF',' ');
                int end = raw.IndexOf(']'), sep = raw.IndexOf(" > ",StringComparison.Ordinal);
                if (!raw.StartsWith('[') || end < 2 || sep <= end || raw.Length > 1024 ||
                    !DateTimeOffset.TryParseExact(raw[1..end].Trim(),"yyyy.MM.dd HH:mm:ss",CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var at) ||
                    at > now.AddSeconds(60) || !_seen.TryAdd(raw,at)) continue;
                var text=raw[(sep+3)..].Trim();
                if (Regex.IsMatch(text,@"置顶|motd|message of the day",RegexOptions.IgnoreCase)) continue;
                _messages++;
                if (at>=_lastMessage)
                {
                    _lastMessage=at;
                    _preview=text[..Math.Min(text.Length,74)];
                }
                if (at<cutoff) continue;
                if (_started && cursor!=null && batch.Cursor.Generation==cursor.Generation)
                { _live++; _lastLive=now; }
                var parsed=Parse(text,at>now?now:at,_map).ToArray();
                if (parsed.Length==0) continue;
                _reports++;
                if (at>=_lastReport)
                {
                    _lastReport=at;
                    _result=string.Join("、",parsed.Select(p=>p.System))+(parsed[0].Clear?" · 已离开该星系":" · 敌情");
                }
                reports.AddRange(parsed.Select(r=>r with {Channel=_prefix[..^1]}));
            }
        }
        _started=true;
        var latest=_latest==null ? null : new FileInfo(_latest);
        bool exists=latest?.Exists==true;
        bool read=exists && _cursors.TryGetValue(_latest,out var current) && current.Offset>0;
        Healthy=read && latest.LastWriteTimeUtc>=now.UtcDateTime.AddHours(-12);
        string state=!exists?"未找到频道文件":!read?"等待可读记录":!Healthy?"日志已超过 12 小时未更新":
            _live>0 ? $"已接收新增消息 {_live} 条" : "已读取日志，等待新增消息";
        Status=$"{_prefix[..^1]} · {state} · 最近消息 {Stamp(_lastMessage)}";
        Diagnostics=exists ? $"文件写入 {latest.LastWriteTime:MM-dd HH:mm:ss}    已读 {_cursors.GetValueOrDefault(_latest)?.Offset??0:N0} / {latest.Length:N0} 字节\n"+
            $"本次读取 {_messages} 条（含回放）   新增 {_live} 条   最近接收 {Stamp(_lastLive)}\n"+
            $"近 15 分钟回放及后续识别 {_reports} 条   最近 {Stamp(_lastReport)}   {_result}\n"+
            $"最近消息  {_preview}\n{latest.FullName}" : $"等待 {_prefix}*.txt\n{_dir}";
        return reports.OrderBy(r=>r.At).ToArray();
    }

    public static IEnumerable<Report> Parse(string text,DateTimeOffset at,GateMap map)
    {
        if (Regex.IsMatch(text,@"[?？]|置顶|击杀[：:]|kill:|motd|https?://|情况如何|有人吗",RegexOptions.IgnoreCase)) yield break;
        bool clear = Regex.IsMatch(text,@"\b(clr|clear)\b|已清|清了",RegexOptions.IgnoreCase);
        var parts = Regex.Split(text,@"[\s*,，;；:：/→()（）]+");
        var systems = parts.Select(map.Normalize).Where(s=>s.Length>0).Distinct().ToArray();
        if (systems.Length == 0) yield break;
        string detail = string.Join(' ',parts.Where(p=>p.Length>0 && map.Normalize(p)==""));
        var number = Regex.Match(detail,@"(?:^|\s)\+?(\d{1,4})(?=\+|\s|人|$)");
        int count = number.Success ? int.Parse(number.Groups[1].Value,CultureInfo.InvariantCulture) : 0;
        string target = !clear && count == 0 && systems.Length == 1 &&
            Regex.IsMatch(detail,@"^[\p{L}][\p{L}\d' -]{1,36}$") &&
            !Regex.IsMatch(detail,@"级|^nv$|^red$|^neut$|太空舱|敌对|舰队",RegexOptions.IgnoreCase) ? detail : "";
        foreach (string system in systems) yield return new(system,at,text,target,count,clear);
    }
    public void Dispose() => _watch?.Dispose();
}
