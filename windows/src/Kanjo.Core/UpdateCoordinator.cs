namespace Kanjo.Core;

/// <summary>
/// 更新状态机：把 <see cref="IUpdateManager"/> 的「检查」和用户接受后的「下载 → 装上并重启」串起来，
/// 维护界面要读的 <see cref="Status"/>，并把通知切到 UI 线程。和 Mac（Sparkle）一样：
/// 检查只负责发现新版本，**不经用户同意绝不下载、绝不安装**。
///
/// 这里的每一条都对应界面上的东西：
/// <list type="bullet">
/// <item>Idle → Checking → UpToDate：设置页的「Checking… / You're up to date」；</item>
/// <item>Checking → Available(version)：面板和设置页的「Kanjo 0.5.3 is available」+「Update」，
///       按钮走 <see cref="InstallAsync"/>；</item>
/// <item>Available → Downloading(progress) → Ready(version) → 重启装上；</item>
/// <item>任何一步异常 → Failed(短消息)：可重试，下次定时检查还会再来。</item>
/// </list>
///
/// 同一时间只有一次检查：定时器、设置页按钮都调 <see cref="CheckNowAsync"/>，
/// 正在跑时直接拿到同一个 Task；下载安装期间不再检查。
/// 定时检查（启动 30 秒 + 每 6 小时）受「自动检查更新」开关控制，手动检查不受限。
/// 上次检查时间记在设置里，重启后还在。
/// </summary>
public sealed class UpdateCoordinator : IDisposable
{
    private readonly IUpdateManager? _manager;
    private readonly IBackgroundScheduler _timers;
    private readonly Action<Action> _dispatch;
    private readonly object _lock = new();

    private readonly AppSettings? _settings;

    private IBackgroundTimer? _firstCheck;
    private IBackgroundTimer? _periodic;
    private Task? _running;
    private Task? _installing;
    private int _runId;
    private DateTimeOffset? _lastCheckedAt;
    private UpdateStatus _status;
    private string? _dismissedVersion;
    private bool _disposed;

    /// <summary>状态变了（可能由后台线程触发；通知已经过 <c>dispatch</c>，到 UI 线程了）。</summary>
    public event Action? Changed;

    /// <param name="manager">Velopack 的窄接口；null = 不是安装版（开发运行 / 便携版）。</param>
    /// <param name="currentVersion">本进程的版本号（非安装版也显示）。</param>
    /// <param name="timers">定时器工厂（测试注入假实现）。</param>
    /// <param name="dispatch">把回调切到 UI 线程；默认直接执行（单元测试）。</param>
    /// <param name="settings">自动检查开关和上次检查时间存这里；null = 开关恒开、时间不落盘。</param>
    public UpdateCoordinator(IUpdateManager? manager, string currentVersion, IBackgroundScheduler? timers = null,
        Action<Action>? dispatch = null, AppSettings? settings = null)
    {
        _manager = manager;
        _timers = timers ?? ThreadPoolBackgroundScheduler.Shared;
        _dispatch = dispatch ?? (action => action());
        _settings = settings;
        _lastCheckedAt = settings?.GetDate(SettingsKeys.UpdateLastCheckedAt);
        CurrentVersion = currentVersion;
        _status = Stamp(manager is null
            ? UpdateStatus.NotInstalled(currentVersion)
            // 上次用户接受过、下载好了但没装上（重启没起来 / 进程中途退出）：直接进 Ready，界面立刻能重启更新。
            : manager.PendingRestartVersion is { Length: > 0 } pending
                ? new UpdateStatus(UpdateState.Ready, pending) { CurrentVersion = currentVersion }
                : new UpdateStatus(UpdateState.Idle) { CurrentVersion = currentVersion });
    }

    /// <summary>设置里的「自动检查更新」（默认开，和 Sparkle 的 SUEnableAutomaticChecks 一致）。</summary>
    public bool AutomaticChecks => _settings?.Bool(SettingsKeys.AutomaticUpdateChecks, true) ?? true;

    private UpdateStatus Stamp(UpdateStatus status) => status with { LastCheckedAt = _lastCheckedAt };

    /// <summary>本进程的版本号（设置页「Current version」）。</summary>
    public string CurrentVersion { get; }

    /// <summary>
    /// 截图专用：把一个假状态直接塞进来（不联网、不跑定时器）。
    /// 只有 <c>--snapshot</c> 模式会走这条路 —— 正常运行时状态一律来自 Velopack。
    /// </summary>
    public void SeedForSnapshot(UpdateStatus status)
    {
        lock (_lock)
        {
            if (_disposed) return;
            _status = status.CurrentVersion.Length == 0
                ? status with { CurrentVersion = CurrentVersion }
                : status;
        }
    }

    /// <summary>当前状态快照。</summary>
    public UpdateStatus Status
    {
        get { lock (_lock) return _status; }
    }

