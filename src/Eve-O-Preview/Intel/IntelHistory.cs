using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using EveOPreview.Services.Logs;
using Microsoft.Data.Sqlite;

namespace EveOPreview.Intel;

internal readonly record struct IntelBin(long Slot,string System,bool Enemy,bool Fleet)
{
    public DateTime Local => DateTimeOffset.FromUnixTimeSeconds(Slot*900).LocalDateTime;
}
internal sealed record HistorySnapshot(string Channel,GateMap Map,IntelBin[] Bins,int Files,int Skipped,DateTimeOffset Updated);

// This archive is independent of Combat.sqlite and the simulation. No chat text or player names.
internal sealed class IntelHistory(string root)
{
    private HistorySnapshot _last;
    private readonly Dictionary<string,(long Length,DateTime Stamp)> _known=new(StringComparer.OrdinalIgnoreCase);

    internal HistorySnapshot Sync(GateMap map,string directory,string channel,DateTimeOffset now)
    {
        var names=ChannelLogs.Names(channel);
        if (names.Length==0 || names.Any(n=>n.IndexOfAny(Path.GetInvalidFileNameChars())>=0))
            throw new ArgumentException("频道名无效");
        var selected=names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files=new DirectoryInfo(directory).EnumerateFiles("*.txt")
            .Where(f=>selected.Contains(ChannelLogs.NameOf(f.Name))).ToArray();
        bool reload=_last==null || _last.Map!=map || _last.Channel!=channel;
        if (reload) _known.Clear();
        var changed=files.Where(f=>!_known.TryGetValue(f.FullName,out var old)||old!=(f.Length,f.LastWriteTimeUtc)).ToArray();
        if (!reload && changed.Length==0 && files.Length==_last.Files && _last.Skipped==0)
            return _last=_last with { Updated=now };
        var folder=Path.Combine(root,"logs");
        Directory.CreateDirectory(folder);
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource=Path.Combine(folder,"IntelHistory.sqlite"),Pooling=false,DefaultTimeout=2 }.ToString());
        db.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            CREATE TABLE IF NOT EXISTS bins(channel TEXT COLLATE NOCASE, slot INTEGER, system TEXT, enemy INTEGER, fleet INTEGER,
                PRIMARY KEY(channel,slot,system)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS cursors(channel TEXT COLLATE NOCASE, identity TEXT, offset INTEGER, encoding TEXT, digest TEXT, dropping INTEGER,
                PRIMARY KEY(channel,identity)) WITHOUT ROWID;
            """;
        cmd.ExecuteNonQuery();
        int skipped=0;
        foreach(var file in changed)
        {
            try
            {
                Import(db,map,ChannelLogs.NameOf(file.Name),file.FullName,now);
                _known[file.FullName]=(file.Length,file.LastWriteTimeUtc);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            { skipped++; }
        }
        cmd.CommandText="CREATE TEMP TABLE IF NOT EXISTS selected_channels(name TEXT COLLATE NOCASE PRIMARY KEY); DELETE FROM selected_channels;";
        cmd.ExecuteNonQuery();
        cmd.CommandText="INSERT OR IGNORE INTO selected_channels VALUES($c)";
        var parameter=cmd.Parameters.Add("$c",SqliteType.Text);
        foreach(var name in names) { parameter.Value=name; cmd.ExecuteNonQuery(); }
        cmd.Parameters.Clear();
        cmd.CommandText="SELECT slot,system,MAX(enemy),MAX(fleet) FROM bins WHERE channel IN (SELECT name FROM selected_channels) GROUP BY slot,system ORDER BY slot";
        using var reader=cmd.ExecuteReader();
        var rows=new List<IntelBin>();
        while(reader.Read()) rows.Add(new(reader.GetInt64(0),reader.GetString(1),reader.GetBoolean(2),reader.GetBoolean(3)));
        return _last=new(channel,map,rows.ToArray(),files.Length,skipped,now);
    }

    private static string Digest(string anchor) => Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(anchor)));

    private static void Import(SqliteConnection db,GateMap map,string channel,string file,DateTimeOffset now)
    {
        using var stream=CompleteLogReader.OpenShared(file);
        string identity=CompleteLogReader.Identity(stream);
        LogCursor cursor=null;
        using var checkpoint=db.CreateCommand();
        checkpoint.Parameters.AddWithValue("$c",channel);
        checkpoint.Parameters.AddWithValue("$id",identity);
        checkpoint.CommandText="SELECT offset,encoding,digest,dropping FROM cursors WHERE channel=$c AND identity=$id";
        using(var reader=checkpoint.ExecuteReader())
        {
            if(reader.Read() && reader.GetInt64(0)<=stream.Length)
            {
                long offset=reader.GetInt64(0);
                string anchor=CompleteLogReader.ReadAnchor(stream,offset);
                if(Digest(anchor)==reader.GetString(2)) cursor=new(identity,0,offset,reader.GetString(1),anchor,reader.GetBoolean(3));
            }
        }
        if(cursor?.Offset==stream.Length) return;
        using var tx=db.BeginTransaction();
        checkpoint.Transaction=tx;
        using var put=db.CreateCommand();
        put.Transaction=tx;
        put.CommandText="""
            INSERT INTO bins VALUES($c,$t,$s,$e,$f) ON CONFLICT(channel,slot,system) DO UPDATE
            SET enemy=MAX(enemy,excluded.enemy),fleet=MAX(fleet,excluded.fleet)
            """;
        put.Parameters.AddWithValue("$c",channel);
        var slot=put.Parameters.Add("$t",SqliteType.Integer);
        var system=put.Parameters.Add("$s",SqliteType.Text);
        var enemy=put.Parameters.Add("$e",SqliteType.Integer);
        var fleet=put.Parameters.Add("$f",SqliteType.Integer);
        while(true)
        {
            var batch=CompleteLogReader.Read(stream,identity,cursor);
            cursor=batch.Cursor;
            foreach(var line in batch.Lines)
            {
                string raw=line.Text.TrimStart('\uFEFF',' ');
                int end=raw.IndexOf(']'),sep=raw.IndexOf(" > ",StringComparison.Ordinal);
                if(!raw.StartsWith('[')||end<2||sep<=end||raw.Length>1024||
                    !DateTimeOffset.TryParseExact(raw[1..end].Trim(),"yyyy.MM.dd HH:mm:ss",CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var at) ||
                    at>now.AddSeconds(60) || at.Year<2003) continue;
                var body=raw[(sep+3)..].Trim();
                if(body.Contains("message of the day",StringComparison.OrdinalIgnoreCase)) continue;
                foreach(var r in IntelFeed.Parse(body,at,map))
                {
                    slot.Value=at.ToUnixTimeSeconds()/900;
                    system.Value=r.System;
                    enemy.Value=r.Clear?0:1;
                    fleet.Value=!r.Clear&&r.Count>=10?1:0;
                    put.ExecuteNonQuery();
                }
            }
            if(!batch.More) break;
        }
        checkpoint.CommandText="INSERT OR REPLACE INTO cursors VALUES($c,$id,$offset,$enc,$hash,$drop)";
        checkpoint.Parameters.AddWithValue("$offset",cursor.Offset);
        checkpoint.Parameters.AddWithValue("$enc",cursor.Encoding);
        checkpoint.Parameters.AddWithValue("$hash",Digest(cursor.Anchor));
        checkpoint.Parameters.AddWithValue("$drop",cursor.Dropping);
        checkpoint.ExecuteNonQuery();
        tx.Commit();
    }
}
