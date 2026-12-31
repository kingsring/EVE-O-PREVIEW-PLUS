//Eve-O Preview Plus is a program designed to deliver quality of life tooling. Primarily but not limited to enabling rapid window foreground and focus changes for the online game Eve Online.
//Copyright (C) 2026  Aura Asuna
//
//This program is free software: you can redistribute it and/or modify
//it under the terms of the GNU General Public License as published by
//the Free Software Foundation, either version 3 of the License, or
//(at your option) any later version.
//
//This program is distributed in the hope that it will be useful,
//but WITHOUT ANY WARRANTY; without even the implied warranty of
//MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
//GNU General Public License for more details.
//
//You should have received a copy of the GNU General Public License
//along with this program.  If not, see <https://www.gnu.org/licenses/>.

using Autofac;
using EveOPreview.Configuration;
using EveOPreview.Configuration.Implementation;
using EveOPreview.Configuration.Interface;
using EveOPreview.Presenters;
using EveOPreview.Services;
using EveOPreview.Services.Implementation;
using EveOPreview.Services.Interface;
using EveOPreview.View;
using EveOPreview.Input;
using MediatR;
using Serilog;
using Serilog.Events;
using System;
using System.Linq;
using System.IO;
using System.Threading;
using Avalonia.Controls.ApplicationLifetimes;
using Autofac.Extensions.DependencyInjection;
using MediatR.Extensions.Autofac.DependencyInjection;
using Avalonia;
using EveOPreview.UI;

namespace EveOPreview
{
    static class Program
    {
        private static string MUTEX_NAME = "EVE-O Preview Plus Single Instance Mutex";

        private static Mutex _singleInstanceMutex;

        /// <summary>The main entry point for the application.</summary>
        [STAThread]
        static void Main(params string[] args)
        {
            if (args.Contains("--validate-desktop"))
            {
                Environment.ExitCode = DesktopValidation.Run(args);
                return;
            }
            if (args.Contains("--validate-workspace"))
            {
                ValidateWorkspace();
                return;
            }

            if (args?.Any(x => x == "--attach-debug-sidecar") == true)
            {
                DebuggerSidecar.RunAsTheSideCar(args);
            }
            else
            {
                if (ReleaseUpdate.Forward(args)) return;
                var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                try
                {
                    UserStore.Current=new UserStore(ReleaseUpdate.Base(ReleaseUpdate.Install),local);
                    SetupLogger(args);
                }
                catch(Exception e) { ShowStartupError(0,e.Message,"无法打开用户目录",16); return; }
                using var logLifetime = Log.Logger as IDisposable;
                ExceptionHandler handler = new ExceptionHandler();
                handler.SetupClrExceptionHandler();
                
                Log.Information("Starting new instance of EVE-O Preview Plus");
                
                // The very usual Mutex-based single-instance screening
                // 'token' variable is used to store reference to the instance Mutex
                // during the app lifetime
                Program._singleInstanceMutex = Program.GetInstanceToken();
                using var instanceToken = _singleInstanceMutex;

                // If it was not possible to acquire the app token then another app instance is already running
                // Nothing to do here
                if (Program._singleInstanceMutex == null)
                {
                    Log.Warning("An existing instance of EVE-O Preview Plus is already running. Exiting.");
                    return;
                }

                
                AppBuilder.Configure<WorkspaceApp>()
                    .UsePlatformDetect()
                    .WithInterFont()
                    .SetupWithClassicDesktopLifetime(args);
                handler.SetupDispatcherExceptionHandler();
                var lifetime = (ClassicDesktopStyleApplicationLifetime)Avalonia.Application.Current.ApplicationLifetime;
                lifetime.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
                try { DataWindow.Initialize(UserStore.Current,local); }
                catch (OperationCanceledException) { return; }
                catch (Exception e)
                {
                    Log.Error(e,"User data preparation failed");
                    ShowStartupError(0,e.Message+"\n原有数据未删除。请检查数据目录或备份。\n"+UserStore.Current.Root,"无法载入用户数据",16);
                    return;
                }
                lifetime.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
                using var inputEvents = new WindowsGlobalPointerInput(Log.Logger);
                using var container = CreateApplicationContainerBuilder(Log.Logger, inputEvents, lifetime).Build();
                // Resolve the presenter before opening so its settings/close callbacks are installed.
                container.Resolve<MainFormPresenter>();
                lifetime.MainWindow = container.Resolve<WorkspaceWindow>();
                
                DebuggerSidecar.LaunchTheSideCar();

                Avalonia.Threading.Dispatcher.UIThread.Post(()=>
                {
                    ReleaseUpdate.Ready();
                    UserStore.Current.ConfirmVersion();
                },Avalonia.Threading.DispatcherPriority.Background);
                lifetime.Start(args);
                if(DataWindow.RestartId!=null) ReleaseUpdate.Restart(DataWindow.RestartId);
            }
        }

