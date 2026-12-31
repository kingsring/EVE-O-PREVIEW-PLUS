using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using EveOPreview.UI;

namespace EveOPreview.ConfigurationSync;

internal sealed record SyncPair(byte[] User, byte[] Character)
{
    public string Digest => Convert.ToHexString(SHA256.HashData(User)) + Convert.ToHexString(SHA256.HashData(Character));
    public void Verify(SyncParts parts)
    {
        if (parts != SyncParts.Layout) new BlueSettings(User).Require(true);
        new BlueSettings(Character).Require(false);
    }

    public SyncPair MergeInto(SyncPair target, SyncParts parts, bool skipUser)
    {
        bool overview = parts.HasFlag(SyncParts.Overview), layout = parts.HasFlag(SyncParts.Layout), full = parts == SyncParts.All;
        long stamp = DateTime.UtcNow.ToFileTimeUtc();
        var account = skipUser || parts == SyncParts.Layout ? target.User :
            BlueSettings.Merge(User, target.User, true, overview, layout, full, stamp);
        var character = BlueSettings.Merge(Character, target.Character, false, overview, layout, full, stamp);
        return new(account, character);
    }
}

internal sealed class SyncFiles(string directory, long user, long character)
{
    public string User => Path.Combine(directory, $"core_user_{user}.dat");
    public string Character => Path.Combine(directory, $"core_char_{character}.dat");

    public static bool Ordinary(string path) => !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    public static byte[] Read(string file)
    {
        if (!Ordinary(file)) throw new InvalidDataException("无法处理链接文件。");
        using var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (reader.Length is < 6 or > BlueSettings.Limit) throw new InvalidDataException("配置文件长度异常。");
        var data = new byte[reader.Length];
        reader.ReadExactly(data);
        return data;
    }

    public SyncPair Load() => new(Read(User), Read(Character));

    public static void Atomic(string path, byte[] bytes)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Durable(temp, bytes);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    private static void Durable(string path, byte[] bytes)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes);
        file.Flush(true);
    }

    public void Commit(SyncPair before, SyncPair after, Func<bool> safe)
    {
        var changes = new[] { (Path: User, Old: before.User, New: after.User),
                              (Path: Character, Old: before.Character, New: after.Character) }
            .Where(x => !x.Old.SequenceEqual(x.New)).ToArray();
        var suffix = ".preview-" + Guid.NewGuid().ToString("N");
        var written = new Stack<(string Path, byte[] New)>();
        bool rollbackFailed = false;
        try
        {
            foreach (var x in changes) Durable(x.Path + suffix, x.New);
            foreach (var x in changes)
            {
                if (!safe() || !Read(x.Path).SequenceEqual(x.Old)) throw Changed();
                File.Replace(x.Path + suffix, x.Path, x.Path + suffix + ".previous");
                written.Push((x.Path, x.New));
                if (!Read(x.Path + suffix + ".previous").SequenceEqual(x.Old) ||
                    !Read(x.Path).SequenceEqual(x.New)) throw Changed();
            }
        }
        catch
        {
            while (written.TryPop(out var x))
            {
                try
                {
                    if (Read(x.Path).SequenceEqual(x.New)) File.Replace(x.Path + suffix + ".previous", x.Path, null);
                    else rollbackFailed = true;
                }
                catch { rollbackFailed = true; }
            }
            if (rollbackFailed) throw new IOException("配置发生并发写入，请检查备份和 .previous 文件。");
            throw;
        }
        finally
        {
            foreach (var x in changes)
            {
                File.Delete(x.Path + suffix);
                if (!rollbackFailed) File.Delete(x.Path + suffix + ".previous");
            }
        }
    }

    private static InvalidDataException Changed() => new("客户端状态或配置发生变化，请重新检查后重试。");
}
