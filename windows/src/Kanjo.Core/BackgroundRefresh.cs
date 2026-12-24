namespace Kanjo.Core;

/// <summary>刷新触发方式（对应 Mac 的 qualityOfService：userInitiated / background）。</summary>
public enum RefreshTrigger
{
    UserInitiated,
    Background,
}

/// <summary>一次性的 / 周期性的后台计时器。测试注入假实现，运行时不碰真实时钟。</summary>
public interface IBackgroundTimer : IDisposable
{
    bool IsActive { get; }
}

/// <summary>后台计时器工厂：只提供「延时执行一次」和「每 N 秒执行一次」两件事。</summary>
public interface IBackgroundScheduler
{
    IBackgroundTimer ScheduleOnce(TimeSpan delay, Action callback);

    IBackgroundTimer SchedulePeriodic(TimeSpan interval, Action callback);
}

/// <summary>真实实现：<see cref="Timer"/>（线程池，不占 UI 线程）。</summary>
public sealed class ThreadPoolBackgroundScheduler : IBackgroundScheduler
{
    public static ThreadPoolBackgroundScheduler Shared { get; } = new();

    private sealed class TimerHandle : IBackgroundTimer
    {
        private readonly Timer _timer;
        private readonly object _lock = new();
        private bool _active = true;

        public TimerHandle(Timer timer) => _timer = timer;

        public bool IsActive
        {
            get { lock (_lock) return _active; }
        }

        internal bool TryComplete(bool dispose)
        {
            lock (_lock)
            {
                if (!_active) return false;
                _active = false;
            }
            if (dispose) _timer.Dispose();
            return true;
        }

        public void Dispose() => TryComplete(dispose: true);
    }

    public IBackgroundTimer ScheduleOnce(TimeSpan delay, Action callback)
    {
        if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
        TimerHandle? handle = null;
        var timer = new Timer(_ =>
        {
            if (handle is null || !handle.TryComplete(dispose: true)) return;
            callback();
        }, null, Timeout.Infinite, Timeout.Infinite);
        handle = new TimerHandle(timer);
        timer.Change(delay, Timeout.InfiniteTimeSpan);
        return handle;
    }

    public IBackgroundTimer SchedulePeriodic(TimeSpan interval, Action callback)
    {
        if (interval <= TimeSpan.Zero) interval = TimeSpan.FromSeconds(1);
        TimerHandle? handle = null;
        var timer = new Timer(_ =>
        {
            if (handle is null || !handle.IsActive) return;
            callback();
        }, null, Timeout.Infinite, Timeout.Infinite);
        handle = new TimerHandle(timer);
        timer.Change(interval, interval);
        return handle;
    }
}

/// <summary>
/// 调度用的时间：从单调时钟推出来，不随墙上时钟变化（NTP 校时、手动改时间、时区）。
/// <see cref="Environment.TickCount64"/>（GetTickCount64）在 Windows 上睡眠期间也继续走，
/// 所以睡过去的时间唤醒后仍算作已经过去（刷新该到点了就补刷）。
/// 墙上时间只在构造时取一次当起点，之后只用单调读数往前加。
/// </summary>
public sealed class MonotonicClock
{
    private readonly Func<long> _ticksMs;
    private readonly long _originTicks;
    private readonly DateTimeOffset _origin;

    /// <summary>进程共享的时钟（运行时用）。</summary>
    public static MonotonicClock System { get; } = new();

    /// <param name="ticksMs">毫秒单调读数；测试注入假值。默认 <see cref="Environment.TickCount64"/>。</param>
    /// <param name="origin">起点对应的墙上时间；默认现在。</param>
    public MonotonicClock(Func<long>? ticksMs = null, DateTimeOffset? origin = null)
    {
        _ticksMs = ticksMs ?? (() => Environment.TickCount64);
        _origin = origin ?? DateTimeOffset.UtcNow;
        _originTicks = _ticksMs();
    }

    public DateTimeOffset Now => _origin.AddMilliseconds(_ticksMs() - _originTicks);
}

/// <summary>
/// 后台刷新的编排（Mac <c>ReportStore</c> 里 scheduler / timer / watcher / 电源事件那部分）：
/// <list type="bullet">
/// <item>文件变化 → <see cref="RefreshScheduler.OnFileEvent"/> → 按后台刷新间隔要求后台刷新；</item>
/// <item>兜底定时器（设置里的「Fallback refresh interval」）→ <see cref="RefreshScheduler.OnFallbackTimerFired"/>；</item>
/// <item>睡眠 / 唤醒 / 节电模式 / 系统繁忙 → 暂停与补刷；</item>
/// <item>面板打开 → 只有显示的是启动缓存旧报告（或从没刷过）才刷一次。</item>
/// </list>
/// 计时器、监听器、电源事件都从外面注入；真正的数据加载由 <see cref="RefreshRequested"/> 的订阅者完成。
/// </summary>
public sealed class RefreshEngine : IDisposable
{
    private readonly object _lock = new();
    private readonly IBackgroundScheduler _timers;
    private readonly Func<DateTimeOffset> _clock;
    private readonly RefreshScheduler _scheduler;

