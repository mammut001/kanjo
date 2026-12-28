using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using Kanjo.App.Views;
using Kanjo.Core;

namespace Kanjo.App;

/// <summary>设置页里按 agent 写配置的那几类动作（错误按「类别 + agent」记住）。</summary>
public enum ConfigWriteKind
{
    QuotaReset,
    Subscription,
}

/// <summary>
/// 应用服务容器：设置、数据源（--data / CLI）、磁盘报告、配置写入、家庭上报 / 发布，
/// 以及后台刷新的编排（文件监听 / 兜底定时器 / 电源事件 / 面板打开）。
/// 所有状态都从设置里读，UI 只订阅 <see cref="Changed"/>。
/// </summary>
public sealed class AppServices
{
    private readonly object _refreshLock = new();
    private readonly Dictionary<string, string> _pendingAntigravityAccountPlans = new(StringComparer.Ordinal);
    private readonly HashSet<string> _writingAntigravityEmails = new(StringComparer.Ordinal);
    private int _generation;
    private CancellationTokenSource? _refreshCancellation;
    private IReportCommandRunner? _reportRunner;

    /// <summary>还没写进 overrides.json 的 Antigravity 账号套餐选择（email → plan key）。</summary>
    public IReadOnlyDictionary<string, string> PendingAntigravityAccountPlans
    {
        get
        {
            lock (_pendingAntigravityAccountPlans)
            {
                return new Dictionary<string, string>(_pendingAntigravityAccountPlans, StringComparer.Ordinal);
            }
        }
    }

    /// <summary>最近一次 Antigravity 账号套餐写入失败（设置行展示）。</summary>
    public string? AccountPlanError { get; private set; }

    private readonly Dictionary<(ConfigWriteKind, string), string> _configWriteErrors = new();

    /// <summary>
    /// 某一行最近一次配置写入失败的信息。记在这里而不是行上：失败后的 <see cref="NotifyChanged"/>
    /// 会让设置页重建所有行，行自己的字段留不住（和 <see cref="AccountPlanError"/> 同理）。
    /// </summary>
    public string? ConfigWriteError(ConfigWriteKind kind, string agent)
    {
        lock (_configWriteErrors) return _configWriteErrors.GetValueOrDefault((kind, agent));
    }

    /// <summary>记下（或用 null 清掉）某一行的配置写入错误。</summary>
    public void RecordConfigWriteError(ConfigWriteKind kind, string agent, string? error)
    {
        lock (_configWriteErrors)
        {
            if (error is null) _configWriteErrors.Remove((kind, agent));
            else _configWriteErrors[(kind, agent)] = error;
        }
    }

    public AppSettings Settings { get; }
    public string[] Arguments { get; }
    public string? DataOverride { get; }
    public string? DiskDataOverride { get; }

    /// <summary>UI 状态变化（报告 / 语言 / 设置变更）。可能在后台线程触发。</summary>
    public event Action? Changed;

    public UsageReport? Report { get; private set; }
    public string? Error { get; private set; }
    public bool IsLoading { get; private set; }
    public DateTimeOffset? LastRefresh { get; private set; }
    public string SourceDescription { get; private set; } = "";

    /// <summary>当前这次「看得见的」加载从什么时候开始（首次加载页的计时用）。</summary>
    public DateTimeOffset? LoadingStartedAt { get; private set; }

    /// <summary>
    /// CLI 上次完整导出的缓存，启动时先显示它。只有真正运行的应用才设置（见 <see cref="Create"/>），
    /// 测试里为 null，不会读到用户的真实缓存。
    /// </summary>
    public LastExportCache? LastExport { get; init; }

    /// <summary>手上的报告来自启动缓存，实时刷新还没成功过。</summary>
    public bool IsStaleReport { get; private set; }
    public string? StaleReportGeneratedAt { get; private set; }

    public ConfigDataSource Config { get; }
    public DiskStore Disk { get; }
    public FamilyReportStore Family { get; }
    public PublishStore Publish { get; }

    /// <summary>
    /// 手机快照上传（Mac 的 <c>CloudSyncStore.shared</c>）和 Windows 独有的「登录 iCloud」。构造函数给的是
    /// 空壳：没有 API token、令牌只在内存里、开不了浏览器、不写注册表；真正的读写只在 <see cref="Create"/>
    /// 里装上，测试碰不到用户的令牌和注册表。
    /// </summary>
    public CloudSyncStore CloudSync { get; private set; } = null!;
    public CloudSignIn CloudSignIn { get; private set; } = null!;

    /// <summary>换掉上传用的客户端和登录要用的两个系统动作。要在界面建出来之前调用。</summary>
    public void UseCloudSync(CloudKitWebClient client, IUrlSchemeRegistrar registrar, Func<Uri, bool> openUrl,
        Func<bool, byte[]>? export = null, bool isPreview = false, string? executablePath = null,
        Func<DateTimeOffset>? clock = null)
    {
        CloudSignIn?.Dispose();
        CloudSync = new CloudSyncStore(Settings, client, export ?? (hide => BuildRunner().ExportMobile(hide)),
            isPreview, clock);
        CloudSignIn = new CloudSignIn(CloudSync, registrar, openUrl, executablePath, clock);
    }

    /// <summary>
    /// 「登录时打开」（设置 → 通用）。构造函数给的是空壳（没有启动器，不显示这一行、不写注册表）；
    /// 真正的 HKCU 读写只在 <see cref="Create"/> 里装上，测试碰不到用户的 Run 键。
    /// </summary>
    public LaunchAtLoginController LaunchAtLogin { get; private set; } = new(new NoStartupRegistry(), null);

    /// <summary>换掉「登录时打开」用的注册表和启动器路径（<c>null</c> = 不是安装版，这一行不显示）。</summary>
    public void UseLaunchAtLogin(IStartupRegistry registry, string? launcherPath) =>
        LaunchAtLogin = new LaunchAtLoginController(registry, launcherPath);

    private sealed class NoStartupRegistry : IStartupRegistry
    {
        public string? ReadRunValue() => null;

