using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using EveOPreview.Configuration.Implementation;
using Microsoft.Data.Sqlite;

namespace EveOPreview;

[Flags]
internal enum DataPart { Settings=1, Profiles=2, Combat=4, Intel=8, Preferences=3, All=15 }

// Only the small pointer changes at activation. Old generations remain untouched.
internal sealed class UserStore
{
    internal const string Global="EVE-O Preview.settings.json", Profile="EVE-O Preview.json";
    internal const string Combat="logs/Combat.sqlite", IntelDb="logs/IntelHistory.sqlite";
    internal const string Selected="SelectedProfile.json";
    internal static readonly string[] Settings=[Global,"Intel.settings.json","Focus.settings.json"];
    internal static readonly Version Version=typeof(UserStore).Assembly.GetName().Version;
    internal static UserStore Current { get; set; }
    internal string Root { get; }
    internal string App { get; }
    internal bool Portable { get; }
    internal string Data => Path.Combine(Root,Id);
    internal string Backups => Path.Combine(Root,"Backups");
    internal string Id { get; private set; }
    internal string Pending => Path.Combine(Root,"pending.zip");
    internal bool Exists => Id!=null;
    private string Pointer => Path.Combine(Root,"active.txt");
    private static string Stamp => DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff");
    internal UserStore(string app,string local)
    {
        App=Path.GetFullPath(app);
        Portable=File.Exists(Path.Combine(App,"portable.flag"));
        Root=Portable?Path.Combine(App,"UserData"):Path.Combine(local,"EVE-O-Preview-Plus");
        Directory.CreateDirectory(Root);
        if(File.Exists(Pointer))
        {
            Id=File.ReadAllText(Pointer).Trim();
            if(!Guid.TryParseExact(Id,"N",out _) || !Directory.Exists(Data) || !File.Exists(Path.Combine(Data,"schema.json")))
                throw new InvalidDataException("数据指针损坏，已停止启动，原数据保留在 "+Root);
        }
    }

    internal static void Atomic(string file,string text)
    {
        string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllText(tmp,text);
        File.Move(tmp,file,true);
    }