    private ILogWatcherFactory? _watcherFactory;
    private IPowerMonitor? _power;
    private ILogWatcher? _watcher;
    private IBackgroundTimer? _scheduled;
    private long _scheduledGeneration;
    private IBackgroundTimer? _fallback;
    private IBackgroundTimer? _busyCheck;
    private bool _disposed;

    /// <summary>系统繁忙时每隔这么久再看一次（Mac 的 busyCheckTimer）。</summary>
    public static readonly TimeSpan BusyRecheckInterval = TimeSpan.FromSeconds(60);

    public RefreshEngine(IBackgroundScheduler? timers = null, Func<DateTimeOffset>? clock = null,
        int fallbackMinutes = RefreshScheduler.DefaultFallbackMinutes, TimeSpan? backgroundInterval = null)
    {
        _timers = timers ?? ThreadPoolBackgroundScheduler.Shared;
        // 默认用单调时钟：墙上时间被往回调时，间隔不能跟着变长或变短。
        _clock = clock ?? (() => MonotonicClock.System.Now);
        _scheduler = new RefreshScheduler(fallbackMinutes, backgroundInterval: backgroundInterval);
    }

    /// <summary>后台刷新前问一次「系统忙不忙」；null = 不检查。只在后台线程上调用。</summary>
    public Func<bool>? SystemBusyProbe { get; set; }

    public TimeSpan BackgroundInterval
    {
        get { lock (_lock) return _scheduler.BackgroundInterval; }
    }

    public bool IsSystemBusy
    {
        get { lock (_lock) return _scheduler.IsSystemBusy; }
    }

    /// <summary>设置页改了「Background refresh」：已排好的刷新按新间隔重排。</summary>
    public void SetBackgroundInterval(TimeSpan interval)
    {
        lock (_lock)
        {
            if (_disposed) return;
            var action = _scheduler.OnBackgroundIntervalChanged(interval, _clock());
            // 设置页在 UI 线程上调这里：按新间隔已经到点的刷新也交给计时器（线程池），
            // 不能在当前线程上跑繁忙探针和 CLI。
            if (action.Kind == RefreshActionKind.ScheduleRefresh) ArmLocked(action.Delay);
        }
    }

    /// <summary>需要开始一次刷新（<see cref="RefreshTrigger.UserInitiated"/> 来自托盘 / 面板按钮）。</summary>
    public event Action<RefreshTrigger>? RefreshRequested;

    /// <summary>系统时区换了：订阅者重画显示时间的地方（在后台线程上触发）。</summary>
    public event Action? TimeZoneChanged;

    public int FallbackMinutes
    {
        get { lock (_lock) return _scheduler.FallbackMinutes; }
    }

    public bool IsRefreshing
    {
        get { lock (_lock) return _scheduler.IsRefreshing; }
    }

    public bool IsAsleep
    {
        get { lock (_lock) return _scheduler.IsAsleep; }
    }

    public bool IsLowPowerMode
    {
        get { lock (_lock) return _scheduler.IsLowPowerMode; }
    }

    public bool PendingWakeRefresh
    {
        get { lock (_lock) return _scheduler.PendingWakeRefresh; }
    }

    public bool HasScheduledRefresh
    {
        get { lock (_lock) return _scheduled is { IsActive: true }; }
    }

    public bool HasFallbackTimer
    {
        get { lock (_lock) return _fallback is { IsActive: true }; }
    }

    public bool IsWatching
    {
        get { lock (_lock) return _watcher is { IsActive: true }; }
    }

    public IReadOnlyList<string> WatchedPaths
    {
        get { lock (_lock) return _watcher?.Paths ?? []; }
    }

    /// <summary>接上文件监听器与电源事件源（启动时调用一次）。</summary>
    public void Attach(ILogWatcherFactory watchers, IPowerMonitor? power)
    {
        lock (_lock)
        {
            if (_disposed) return;
            _watcherFactory = watchers;
            _power = power;
        }
        if (power is null) return;
        power.WillSuspend += HandleWillSuspend;
        power.DidResume += HandleDidResume;
        power.LowPowerModeChanged += HandleLowPowerModeChanged;
        power.TimeZoneChanged += HandleTimeZoneChanged;
        power.Start();
        // 轮询只在节电模式发生变化时通知。启动时已经开着的话，不读当前值就会一直当成没开。
        if (power.IsLowPowerMode) SetLowPowerMode(true);
    }