        public void WriteRunValue(string command) => throw new InvalidOperationException("no startup registry");

        public void DeleteRunValue()
        {
        }

        public bool? ReadApproval() => null;

        public void DeleteApproval()
        {
        }
    }

    private sealed class NoUrlSchemes : IUrlSchemeRegistrar
    {
        public bool Register(string scheme, string executablePath) => false;

        public bool Unregister(string scheme) => false;
    }

    private static bool OpenInBrowser(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps) return false;
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 自动更新的状态（面板横幅 + 设置页 Updates 卡片）。默认是「没安装」的空壳，
    /// 由 <see cref="App.KanjoApplication"/> / 截图在拿到真正的 <see cref="App.UpdateService"/> 后
    /// 用 <see cref="UseUpdates"/> 换掉。
    /// </summary>
    public UpdateService Updates { get; private set; } = UpdateService.CreateUnavailable();

    /// <summary>
    /// 更新状态变了。**不**走 <see cref="Changed"/>：那会让整个面板重建成新的一页（下载进度
    /// 每跳 5% 就把设置页的滚动位置清零）。界面只重建横幅和 Updates 卡片。
    /// </summary>
    public event Action? UpdatesChanged;

    /// <summary>装上真正的更新服务（状态变化会触发 <see cref="UpdatesChanged"/>）。</summary>
    public void UseUpdates(UpdateService updates)
    {
        Updates.Changed -= OnUpdatesChanged;
        Updates = updates;
        Updates.Changed += OnUpdatesChanged;
        OnUpdatesChanged();
    }

    private void OnUpdatesChanged() => UpdatesChanged?.Invoke();

    /// <summary>文件变化 / 兜底定时器 / 睡眠唤醒 / 节电模式 / 面板打开。</summary>
    public RefreshEngine Background { get; }

    /// <summary>磁盘报告缓存的目录（测试 / 隔离用）；null 表示 <c>%LOCALAPPDATA%\Kanjo</c>。</summary>
    public string? CacheDirectory { get; }

    public AppServices(AppSettings settings, string[] arguments, string? cacheDirectory = null,
        IBackgroundScheduler? timers = null, ILogWatcherFactory? watcherFactory = null,
        IPowerMonitor? powerMonitor = null, IEnumerable<string>? logPathsFallback = null,
        IFamilyTokenStorage? familyTokens = null, IDiskSource? diskSource = null,
        Func<CancellationToken, UsageReport>? loadCliReport = null)
    {
        Settings = settings;
        Arguments = arguments;
        CacheDirectory = cacheDirectory;
        _loadCliReport = loadCliReport;
        L10n.Store = settings;
        DataOverride = DefaultPaths.DataOverride(arguments, AppSettings.ReadEnvironment());
        DiskDataOverride = DefaultPaths.DiskDataOverride(arguments);
        // 截图要可复现：热力条 / 相对日期都基于报告时间，而不是墙钟。
        SnapshotMode = arguments.Contains("--snapshot") ||
                       arguments.Any(a => a.StartsWith("--snapshot=", StringComparison.Ordinal));

        Config = new ConfigDataSource(() => BuildRunner())
        {
            // 后台回调切回 UI 线程（设置页预热档位表用）。
            CompletionDispatcher = DispatchAction,
        };
        Disk = new DiskStore(rescan =>
            {
                var (source, description) = diskSource is null ? MakeDiskSource(rescan) : (diskSource, "test");
                return (new TrackedDiskSource(this, source), description);
            },
            DiskDataOverride is null ? new DiskReportCache(cacheDirectory) : null,
            // 文件演示（--disk-data）和截图从不自动清理。
            autoCleanMerged: DiskDataOverride is null && !SnapshotMode
                ? () => settings.Bool(SettingsKeys.DiskAutoCleanMergedWorktrees, false)
                : null);
        Family = new FamilyReportStore(settings, familyTokens ?? NewTokenStorage(), () => ReportRunnerOrNull(),
            NoNetworkReason);
        Publish = new PublishStore(settings, () => ReportRunnerOrNull(), NoNetworkReason);
        UseCloudSync(new CloudKitWebClient(new InMemoryCloudKitTokenStorage(), () => null), new NoUrlSchemes(),
            _ => false);
        // 磁盘扫描、家庭上报、发布进度都不走 Changed：那会把当前页拆掉重建。
        // 磁盘页和设置页各自订阅自己要看的事件；底栏只跟 Disk.Changed 改状态文字。

        var scheduler = timers ?? ThreadPoolBackgroundScheduler.Shared;
        Background = new RefreshEngine(scheduler, null,
            settings.Int(SettingsKeys.RefreshMinutes, SettingsDefaults.RefreshMinutes),
            BackgroundRefreshInterval.From(settings));
        // 只有真正运行时才看系统忙不忙（测试注入假电源监视器，截图完全静止）。
        if (powerMonitor is null && !SnapshotMode && OperatingSystem.IsWindows())
        {
            Background.SystemBusyProbe = SystemBusy.IsBusyNow;
        }
        Background.RefreshRequested += OnRefreshRequested;
        // 系统时区换了：面板和托盘马上按新时区重画。
        Background.TimeZoneChanged += () => DispatchAction(NotifyChanged);
        // 截图模式完全静止：不挂系统事件、不起轮询（否则离屏渲染会去读真实电源状态）。
        Background.Attach(watcherFactory ?? new FileSystemLogWatcherFactory(),
            SnapshotMode ? NullPowerMonitor.Shared : powerMonitor ?? CreatePowerMonitor());
        LogPathsFallback = logPathsFallback?.ToList();
    }

    /// <summary>CLI `paths` 不可用时用的兜底目录（测试注入；正式运行只信 CLI）。</summary>
    public IReadOnlyList<string>? LogPathsFallback { get; }

    /// <summary>最近一次解析到的日志目录（托盘 / 测试可见）。</summary>
    public IReadOnlyList<string> LogPaths { get; private set; } = [];