    private static bool Plain(string path) => (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;
    internal static bool HasData(string path) => Directory.Exists(path) &&
        (Settings.Append(Profile).Append(Combat).Append(IntelDb).Any(f=>File.Exists(Path.Combine(path,f))) ||
        Directory.Exists(Path.Combine(path,"Profiles")) && Directory.EnumerateDirectories(Path.Combine(path,"Profiles"))
            .Any(d=>File.Exists(Path.Combine(d,Profile))));

    internal IEnumerable<string> Candidates(string local)
    {
        var list=new List<string>();
        void Check(string path)
        {
            try
            {
                if (!Directory.Exists(path)||!Plain(path)||path.Equals(App,StringComparison.OrdinalIgnoreCase)) return;
                if(HasData(path)) list.Add(path);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        }
        if(!Portable) Check(Path.Combine(local,"Eve-O Preview"));
        try
        {
            if(Directory.GetParent(App) is {} parent)
                foreach(var dir in parent.EnumerateDirectories().Where(d=>d.Name.StartsWith("EVE-O",StringComparison.OrdinalIgnoreCase) ||
                    d.Name.StartsWith("Preview-Plus",StringComparison.OrdinalIgnoreCase) ||
                    File.Exists(Path.Combine(d.FullName,"EVE-O Preview Plus.exe"))).Take(100)) Check(dir.FullName);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(p=>Settings.Append(Combat).Append(IntelDb)
            .Max(f=>File.GetLastWriteTimeUtc(Path.Combine(p,f))));
    }

    private static DataPart Kind(string name)
    {
        if(name==Selected) return DataPart.Profiles;
        if(Settings.Contains(name,StringComparer.OrdinalIgnoreCase)) return DataPart.Settings;
        if(name.Equals(Combat,StringComparison.OrdinalIgnoreCase)) return DataPart.Combat;
        if(name.Equals(IntelDb,StringComparison.OrdinalIgnoreCase)) return DataPart.Intel;
        var parts=name.Split('/');
        if(parts.Length==3 && parts[0]=="Profiles" && ProfileManager.IsValidProfileName(parts[1]) &&
            parts[2]==Profile) return DataPart.Profiles;
        throw new InvalidDataException("备份中含有不支持的文件 "+name);
    }

    private static IEnumerable<(string Key,string Path)> Files(string root)
    {
        foreach(var key in Settings.Append(Selected).Append(Combat).Append(IntelDb))
        {
            string path=Path.Combine(root,key);
            if(!File.Exists(path)) continue;
            if(!Plain(path) || !Plain(Path.GetDirectoryName(path))) throw new InvalidDataException("不支持链接文件 "+path);
            yield return (key,path);
        }
        string profiles=Path.Combine(root,"Profiles");
        if(Directory.Exists(profiles) && Plain(profiles))
            foreach(var dir in Directory.EnumerateDirectories(profiles))
            {
                string source=Path.Combine(dir,Profile);
                if(Plain(dir) && File.Exists(source) && Plain(source)) yield return ("Profiles/"+Path.GetFileName(dir)+"/"+Profile,source);
            }
        string legacy=Path.Combine(root,Profile);
        if(File.Exists(legacy) && Plain(legacy) && !File.Exists(Path.Combine(profiles,"Default",Profile)))
            yield return ("Profiles/Default/"+Profile,legacy);
    }

    private static void ValidateConfig(string key,string path)
    {
        if(new FileInfo(path).Length>64*1024*1024) throw new InvalidDataException("配置文件过大 "+key);
        var json=Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(path));
        int max=Kind(key)==DataPart.Profiles?3:1;
        if((int?)json["ConfigVersion"]>max || (int?)json["SchemaVersion"]>1)
            throw new InvalidDataException("配置来自更高版本，请升级程序 "+key);
        if(key.EndsWith("/"+Profile,StringComparison.Ordinal))
            _=json.ToObject<ThumbnailConfiguration>() ?? throw new InvalidDataException("角色配置无效");
        if(key=="Intel.settings.json") _=JsonSerializer.Deserialize<Intel.IntelOptions>(File.ReadAllText(path));
        if(key=="Focus.settings.json") Services.FocusTracker.Validate(File.ReadAllText(path));
    }

    private static SqliteConnection Open(string file,bool read)
    {
        var db=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=file,Pooling=false,
            Mode=read?SqliteOpenMode.ReadOnly:SqliteOpenMode.ReadWriteCreate,DefaultTimeout=5}.ToString());
        db.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="PRAGMA trusted_schema=OFF";
        cmd.ExecuteNonQuery();
        return db;
    }

    private static int Schema(string path)
    {
        using var db=Open(path,true);
        using var cmd=db.CreateCommand();
        cmd.CommandText="PRAGMA user_version";
        int version=Convert.ToInt32(cmd.ExecuteScalar());
        if(version>(Path.GetFileName(path).Equals("Combat.sqlite",StringComparison.OrdinalIgnoreCase)?4:0))
            throw new InvalidDataException("数据库版本较新，请升级程序");
        return version;
    }

