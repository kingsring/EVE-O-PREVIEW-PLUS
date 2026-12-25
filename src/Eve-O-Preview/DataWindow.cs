using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using EveOPreview.Intel;

namespace EveOPreview;

internal sealed class DataWindow : Window
{
    private readonly UserStore _store;
    private readonly TextBlock _status=Look.Label("",14,"#F6C76F");
    private readonly StackPanel _body=new(){Spacing=10,Margin=new Thickness(22)};
    private CancellationTokenSource _stop=new();
    private readonly CheckBox _settings=Option("全局、频道与高亮",true),_profiles=Option("角色档案与布局",true),
        _combat=Option("战斗历史",false),_intel=Option("敌情历史",false);
    private bool _busy;
    private static CheckBox Option(string text,bool value)=>new(){Content=text,IsChecked=value,Margin=new Thickness(0,0,12,0)};
    private DataPart Selected=>(_settings.IsChecked==true?DataPart.Settings:0)|(_profiles.IsChecked==true?DataPart.Profiles:0)|
        (_combat.IsChecked==true?DataPart.Combat:0)|(_intel.IsChecked==true?DataPart.Intel:0);
    internal static string RestartId;
    private readonly Action<ReleaseUpdate> _install;
    internal void Install(ReleaseUpdate release)=>_install(release);
    internal DataWindow(UserStore store)
    {
        _store=store;
        Title="数据管理与更新 · EVE-O Preview Plus";
        Width=660; Height=706; MinWidth=450; MinHeight=380;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Dark;
        Background=Look.Ink("#101E2C");
        _status.Margin=new Thickness(22,10);
        DockPanel.SetDock(_status,Dock.Bottom);
        Content=new DockPanel { Children={_status,new ScrollViewer { Content=_body }} };
        _body.Children.Add(Look.Label(store.Portable?"便携模式 · UserData":"本机用户数据",22));
        _body.Children.Add(Look.Label(store.Root,13,"#A7C3D9"));
        Closing+=(_,e)=>{ if(_busy) { _stop.Cancel(); e.Cancel=true; } };
    }

    private async void Run(Func<Task> action)
    {
        if(_busy) return;
        if(_stop.IsCancellationRequested) _stop=new();
        _busy=true;
        _body.IsEnabled=false;
        _status.Text="正在处理，请稍候…";
        try { await action(); }
        catch(Exception e) { _status.Text="操作未完成 · "+e.Message; }
        finally { _busy=false; _body.IsEnabled=true; }
    }

    private async Task<string> Folder()
    {
        var items=await StorageProvider.OpenFolderPickerAsync(new(){Title="选择旧版程序或用户数据目录"});
        return items.FirstOrDefault()?.TryGetLocalPath();
    }

    internal void Bootstrap(string local,string error)
    {
        _body.Children.Add(Look.Label(error==null?"首次使用 · 从旧版复制设置和两份历史库，原目录保持不变。":"数据检查失败 · 原始文件已保留",16));
        string[] choices=error==null?_store.Candidates(local).ToArray():
            Directory.Exists(_store.Backups)?Directory.GetFiles(_store.Backups,"config-*.zip").OrderByDescending(x=>x).ToArray():[];
        var picker=new ComboBox {ItemsSource=choices,SelectedIndex=choices.Length>0?0:-1,HorizontalAlignment=HorizontalAlignment.Stretch};
        _body.Children.Add(picker);
        _status.Text=error ?? (choices.Length>0?"已按最近使用时间推荐，请确认来源项目。":"没有发现旧版，可手动选择或全新开始。");
        bool success=false;
        async Task Load(string path)
        {
            await Task.Run(()=>{
                if(error==null) _store.Activate(path);
                else
                {
                    _store.Queue(path,DataPart.Preferences);
                    _store.ApplyPending();
                }
                _store.Prepare();
            });
            success=true;
            _busy=false;
            Close();
        }
        if(choices.Length>0) _body.Children.Add(Look.Button(error==null?"导入并启动":"从选中备份恢复并启动",
            ()=>Run(()=>Load((string)picker.SelectedItem)),true));
        _body.Children.Add(Look.Button("手动选择旧目录",()=>Run(async()=>{
            var path=await Folder();
            if(path!=null) await Load(path); else _status.Text="已取消选择";
        })));
        if(error==null) _body.Children.Add(Look.Button("全新开始（不导入）",()=>Run(()=>Load(null))));
        _body.Children.Add(Look.Button("退出，不更改数据",Close));
        var frame=new DispatcherFrame();
        Closed+=(_,_)=>{ frame.Continue=false; };
        Show();
        Dispatcher.UIThread.PushFrame(frame);
        if(!success) throw new OperationCanceledException();
    }

