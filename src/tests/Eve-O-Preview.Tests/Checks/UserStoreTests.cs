using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xunit;

namespace EveOPreview.Tests.Checks;

public sealed class UserStoreTests : IDisposable
{
    private readonly string root=Directory.CreateTempSubdirectory("eve-data-").FullName;
    private string App=>Path.Combine(root,"EVE-O Preview-new");
    private string Local=>Path.Combine(root,"Local");
    private string Legacy=>Path.Combine(root,"EVE-O Preview-old");
    private static void Write(string dir,string key,string text)
    {
        var file=Path.Combine(dir,key);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file,text);
    }
    private static string Profile=>"Profiles/Default/"+UserStore.Profile;
    public UserStoreTests()
    {
        Directory.CreateDirectory(App);
        Write(Legacy,Profile,"{\"ConfigVersion\":3}");
        Write(Legacy,"Intel.settings.json","{\"Channel\":\"Example\"}");
        Write(Legacy,"Focus.settings.json","{\"Enabled\":true}");
        Write(Legacy,UserStore.Global,"{\"Theme\":\"Dark\"}");
    }
    [Fact]
    public void NotesArePlainText()
    {
        Assert.Equal("Changes\nRadar and guide",UpdateMonitor.PlainNotes("## Changes\n**Radar** and [guide](https://example.org)"));
    }

    [Fact]
    public void UpdateScheduleHandlesRestartAndClockRollback()
    {
        var now=DateTimeOffset.UtcNow;
        Assert.Equal(TimeSpan.Zero,UpdateMonitor.Remaining(null,now));
        Assert.Equal(TimeSpan.FromHours(22),UpdateMonitor.Remaining(now.AddHours(-2),now));
        Assert.Equal(TimeSpan.Zero,UpdateMonitor.Remaining(now.AddDays(-1),now));
        Assert.Equal(TimeSpan.Zero,UpdateMonitor.Remaining(now.AddHours(1),now));
    }

    [Fact]
    public void IndependentSeriesPreservesLegacyProfile()
    {
        var store=new UserStore(App,Local);
        store.Activate(Legacy);
        Write(store.Data,"schema.json",JsonSerializer.Serialize(new {Schema=1,Build="10.1.0.35"}));
        store.Prepare();
        store.ConfirmVersion();
        Assert.Contains("Plus",File.ReadAllText(Path.Combine(store.Data,"schema.json")));
        Assert.Equal(File.ReadAllText(Path.Combine(Legacy,Profile)),File.ReadAllText(Path.Combine(store.Data,Profile)));
        Write(store.Data,"schema.json",JsonSerializer.Serialize(new {Schema=1,Series="Plus",Build="99.0.0.0"}));
        Assert.Throws<InvalidDataException>(()=>store.Prepare());
    }

    [Fact]
    public void RehearseMigrationFromReadOnlySource()
    {
        if(Environment.GetEnvironmentVariable("EVE_MIGRATION_FIXTURE") is not {} source) return;
        var store=new UserStore(App,Local);
        store.Activate(source);
        store.Prepare();
        foreach(string key in UserStore.Settings.Append(Profile).Where(k=>File.Exists(Path.Combine(source,k))))
            Assert.True(File.ReadAllBytes(Path.Combine(source,key)).SequenceEqual(File.ReadAllBytes(Path.Combine(store.Data,key))));
        foreach(var (name,table) in new[]{(UserStore.Combat,"entries"),(UserStore.IntelDb,"bins")})
        {
            long Count(string dir)
            {
                using var db=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=Path.Combine(dir,name),
                    Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
                db.Open();
                using var cmd=db.CreateCommand();
                cmd.CommandText="SELECT COUNT(*) FROM "+table;
                return Convert.ToInt64(cmd.ExecuteScalar());
            }
            Assert.Equal(Count(source),Count(store.Data));
        }
        Assert.True(File.Exists(Path.Combine(store.Data,"StaticData","current.json")));
        Assert.Equal(store.Data,new UserStore(Path.Combine(root,"moved"),Local).Data);
    }

    [Fact]
    public void DetectMigrateMoveAndIsolatePortable()
    {
        var store=new UserStore(App,Local);
        Assert.Contains(Legacy,store.Candidates(Local));
        store.Activate(Legacy);
        store.Prepare();
        var moved=new UserStore(Path.Combine(root,"latest"),Local);
        Assert.Equal(store.Data,moved.Data);
        foreach(var name in UserStore.Settings.Append(Profile))
            Assert.Equal(File.ReadAllText(Path.Combine(Legacy,name)),File.ReadAllText(Path.Combine(moved.Data,name)));
        Write(App,"portable.flag","");
        var isolated=new UserStore(App,Local);
        Assert.True(isolated.Portable);
        Assert.False(isolated.Exists);
        isolated.Activate(null);
        Assert.NotEqual(store.Data,isolated.Data);
        Assert.True(File.Exists(Path.Combine(store.Data,Profile)));
    }

    [Fact]
    public void ImportedDatabasesIncludeCommittedWalAndPreserveUnselectedHistory()
    {
        Directory.CreateDirectory(Path.Combine(Legacy,"logs"));
        using var db=new SqliteConnection("Data Source="+Path.Combine(Legacy,UserStore.Combat)+";Pooling=False");
        db.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="PRAGMA journal_mode=WAL; CREATE TABLE entries(id INTEGER); INSERT INTO entries VALUES (23);";
        cmd.ExecuteNonQuery();
        using var intel=new SqliteConnection("Data Source="+Path.Combine(Legacy,UserStore.IntelDb)+";Pooling=False");
        intel.Open();
        using var insert=intel.CreateCommand();
        insert.CommandText="CREATE TABLE bins(id INTEGER); INSERT INTO bins VALUES (55);";
        insert.ExecuteNonQuery();
        var store=new UserStore(App,Local);
        store.Activate(Legacy);
        store.Prepare();
        Assert.Single(Directory.GetFiles(store.Backups,"Combat.sqlite",SearchOption.AllDirectories));
        string old=store.Data;
        string file=Path.Combine(root,"preferences.zip");
        store.Export(old,file,DataPart.Preferences);
        using(var archive=ZipFile.OpenRead(file)) Assert.All(archive.Entries,e=>Assert.EndsWith(".json",e.FullName));
        Write(old,"Intel.settings.json","{\"Channel\":\"Changed\"}");
        store.Queue(file,DataPart.Settings);
        Assert.Equal(old,store.Data);
        store.ApplyPending();
        Assert.NotEqual(old,store.Data);
        Assert.Contains("Changed",File.ReadAllText(Path.Combine(old,"Intel.settings.json")));
        Assert.Contains("Example",File.ReadAllText(Path.Combine(store.Data,"Intel.settings.json")));
        foreach(var (name,table,id) in new[]{(UserStore.Combat,"entries",23),(UserStore.IntelDb,"bins",55)})
        {
            using var snapshot=new SqliteConnection("Data Source="+Path.Combine(store.Data,name)+";Pooling=False");
            snapshot.Open();
            using var query=snapshot.CreateCommand();
            query.CommandText="SELECT id FROM "+table;
            Assert.Equal(id,Convert.ToInt32(query.ExecuteScalar()));
        }
    }

    [Fact]
    public void DamagedOrNewerInputsCannotReplaceActiveStore()
    {
        var store=new UserStore(App,Local);
        store.Activate(Legacy);
        var id=store.Id;
        for(int n=0;n<7;n++) store.Backup();
        Assert.Equal(5,Directory.GetFiles(store.Backups,"config-*.zip").Length);
        Write(Legacy,Profile,"{\"ConfigVersion\":999}");
        Assert.Throws<InvalidDataException>(()=>store.Activate(Legacy));
        Write(Legacy,Profile,"{");
        Assert.ThrowsAny<Exception>(()=>store.Activate(Legacy));
        var path=Path.Combine(root,"attack.zip");
        using(var zip=ZipFile.Open(path,ZipArchiveMode.Create)) zip.CreateEntry("../settings.json");
        Assert.Throws<InvalidDataException>(()=>store.Queue(path,DataPart.All));
        Assert.False(File.Exists(store.Pending));
        Assert.Equal(id,new UserStore(App,Local).Id);
        Write(store.Data,Profile,"{");
        store.Queue(Directory.GetFiles(store.Backups,"config-*.zip").First(),DataPart.Preferences);
        store.ApplyPending();
        store.Prepare();
        Assert.Equal("{\"ConfigVersion\":3}",File.ReadAllText(Path.Combine(store.Data,Profile)));
    }

    [Fact]
    public void CheckUpdateDigestAndBlockTraversal()
    {
        var path=Path.Combine(root,"release.zip");
        using(var zip=ZipFile.Open(path,ZipArchiveMode.Create)) zip.CreateEntry("EVE-O Preview Plus/../bad.exe");
        var hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        var release=ReleaseUpdate.Parse(JsonSerializer.Serialize(new {tag_name="plus-v99.0.0",assets=new[]{
            new {name="EVE-O-Preview-Plus-Windows-x64-Clean.zip",digest="sha256:"+hash,size=new FileInfo(path).Length}}}));
        Assert.True(release.Newer);
        Assert.Equal(new Version(99,0,0,0),release.Target);
        Assert.False((release with {Tag="v10.1.0.35"}).Newer);
        Assert.False((release with {Tag="intel-old"}).Newer);
        Assert.Throws<InvalidDataException>(()=>release.Extract(path,App));
        Assert.Throws<InvalidDataException>(()=>(release with {Digest=new string('0',64)}).Extract(path,App));
        Assert.False(File.Exists(Path.Combine(root,"bad.exe")));
    }
    public void Dispose()=>Directory.Delete(root,true);
}