    /// <summary>
    /// 开始监听这些目录（Mac 的 <c>startLogWatcher</c>）。目录不存在时工厂会跳过；
    /// 一个都不剩就没有监听器，下次刷新时会再试（<see cref="IsWatching"/> 为 false）。
    /// </summary>
    public void StartWatcher(IReadOnlyList<string> paths)
    {
        ILogWatcher? old;
        ILogWatcher? created = null;
        lock (_lock)
        {
            if (_disposed) return;
            old = _watcher;
            _watcher = null;
            if (_watcherFactory is { } factory && paths.Count > 0)
            {
                created = factory.Start(paths, OnFileEvent);
            }
            _watcher = created;
        }
        old?.Dispose();
    }

    public void StopWatcher()
    {
        ILogWatcher? old;
        lock (_lock)
        {
            old = _watcher;
            _watcher = null;
        }
        old?.Dispose();
    }

    /// <summary>设置页改了「Fallback refresh interval」：销毁旧定时器，按新间隔重建（0 = 关）。</summary>
    public void RestartFallbackTimer(int minutes)
    {
        var migrated = RefreshScheduler.MigrateFallbackMinutes(minutes);
        lock (_lock)
        {
            _fallback?.Dispose();
            _fallback = null;
            _scheduler.FallbackMinutes = migrated;
            if (_disposed || migrated <= 0) return;
            _fallback = _timers.SchedulePeriodic(TimeSpan.FromMinutes(migrated), OnFallbackTick);
        }
    }

    /// <summary>文件监听器报来一个变化事件。</summary>
    public void OnFileEvent()
    {
        RefreshAction action;
        lock (_lock)
        {
            if (_disposed) return;
            action = _scheduler.OnFileEvent(_clock());
        }
        Handle(action);
    }

    /// <summary>一次刷新开始（<see cref="RefreshScheduler.OnRefreshStarted"/>：取消待触发的防抖任务）。</summary>
    public void BeginRefresh()
    {
        lock (_lock)
        {
            if (_disposed) return;
            CancelScheduledLocked();
            _scheduler.OnRefreshStarted(_clock());
        }
    }

    /// <summary>一次刷新结束（包括失败）：更新上次刷新时间，并按需要安排合并后的补刷。</summary>
    public void EndRefresh()
    {
        RefreshAction action;
        lock (_lock)
        {
            if (_disposed) return;
            action = _scheduler.OnRefreshFinished(_clock());
        }
        Handle(action);
    }

    /// <summary>面板打开：显示的是启动缓存旧报告（或从没刷过）才刷一次（Mac 的规则）。</summary>
    public void OnPanelOpened(bool isStaleReport = false)
    {
        bool should;
        lock (_lock)
        {
            if (_disposed) return;
            should = _scheduler.ShouldRefreshOnOpen(isStaleReport);
            if (should) CancelScheduledLocked();
        }
        if (should) RefreshRequested?.Invoke(RefreshTrigger.Background);
    }

    /// <summary>用户主动刷新（托盘右键 / 面板刷新按钮）：取消待触发的防抖任务，立刻刷。</summary>
    public void RequestRefresh()
    {
        lock (_lock)
        {
            if (_disposed) return;
            CancelScheduledLocked();
        }
        RefreshRequested?.Invoke(RefreshTrigger.UserInitiated);
    }

    /// <summary>系统将要睡眠（Mac <c>onWillSleep</c>）：取消待触发的刷新，标记为睡眠。</summary>
    public void Suspend()
    {
        lock (_lock)
        {
            if (_disposed) return;
            CancelScheduledLocked();
            _scheduler.OnSleep();
        }
    }

    /// <summary>系统唤醒（Mac <c>onDidWake</c>）。</summary>
    public void Resume()
    {
        RefreshAction action;
        lock (_lock)
        {
            if (_disposed) return;
            action = _scheduler.OnWake(_clock());
        }
        Handle(action);
    }

    /// <summary>节电模式开关（Mac <c>onPowerStateDidChange</c>）。</summary>
    public void SetLowPowerMode(bool enabled)
    {
        RefreshAction action;
        lock (_lock)
        {
            if (_disposed) return;
            // 打开节电：已挂的防抖刷新不能照常在节电时触发（调度器把它记成恢复后补刷）。
            if (enabled) CancelScheduledLocked();
            action = _scheduler.OnLowPowerModeChanged(enabled, _clock());
        }
        Handle(action);
    }

