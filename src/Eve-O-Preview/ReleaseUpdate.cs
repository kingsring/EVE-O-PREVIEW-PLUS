using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace EveOPreview;

internal sealed record ReleaseUpdate(string Tag,string Name,long Size,string Digest)
{
    internal string Notes { get; init; } = "";
    internal const string Exe="EVE-O Preview Plus.exe";
    private const string Repo="kingsring/EVE-O-PREVIEW-PLUS";
    internal const string Releases="https://github.com/"+Repo+"/releases/latest";
    private static readonly HttpClient Http=new() {Timeout=TimeSpan.FromMinutes(30),MaxResponseContentBufferSize=4*1024*1024};
    static ReleaseUpdate() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("EVE-O-Preview-Plus/"+UserStore.Version);
    internal static string Install => Path.GetDirectoryName(Environment.ProcessPath);
    internal static string Base(string dir) =>
        Path.GetFileName(Path.GetDirectoryName(dir))==".eve-versions" && Guid.TryParseExact(Path.GetFileName(dir),"N",out _)
        ? Directory.GetParent(dir).Parent.FullName : dir;
    private static string Versions=>Path.Combine(Base(Install),".eve-versions");
    private static string Active=>Path.Combine(Versions,"active.txt");
    private static string Trial=>Path.Combine(Versions,"trial.txt");
    private static string PathFor(string id)=>Path.Combine(Versions,id,Exe);
    internal static ReleaseUpdate Parse(string json)
    {
        using var doc=JsonDocument.Parse(json);
        var obj=doc.RootElement;
        var tag=obj.GetProperty("tag_name").GetString();
        if(!Regex.IsMatch(tag,@"^[a-zA-Z0-9][a-zA-Z0-9._-]*$")) throw new InvalidDataException("版本标签不受支持");
        foreach(var a in obj.GetProperty("assets").EnumerateArray())
        {
            var name=a.GetProperty("name").GetString();
            if(!Regex.IsMatch(name,@"^EVE-O-Preview-Plus-[a-zA-Z0-9._-]*x64[a-zA-Z0-9._-]*\.zip$",RegexOptions.IgnoreCase)) continue;
            if(!a.TryGetProperty("digest",out var digest) || !Regex.IsMatch(digest.GetString()??"","^sha256:[0-9a-f]{64}$"))
                throw new InvalidDataException("GitHub 未提供 SHA-256，已停止自动更新");
            long size=a.GetProperty("size").GetInt64();
            if(size<=0 || size>1024L*1024*1024) throw new InvalidDataException("发行包大小异常");
            return new(tag,name,size,digest.GetString()[7..]) { Notes=obj.TryGetProperty("body",out var body)?body.GetString()??"":"" };
        }
        throw new InvalidDataException("没有找到 Windows x64 发行包");
    }
    internal static async Task<ReleaseUpdate> Check(CancellationToken ct) =>
        Parse(await Http.GetStringAsync("https://api.github.com/repos/"+Repo+"/releases/latest",ct));

    internal Version Target => Regex.Match(Tag,@"^plus-v(\d+\.\d+\.\d+)$") is { Success:true } match &&
        Version.TryParse(match.Groups[1].Value+".0",out var v) ? v : null;
    internal bool Newer => Target>UserStore.Version;

