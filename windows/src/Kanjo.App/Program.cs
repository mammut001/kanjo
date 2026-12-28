using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Kanjo.App.Views;
using Kanjo.Core;
using Velopack;

namespace Kanjo.App;

public static class Program
{
    /// <summary>
    /// 界面上的数字和日期只看应用内语言（<see cref="Fmt"/> 自己带格式），和 Mac 一样不跟随系统「区域」。
    /// 把整个进程固定住，漏写格式的地方才不会在德语系统上拼出「1,5」、在泰语系统上写出佛历年份。
    /// 系统语言的判断用的是 <see cref="CultureInfo.CurrentUICulture"/>，不受影响。
    /// </summary>
    public static void PinFormats() =>
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;

    /// <summary>
    /// 启动模式：
    /// - `--snapshot &lt;out.png&gt; [...]`：离屏渲染成 PNG 后退出 0（macOS 上也能跑，用于开发对图）。
    /// - `--share-image &lt;out.png&gt; --data &lt;json&gt;`：离屏渲染用量分享图后退出 0。
    /// - `--window`：普通窗口（开发调试用）。
    /// - `--welcome`：只开欢迎窗口（开发调试用）。
    /// - 默认：托盘应用（Windows 上是通知区域图标 + 弹出面板）。
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // Velopack 必须第一个跑：安装后首次启动 / 更新后的钩子靠它。
        // 启动时不自动应用已下载的更新：和 Mac 一样，只有用户接受了才装（见 UpdateCoordinator.InstallAsync）。
        var velopack = VelopackApp.Build()
            .SetAutoApplyOnStartup(false);
        if (OperatingSystem.IsWindows())
        {
            // 卸载钩子：清掉「登录时打开」登记的 Run 项（设置里打开过才有，见 WindowsStartup），免得登录时指向已删的目录。
            // 用户数据 %APPDATA%\Kanjo 和 %LOCALAPPDATA%\kanjo 一律保留，和 Mac 的 zap 规则一致。
            velopack = velopack.OnBeforeUninstallFastCallback(_ =>
            {
                WindowsStartup.RemoveRunEntry();
                // 「登录 iCloud」时注册过的回调链接指向即将删掉的目录，一起删。
                new WindowsUrlSchemeRegistrar().Unregister(CloudSignInCallback.Scheme);
            });
        }
        velopack.Run();
        PinFormats();

        // 浏览器带着登录回调拉起的进程：把地址交给正在运行的实例就退出，别的参数一概不看
        // （地址是网页能控制的内容）。没有正在运行的实例就没有正在等的登录，直接丢掉。
        if (CloudSignInCallback.IsCallbackLaunch(args, out var callbackUrl))
        {
            if (callbackUrl is not null)
            {
                using var transport = new NamedPipeSingleInstanceTransport();
                transport.Send(SingleInstanceCoordinator.DefaultName,
                    SingleInstanceMessage.SignInCallback(callbackUrl));
            }
            return 0;
        }

        L10n.Store ??= AppSettings.ForLaunch(args, AppSettings.ReadEnvironment());
        L10n.ResetCache();

        // 诊断：`--print-source[=<file>]` 打印解析出来的 python / CLI 目录 / 数据源后退出 0。
        // 读的是真实设置（和托盘运行时同一份），但只读不写；冒烟测试用它对安装版做断言。
        if (args.Contains("--print-source") ||
            args.Any(a => a.StartsWith("--print-source=", StringComparison.Ordinal)))
        {
            return SourceDiagnostics.Print(Console.Out, args);
        }

        if (DefaultPaths.FlagValue("--snapshot", args) is { } snapshotPath)
        {
            var route = DefaultPaths.FlagValue("--route", args) ?? "overview";
            var scale = SnapshotRunner.ParseScale(DefaultPaths.FlagValue("--snapshot-scale", args));
            var appearance = SnapshotRunner.ParseAppearance(DefaultPaths.FlagValue("--snapshot-appearance", args));
            return SnapshotRunner.Run(snapshotPath, route, scale, appearance);
        }

        if (DefaultPaths.FlagValue("--share-image", args) is { } sharePath)
        {
            return ShareImageRunner.Run(sharePath, args);
        }

        // 单实例：托盘应用第二次启动时把「激活面板」发给已运行的实例，然后自己退出。
        // --window / --welcome（开发预览）不限制，方便同时开窗口和托盘。
        SingleInstanceCoordinator? single = null;
        if (!args.Contains("--window") && !args.Contains("--welcome"))
        {
            single = new SingleInstanceCoordinator();
            if (!single.IsPrimary)
            {
                single.RequestActivation();
                single.Dispose();
                return 0;
            }
        }

        // 主实例：协调器交给 KanjoApplication，收到「激活」时把面板弹出来。
        KanjoApplication.SingleInstance = single;
        CrashReport.Install();

        try
        {
            return AppBuilder.Configure<KanjoApplication>()
                .UsePlatformDetect()
                .WithInterFont()
                .With(Type.FontOptions())
                .LogToTrace()
                .StartWithClassicDesktopLifetime(args);
        }
        catch (Exception e)
        {
            // 运行中没处理的异常也会到这里。
            CrashReport.Report(e);
            // 无显示器 / 沙箱环境（远程 CI、没有窗口服务器的会话）里原生后端起不来。
            // 截图模式不需要窗口，用 --snapshot；这里给出可读的提示而不是一串堆栈。
            Console.Error.WriteLine($"Kanjo stopped or could not start the desktop backend: {e.Message}");
            Console.Error.WriteLine("If this machine has no display, use --snapshot <out.png> instead.");
            return 1;
        }
        finally
        {
            single?.Dispose();
        }
    }
}