    internal static void Snapshot(string from,string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to));
        if(File.Exists(to)) throw new IOException("目标备份已存在");
        using var source=Open(from,true);
        using var dest=Open(to,false);
        source.BackupDatabase(dest);
        using var cmd=dest.CreateCommand();
        cmd.CommandText="PRAGMA quick_check";
        if((string)cmd.ExecuteScalar()!="ok") throw new InvalidDataException("数据库完整性检查失败");
        cmd.CommandText="PRAGMA journal_mode=DELETE";
        cmd.ExecuteScalar();
    }

    private static void Copy(string key,string from,string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to));
        if(Kind(key) is DataPart.Intel or DataPart.Combat)
        {
            Schema(from);
            Snapshot(from,to);
            using var db=Open(to,true);
            using var cmd=db.CreateCommand();
            cmd.CommandText=Kind(key)==DataPart.Combat?"SELECT 1 FROM entries LIMIT 1":"SELECT 1 FROM bins LIMIT 1";
            cmd.ExecuteScalar();
        }
        else
        {
            File.Copy(from,to);
            ValidateConfig(key,to);
        }
    }

    private string Scratch()
    {
        string dir=Path.Combine(Root,"work-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    internal void Export(string source,string destination,DataPart parts)
    {
        if(File.Exists(Path.Combine(source,"schema.json"))) ValidateSchema(source);
        string temp=Scratch();
        try
        {
            int count=0;
            foreach(var (key,path) in Files(source))
                if((parts&Kind(key))!=0) { Copy(key,path,Path.Combine(temp,key)); count++; }
            if(count==0) throw new InvalidDataException("没有找到所选数据，请检查目录和勾选项。");
            string staged=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
            ZipFile.CreateFromDirectory(temp,staged,CompressionLevel.Fastest,false);
            File.Move(staged,destination,false);
        }
        finally { Directory.Delete(temp,true); }
    }

    private void Extract(string archive,string temp,DataPart parts)
    {
        using var zip=ZipFile.OpenRead(archive);
        var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        foreach(var entry in zip.Entries)
        {
            string key=entry.FullName;
            if(key.EndsWith('/') && entry.Length==0) continue;
            var kind=Kind(key);
            if((parts&kind)==0) continue;
            if(!used.Add(key) || used.Count>4096 || entry.Length>16L<<30 || (total+=entry.Length)>32L<<30)
                throw new InvalidDataException("备份文件重复或超过导入限制");
            string path=Path.Combine(temp,key);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            entry.ExtractToFile(path,false);
        }
        if(used.Count==0) throw new InvalidDataException("备份中没有所选内容");
    }

    internal void Queue(string source,DataPart parts)
    {
        if(File.Exists(Pending)) throw new IOException("已有待导入数据，请先重启或取消。");
        if(Directory.Exists(source)) { Export(source,Pending,parts); return; }
        string temp=Scratch();
        try { Extract(source,temp,parts); Export(temp,Pending,parts); }
        finally { Directory.Delete(temp,true); }
    }

    internal void ApplyPending()
    {
        string temp=Scratch();
        try
        {
            Extract(Pending,temp,DataPart.All);
            Activate(temp);
            File.Move(Pending,Path.Combine(Root,"imported-"+Id+".zip"));
        }
        finally { Directory.Delete(temp,true); }
    }

    internal void Activate(string source)
    {
        string next=Guid.NewGuid().ToString("N");
        string dest=Path.Combine(Root,next);
        Directory.CreateDirectory(dest);
        if(source!=null && File.Exists(Path.Combine(source,"schema.json"))) ValidateSchema(source);
        var picked=source==null?new Dictionary<string,string>():Files(source).ToDictionary(x=>x.Key,x=>x.Path,StringComparer.OrdinalIgnoreCase);
        if(source!=null && picked.Count==0) throw new InvalidDataException("未找到可迁移配置或数据库");
        if(Exists)
        {
            ValidateSchema(Data);
            foreach(var (key,path) in Files(Data)) picked.TryAdd(key,path);
        }
        foreach(var pair in picked) Copy(pair.Key,pair.Value,Path.Combine(dest,pair.Key));
        Directory.CreateDirectory(Path.Combine(dest,"Profiles"));
        SeedMap(dest,Exists?Data:source);
        Record(dest);
        if(Exists) Atomic(Path.Combine(Root,"previous.txt"),Id);
        Atomic(Pointer,next);
        Id=next;
    }

    private void SeedMap(string dest,string previous)
    {
        var choices=new[]{App,previous}.Where(x=>x!=null).Select(x=>Path.Combine(x,"StaticData","current.json"))
            .Where(File.Exists).ToList();
        foreach(var file in choices.OrderByDescending(p=>JsonDocument.Parse(File.ReadAllText(p)).RootElement.GetProperty("Build").GetInt64()))
        {
            string content=File.ReadAllText(file);
            using var json=JsonDocument.Parse(content);
            string name=json.RootElement.GetProperty("File").GetString();
            if(name==null || !System.Text.RegularExpressions.Regex.IsMatch(name,@"^sde-[a-zA-Z0-9-]+\.sqlite$")) continue;
            string db=Path.Combine(Path.GetDirectoryName(file),name);
            if(!File.Exists(db)) continue;
            string folder=Path.Combine(dest,"StaticData");
            Directory.CreateDirectory(folder);
            if(!File.Exists(Path.Combine(folder,name))) File.Copy(db,Path.Combine(folder,name));
            Atomic(Path.Combine(folder,"current.json"),content);
            return;
        }
    }

    private static void Record(string path)=>Atomic(Path.Combine(path,"schema.json"),
        JsonSerializer.Serialize(new {Schema=1,Series="Plus",Build=Version.ToString()}));

    private static Version ValidateSchema(string path)
    {
        using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(path,"schema.json")));
        if(doc.RootElement.GetProperty("Schema").GetInt32()!=1) throw new InvalidDataException("数据版本不兼容，已停止写入。");
        var writer=System.Version.Parse(doc.RootElement.GetProperty("Build").GetString());
        if(!doc.RootElement.TryGetProperty("Series",out var series))
        {
            if(writer==new Version(10,1,0,35)) return new Version(0,0);
            throw new InvalidDataException("无法识别旧版数据版本，已停止写入。");
        }
        if(series.GetString()!="Plus") throw new InvalidDataException("数据来源不兼容。");
        if(writer>Version) throw new InvalidDataException("用户数据由更新版本创建，停止写入。请运行相同或更高版本。");
        return writer;
    }

    internal string Previous
    {
        get
        {
            string prev=Path.Combine(Root,"previous.txt");
            if(!File.Exists(prev)) return null;
            string id=File.ReadAllText(prev);
            return Guid.TryParseExact(id,"N",out _) && id!=Id && Directory.Exists(Path.Combine(Root,id))?Path.Combine(Root,id):null;
        }
    }

    internal void Prepare()
    {
        bool upgrade=ValidateSchema(Data)<Version;
        foreach(var (key,path) in Files(Data))
        {
            if(Kind(key) is DataPart.Settings or DataPart.Profiles) ValidateConfig(key,path);
            else if(Schema(path)<(key==Combat?4:0))
            {
                string backup=Path.Combine(Backups,"database-"+Stamp, key);
                Snapshot(path,backup);
            }
        }
        if(upgrade || !Directory.Exists(Backups) || !Directory.EnumerateFiles(Backups,"config-*.zip").Any()) Backup();
        // Commit a new writer version only after the workspace has opened successfully.
        if(!File.Exists(Path.Combine(Data,"StaticData","current.json"))) SeedMap(Data,null);
    }

    internal void ConfirmVersion()
    {
        if(ValidateSchema(Data)<Version) Record(Data);
    }

    internal void Backup()
    {
        if(!Files(Data).Any(x=>(Kind(x.Key)&DataPart.Preferences)!=0)) return;
        Directory.CreateDirectory(Backups);
        Export(Data,Path.Combine(Backups,"config-"+Stamp+".zip"),DataPart.Preferences);
        foreach(var old in Directory.GetFiles(Backups,"config-*.zip")
            .Where(p=>System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(p),@"^config-[0-9]{8}-[0-9]{6}-[0-9]{7}\.zip$"))
            .OrderByDescending(x=>x).Skip(5))
            File.Delete(old);
    }
}