    private static IPowerMonitor CreatePowerMonitor() =>
        OperatingSystem.IsWindows() ? new WindowsPowerMonitor() : NullPowerMonitor.Shared;

    private static IFamilyTokenStorage NewTokenStorage() =>
        WindowsCredentialFamilyTokenStorage.IsSupported
            ? new WindowsCredentialFamilyTokenStorage()
            : new InMemoryFamilyTokenStorage();

    public static AppServices Create(string[] arguments, string? settingsDirectory = null,
        string? cacheDirectory = null)
    {
        var settings = AppSettings.ForLaunch(arguments, AppSettings.ReadEnvironment(), settingsDirectory);
        FamilyReportMigration.Migrate(settings);
        CustomCliCommand.SetAsideStoredCommand(settings);
        var services = new AppServices(settings, arguments, cacheDirectory) { LastExport = new LastExportCache() };
        if (AgyAccountSwitcher.IsEnabled()) services.EnableAgySwitch();
        // 预览（测试 suite / --window / 截图）和 Mac 一样不同步，也不碰真的登录令牌。
        var preview = services.SnapshotMode ||
                      AppSettings.SuiteName(arguments, AppSettings.ReadEnvironment()) is not null;
        services.UseCloudSync(
            new CloudKitWebClient(
                preview ? new InMemoryCloudKitTokenStorage() : new DpapiCloudKitTokenStorage(cacheDirectory),
                // 截图不读本机的 token：同样的参数在哪台机器上都出同一张图。
                () => services.SnapshotMode ? null : CloudKitApiToken.Load(directory: settingsDirectory)),
            new WindowsUrlSchemeRegistrar(), OpenInBrowser, isPreview: preview);
        // 预览 / 测试不找启动器：这一行不显示，也就不会写 Run 键。安装版才有 Update.exe。
        services.UseLaunchAtLogin(new RegistryStartupStore(),
            preview ? null : StartupLauncher.Find(DefaultPaths.AppDirectory));
        return services;
    }

    /// <summary>
    /// Antigravity 账号切换；没开（<see cref="AgyAccountSwitcher.EnableVariable"/> 不是 1）时为 null，
    /// 界面和行为与原来完全一样。和 <see cref="LastExport"/> 一样只在 <see cref="Create"/> 里打开，
    /// 测试里要自己注入假的执行器。
    /// </summary>
    public AgyAccountSwitcher? AgySwitch { get; private set; }

    public AgyAccountSwitcher EnableAgySwitch(Func<IReadOnlyList<string>, CliResult>? run = null,
        Func<int?>? countRunning = null, Action<Action>? background = null)
    {
        // 子进程继承本进程的环境变量，CLI 那边的开关因此也是开着的。
        run ??= arguments => BuildRunner(timeout: AgyAccountSwitcher.Timeout).Run(arguments);
        background ??= work => Task.Run(work);
        var switcher = new AgyAccountSwitcher(run, countRunning)
        {
            Background = background,
            Dispatch = action => DispatchAction(action),
        };
        switcher.Switched += () => background(() => Refresh());
        AgySwitch = switcher;
        return switcher;
    }

    /// <summary>订阅卡是否展开（「Show N more」开关；批次 2 起是页面本地状态，保留给截图 / 兼容）。</summary>
    public bool SubscriptionCardExpanded { get; set; }

    /// <summary>
    /// 额度钉选自动展开后用户点了「收起」的 agent；存在服务上，因为总览页会随 Changed 整页重建。
    /// </summary>
    public string? DismissedQuotaRouteAgent { get; set; }

    /// <summary>
    /// 面板收起后重新弹出：Mac 上放在视图 <c>@State</c> 里、这边为了熬过整页重建而记在服务上的状态
    /// 这时一起丢掉（钉住的额度卡被关掉过、设置行上的写入错误）。
    /// </summary>
    public void ResetPageState()
    {
        DismissedQuotaRouteAgent = null;
        lock (_configWriteErrors) _configWriteErrors.Clear();
    }

    /// <summary>「+N more」模型的展开状态（总览页本地状态）。</summary>
    public bool ModelsExpanded { get; set; }

    /// <summary>页面切换请求（底栏按钮 / 续费日提醒 / 返回按钮）。</summary>
    public event Action<AppRoute>? NavigateRequested;

    public void RequestNavigate(AppRoute route) => NavigateRequested?.Invoke(route);

    /// <summary>截图模式（--snapshot）：所有「现在」都取报告时间，保证图片可复现。</summary>
    public bool SnapshotMode { get; }

    /// <summary>
    /// 是否运行后台行为（监听 / 定时器 / 电源事件）。`--snapshot` 是离屏渲染，什么都不要跑；
    /// 托盘模式和 `--window` 开发预览都跑（Mac 的 ReportStore 是单例，预览窗口也照样有定时器）。
    /// </summary>
    public bool RunsBackground => !SnapshotMode;

    /// <summary>当前时钟（默认 UtcNow）；测试可替换它来固定「现在」。</summary>
    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>
    /// 当前时刻：正常运行时是真实时钟（和 Mac 一致）；只有 --snapshot 才固定在报告的 generated_at，
    /// 这样截图里的相对日期 / 账期倒计时可复现。
    /// </summary>
    public DateTimeOffset Now
    {
        get
        {
            if (!SnapshotMode) return Clock();
            if (Report is { } r && ReportDates.ParseTimestamp(r.GeneratedAt) is { } generated) return generated;
            if (Disk.Report is { } d && ReportDates.ParseTimestamp(d.ScannedAt ?? d.GeneratedAt) is { } scanned)
            {
                return scanned;
            }
            return Clock();
        }
    }

    public string Language => Settings.Str(SettingsKeys.AppLanguage, SettingsDefaults.AppLanguage);

    public MenuBarMode Mode => MenuBarModes.Parse(Settings.Str(SettingsKeys.MenuBarMode, SettingsDefaults.MenuBarMode))
                               ?? MenuBarMode.Cost;

    public bool ShowAmount => Settings.Bool(SettingsKeys.ShowAmountInMenuBar, SettingsDefaults.ShowAmountInMenuBar);