    internal static void Initialize(UserStore store,string local)
    {
        if(!store.Exists)
        {
            if(UserStore.HasData(store.App)) store.Activate(store.App);
            else { new DataWindow(store).Bootstrap(local,null); return; }
        }
        if(File.Exists(store.Pending))
        {
            try { store.ApplyPending(); }
            catch (Exception e)
            {
                if(!File.Exists(store.Pending)) throw;
                File.Move(store.Pending,Path.Combine(store.Root,"failed-"+Guid.NewGuid().ToString("N")+".zip"));
                Program.ShowStartupError(0,"导入失败，文件已保留。"+e.Message,"数据导入",48);
            }
        }
        try { store.Prepare(); }
        catch(Exception e) when(e is Newtonsoft.Json.JsonException or System.Text.Json.JsonException)
        {
            new DataWindow(store).Bootstrap(local,e.Message);
        }
    }

    internal DataWindow(UserStore store,Action exit):this(store)
    {
        var b=_body.Children;
        void Open(string path)
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
        }
        b.Add(Look.Row(Look.Button("打开当前数据",()=>Open(store.Data)),Look.Button("打开备份",()=>Open(store.Backups)),
            Look.Button("立即备份配置",()=>Run(async()=>{await Task.Run(store.Backup);_status.Text="配置备份完成，自动保留最近 5 份。";}))));
        b.Add(Look.Label("导入与导出",19));
        b.Add(Look.Row(_settings,_profiles,_combat,_intel));
        b.Add(Look.Label("只导入可信来源。选中的同名配置或历史库会在下次启动时替换，不合并数据库。未选项保留，原数据目录保留。备份含私人信息，请勿公开。",13,"#ABC2D9"));
        async Task Queue(string path)
        {
            if(path==null){_status.Text="已取消";return;}
            var parts=Selected;
            await Task.Run(()=>store.Queue(path,parts));
            _status.Text="已验证并暂存，退出后重新启动即可导入。";
        }
        b.Add(Look.Row(Look.Button("导入旧目录",()=>Run(async()=>await Queue(await Folder()))),
            Look.Button("导入或恢复 ZIP",()=>Run(async()=>{
                var result=await StorageProvider.OpenFilePickerAsync(new(){Title="选择本工具导出的备份",FileTypeFilter=[new FilePickerFileType("备份"){Patterns=["*.zip"]}]});
                await Queue(result.FirstOrDefault()?.TryGetLocalPath());
            })),Look.Button("取消待导入",()=>Run(()=>{
                if(File.Exists(store.Pending)) File.Move(store.Pending,Path.Combine(store.Root,"cancelled-"+Guid.NewGuid().ToString("N")+".zip"));
                _status.Text="当前没有待导入任务";return Task.CompletedTask;
            }))));
        if(store.Previous is {} previous)
            b.Add(Look.Button("从上一次导入前的副本恢复选中数据",()=>Run(()=>Queue(previous))));
        b.Add(Look.Button("导出选中数据到新 ZIP",()=>Run(async()=>{
            var result=await StorageProvider.SaveFilePickerAsync(new(){SuggestedFileName=$"EVE-Backup-{DateTime.Now:yyyyMMdd-HHmmss}.zip",DefaultExtension="zip"});
            string path=result?.TryGetLocalPath();
            if(path==null){_status.Text="已取消";return;}
            if(File.Exists(path)) throw new IOException("请使用新的备份文件名，避免覆盖已有备份。");
            var parts=Selected;
            await Task.Run(()=>store.Export(store.Data,path,parts));
            _status.Text="导出完成 · "+path;
        }),true));
        b.Add(Look.Label("版本更新 · "+UserStore.Version.ToString(3),19));
        var update=Look.Label("从 GitHub 官方项目检查正式发行版本。下载后校验 SHA-256 和启动自检。",13,"#ABC2D9");
        ReleaseUpdate release=null;
        _install=chosen=>Run(async()=>{
            var verified=await ReleaseUpdate.Check(_stop.Token);
            if(verified.Tag!=chosen.Tag || verified.Digest!=chosen.Digest || !verified.Newer)
                throw new InvalidDataException("发行信息已变化，请重新检查。");
            var progress=new Progress<string>(text=>_status.Text=text);
            string id=await verified.Stage(progress,_stop.Token);
            await Task.Run(store.Backup);
            RestartId=id;
            _status.Text="新版已就绪，退出后切换版本。";
            _busy=false;
            Close();
            exit();
        });
        var download=Look.Button("下载并更新",()=>Install(release),true);
        download.IsEnabled=false;
        b.Add(update);
        b.Add(Look.Row(Look.Button("检查更新",()=>Run(async()=>{
            download.IsEnabled=false;
            release=await ReleaseUpdate.Check(_stop.Token);
            update.Text=$"{release.Tag} · {release.Name} · {release.Size/1048576.0:F1} MB";
            download.IsEnabled=release.Newer;
            _status.Text=release.Newer?"发现新版，请保存未应用的设置后继续。":"没有可自动安装的更高版本。旧式标签请查看发行页。";
        })),download,Look.Button("发行页",()=>Process.Start(new ProcessStartInfo(ReleaseUpdate.Releases){UseShellExecute=true}))));
        if(File.Exists(store.Pending)) _status.Text="有待导入的数据，下次启动时应用。";
    }
}