    /// <summary>已下载、可以立刻重启装上的版本；没有则为 null。</summary>
    public bool HasReadyUpdate => Status.State == UpdateState.Ready;

    /// <summary>用户关掉了哪个版本的横幅（下次启动不继承，见 <see cref="UpdateBanner"/>）。</summary>
    public string? DismissedVersion
    {
        get { lock (_lock) return _dismissedVersion; }
    }

    /// <summary>关闭横幅：只对当前这个版本有效。</summary>
    public void DismissBanner()
    {
        var version = Status.Version;
        if (version is not { Length: > 0 }) return;
        lock (_lock) _dismissedVersion = version;
        Notify();
    }

    /// <summary>启动后 30 秒第一次检查，之后每 6 小时一次（非安装版什么都不做）。</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_disposed || _manager is null || _firstCheck is not null) return;
            _firstCheck = _timers.ScheduleOnce(UpdatePolicy.InitialDelay, () =>
            {
                ScheduledCheck();
                lock (_lock)
                {
                    if (_disposed) return;
                    _periodic = _timers.SchedulePeriodic(UpdatePolicy.Interval, ScheduledCheck);
                }
            });
        }
    }

    /// <summary>定时器触发的检查：开关关着就什么都不做（定时器照跑，重新打开后自然恢复）。</summary>
    private void ScheduledCheck()
    {
        if (AutomaticChecks) _ = CheckNowAsync();
    }

    /// <summary>开关刚被改过：打开且离上次检查已超过一个周期时立刻补一次。</summary>
    public void OnAutomaticChecksChanged()
    {
        if (!AutomaticChecks) return;
        DateTimeOffset? last;
        lock (_lock) last = _lastCheckedAt;
        if (last is null || DateTimeOffset.UtcNow - last >= UpdatePolicy.Interval) _ = CheckNowAsync();
    }

    /// <summary>
    /// 只问有没有新版本（不下载）。正在检查时返回同一个 Task；正在下载安装时返回安装的那个。
    /// </summary>
    public Task CheckNowAsync()
    {
        IUpdateManager? manager;
        int runId;
        lock (_lock)
        {
            if (_disposed || _manager is null) return Task.CompletedTask;
            if (_installing is { IsCompleted: false }) return _installing;
            if (_running is { IsCompleted: false }) return _running;
            manager = _manager;
            runId = ++_runId;
            // 放到线程池：RunAsync 的第一件事就是改状态 + 发通知，不能在锁里跑用户回调。
            _running = Task.Run(() => RunAsync(manager, runId));
            return _running;
        }
    }

    private async Task RunAsync(IUpdateManager manager, int runId)
    {
        try
        {
            // 已经有可下载 / 可装上的版本：后台检查不能把那个按钮藏起来，检查失败时原样保留。
            var offered = Status is { State: UpdateState.Available or UpdateState.Ready } current ? current : null;
            if (offered is null)
                SetStatus(new UpdateStatus(UpdateState.Checking) { CurrentVersion = CurrentVersion });

            string? version = null;
            Exception? failure = null;
            try
            {
                version = await manager.CheckForUpdateAsync().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                failure = e;
            }
            if (IsDisposed) return;
            RecordCheck();

            if (failure is not null)
            {
                if (offered is null)
                {
                    Fail(failure, runId: runId);
                    return;
                }
                System.Diagnostics.Trace.WriteLine($"kanjo: update check failed: {failure.Message}");
                FinishRun(runId, offered);
                return;
            }

            // 已下载的版本：没有更新的就保持 Ready。
            if (offered is { State: UpdateState.Ready } &&
                (version is not { Length: > 0 } || version == offered.Version))
            {
                FinishRun(runId, offered);
                return;
            }

            FinishRun(runId, version is { Length: > 0 }
                ? new UpdateStatus(UpdateState.Available, version) { CurrentVersion = CurrentVersion }
                : new UpdateStatus(UpdateState.UpToDate) { CurrentVersion = CurrentVersion });
        }
        finally
        {
            lock (_lock)
            {
                if (_runId == runId) _running = null;
            }
        }
    }

    private void RecordCheck()
    {
        var now = DateTimeOffset.UtcNow;
        lock (_lock) _lastCheckedAt = now;
        _settings?.SetDate(SettingsKeys.UpdateLastCheckedAt, now);
    }

    /// <summary>
    /// 用户接受了更新：下载发现的那个版本，装上并重启。只在 Available（或上次安装失败、仍带版本号的
    /// Failed）时有效；重复点击返回同一个 Task。
    /// </summary>
    public Task InstallAsync()
    {
        lock (_lock)
        {
            if (_disposed || _manager is null) return Task.CompletedTask;
            if (_installing is { IsCompleted: false }) return _installing;
            if (_status is not { State: UpdateState.Available or UpdateState.Failed, Version.Length: > 0 })
                return Task.CompletedTask;
            _dismissedVersion = null;
            var manager = _manager;
            var checking = _running;
            _installing = Task.Run(() => InstallCoreAsync(manager, checking));
            return _installing;
        }
    }

    private async Task InstallCoreAsync(IUpdateManager manager, Task? checking)
    {
        try
        {
            if (checking is not null) await checking.ConfigureAwait(false);
            if (Status is not { State: UpdateState.Available or UpdateState.Failed, Version: { Length: > 0 } version })
                return;

            SetStatus(new UpdateStatus(UpdateState.Downloading, version) { CurrentVersion = CurrentVersion });
            var lastReported = 0;
            var progressGate = new object();
            try
            {
                // Velopack 的进度回调是 0–100，可能从任何线程来；SetStatus 会切到 UI 线程。
                // 相同的百分点只通知一次，1–99 还要跨过 5% 的档位：否则 0% / 100% 会把设置页反复重建。
                await manager.DownloadAsync(percent =>
                {
                    if (IsDisposed) return;
                    lock (progressGate)
                    {
                        if (percent == lastReported) return;
                        if (percent is > 0 and < 100 && percent - lastReported < 5) return;
                        lastReported = percent;
                    }
                    SetStatus(new UpdateStatus(UpdateState.Downloading, version, percent)
                    {
                        CurrentVersion = CurrentVersion,
                    });
                }, CancellationToken.None).ConfigureAwait(false);
                if (IsDisposed) return;

                FinishInstall(new UpdateStatus(UpdateState.Ready, version, 100) { CurrentVersion = CurrentVersion });
                manager.RestartToApply();
            }
            catch (Exception e)
            {
                Fail(e, version);
            }
        }
        finally
        {
            lock (_lock) _installing = null;
        }
    }

    /// <summary>和 <see cref="FinishRun"/> 一样：清掉「正在安装」和写入状态在同一把锁里。</summary>
    private void FinishInstall(UpdateStatus status)
    {
        lock (_lock)
        {
            _installing = null;
            if (_disposed) return;
            _status = Stamp(status);
        }
        Notify();
    }

    /// <summary>失败只记一句短消息（界面上可重试），下次定时检查会再试。</summary>
    private void Fail(Exception e, string? version = null, int? runId = null)
    {
        System.Diagnostics.Trace.WriteLine($"kanjo: update failed: {e.Message}");
        var status = new UpdateStatus(UpdateState.Failed, version, 0, UpdateStatusText.Shorten(e.Message))
        {
            CurrentVersion = CurrentVersion,
        };
        if (runId is { } id) FinishRun(id, status);
        else FinishInstall(status);
    }

    /// <summary>
    /// 写入终态并把 <see cref="_running"/> 清空放进同一把锁里：保证任何看到终态（或收到
    /// <see cref="Changed"/>）的调用方再调 <see cref="CheckNowAsync"/> 时，不会因为外层 Task
    /// 还没来得及切到 IsCompleted 而被误当成「上一次还在跑」。
    /// </summary>
    private void FinishRun(int runId, UpdateStatus status)
    {
        lock (_lock)
        {
            if (_runId == runId) _running = null;
            if (_disposed) return;
            _status = Stamp(status);
        }
        Notify();
    }

    /// <summary>
    /// 装上已下载的版本并重启（进程在这里退出）。界面上的横幅按钮、设置页按钮、托盘菜单都走这里。
    /// </summary>
    public void RestartToUpdate()
    {
        IUpdateManager? manager;
        string? version;
        lock (_lock)
        {
            if (_disposed) return;
            manager = _manager;
            version = _status.Version;
        }
        if (manager is null) return;

        // 更新器要换掉正在运行的 exe：不要占着 UI 线程（和托盘菜单原来的做法一致）。
        Task.Run(() =>
        {
            try
            {
                manager.RestartToApply();
            }
            catch (Exception e)
            {
                // 更新器起不来：显示原因，可以再点一次。
                Fail(e, version);
            }
        });
    }

    private bool IsDisposed
    {
        get { lock (_lock) return _disposed; }
    }

    private void SetStatus(UpdateStatus status)
    {
        lock (_lock)
        {
            if (_disposed) return;
            _status = Stamp(status);
        }
        Notify();
    }

    /// <summary>通知切到 UI 线程：面板 / 设置页收到后重建（和 <c>AppServices.Changed</c> 的规则一致）。</summary>
    private void Notify()
    {
        void Raise()
        {
            if (IsDisposed) return;
            Changed?.Invoke();
        }
        try
        {
            _dispatch(Raise);
        }
        catch (Exception)
        {
            // 没有 UI 线程（单元测试 / 无显示器）：直接执行。
            Raise();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _firstCheck?.Dispose();
            _firstCheck = null;
            _periodic?.Dispose();
            _periodic = null;
        }
    }
}