    /// <summary>当前范围；存的是 <c>custom:…</c> 且日期合法时为 <see cref="TimeRange.Custom"/>（和 <see cref="RangeContext"/> 同一规则）。</summary>
    public TimeRange Range
    {
        get
        {
            var raw = Settings.Str(SettingsKeys.TimeRange, SettingsDefaults.TimeRange);
            if (CustomRange.Parse(raw) is not null) return TimeRange.Custom;
            return TimeRanges.Parse(raw) ?? TimeRange.All;
        }
    }

    public PanelViewMode PanelViewMode => Settings.PanelViewMode;

    public void SetPanelViewMode(PanelViewMode mode)
    {
        var previous = Settings.PanelViewMode;
        Settings.PanelViewMode = mode;
        if (previous != mode) NotifyChanged();
    }

    /// <summary>当前范围内的金额与 token（和总览 hero 同一个数）。</summary>
    public (double Cost, long Tokens, TimeRange Range) CurrentTotals()
    {
        if (Report is not { } report) return (0, 0, Range);
        var ctx = new RangeContext(report, Settings.GetString(SettingsKeys.TimeRange));
        if (ctx.IsAll) return (report.Totals.Cost, report.Totals.Tokens.Total, ctx.Range);
        var filtered = ctx.Filtered();
        return (filtered.Cost, filtered.Tokens, ctx.Range);
    }

    public string TrayTooltipText()
    {
        var (cost, tokens, range) = CurrentTotals();
        var currency = Report?.Currency ?? "USD";
        return Core.TrayTooltip.Build(Report is not null, Error is not null, ShowAmount, Mode, cost, tokens, currency, range,
            showRange: Settings.Bool(SettingsKeys.ShowRangeInMenuBar, false));
    }

    public TrayStatus TrayStatus => Core.TrayTooltip.Status(Report is not null, Error is not null);

    /// <summary>从 --data 或 CLI 读一次报告。同步执行（UI 线程调用时请自己放到后台）。</summary>
    public void Refresh() => Refresh(RefreshTrigger.UserInitiated);

    /// <summary>
    /// 一次刷新（对应 Mac 的 <c>ReportStore.refresh(qualityOfService:)</c>）：
    /// 取消待触发的防抖任务 → scheduler.onRefreshStarted → 加载 → scheduler.onRefreshFinished。
    /// 失败时保留上一份报告（面板顶部显示错误），但不触发发布 / 家庭上报（Mac 只在成功分支调用）。
    /// </summary>
    public void Refresh(RefreshTrigger trigger) => Refresh(trigger, lowPriority: true);

    /// <param name="trigger">谁触发的。</param>
    /// <param name="lowPriority">静默刷新是否让出 CPU；用户刚改了东西、在等结果时为 false。</param>
    private void Refresh(RefreshTrigger trigger, bool lowPriority)
    {
        Background.BeginRefresh();
        int generation;
        CancellationTokenSource cancellation;
        bool quiet;
        lock (_refreshLock)
        {
            _refreshCancellation?.Cancel();
            cancellation = new CancellationTokenSource();
            _refreshCancellation = cancellation;
            generation = ++_generation;
            // 后台刷新是静默的：底栏不变成「Refreshing…」、按钮不变灰（Mac 的 refresh(quiet: true)）。
            // 首次加载、用户点刷新、打开面板触发的刷新，才显示加载中。
            quiet = trigger == RefreshTrigger.Background && !_openingPanel && (Report is not null || Error is not null);
            if (!quiet)
            {
                IsLoading = true;
                LoadingStartedAt ??= DateTimeOffset.UtcNow;
            }
        }
        if (!quiet) Changed?.Invoke();

        UsageReport? loaded = null;
        var superseded = false;
        try
        {
            loaded = LoadReport(cancellation.Token, background: quiet && lowPriority);
            lock (_refreshLock)
            {
                if (generation != _generation)
                {
                    superseded = true;
                }
                else
                {
                    Report = loaded;
                    Error = null;
                    IsStaleReport = false;
                    StaleReportGeneratedAt = null;
                    LastRefresh = Clock();
                    ReconcilePendingAccountPlans(loaded);
                }
            }
        }
        catch (Exception e)
        {
            lock (_refreshLock)
            {
                if (generation != _generation) superseded = true;
                // 刷新失败时保留上一份报告，面板顶部显示错误。
                else Error = e is DataSourceError d ? d.Message : e.Message;
            }
        }
        finally
        {
            lock (_refreshLock)
            {
                if (ReferenceEquals(_refreshCancellation, cancellation)) _refreshCancellation = null;
                cancellation.Dispose();
                if (!superseded)
                {
                    IsLoading = false;
                    LoadingStartedAt = null;
                }
            }
            Changed?.Invoke();
        }

        if (superseded) return;
        Background.EndRefresh();

        // 兜底监听重建：成功和失败都要。磁盘不在后台扫：和 Mac 一样只在打开磁盘页或用户要求时扫。
        AfterRefresh();
        if (loaded is not null)
        {
            // 上传 / 发布 / 家庭上报只看成功加载的新报告。
            Task.Run(() => ReportLoaded(loaded));
        }
    }

    /// <summary>只加载，不触发通知（快照用，避免 UI 抖动）。</summary>
    public void LoadQuietly()
    {
        try
        {
            Report = LoadReport();
            Error = null;
            LastRefresh = Clock();
            ReconcilePendingAccountPlans(Report);
        }
        catch (Exception e)
        {
            Error = e is DataSourceError d ? d.Message : e.Message;
        }
    }

    // 账号套餐的写入队列（Mac 的 WriteQueue + startWriteQueueIfNeeded）：同一时间只有一个写入任务。