    private void HandleWillSuspend(object? sender, EventArgs e) => Suspend();

    private void HandleDidResume(object? sender, EventArgs e) => Resume();

    private void HandleLowPowerModeChanged(object? sender, LowPowerModeEventArgs e) =>
        SetLowPowerMode(e.Enabled);

    private void HandleTimeZoneChanged(object? sender, EventArgs e)
    {
        lock (_lock)
        {
            if (_disposed) return;
        }
        TimeZoneChanged?.Invoke();
        // 报告里的日期是按旧时区分的桶（CLI 写的 timezone 字段），按文件变化的节奏重读一次。
        OnFileEvent();
    }

    private void OnFallbackTick()
    {
        RefreshAction action;
        lock (_lock)
        {
            if (_disposed) return;
            action = _scheduler.OnFallbackTimerFired(_clock());
        }
        Handle(action);
    }

    private void OnScheduledTimer(long generation)
    {
        lock (_lock)
        {
            if (_disposed || generation != _scheduledGeneration || _scheduled is null) return;
            _scheduled = null;
            if (_scheduler.IsAsleep || _scheduler.IsLowPowerMode) return;
        }
        RequestBackgroundRefresh();
    }

    /// <summary>后台刷新的唯一出口：系统正忙就推迟，每分钟再看一次。</summary>
    private void RequestBackgroundRefresh()
    {
        // 这里马上就要刷新了，从忙变闲带出来的补刷动作不用再执行一遍。
        CheckBusy(resume: false);
        lock (_lock)
        {
            if (_disposed) return;
            if (_scheduler.IsSystemBusy)
            {
                CancelScheduledLocked();
                _scheduler.DeferForBusy();
                return;
            }
        }
        RefreshRequested?.Invoke(RefreshTrigger.Background);
    }

    private void OnBusyCheckTick() => CheckBusy(resume: true);

    /// <summary>问一次繁忙探针；<paramref name="resume"/> 时从忙变闲会补上推迟的刷新。</summary>
    private void CheckBusy(bool resume)
    {
        if (SystemBusyProbe is not { } probe) return;
        bool busy;
        try
        {
            busy = probe();
        }
        catch (Exception)
        {
            busy = false;
        }
        RefreshAction action;
        lock (_lock)
        {
            if (_disposed || busy == _scheduler.IsSystemBusy) return;
            action = _scheduler.OnSystemBusyChanged(busy, _clock());
            _busyCheck?.Dispose();
            _busyCheck = busy ? _timers.SchedulePeriodic(BusyRecheckInterval, OnBusyCheckTick) : null;
            if (!resume) return;
        }
        Handle(action);
    }

    private void Handle(RefreshAction action)
    {
        switch (action.Kind)
        {
            case RefreshActionKind.RefreshNow:
                lock (_lock)
                {
                    if (_disposed) return;
                    CancelScheduledLocked();
                }
                RequestBackgroundRefresh();
                return;
            case RefreshActionKind.ScheduleRefresh:
                ScheduleBackground(action.Delay);
                return;
            default:
                return;
        }
    }

    private void ScheduleBackground(TimeSpan delay)
    {
        if (delay <= TimeSpan.Zero)
        {
            lock (_lock)
            {
                if (_disposed) return;
                CancelScheduledLocked();
            }
            RequestBackgroundRefresh();
            return;
        }
        lock (_lock)
        {
            if (_disposed) return;
            ArmLocked(delay);
        }
    }

    private void ArmLocked(TimeSpan delay)
    {
        CancelScheduledLocked();
        var generation = ++_scheduledGeneration;
        _scheduled = _timers.ScheduleOnce(delay, () => OnScheduledTimer(generation));
    }

    private void CancelScheduledLocked()
    {
        _scheduledGeneration++;
        _scheduled?.Dispose();
        _scheduled = null;
    }

    public void Dispose()
    {
        ILogWatcher? watcher;
        IPowerMonitor? power;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            CancelScheduledLocked();
            _fallback?.Dispose();
            _fallback = null;
            _busyCheck?.Dispose();
            _busyCheck = null;
            watcher = _watcher;
            _watcher = null;
            power = _power;
            _power = null;
        }
        watcher?.Dispose();
        if (power is null) return;
        power.WillSuspend -= HandleWillSuspend;
        power.DidResume -= HandleDidResume;
        power.LowPowerModeChanged -= HandleLowPowerModeChanged;
        power.TimeZoneChanged -= HandleTimeZoneChanged;
        power.Dispose();
    }
}
