using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// 后台行为（批次 3）：文件监听 → 防抖 → 刷新、兜底定时器重排、睡眠 / 唤醒 / 节电模式、
/// 面板打开刷新。全部用假计时器与假监听器，不碰真实时钟。
/// </summary>
public sealed class RefreshEngineTests : KanjoTestCase
{
    private static DateTimeOffset At(double seconds) => DateTimeOffset.FromUnixTimeSeconds((long)seconds);

    private sealed class Clock
    {
        public DateTimeOffset Now { get; set; } = At(1_000);

        public void Advance(double seconds) => Now = Now.AddSeconds(seconds);
    }

    private static (RefreshEngine Engine, FakeBackgroundScheduler Timers, FakeLogWatcherFactory Watchers,
        FakePowerMonitor Power, Clock Clock, List<RefreshTrigger> Refreshes) NewEngine(int fallbackMinutes = 30)
    {
        var timers = new FakeBackgroundScheduler();
        var watchers = new FakeLogWatcherFactory();
        var power = new FakePowerMonitor();
        var clock = new Clock();
        var engine = new RefreshEngine(timers, () => clock.Now, fallbackMinutes);
        var refreshes = new List<RefreshTrigger>();
        engine.RefreshRequested += trigger => refreshes.Add(trigger);
        engine.Attach(watchers, power);
        return (engine, timers, watchers, power, clock, refreshes);
    }

    [Fact]
    public void TestFileEventSchedulesDebouncedRefresh()
    {
        var (engine, timers, watchers, _, clock, refreshes) = NewEngine();
        using var _engine = engine;
        watchers.Missing.Clear();
        engine.StartWatcher(["/tmp/kanjo-logs"]);
        Assert.True(engine.IsWatching);

        // 事件落在 t=1000；上次刷新时间是「很久以前」，所以只等 5 秒。
        watchers.RaiseFileEvent();
        var pending = timers.LastPending;
        Assert.NotNull(pending);
        Assert.Equal(TimeSpan.FromSeconds(5), pending!.Delay);
        Assert.Empty(refreshes);

        // 期间再来事件：不重新计时。
        clock.Advance(2);
        watchers.RaiseFileEvent();
        Assert.Same(pending, timers.LastPending);

        // 计时器到点 → 后台刷新一次。
        timers.LastPending!.Fire();
        Assert.Equal([RefreshTrigger.Background], refreshes);
    }

    [Fact]
    public void TestIntervalChangeReschedulesPendingRefresh()
    {
        var (engine, timers, watchers, _, clock, _) = NewEngine();
        using var _engine = engine;
        engine.StartWatcher(["/tmp/kanjo-logs"]);
        engine.BeginRefresh();
        engine.EndRefresh();

        clock.Advance(10);
        watchers.RaiseFileEvent();
        var armed = timers.LastPending!;
        Assert.Equal(TimeSpan.FromSeconds(50), armed.Delay);

        engine.SetBackgroundInterval(TimeSpan.FromMinutes(5));
        Assert.True(armed.WasCancelled);
        Assert.Equal(TimeSpan.FromSeconds(290), timers.LastPending!.Delay);
        Assert.Equal(TimeSpan.FromMinutes(5), engine.BackgroundInterval);
    }

    [Fact]
    public void TestIntervalChangeNeverRefreshesOnTheCallingThread()
    {
        var (engine, timers, watchers, _, clock, refreshes) = NewEngine();
        using var _engine = engine;
        var probes = 0;
        engine.SystemBusyProbe = () =>
        {
            probes++;
            return false;
        };
        engine.SetBackgroundInterval(TimeSpan.FromMinutes(5));
        engine.StartWatcher(["/tmp/kanjo-logs"]);
        engine.BeginRefresh();
        engine.EndRefresh();
        clock.Advance(10);
        watchers.RaiseFileEvent();
        var armed = timers.LastPending!;

        // 换成 1 分钟时这次刷新早就到点了：只排到计时器上，调用方不跑探针也不跑刷新。
        clock.Advance(60);
        engine.SetBackgroundInterval(TimeSpan.FromMinutes(1));
        Assert.Empty(refreshes);
        Assert.Equal(0, probes);
        Assert.True(armed.WasCancelled);
        Assert.Equal(TimeSpan.Zero, timers.LastPending!.Delay);

        timers.LastPending!.Fire();
        Assert.Equal([RefreshTrigger.Background], refreshes);
        Assert.Equal(1, probes);
    }