    private readonly object _planQueueLock = new();
    /// <summary>还没开始写的选择：email → (写给 CLI 的值, plan key)。同一账号只留最后一次。</summary>
    private readonly Dictionary<string, (string Plan, string Key)> _planQueue = new(StringComparer.Ordinal);
    /// <summary>账号之间按首次入队的顺序写。</summary>
    private readonly List<string> _planOrder = [];
    private bool _planWriterRunning;
    /// <summary>写入任务和整行移除不能交错。</summary>
    private readonly object _planWriteGate = new();

    /// <summary>队列空着满这么久才静默刷新一次（Mac 是 1 秒）。</summary>
    public TimeSpan AccountPlanIdleDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 记下选择并立刻更新 UI；排队写入 <c>antigravity_accounts.&lt;email&gt;.plan</c>。
    /// <paramref name="plan"/> 为 null / "" / "none" 时写入显式 none。
    /// </summary>
    public void SetAntigravityAccountPlan(string email, string? plan)
    {
        if (!CanEditSubscriptions) return;
        var normEmail = email.Trim().ToLowerInvariant();
        var key = AntigravityAggregation.NormalizedPlanKey(plan);
        lock (_pendingAntigravityAccountPlans) _pendingAntigravityAccountPlans[normEmail] = key;
        AccountPlanError = null;
        bool startWriter;
        lock (_planQueueLock)
        {
            if (!_planQueue.ContainsKey(normEmail)) _planOrder.Add(normEmail);
            _planQueue[normEmail] = (key.Length == 0 ? "none" : key, key);
            // 入队就算「在写」：写完之前，刷新读回来的值不能把本地的选择核销掉。
            lock (_writingAntigravityEmails) _writingAntigravityEmails.Add(normEmail);
            startWriter = !_planWriterRunning;
            _planWriterRunning = true;
        }
        NotifyChanged();
        if (startWriter) Task.Run(WriteAccountPlansAsync);
    }

    private async Task WriteAccountPlansAsync()
    {
        while (true)
        {
            if (WriteNextAccountPlan()) continue;
            await Task.Delay(AccountPlanIdleDelay).ConfigureAwait(false);
            lock (_planQueueLock)
            {
                if (_planOrder.Count > 0) continue;
                _planWriterRunning = false;
            }
            // 静默刷新（Mac 的 refresh(quiet: true)）：面板不进加载状态，编辑按钮不变灰。用户刚改完，照常的优先级。
            Refresh(RefreshTrigger.Background, lowPriority: false);
            return;
        }
    }

    /// <summary>从队头取一个写掉；队列空时返回 false。</summary>
    private bool WriteNextAccountPlan()
    {
        lock (_planWriteGate)
        {
            string email;
            (string Plan, string Key) write;
            lock (_planQueueLock)
            {
                if (_planOrder.Count == 0) return false;
                email = _planOrder[0];
                _planOrder.RemoveAt(0);
                write = _planQueue[email];
                _planQueue.Remove(email);
            }
            try
            {
                Config.SetAntigravityAccountPlan(email, write.Plan);
            }
            catch (Exception e)
            {
                // 写失败就撤回这次选择（后面又排了新选择的话以新的为准）。
                lock (_planQueueLock)
                {
                    if (!_planQueue.ContainsKey(email))
                    {
                        lock (_pendingAntigravityAccountPlans)
                        {
                            if (_pendingAntigravityAccountPlans.GetValueOrDefault(email) == write.Key)
                            {
                                _pendingAntigravityAccountPlans.Remove(email);
                            }
                        }
                    }
                }
                AccountPlanError = e.Message;
            }
            ReleaseWritingAccount(email);
        }
        NotifyChanged();
        return true;
    }

    /// <summary>这个账号写完了，而且没有排着的新选择：之后的刷新可以核销它。</summary>
    private void ReleaseWritingAccount(string email)
    {
        lock (_planQueueLock)
        {
            if (_planQueue.ContainsKey(email)) return;
            lock (_writingAntigravityEmails) _writingAntigravityEmails.Remove(email);
        }
    }

