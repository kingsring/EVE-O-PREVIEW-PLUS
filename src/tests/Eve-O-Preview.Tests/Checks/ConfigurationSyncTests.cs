using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using EveOPreview.ConfigurationSync;
using EveOPreview.UI;
using Xunit;

namespace EveOPreview.Tests.Checks;

public sealed class ConfigurationSyncTests
{
    private static readonly SyncRole Pilot = new("test","Demo","Pilot",101,201);

    [Theory]
    [InlineData(SyncClient.Selecting, true, true, false)]
    [InlineData(SyncClient.Returning, true, true, false)]
    [InlineData(SyncClient.Saving, true, false, false)]
    [InlineData(SyncClient.Closed, true, true, true)]
    [InlineData(SyncClient.Closed, false, false, false)]
    [InlineData(SyncClient.InGame, true, false, false)]
    [InlineData(SyncClient.Unknown, true, false, false)]
    public void WritesRespectFileScope(SyncClient client, bool stable, bool layout, bool account)
    {
        var c = new SyncCandidate(Pilot,client,default,stable);
        Assert.Equal(layout,c.Wait(SyncParts.Layout) == "");
        foreach (var scope in new[]{SyncParts.All,SyncParts.Overview,SyncParts.Layout | SyncParts.Overview})
            Assert.Equal(account,c.Wait(scope) == "");
    }

    // Two stamped fields and a string shared across dictionary sections.
    private static byte[] Stream(bool inline, bool account, byte marker, byte keep, long stamp)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        void Key(string name, bool shared = false)
        {
            w.Write((byte)(shared ? 83 : 19));
            w.Write((byte)name.Length);
            w.Write(Encoding.UTF8.GetBytes(name));
        }
        void Field(byte value, long time)
        {
            w.Write(new byte[]{22,1,44,47,8});
            w.Write(time);
            w.Write((byte)6);
            w.Write(value);
        }
        w.Write(inline ? new byte[]{125,1} : new byte[]{126,1,0,0,0});
        w.Write(new byte[]{22,2});
        Field(marker,stamp); Key("key",true); Key(account ? "overview" : "windows");
        Field(keep,1); w.Write((byte)27); w.Write((byte)(inline ? 0 : 1)); Key("other");
        if (!inline) w.Write(1);
        return stream.ToArray();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void MergeRebuildsSharedSlotsAcrossStreamVersions(bool sourceInline, bool targetInline)
    {
        foreach (bool account in new[]{false,true})
        {
            byte[] source = Stream(sourceInline,account,5,8,10);
            byte[] target = Stream(targetInline,account,7,9,20);
            var result = BlueSettings.Merge(source,target,account,account,!account,false,30);
            Assert.Equal(result,new BlueSettings(result).Encode());
            Assert.Equal(target[0],result[0]);
            Assert.True(result.AsSpan().IndexOf(new byte[]{6,5}) >= 0);
            Assert.True(result.AsSpan().IndexOf(new byte[]{6,9}) >= 0);
            Assert.True(result.AsSpan().IndexOf(new byte[]{6,8}) < 0);
            Assert.True(result.AsSpan().IndexOf(BitConverter.GetBytes(30L)) >= 0);
        }
    }

    [Fact]
    public void RefuseTruncatedDataAndUnresolvedReferences()
    {
        Assert.Throws<InvalidDataException>(() => new BlueSettings([125,1,22,1,27,0,1]));
        var raw = Stream(false,false,1,2,3);
        Assert.Throws<InvalidDataException>(() => new BlueSettings(raw[..^4]));
        Assert.Throws<InvalidDataException>(() => new BlueSettings(raw).Require(true));
    }