    internal async Task<string> Stage(IProgress<string> progress,CancellationToken ct)
    {
        if(!Newer) throw new InvalidOperationException("没有已确认的更高版本");
        string id=Guid.NewGuid().ToString("N"), dest=Path.Combine(Versions,id);
        Directory.CreateDirectory(dest);
        string file=Path.Combine(dest,"download.tmp");
        using var res=await Http.GetAsync("https://github.com/"+Repo+"/releases/download/"+Tag+"/"+Name,
            HttpCompletionOption.ResponseHeadersRead,ct);
        res.EnsureSuccessStatusCode();
        if(res.RequestMessage.RequestUri.Scheme!="https") throw new InvalidDataException("下载地址无效");
        using(var input=await res.Content.ReadAsStreamAsync(ct))
        using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true))
        {
            byte[] buffer=new byte[131072];
            int count,percent=-1;
            while((count=await input.ReadAsync(buffer,ct))>0)
            {
                if(output.Position+count>Size) throw new InvalidDataException("下载长度错误");
                await output.WriteAsync(buffer.AsMemory(0,count),ct);
                int done=(int)(output.Position*100/Size);
                if(done!=percent) progress.Report($"下载中 {percent=done}%");
            }
        }
        progress.Report("正在核对 GitHub SHA-256 并测试新版本…");
        await Task.Run(()=>Extract(file,dest),ct);
        File.Delete(file);
        var exe=PathFor(id);
        if(!Version.TryParse(FileVersionInfo.GetVersionInfo(Path.Combine(dest,"EVE-O Preview Plus.dll")).FileVersion,out var ver)
            || ver<=UserStore.Version || ver!=Target)
            throw new InvalidDataException("版本号不匹配，未切换");
        using var check=Start(exe,"--validate-workspace");
        await check.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromMinutes(2),ct);
        if(check.ExitCode!=0) throw new InvalidOperationException("新版本自检失败，仍使用当前版本");
        return id;
    }

    internal void Extract(string file,string dest)
    {
        using(var stream=File.OpenRead(file))
            if(stream.Length!=Size || !Convert.ToHexString(SHA256.HashData(stream)).Equals(Digest,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("校验失败，未执行任何更新文件");
        using var zip=ZipFile.OpenRead(file);
        const string prefix="EVE-O Preview Plus/";
        long total=0;
        foreach(var entry in zip.Entries)
        {
            if(!entry.FullName.StartsWith(prefix,StringComparison.Ordinal)) throw new InvalidDataException("发行包格式错误");
            var key=entry.FullName[prefix.Length..];
            if(key.EndsWith('/') || key=="") continue;
            if(key.Split('/').Any(x=>!Configuration.Implementation.ProfileManager.IsValidProfileName(x)) ||
                (total+=entry.Length)>3L*1024*1024*1024 || key.Equals("portable.flag",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("发行包路径或大小异常");
            string target=Path.GetFullPath(Path.Combine(dest,key));
            if(!target.StartsWith(Path.GetFullPath(dest)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("发行包路径越界");
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            entry.ExtractToFile(target,false);
        }
        if(!File.Exists(Path.Combine(dest,Exe))) throw new InvalidDataException("缺少主程序");
    }

    internal static Process Start(string path,params string[] args)
    {
        var info=new ProcessStartInfo(path) { UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(path) };
        foreach(var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info);
    }

    // Keep the original executable as a stable, portable entry point.
    internal static bool Forward(string[] args)
    {
        if(args.Length==3 && args[0]=="--finish-update" && int.TryParse(args[1],out var pid))
        {
            string trial=args[2];
            if(!Guid.TryParseExact(trial,"N",out _) || !File.Exists(Trial) || File.ReadAllText(Trial)!=trial) return true;
            try { using var parent=Process.GetProcessById(pid); if(!parent.WaitForExit(120000)) return true; }
            catch(ArgumentException) { }
            try
            {
                using var child=Start(PathFor(trial));
                while(!child.WaitForExit(500))
                    if(!File.Exists(Trial) || File.ReadAllText(Trial)!=trial) return true;
                if(!File.Exists(Trial)) return true;
            }
            catch(Exception e) { Program.ShowStartupError(0,e.Message,"新版启动失败，返回上一个版本",48); }
            if(File.Exists(Trial) && File.ReadAllText(Trial)==trial)
            {
                File.Delete(Trial);
                Start(Environment.ProcessPath);
            }
            return true;
        }
        if(!File.Exists(Active) || Base(Install)!=Install) return false;
        string id=File.ReadAllText(Active);
        if(!Guid.TryParseExact(id,"N",out _) || !File.Exists(PathFor(id))) return false;
        Start(PathFor(id),args);
        return true;
    }

    internal static void Restart(string id)
    {
        if(!Guid.TryParseExact(id,"N",out _)) throw new InvalidDataException();
        UserStore.Atomic(Trial,id);
        Start(Environment.ProcessPath,"--finish-update",Environment.ProcessId.ToString(),id);
    }

    internal static void Ready()
    {
        if(Base(Install)==Install || !File.Exists(Trial)) return;
        string id=File.ReadAllText(Trial);
        if(!Guid.TryParseExact(id,"N",out _) || Path.GetFileName(Install)!=id) return;
        try
        {
            UserStore.Atomic(Active,id);
            File.Delete(Trial);
        }
        catch(IOException e) { Serilog.Log.Warning(e,"Could not switch version pointer"); }
    }
}