    /// <summary>
    /// 顺序清除多个 Antigravity 账号的套餐（写显式 "none"），供整行移除在后台线程同步调用，
    /// 避免并发触发多次 <see cref="Refresh"/>。
    /// </summary>
    public void ClearAntigravityAccountPlansSync(IReadOnlyList<string> emails)
    {
        if (!CanEditSubscriptions || emails.Count == 0) return;
        var normEmails = emails
            .Select(e => e.Trim().ToLowerInvariant())
            .Where(e => e.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (normEmails.Count == 0) return;

        lock (_pendingAntigravityAccountPlans)
        {
            foreach (var e in normEmails) _pendingAntigravityAccountPlans[e] = "";
        }
        AccountPlanError = null;
        lock (_planWriteGate)
        {
            lock (_planQueueLock)
            {
                // 排着还没写的旧选择作废，不然移除之后又会被写回去。
                foreach (var e in normEmails)
                {
                    _planQueue.Remove(e);
                    _planOrder.Remove(e);
                }
                lock (_writingAntigravityEmails)
                {
                    foreach (var e in normEmails) _writingAntigravityEmails.Add(e);
                }
            }
            var written = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var e in normEmails)
                {
                    Config.SetAntigravityAccountPlan(e, "none");
                    written.Add(e);
                }
            }
            catch
            {
                lock (_pendingAntigravityAccountPlans)
                {
                    var remaining = AntigravityAggregation.UndoingUnwrittenClears(
                        _pendingAntigravityAccountPlans, normEmails, written);
                    _pendingAntigravityAccountPlans.Clear();
                    foreach (var (k, v) in remaining) _pendingAntigravityAccountPlans[k] = v;
                }
                throw;
            }
            finally
            {
                foreach (var e in normEmails) ReleaseWritingAccount(e);
            }
        }
    }

    private void ReconcilePendingAccountPlans(UsageReport? report)
    {
        if (report is null) return;
        // 报告里一个 Antigravity 账号都没有时也要对账：最后一个仅靠配置存在的账号被清空后就是这样。
        IReadOnlyList<AntigravityAccount> accounts = report.AntigravityAccounts?.Accounts ?? [];
        HashSet<string> busy;
        lock (_writingAntigravityEmails) busy = [.. _writingAntigravityEmails];
        lock (_pendingAntigravityAccountPlans)
        {
            if (_pendingAntigravityAccountPlans.Count == 0) return;
            var remaining = AntigravityAggregation.RemainingPending(
                _pendingAntigravityAccountPlans, accounts, busy);
            if (remaining.Count == _pendingAntigravityAccountPlans.Count) return;
            _pendingAntigravityAccountPlans.Clear();
            foreach (var (k, v) in remaining) _pendingAntigravityAccountPlans[k] = v;
        }
    }

    /// <summary>
    /// 托盘模式启动（Mac 的 <c>ReportStore.init</c> 顺序）：先刷一次用量，再建兜底定时器，
    /// 最后解析日志目录挂监听。
    /// </summary>
    public void StartBackground()
    {
        ShowLastExport();
        Refresh();
        Background.RestartFallbackTimer(
            Settings.Int(SettingsKeys.RefreshMinutes, SettingsDefaults.RefreshMinutes));
        SetupWatcher();
    }

    /// <summary>
    /// 启动时先把 CLI 上次导出的缓存显示出来（Mac 的 <c>startInitialLoad</c>），实时刷新随后替换它。
    /// 只给 CLI 来源用：<c>--data</c> 和截图模式都不读。
    /// </summary>
    public void ShowLastExport()
    {
        if (LastExport is not { } cache) return;
        var kind = SourceResolution.Resolve(Settings.GetString(SettingsKeys.SourceKind));
        if (!LastExportCache.ShouldUse(kind, DataOverride is not null, SnapshotMode)) return;
        if (cache.Load() is not { } cached) return;
        lock (_refreshLock)
        {
            if (Report is not null) return;
            Report = cached;
            IsStaleReport = true;
            StaleReportGeneratedAt = cached.GeneratedAt;
        }
        Changed?.Invoke();
    }

    /// <summary>引擎正在因为「面板打开」要求刷新（这一次是看得见的，Mac 的 <c>refresh(quiet: false)</c>）。</summary>
    private volatile bool _openingPanel;

    /// <summary>面板每次打开（Mac 的 <c>MenuPanelView.onAppear</c> → <c>ReportStore.onPanelOpened</c>）。</summary>
    public void OnPanelOpened()
    {
        // 引擎只在「显示启动缓存旧报告」或「从没刷成过」时真的要求刷新；Mac 这两种都是看得见的刷新。
        _openingPanel = true;
        try
        {
            Background.OnPanelOpened(IsStaleReport);
        }
        finally
        {
            _openingPanel = false;
        }
    }

    /// <summary>托盘右键「Refresh」：用户主动刷新，取消待触发的防抖任务。</summary>
    public void RequestUserRefresh() => Background.RequestRefresh();

    /// <summary>设置里改了「Fallback refresh interval」：立即按新值重排（Mac 的 <c>store.restartTimer()</c>）。</summary>
    public void RestartFallbackTimer() =>
        Background.RestartFallbackTimer(
            Settings.Int(SettingsKeys.RefreshMinutes, SettingsDefaults.RefreshMinutes));

    /// <summary>设置里改了「Background refresh」（Mac 的 <c>applyBackgroundInterval</c>）。</summary>
    public void ApplyBackgroundInterval() => Background.SetBackgroundInterval(BackgroundRefreshInterval.From(Settings));

    private void OnRefreshRequested(RefreshTrigger trigger) => Refresh(trigger);

    /// <summary>
    /// 重新解析日志目录并重建监听（Mac 的 <c>setupWatcher</c>）：
    /// 只有 CLI 数据源且没有 --data 覆盖时监听；Mac 用 `kanjo paths --json` 拿路径，这里也一样。
    /// </summary>
    public void SetupWatcher() => SetupWatcher(force: true);

    private bool ShouldWatchLogs => LogWatchPaths.ShouldWatch(DataOverride is not null,
        SourceResolution.Resolve(Settings.GetString(SettingsKeys.SourceKind)));

    /// <param name="force">启动 / 设置改动 / 还没有监听时总是重新取目录；否则隔一阵才取，目录变了才重建监听。</param>
    private void SetupWatcher(bool force)
    {
        if (!ShouldWatchLogs)
        {
            Interlocked.Increment(ref _watcherRequest);
            Background.StopWatcher();
            LogPaths = [];
            return;
        }
        if (!_watcherPaths.Begin(force)) return;
        var request = Interlocked.Increment(ref _watcherRequest);

        var runner = BuildRunner();
        Task.Run(() =>
        {
            IReadOnlyList<string>? found = null;
            try
            {
                found = ReportPaths(runner);
            }
            catch (Exception)
            {
                // CLI paths 拿不到：靠兜底定时器刷新（和 Mac 的注释一致）。
            }
            // 设置又改过：较新的那次才算数，不然旧命令的目录会盖掉新的。
            if (request != Volatile.Read(ref _watcherRequest)) return;
            var changed = _watcherPaths.Finish(found);
            if (!changed && !force) return;
            var paths = found ?? LogPathsFallback ?? [];
            if (paths.Count == 0) return;
            DispatchAction(() =>
            {
                // 取目录要几秒，期间数据源可能已经换掉：那时不能再把监听打开。
                if (request != Volatile.Read(ref _watcherRequest) || !ShouldWatchLogs) return;
                LogPaths = paths;
                Background.StartWatcher(paths);
            });
        });
    }

    private readonly WatcherPathsState _watcherPaths = new();
    private int _watcherRequest;

    /// <summary>`kanjo paths --json` 里所有 agent 的目录（去重）。</summary>
    public IReadOnlyList<string> ReportPaths(CliRunner runner) => LogWatchPaths.Flatten(runner.Paths());

    private bool UsesCliSource =>
        SourceResolution.Resolve(Settings.GetString(SettingsKeys.SourceKind)) == SourceKind.Cli;

    /// <summary>用量刷新完成后：监听器自愈。放后台，不阻塞 UI。</summary>
    private void AfterRefresh()
    {
        // 监听器没建起来（目录还不存在 / CLI paths 当时失败）时，下一次刷新再试一次；
        // 建起来了也隔一阵重新取一次目录，好发现新装的 agent。
        if (RunsBackground && DataOverride is null && UsesCliSource)
        {
            SetupWatcher(force: !Background.IsWatching);
        }
    }

    /// <summary>
    /// 把这份报告交给手机快照上传：开了、登录了、账户也确认过才会真的导出和上传
    /// （<see cref="CloudSyncStore"/> 自己判断）。
    /// </summary>
    public async Task SyncToCloudAsync(UsageReport report)
    {
        try
        {
            await CloudSync.ReportDidRefreshAsync(report).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 上传失败不影响用量。
        }
    }

    /// <summary>成功加载报告后：手机快照 / 发布到网站 / 家庭上报（Mac 的 reportDidRefresh 调用点，顺序一致）。</summary>
    private void ReportLoaded(UsageReport report)
    {
        // 导出和上传可能要几分钟，不等它。
        _ = SyncToCloudAsync(report);
        try
        {
            Publish.ReportDidRefresh(report);
        }
        catch (Exception)
        {
            // 发布失败不影响用量。
        }
        try
        {
            Family.ReportDidRefresh(report);
        }
        catch (Exception)
        {
            // 上报失败不影响用量。
        }
    }

    /// <summary>当前数据源的可读描述（和 Mac 的 <c>makeSource</c> 文案一致，出错时也能显示）。</summary>
    public string DescribeSource()
    {
        if (DataOverride is { } path)
        {
            // 截图模式只露文件名：完整路径会随生成目录变化，还会把开发机的目录写进公开截图。
            var shown = SnapshotMode ? Path.GetFileName(path) : path;
            return $"File (--data): {shown}";
        }
        var kind = SourceResolution.Resolve(Settings.GetString(SettingsKeys.SourceKind));
        if (kind == SourceKind.File)
        {
            return $"File: {SourceResolution.FileFor(Settings.GetString(SettingsKeys.FilePath))}";
        }
        return DescribeCliSource();
    }

    /// <summary>
    /// CLI 来源的描述：`Command: python -m kanjo export (in &lt;cli dir&gt;)`。
    /// 安装版里 python 和 cli 目录都是包里的（&lt;appdir&gt;\python\python.exe、&lt;appdir&gt;\cli），
    /// 用真实解析出来的值，而不是写死一句默认命令。
    /// </summary>
    private string DescribeCliSource()
    {
        var runner = BuildRunner();
        if (runner.Command is { } custom)
        {
            var directory = runner.CommandWorkingDirectory;
            return $"Command: {custom}" + (directory is null ? "" : $" (in {directory})");
        }
        var python = runner.PythonExecutable ?? CliRunner.ResolvePython()?.Executable;
        var cwd = CliRunner.ResolveCliDirectory(runner.WorkingDirectory);
        var command = python is null ? "python -m kanjo export" : $"{Path.GetFileName(python)} -m kanjo export";
        return $"Command: {command}" + (cwd is null ? "" : $" (in {cwd})");
    }

    private readonly Func<CancellationToken, UsageReport>? _loadCliReport;

    private UsageReport LoadReport(CancellationToken cancellationToken = default, bool background = false)
    {
        SourceDescription = DescribeSource();
        if (DataOverride is { } path)
        {
            return new FileDataSource(path).Load();
        }

        var kind = SourceResolution.Resolve(Settings.GetString(SettingsKeys.SourceKind));
        if (kind == SourceKind.File)
        {
            // 只有文件来源且路径留空时才读示例数据（Mac 的 settings.file_note）。
            return new FileDataSource(SourceResolution.FileFor(Settings.GetString(SettingsKeys.FilePath))).Load();
        }

        return _loadCliReport?.Invoke(cancellationToken) ?? BuildRunner(cancellationToken, background: background).Export();
    }

    public CliRunner BuildRunner(CancellationToken cancellationToken = default, TimeSpan? timeout = null,
        bool background = false)
    {
        var configuredDir = Settings.Str(SettingsKeys.CliWorkingDirectory, SettingsDefaults.CliWorkingDirectory).Trim();
        return new CliRunner
        {
            WorkingDirectory = configuredDir.Length == 0 ? null : configuredDir,
            Command = CustomCliCommand.Effective(Settings.GetString(SettingsKeys.CliCommand)),
            CancellationToken = cancellationToken,
            Timeout = timeout ?? TimeSpan.FromSeconds(300),
            Background = background,
        };
    }

    /// <summary>能跑 CLI 时返回 runner，否则 null（发布 / 家庭上报用）。</summary>
    public CliRunner? BuildRunnerOrNull()
    {
        try
        {
            var runner = BuildRunner();
            return runner.CanRun(out _) ? runner : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>发布 / 家庭上报用的命令运行器（截图 / 测试可换成假实现）。</summary>
    public IReportCommandRunner? ReportRunnerOrNull() => _reportRunner ?? BuildRunnerOrNull();

    /// <summary>替换发布 / 家庭上报的执行器（测试注入假实现）。</summary>
    public void UseReportRunner(IReportCommandRunner? runner) => _reportRunner = runner;

    /// <summary>`KANJO_NO_NETWORK=1` 或报告的 config.no_network 为真时，发布 / 上报暂停。</summary>
    public string? NoNetworkReason()
    {
        if (Environment.GetEnvironmentVariable("KANJO_NO_NETWORK") == "1") return "KANJO_NO_NETWORK=1";
        if (Report?.Config.NoNetwork == true) return "config.no_network";
        return null;
    }

    /// <summary>设置里的订阅编辑只在 CLI 数据源且没有 --data 覆盖时可用。</summary>
    public bool CanEditSubscriptions =>
        DataOverride is null &&
        SourceResolution.Resolve(Settings.GetString(SettingsKeys.SourceKind)) == SourceKind.Cli;

    /// <summary>磁盘页的数据源：`--disk-data` 文件，否则 CLI（`disk --json --max-age 21600 [--rescan]`）。</summary>
    private (IDiskSource Source, string Description) MakeDiskSource(bool rescan)
    {
        if (DiskDataOverride is { } file)
        {
            return (new FileDiskSource(file), $"File (--disk-data): {file}");
        }
        var runner = BuildRunner();
        var shown = DiskCommand.Report(runner.Command ?? "python -m kanjo export", rescan, TimeSpan.FromHours(6));
        var cwd = runner.Command is null
            ? CliRunner.ResolveCliDirectory(runner.WorkingDirectory)
            : runner.CommandWorkingDirectory;
        var description = $"Command: {shown}" + (cwd is null ? "" : $" (in {cwd})");
        return (new CliCliDiskSource(runner, rescan), description);
    }

    private int _diskCleans;

    /// <summary>有磁盘清理（含 dry-run）正在跑：这时不能把磁盘页换掉，结果会丢。</summary>
    public bool IsDiskCleanRunning => Volatile.Read(ref _diskCleans) > 0;

    private CleanResult CountDiskClean(Func<CleanResult> clean)
    {
        Interlocked.Increment(ref _diskCleans);
        try
        {
            return clean();
        }
        finally
        {
            Interlocked.Decrement(ref _diskCleans);
        }
    }

    /// <summary>原样转给真正的数据源，只多记一下有没有清理在跑。</summary>
    private sealed class TrackedDiskSource(AppServices owner, IDiskSource inner) : ICancellableDiskSource
    {
        public DiskReport Load() => inner.Load();

        public DiskReport Load(CancellationToken cancellationToken) =>
            inner is ICancellableDiskSource cancellable ? cancellable.Load(cancellationToken) : inner.Load();

        public CleanResult Clean(IReadOnlyList<string> ids, string? olderThan, bool confirmed,
            IReadOnlyList<string>? onlyPaths = null) =>
            owner.CountDiskClean(() => inner.Clean(ids, olderThan, confirmed, onlyPaths));

        public CleanResult CleanMergedWorktrees(bool confirmed, IReadOnlyList<string>? onlyPaths = null) =>
            owner.CountDiskClean(() => inner.CleanMergedWorktrees(confirmed, onlyPaths));
    }

    public void NotifyChanged() => Changed?.Invoke();

    /// <summary>打开设置的同步页；托盘运行时接到 <see cref="TrayController.ShowSyncSettings"/>。</summary>
    public Action ShowSyncSettings { get; set; } = () => { };

    /// <summary>iCloud 同步的开关（设置页和欢迎窗口共用）：变了就重置上传状态并刷新一次。</summary>
    public void SetCloudSyncEnabled(bool value)
    {
        Settings.Set(SettingsKeys.CloudSyncEnabled, value);
        CloudSync.SetEnabled(value);
        if (value) CloudSync.ResetUploadState();
        else CloudSignIn.Cancel();
        LoadCloudAccountCode();
        NotifyChanged();
        if (value) RefreshForSync();
    }

    /// <summary>刷新一次用量，成功后会走到上传（跑 CLI 要几秒，放后台）。</summary>
    public void RefreshForSync() => Task.Run(() => Refresh(RefreshTrigger.UserInitiated));

    public void LoadCloudAccountCode()
    {
        if (SnapshotMode) return;
        var sync = CloudSync;
        _ = Task.Run(async () =>
        {
            try
            {
                await sync.LoadAccountCodeAsync();
            }
            catch (Exception)
            {
                // 识别码拿不到：设置的同步页给「重试」。
            }
        });
    }

    /// <summary>把回调切到 UI 线程；测试可换成直接执行（默认走 Avalonia 的 Dispatcher）。</summary>
    public Action<Action> DispatchAction { get; set; } = Dispatch;

    private static void Dispatch(Action action)
    {
        try
        {
            if (Dispatcher.UIThread.CheckAccess()) action();
            else Dispatcher.UIThread.Post(action);
        }
        catch (Exception)
        {
            // 没有 UI 线程（单元测试 / 无显示器）：直接执行。
            action();
        }
    }

    /// <summary>设置变更后重新读数据（语言 / 范围 / 数据源 / 定时器 / 监听器）。</summary>
    public void ApplySettings()
    {
        L10n.ResetCache();
        if (RunsBackground)
        {
            // Mac 的 applySettings 顺序：restartTimer() → setupWatcher() → DiskStore.applySettings() → refresh()。
            RestartFallbackTimer();
            ApplyBackgroundInterval();
            SetupWatcher();
        }
        Disk.ApplySettings();
        Config.ResetCache();
        // 刷新可能跑 CLI（几秒）：放到后台，别卡住设置页。
        Task.Run(() => Refresh(RefreshTrigger.UserInitiated));
    }
}

/// <summary>`kanjo disk --json --max-age 21600 [--rescan]` / `disk clean` 的数据源。</summary>
public sealed class CliCliDiskSource : ICancellableDiskSource
{
    private readonly CliRunner _runner;
    private readonly bool _rescan;

    public CliCliDiskSource(CliRunner runner, bool rescan)
    {
        _runner = runner;
        _rescan = rescan;
    }

    public DiskReport Load() => _rescan
        ? _runner.Disk(rescan: true)
        : _runner.Disk(maxAge: TimeSpan.FromHours(6));

    public DiskReport Load(CancellationToken cancellationToken) => _rescan
        ? _runner.Disk(rescan: true, cancellationToken: cancellationToken)
        : _runner.Disk(maxAge: TimeSpan.FromHours(6), cancellationToken: cancellationToken);

    public CleanResult Clean(IReadOnlyList<string> ids, string? olderThan, bool confirmed, IReadOnlyList<string>? onlyPaths = null) =>
        _runner.DiskClean(ids, olderThan, confirmed, onlyPaths);

    public CleanResult CleanMergedWorktrees(bool confirmed, IReadOnlyList<string>? onlyPaths = null) =>
        _runner.DiskClean([], null, confirmed, onlyPaths, mergedWorktrees: true);
}