    [Fact]
    public async Task MultipleProfilesWriteOnlyTheSelectedPairAndRestoreToTheSameProfile()
    {
        var root = Directory.CreateTempSubdirectory("preview-profiles-");
        try
        {
            var target = Pilot with { Character=102, Account=202, Name="Target", Profile="第二套" };
            var roles = new[] { Pilot, target, Pilot with { Profile=target.Profile }, target with { Profile=Pilot.Profile } };
            SyncFiles Pair(SyncRole role) => new(Path.Combine(root.FullName,role.Install,"settings_"+role.Profile),
                role.Account,role.Character);
            for (int i = 0; i < roles.Length; i++)
            {
                var pair = Pair(roles[i]);
                Directory.CreateDirectory(Path.GetDirectoryName(pair.User)!);
                File.WriteAllBytes(pair.User,Stream(false,true,(byte)(10+i),8,2));
                File.WriteAllBytes(pair.Character,Stream(true,false,(byte)(20+i),9,2));
            }
            var before = roles.ToDictionary(r=>r,r=>Pair(r).Load());
            var known = roles.Take(2).Select(r=>new SyncIdentity(r.Name,r.Character,r.Account)).ToArray();
            long now = 0;
            using var service = new SettingsSyncService(root.FullName,Path.Combine(root.FullName,"vault"),
                ()=>new(known,[]),()=>now,false);
            var initial = await service.ReadAsync();
            Assert.Empty(initial.Scope);
            Assert.Equal(4,initial.Candidates.Length);
            Assert.All(roles,r=>Assert.Contains(initial.Candidates,c=>c.Role == r));
            now += 4000;
            var plan = new SyncPlan(Guid.Empty,"two profiles",Pilot,[target],SyncParts.Layout);
            var synced = await service.RunAsync(new(SyncAction.Start,Plan:plan));
            Assert.Equal(SyncStep.Done,Assert.Single(Assert.Single(synced.Jobs).Targets).Step);
            var backup = Assert.Single(synced.Backups);
            Assert.Equal(target,backup.Role);
            Assert.Equal(before[target].Digest,backup.Digest);
            Assert.Equal(before[target].User,Pair(target).Load().User);
            Assert.True(Pair(target).Load().Character.AsSpan().IndexOf(new byte[]{6,20}) >= 0);
            Assert.All(roles.Where(r=>r!=target),r=>Assert.Equal(before[r].Digest,Pair(r).Load().Digest));
            await service.ReadAsync();
            now += 4000;
            var restored = await service.RunAsync(new(SyncAction.Restore,backup.Id,Full:true));
            Assert.Equal(SyncStep.Done,Assert.Single(restored.Jobs[0].Targets).Step);
            Assert.All(roles,r=>Assert.Equal(before[r].Digest,Pair(r).Load().Digest));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task QueuedJobRetainsScopeAndCancelsWithoutChangingEitherFile()
    {
        var root = Directory.CreateTempSubdirectory("preview-sync-");
        try
        {
            string vault = Path.Combine(root.FullName,"vault");
            string folder = Directory.CreateDirectory(Path.Combine(root.FullName,"test","settings_Demo")).FullName;
            var target = Pilot with { Character=102,Account=202,Name="Target" };
            var known = new[]{Pilot,target}.Select(r=>new SyncIdentity(r.Name,r.Character,r.Account)).ToArray();
            foreach (var r in known)
            {
                var files = new SyncFiles(folder,r.Account,r.Character);
                File.WriteAllBytes(files.User,Stream(false,true,(byte)r.Account,6,2));
                File.WriteAllBytes(files.Character,Stream(true,false,(byte)r.Character,7,2));
            }
            var dest = new SyncFiles(folder,target.Account,target.Character);
            string before = dest.Load().Digest;
            long now = 0;
            SyncObservation observation = new(known,[new(17,10,target.Account,"EVE - Target")]);
            using (var scoped = new SettingsSyncService(root.FullName,vault,()=>observation,()=>now,false,"OnlyThisProfile"))
            {
                var hidden = await scoped.ReadAsync();
                Assert.Empty(hidden.Candidates);
                Assert.Equal("OnlyThisProfile",hidden.Scope);
                var forbidden = new SyncPlan(Guid.Empty,"hidden",Pilot,[target],SyncParts.All);
                await Assert.ThrowsAsync<InvalidDataException>(()=>scoped.RunAsync(new(SyncAction.Start,Plan:forbidden)));
                Assert.False(Directory.Exists(vault));
            }
            SettingsSyncService Open() => new(root.FullName,vault,()=>observation,()=>now,false);
            var plan = new SyncPlan(Guid.Empty,"test",Pilot,[target],SyncParts.Overview);
            Guid id;
            using (var service = Open())
            {
                await service.ReadAsync();
                now += 4000;
                var started = await service.RunAsync(new(SyncAction.Start,Plan:plan));
                id = Assert.Single(started.Jobs).Id;
                Assert.Equal(SyncStep.Waiting,started.Jobs[0].Targets[0].Step);
                await Assert.ThrowsAsync<InvalidDataException>(()=>service.RunAsync(new(SyncAction.Start,Plan:plan)));
                await service.RunAsync(new(SyncAction.Pause,id));
            }
            using var resumed = Open();
            Assert.True(Assert.Single((await resumed.ReadAsync()).Jobs).Paused);
            await resumed.RunAsync(new(SyncAction.Resume,id));
            observation = new(known,[new(17,10,target.Account,"EVE")]);
            resumed.Pump();
            now += 4000;
            resumed.Pump();
            var state = await resumed.ReadAsync();
            Assert.Equal(SyncClient.Returning,Assert.Single(state.Candidates,c=>c.Role==target).Client);
            Assert.Equal(SyncStep.Waiting,state.Jobs[0].Targets[0].Step);
            await resumed.RunAsync(new(SyncAction.Cancel,id));
            Assert.Equal(before,dest.Load().Digest);
            Assert.Empty(Directory.GetFiles(vault,"*.char"));
            Assert.Empty(Directory.GetFiles(vault,"*.user"));
        }
        finally { root.Delete(true); }
    }
}