    [Fact]
    public void TestBusySystemDefersBackgroundRefresh()
    {
        var (engine, timers, watchers, _, clock, refreshes) = NewEngine();
        using var _engine = engine;
        var busy = true;
        engine.SystemBusyProbe = () => busy;
        engine.StartWatcher(["/tmp/kanjo-logs"]);

        watchers.RaiseFileEvent();
        timers.LastPending!.Fire();
        Assert.Empty(refreshes);
        Assert.True(engine.IsSystemBusy);
        Assert.True(engine.PendingWakeRefresh);
        Assert.Equal(RefreshEngine.BusyRecheckInterval, timers.Periodic!.Interval);

        // 还忙着：再看一次仍然不刷。
        clock.Advance(60);
        timers.Periodic!.Fire();
        Assert.Empty(refreshes);

        busy = false;
        clock.Advance(60);
        var check = timers.Periodic!;
        check.Fire();
        Assert.Equal([RefreshTrigger.Background], refreshes);
        Assert.True(check.WasCancelled);
        Assert.False(engine.IsSystemBusy);
    }

    [Fact]
    public void TestRefreshCompletionCoalescesEventsDuringRun()
    {
        var (engine, timers, watchers, _, clock, refreshes) = NewEngine();
        using var _engine = engine;
        engine.StartWatcher(["/tmp/kanjo-logs"]);

        engine.BeginRefresh();
        Assert.True(engine.IsRefreshing);
        Assert.Null(timers.LastPending); // 开始刷新会取消待触发的防抖任务

        watchers.RaiseFileEvent();
        Assert.Empty(refreshes);

        clock.Advance(5);
        engine.EndRefresh();
        Assert.True(engine.HasScheduledRefresh);
        timers.LastPending!.Fire();
        Assert.Equal([RefreshTrigger.Background], refreshes);
    }

    [Fact]
    public void TestFallbackTimerUsesSettingAndRestarts()
    {
        var (engine, timers, _, _, clock, refreshes) = NewEngine(fallbackMinutes: 0);
        using var _engine = engine;

        // 刚刷过一次（t=1000），所以兜底定时器到点那一刻还没到间隔。
        engine.BeginRefresh();
        engine.EndRefresh();

        // 0 = 关：没有定时器。
        engine.RestartFallbackTimer(0);
        Assert.False(engine.HasFallbackTimer);
        Assert.Null(timers.Periodic);

        // 打开：每 30 分钟一次；此时还没到 30 分钟，不刷。
        engine.RestartFallbackTimer(30);
        Assert.True(engine.HasFallbackTimer);
        Assert.Equal(TimeSpan.FromMinutes(30), timers.Periodic!.Interval);
        timers.Periodic.Fire();
        Assert.Empty(refreshes);

        // 改了间隔：旧定时器被销毁，新的是 15 分钟。
        var old = timers.Periodic!;
        engine.RestartFallbackTimer(15);
        Assert.True(old.WasCancelled);
        Assert.Equal(TimeSpan.FromMinutes(15), timers.Periodic!.Interval);
        Assert.Equal(15, engine.FallbackMinutes);

        // 过了兜底间隔再响：刷一次。
        clock.Advance(16 * 60);
        timers.Periodic!.Fire();
        Assert.Equal([RefreshTrigger.Background], refreshes);
    }

    [Fact]
    public void TestFallbackMigrationKeepsStoredSetting()
    {
        var (engine, timers, _, _, _, _) = NewEngine(fallbackMinutes: 0);
        using var _engine = engine;

        // 5 分钟是旧版的默认值：迁移成 30（和 RefreshScheduler 一致）。
        engine.RestartFallbackTimer(5);
        Assert.Equal(30, engine.FallbackMinutes);
        Assert.Equal(TimeSpan.FromMinutes(30), timers.Periodic!.Interval);
    }

    [Fact]
    public void TestSleepSuppressesAndWakeRefreshes()
    {
        var (engine, timers, watchers, power, clock, refreshes) = NewEngine();
        using var _engine = engine;
        engine.StartWatcher(["/tmp/kanjo-logs"]);
        Assert.True(power.IsStarted);

        // 先刷一次，把 lastRefresh 设在 t=1000。
        engine.BeginRefresh();
        engine.EndRefresh();

        power.RaiseSuspend();
        Assert.True(engine.IsAsleep);
        Assert.False(engine.HasScheduledRefresh);

        // 睡眠期间的事件只记下来，不安排刷新（Mac：pendingWakeRefresh）。
        clock.Advance(60);
        watchers.RaiseFileEvent();
        Assert.True(engine.PendingWakeRefresh);
        Assert.Null(timers.LastPending);
        Assert.Empty(refreshes);

        // 唤醒：距上次刷新已超过后台间隔 → 立刻刷。
        clock.Advance(120);
        power.RaiseResume();
        Assert.False(engine.IsAsleep);
        Assert.False(engine.PendingWakeRefresh);
        Assert.Equal([RefreshTrigger.Background], refreshes);
    }