        // Run in the actual executable, so the SDK bundle and Costura resolvers are
        // exercised too. No user profiles, single-instance mutex, discovery, input
        // subscriptions, injection, message boxes or debugger sidecar are involved.
        private static void ValidateWorkspace()
        {
            var root = Path.Combine(Path.GetTempPath(), "EveOPreviewStartup-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                AppBuilder.Configure<WorkspaceApp>().UsePlatformDetect().WithInterFont().SetupWithoutStarting();
                using var logger = new LoggerConfiguration().CreateLogger();
                using var inputEvents = new WindowsGlobalPointerInput(logger);
                using var context = new ClassicDesktopStyleApplicationLifetime();
                var builder = CreateApplicationContainerBuilder(logger, inputEvents, context);
                builder.Register(ctx => new ProfileManager(logger, ctx.Resolve<IMediator>(), Path.Combine(root, "Profiles")))
                    .As<IProfileManager>().SingleInstance();
                // Network availability is separate from executable/resource validation.
                builder.RegisterInstance(new ValidationPortraitProvider()).As<IWorkspacePortraitProvider>();
                using var container = builder.Build();
                UserStore.Current=new UserStore(root,root);
                UserStore.Current.Activate(null);
                var live=Environment.GetCommandLineArgs().Contains("--exercise-updates");
                if(live)
                {
                    var preferences=container.Resolve<ApplicationPreferences>();
                    if(!Path.GetFullPath(preferences.FilePath).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Expected isolated settings");
                    string map=Intel.IntelWorker.StaticFile(AppContext.BaseDirectory);
                    string maps=Directory.CreateDirectory(Path.Combine(root,"StaticData")).FullName;
                    File.Copy(map,Path.Combine(maps,Path.GetFileName(map)));
                    File.Copy(Path.Combine(AppContext.BaseDirectory,"StaticData","current.json"),Path.Combine(maps,"current.json"));
                    preferences.SetTheme("Light");
                    preferences.SetLanguage("zh-Hans");
                }
                var form = (WorkspaceWindow)container.Resolve<IMainFormView>();
                form.ShowActivated = false;
                form.Show();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                if (form.TryGetPlatformHandle()?.Handle == IntPtr.Zero)
                    throw new InvalidOperationException("The workspace native window was not created.");
                var workspace = form.Workspace;
                workspace.Measure(new Avalonia.Size(1180, 800));
                workspace.Arrange(new Avalonia.Rect(0, 0, 1180, 800));
                using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(1180, 800));
                bitmap.Render(workspace);
                var buttons=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(workspace).OfType<Avalonia.Controls.Button>().ToArray();
                foreach(var id in new[]{"SettingsSync","Intel","Channels","Risk","Focus","Data","Updates"})
                    if(!buttons.Any(b=>b.Name=="nav-"+id)) throw new InvalidOperationException("Missing navigation: "+id);
                if(live)
                {
                    buttons.Single(b=>b.Name=="nav-Intel").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    if(!Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(workspace).OfType<Intel.RadarPanel>().Any())
                        throw new InvalidOperationException("Radar did not open");
                    var controls=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(workspace).ToList();
                    var input=controls.OfType<Avalonia.Controls.TextBox>().Single(b=>b.Watermark=="中心星系");
                    var locate=controls.OfType<Avalonia.Controls.Button>().Single(b=>b.Content as string=="定位");
                    using var radarTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
                    var probe=new Avalonia.Threading.DispatcherTimer { Interval=TimeSpan.FromMilliseconds(400) };
                    bool ready=false;
                    probe.Tick+=(_,_)=>{
                        if(controls.OfType<Avalonia.Controls.TextBlock>().Any(t=>t.Text?.Contains("范围内")==true))
                        {
                            ready=true;
                            radarTimeout.Cancel();
                            return;
                        }
                        input.Text="Jita";
                        locate.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                    };
                    probe.Start();
                    Avalonia.Threading.Dispatcher.UIThread.MainLoop(radarTimeout.Token);
                    probe.Stop();
                    if(!ready) throw new InvalidOperationException("Map did not load");
                    bitmap.Render(workspace);
                    using var image=File.Open("radar-"+Guid.NewGuid().ToString("N")+".png",FileMode.CreateNew);
                    bitmap.Save(image);
                }
                buttons.Single(b=>b.Name=="nav-Updates").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                if(!Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(workspace).OfType<Avalonia.Controls.Button>().Any(b=>b.Name=="check-now"))
                    throw new InvalidOperationException("Update page did not open");
                bitmap.Render(workspace);
                if(live)
                {
                    using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(36));
                    var poll=new Avalonia.Threading.DispatcherTimer { Interval=TimeSpan.FromMilliseconds(250) };
                    poll.Tick+=(_,_)=>{
                        if(File.Exists(Path.Combine(UserStore.Current.Root,"update-check.json"))) limit.Cancel();
                    };
                    poll.Start();
                    Avalonia.Threading.Dispatcher.UIThread.MainLoop(limit.Token);
                    poll.Stop();
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    bitmap.Render(workspace);
                    using(var output=File.Open("workspace-"+Guid.NewGuid().ToString("N")+".png",FileMode.CreateNew))
                        bitmap.Save(output);
                    if(!File.Exists(Path.Combine(UserStore.Current.Root,"update-check.json")))
                        throw new InvalidOperationException("No update check result");
                }
                form.Dispose();
                Console.WriteLine("Workspace startup validation passed (configuration, native window, UI resources, rendering and disposal).");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Environment.ExitCode = 1;
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }

        private sealed class ValidationPortraitProvider : IWorkspacePortraitProvider
        {
            public System.Threading.Tasks.Task<byte[]> GetCharacterPortraitAsync(long characterId) =>
                System.Threading.Tasks.Task.FromResult<byte[]>(null);
        }

        private static void SetupLogger(params string[] args)
        {
            var isVerbose = args.Contains("--verbose") || args.Contains("-v");
            var minimumLevel = isVerbose ? LogEventLevel.Verbose : LogEventLevel.Information;

            var fileLogger = new LoggerConfiguration()
                .MinimumLevel.Is(minimumLevel)
                .WriteTo.File(Path.Combine(UserStore.Current.Root,"Logs","EVE-O Preview Plus Log-.txt"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 7,
                    fileSizeLimitBytes: 10 * 1024 * 1024,
                    rollOnFileSizeLimit: true,
                    restrictedToMinimumLevel: minimumLevel,
                    outputTemplate: "{Timestamp:HH:mm:ss.fff} [{Level:u3}] {Properties:j} {Message:lj}{NewLine}{Exception}")
                .CreateLogger();

            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Is(minimumLevel)
                .Enrich.FromLogContext()
                .WriteTo.Sink(new EveOPreview.Helper.AsyncLogSink(fileLogger))
                .CreateLogger();

            Log.Logger.Information("Logger initialized. Application arguments: {Arguments}", string.Join(", ", args ?? Array.Empty<string>()));
        }

        [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="MessageBoxW",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
        internal static extern int ShowStartupError(nint owner,string text,string caption,uint flags);

        private static Mutex GetInstanceToken()
        {
            // The code might look overcomplicated here for a single Mutex operation
            // Yet we had already experienced a Windows-level issue
            // where .NET finalizer thread was literally paralyzed by
            // a failed Mutex operation. That did lead to weird OutOfMemory
            // exceptions later
            try
            {
                Mutex.OpenExisting(Program.MUTEX_NAME);
                // if that didn't fail then another instance is already running
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
            catch (Exception)
            {
                Mutex token = new Mutex(true, Program.MUTEX_NAME, out var result);
                return result ? token : null;
            }
        }

        // Keep the production registrations available for isolated startup checks without
        // installing global hooks or selecting the user's profile directory.
        internal static ContainerBuilder CreateApplicationContainerBuilder(ILogger logger, IGlobalPointerInput inputEvents, IClassicDesktopStyleApplicationLifetime context)
        {
            var builder = new ContainerBuilder();
            var assembly = typeof(Program).Assembly;
            
            builder.RegisterInstance(logger).AsImplementedInterfaces().SingleInstance();
            builder.RegisterInstance(inputEvents).AsImplementedInterfaces().SingleInstance();

            // Singleton registration is used for services
            // Low-level services
            builder.RegisterType<WindowsHotkeyService>().As<IHotkeyService>().SingleInstance();
            builder.RegisterType<WindowManager>().As<IWindowManager>().SingleInstance();
            builder.RegisterType<HookService>().As<IHookService>().SingleInstance();
            builder.RegisterType<ProcessMonitor>().As<IProcessMonitor>().SingleInstance();
            builder.RegisterType<CpuAffinityService>().As<ICpuAffinityService>().SingleInstance();

            // MediatR
            MediatR.Mediator.LicenseKey = "Community";
            
            builder.Register(ctx => new AutofacServiceProvider(ctx.Resolve<ILifetimeScope>()))
                .As<IServiceProvider>()
                .InstancePerLifetimeScope();

            var mediatrConfig = MediatR.Extensions.Autofac.DependencyInjection.Builder.MediatRConfigurationBuilder
                .Create("Community", typeof(Program).Assembly)
                .WithAllOpenGenericHandlerTypesRegistered()
                .Build();

            builder.RegisterMediatR(mediatrConfig);

            // Configuration services
            if (UserStore.Current is { Exists:true } store)
                builder.Register(ctx=>new ProfileManager(logger,ctx.Resolve<IMediator>(),Path.Combine(store.Data,"Profiles")))
                    .As<IProfileManager>().SingleInstance();
            else builder.RegisterType<ProfileManager>().As<IProfileManager>().SingleInstance();
            builder.RegisterType<ConfigurationStorage>().As<IConfigurationStorage>().SingleInstance();
            builder.RegisterType<AppConfig>().As<IAppConfig>().SingleInstance();
            builder.RegisterType<ThumbnailConfiguration>().As<IThumbnailConfiguration>().SingleInstance();
            builder.RegisterType<GlobalEvents>().As<IGlobalEvents>().SingleInstance();
            builder.RegisterType<ApplicationPreferences>().AsSelf().SingleInstance();
            builder.Register(c =>
            {
                var identities = c.Resolve<CharacterIdentityCache>();
                var monitor = c.Resolve<IProcessMonitor>();
                var scope = ConfigurationSync.SettingsSyncService.TestProfile;
                var store = scope == null ? Path.Combine(Path.GetDirectoryName(identities.FilePath), "..", "ConfigurationSync")
                    : Path.Combine(AppContext.BaseDirectory, "ConfigurationSync.Test");
                var installations = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CCP", "EVE");
                if (Environment.GetCommandLineArgs().Contains("--validate-workspace"))
                {
                    installations = Path.Combine(Path.GetDirectoryName(identities.FilePath), "EmptyInstallations");
                    store = Path.Combine(Path.GetDirectoryName(identities.FilePath), "EmptySyncStore");
                }
                return new ConfigurationSync.SettingsSyncService(
                    installations, store, () => ConfigurationSync.ClientObservation.Read(identities, monitor), onlyProfile: scope);
            }).As<UI.ISettingsSync>().SingleInstance();
            builder.RegisterType<CharacterPortraitCache>().AsSelf().As<IWorkspacePortraitProvider>().SingleInstance();
            builder.RegisterType<EveClientUserIdReader>().AsSelf().SingleInstance();
            builder.RegisterType<CharacterIdentityCache>().AsSelf().As<IWorkspaceCharacterProvider>().SingleInstance();
            builder.RegisterType<EveOPreview.Services.Logs.CharacterSystemCache>().SingleInstance();
            builder.RegisterType<EveOPreview.Services.StaticData.StaticDataService>().AsSelf().As<IWorkspaceStaticData>().SingleInstance();
            builder.RegisterType<EveOPreview.Services.Logs.CombatLogService>().AsSelf().As<IWorkspaceCombatLogs>().SingleInstance();
            builder.RegisterType<WindowsWorkspacePreviewCapture>().As<IWorkspacePreviewCapture>().SingleInstance();


            // Application services
            builder.RegisterType<ThumbnailManager>().As<IThumbnailManager>().SingleInstance();
            builder.RegisterType<ThumbnailViewFactory>().As<IThumbnailViewFactory>().SingleInstance();
            builder.RegisterType<ThumbnailDescription>().As<IThumbnailDescription>().SingleInstance();

            // Views
            builder.RegisterType<StaticThumbnailView>().AsSelf().InstancePerDependency();
            builder.RegisterType<LiveThumbnailView>().AsSelf().InstancePerDependency();
            builder.RegisterType<WorkspaceWindow>().AsSelf().As<IMainFormView>().SingleInstance();
            
            // Main presenter and controller
            builder.RegisterInstance(context).As<IClassicDesktopStyleApplicationLifetime>().SingleInstance();
            builder.RegisterType<MainFormPresenter>().AsSelf().SingleInstance();
            builder.RegisterType<ApplicationController>().As<IApplicationController>().SingleInstance();

            return builder;
        }
    }
}