/// <summary>Fluent 主题 + 面板样式 + 托盘 / 窗口的启动编排。</summary>
public sealed class KanjoApplication : Application
{
    /// <summary>主实例的单实例协调器（<see cref="Program.Main"/> 创建，收到「激活」时弹出面板）。</summary>
    public static SingleInstanceCoordinator? SingleInstance { get; set; }

    private TrayController? _tray;
    private AppServices? _services;
    private UpdateService? _updates;

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
        // 控件样式和 headless（截图 / 单测）共用一份，避免两条路径长得不一样。
        AppStyles.Install(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }

        var args = desktop.Args ?? Environment.GetCommandLineArgs();
        // 要在 AppServices.Create 之前看：那里的设置迁移会写键，新用户也会变得像用过。
        var hasPriorUse = WelcomeGate.HasPriorUse(AppSettings.ForLaunch(args), new LastExportCache().FilePath);
        _services = AppServices.Create(args);
        var services = _services;
        L10n.Store = services.Settings;
        L10n.ResetCache();
        // 外观：设置里的值（缺省 Dark）—— 在窗口建出来之前就定好，首帧就是正确颜色。
        Appearance.Apply(services.Settings);
        desktop.Exit += (_, _) => DisposeServices();

        if (args.Contains("--welcome"))
        {
            desktop.Startup += async (_, _) =>
            {
                await Task.Run(services.StartBackground);
                services.NotifyChanged();
            };
            desktop.MainWindow = new WelcomeWindow(services);
            desktop.MainWindow.Show();
        }
        else if (args.Contains("--window"))
        {
            // 开发预览：可以带 --route 直接打开某一页（和 Mac 的 --window --route 一致）。
            // 后台行为（监听 / 定时器）在预览模式下也运行（Mac 的 ReportStore 是单例）。
            desktop.Startup += async (_, _) =>
            {
                await Task.Run(services.StartBackground);
                services.NotifyChanged();
            };
            var rawRoute = DefaultPaths.FlagValue("--route", args);
            var route = DevRoutes.Resolve(rawRoute, services.Report) ?? AppRoute.Overview;
            desktop.MainWindow = new PanelWindow(services, taskbar: true, route: route)
            {
                Title = "Kanjo",
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
            };
            desktop.MainWindow.Show();
            ShortDate.ReferenceNow = null;
        }
        else
        {
            // 纯托盘应用：不占任务栏按钮，关掉主窗口也不会退出。
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // 自动更新（只在 Velopack 装出来的正式版里真的检查；非安装版是一个 NotInstalled 的空壳）。
            // 启动 30 秒后检查、之后每 6 小时一次（设置里可以关掉自动检查）；发现新版本只在面板和设置页
            // 提示，用户点「Update」才下载、装上并重启。
            _updates = UpdateService.Create(args, dispatch: services.DispatchAction, settings: services.Settings);
            services.UseUpdates(_updates);
            // 面板收起时渲染线程歇着；只有托盘应用需要，开发用的窗口模式一直开着。
            IdleRendering.Install();
            desktop.ShutdownRequested += (_, _) => IdleRendering.Wake();
            _tray = new TrayController(services, _updates);
            services.ShowSyncSettings = _tray.ShowSyncSettings;

            // 新用户第一次启动：告诉他图标在哪（测试用的设置 suite 不弹）。
            if (AppSettings.SuiteName(args, AppSettings.ReadEnvironment()) is null &&
                WelcomeGate.TakeFirstLaunch(services.Settings, hasPriorUse))
            {
                desktop.Startup += (_, _) => WelcomeWindow.Show(services);
            }

            // 第二次启动的实例请求激活：把已运行实例的面板弹出来。
            if (SingleInstance is { IsPrimary: true } coordinator)
            {
                coordinator.ActivateRequested += () => _tray?.ActivateFromSecondLaunch();
                // iCloud 登录回调：只有正在等的那一次登录认它（CloudSignIn）。
                coordinator.SignInCallbackReceived += url => _ = HandleSignInCallbackAsync(services, url);
                coordinator.FlushPending();
            }

            // 后台行为：先出托盘图标，再跑第一次刷新 / 兜底定时器 / 日志监听（不阻塞首帧）。
            desktop.Startup += async (_, _) =>
            {
                _updates?.Start();
                await Task.Run(services.StartBackground);
                services.NotifyChanged();
                _tray?.PreparePanelWhenIdle();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task HandleSignInCallbackAsync(AppServices services, string url)
    {
        try
        {
            // 认下了就弹出设置的同步页，让用户核对账户（浏览器抢走焦点时面板已经收起）。
            await services.CloudSignIn.HandleCallbackAsync(url, () => _tray?.ShowSyncSettings());
        }
        catch (Exception)
        {
            // 登录没成不影响别的；设置页上仍然是「登录」按钮或重试。
        }
    }

    /// <summary>
    /// 异常退出时不会走 <c>desktop.Exit</c>：收掉托盘图标（不然它会留在任务栏上，直到鼠标划过）和还在跑的 CLI。
    /// 收尾本身再出错也不能盖住原来的异常。
    /// </summary>
    public static void CleanUpAfterCrash()
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(CleanUpAfterCrash);
            return;
        }
        try
        {
            (Current as KanjoApplication)?.DisposeServices();
        }
        catch (Exception)
        {
            // 进程马上就结束，剩下的由系统回收。
        }
    }

    private void DisposeServices()
    {
        ProcessLifetime.Shared.Dispose();
        _services?.Background.Dispose();
        _updates?.Dispose();
        SingleInstance?.Dispose();
        _tray?.Dispose();
    }
}