    [Fact]
    public void TestWakeShortlyAfterRefreshSchedulesInsteadOfBursting()
    {
        var (engine, timers, watchers, power, clock, refreshes) = NewEngine();
        using var _engine = engine;
        engine.StartWatcher(["/tmp/kanjo-logs"]);

        engine.BeginRefresh();
        engine.EndRefresh();

        power.RaiseSuspend();
        watchers.RaiseFileEvent();
        clock.Advance(10);
        power.RaiseResume();

        // 距上次刷新只有 10 秒：安排剩下的 50 秒再刷，不立刻刷。
        Assert.Empty(refreshes);
        Assert.Equal(TimeSpan.FromSeconds(50), timers.LastPending!.Delay);
    }

    /// <summary>防抖刷新已经排好、电脑睡了：唤醒后要补刷（Suspend 取消了计时器，不能就此丢掉）。</summary>
    [Fact]
    public void TestScheduledRefreshSurvivesSleep()
    {
        var (engine, timers, watchers, power, clock, refreshes) = NewEngine();
        using var _engine = engine;
        engine.StartWatcher(["/tmp/kanjo-logs"]);

        watchers.RaiseFileEvent();
        Assert.True(engine.HasScheduledRefresh);
        power.RaiseSuspend();
        Assert.False(engine.HasScheduledRefresh);

        clock.Advance(30 * 60);
        power.RaiseResume();
        Assert.Equal([RefreshTrigger.Background], refreshes);
    }

    /// <summary>打开节电模式：已排好的防抖刷新要取消，关掉节电后再补。</summary>
    [Fact]
    public void TestLowPowerCancelsArmedRefresh()
    {
        var (engine, timers, watchers, power, clock, refreshes) = NewEngine();
        using var _engine = engine;
        engine.StartWatcher(["/tmp/kanjo-logs"]);

        watchers.RaiseFileEvent();
        var armed = timers.LastPending!;
        engine.SetLowPowerMode(true);
        Assert.False(engine.HasScheduledRefresh);
        Assert.True(armed.WasCancelled);
        Assert.Empty(refreshes);

        clock.Advance(600);
        engine.SetLowPowerMode(false);
        Assert.Equal([RefreshTrigger.Background], refreshes);
    }

    [Fact]
    public void TestLowPowerModeSuppressesAndResumes()
    {
        var (engine, timers, _, power, clock, refreshes) = NewEngine();
        using var _engine = engine;

        engine.BeginRefresh();
        engine.EndRefresh();
        engine.RestartFallbackTimer(30);

        power.RaiseLowPowerMode(true);
        Assert.True(engine.IsLowPowerMode);

        clock.Advance(3600);
        timers.Periodic!.Fire();
        Assert.True(engine.PendingWakeRefresh);
        Assert.Empty(refreshes);

        // 关掉节电模式：补刷一次（距上次刷新已经很久）。
        power.RaiseLowPowerMode(false);
        Assert.False(engine.IsLowPowerMode);
        Assert.Equal([RefreshTrigger.Background], refreshes);
    }

    [Fact]
    public void TestLowPowerAlreadyOnAtAttachSuppressesFallback()
    {
        var timers = new FakeBackgroundScheduler();
        var power = new FakePowerMonitor();
        // 挂上监听之前就已经是节电模式：事件发生在订阅之前，启动时必须读当前值。
        power.RaiseLowPowerMode(true);
        var clock = new Clock();
        var engine = new RefreshEngine(timers, () => clock.Now, 30);
        var refreshes = new List<RefreshTrigger>();
        engine.RefreshRequested += trigger => refreshes.Add(trigger);
        engine.Attach(new FakeLogWatcherFactory(), power);
        using var _engine = engine;

        Assert.True(engine.IsLowPowerMode);
        engine.RestartFallbackTimer(30);
        clock.Advance(3600);
        timers.Periodic!.Fire();
        Assert.Empty(refreshes);
        Assert.True(engine.PendingWakeRefresh);
    }

    /// <summary>系统时区换了：通知界面重画，并像文件变化一样排一次重读（报告按时区分日）。</summary>
    [Fact]
    public void TestTimeZoneChangeNotifiesAndSchedulesRefresh()
    {
        var (engine, timers, _, power, clock, refreshes) = NewEngine();
        using var _engine = engine;
        engine.BeginRefresh();
        engine.EndRefresh();
        clock.Advance(3600);
        var notified = 0;
        engine.TimeZoneChanged += () => notified++;

        power.RaiseTimeZoneChanged();

        Assert.Equal(1, notified);
        Assert.True(engine.HasScheduledRefresh);
        timers.LastPending!.Fire();
        Assert.Equal([RefreshTrigger.Background], refreshes);
    }

    [Fact]
    public void TestTimeZoneTrackerReportsOnlyRealChanges()
    {
        var zone = "China Standard Time";
        var tracker = new LocalTimeZoneTracker(() => zone);
        Assert.False(tracker.Check());

        zone = "Tokyo Standard Time";
        Assert.True(tracker.Check());
        Assert.False(tracker.Check());
    }

    /// <summary>读系统时区前要清掉 .NET 的缓存，否则改了时区读到的还是旧值。</summary>
    [Fact]
    public void TestReadingSystemTimeZoneDropsTheCache()
    {
        var cached = TimeZoneInfo.Local;
        var read = LocalTimeZoneTracker.ReadSystem();

        Assert.NotSame(cached, TimeZoneInfo.Local);
        Assert.StartsWith(TimeZoneInfo.Local.Id + "|", read);
    }

    [Fact]
    public void TestPanelOpenRefreshesOnlyWhenStale()
    {
        var (engine, _, _, _, clock, refreshes) = NewEngine();
        using var _engine = engine;

        // 从没刷过 → 打开面板就刷。
        engine.OnPanelOpened();
        Assert.Equal([RefreshTrigger.Background], refreshes);

        refreshes.Clear();
        engine.BeginRefresh();
        engine.EndRefresh();

        // 刷过之后打开面板不再刷（Mac：后台结果直接显示），多久以前刷的都一样。
        clock.Advance(3600);
        engine.OnPanelOpened();
        Assert.Empty(refreshes);

        // 显示的是启动缓存里的旧报告：刷。
        engine.OnPanelOpened(isStaleReport: true);
        Assert.Equal([RefreshTrigger.Background], refreshes);
    }

    [Fact]
    public void TestUserRefreshCancelsPendingDebounce()
    {
        var (engine, timers, watchers, _, _, refreshes) = NewEngine();
        using var _engine = engine;
        engine.StartWatcher(["/tmp/kanjo-logs"]);

        watchers.RaiseFileEvent();
        var debounced = timers.LastPending!;
        Assert.True(debounced.IsPending);

        engine.RequestRefresh();
        Assert.True(debounced.WasCancelled);
        Assert.Equal([RefreshTrigger.UserInitiated], refreshes);
    }

    [Fact]
    public void TestWatcherSkipsMissingDirectories()
    {
        var (engine, _, watchers, _, _, _) = NewEngine();
        using var _engine = engine;

        engine.StartWatcher(["/tmp/kanjo-missing"]);
        watchers.Missing.Add("/tmp/kanjo-missing");
        engine.StartWatcher(["/tmp/kanjo-missing"]);
        Assert.False(engine.IsWatching);
        Assert.Empty(engine.WatchedPaths);

        // 目录之后出现了：下一次刷新重建监听。
        watchers.Missing.Clear();
        engine.StartWatcher(["/tmp/kanjo-missing", "/tmp/kanjo-other"]);
        Assert.True(engine.IsWatching);
        Assert.Equal(["/tmp/kanjo-missing", "/tmp/kanjo-other"], engine.WatchedPaths);
    }

    [Fact]
    public void TestRestartingWatcherDisposesOldOne()
    {
        var (engine, _, watchers, _, _, _) = NewEngine();
        using var _engine = engine;

        engine.StartWatcher(["/tmp/a"]);
        var first = watchers.Current!;
        engine.StartWatcher(["/tmp/b"]);
        Assert.False(first.IsActive);
        Assert.Equal(["/tmp/b"], engine.WatchedPaths);
    }

    [Fact]
    public void TestStopWatcherClears()
    {
        var (engine, _, _, _, _, _) = NewEngine();
        using var _engine = engine;

        engine.StartWatcher(["/tmp/a"]);
        Assert.True(engine.IsWatching);
        engine.StopWatcher();
        Assert.False(engine.IsWatching);
    }

    [Fact]
    public void TestDisposeStopsEverything()
    {
        var (engine, timers, watchers, power, _, refreshes) = NewEngine();
        engine.StartWatcher(["/tmp/a"]);
        engine.RestartFallbackTimer(30);
        var watcher = watchers.Current!;
        var periodic = timers.Periodic!;

        engine.Dispose();

        Assert.False(watcher.IsActive);
        Assert.True(periodic.WasCancelled);
        Assert.Null(timers.LastPending);

        // 释放后收到的唤醒 / 事件不再触发刷新。
        power.RaiseResume();
        engine.OnPanelOpened();
        Assert.Empty(refreshes);
    }
}
