using Xunit;

namespace Kanjo.Core.Tests;

public sealed class RefreshSchedulerTests : KanjoTestCase
{
    private static DateTimeOffset At(double seconds) => DateTimeOffset.FromUnixTimeSeconds((long)seconds);

    [Fact]
    public void TestFallbackMigration()
    {
        Assert.Equal(30, RefreshScheduler.MigrateFallbackMinutes(5));
        Assert.Equal(30, RefreshScheduler.MigrateFallbackMinutes(10));
        Assert.Equal(30, RefreshScheduler.MigrateFallbackMinutes(14));
        Assert.Equal(15, RefreshScheduler.MigrateFallbackMinutes(15));
        Assert.Equal(30, RefreshScheduler.MigrateFallbackMinutes(30));
        Assert.Equal(60, RefreshScheduler.MigrateFallbackMinutes(60));
        Assert.Equal(0, RefreshScheduler.MigrateFallbackMinutes(0));
    }

    [Fact]
    public void TestFileEventWaitsFiveSeconds()
    {
        var t0 = At(1000);
        var scheduler = new RefreshScheduler(lastRefreshTime: At(0));
        var action = scheduler.OnFileEvent(t0);
        Assert.Equal(RefreshActionKind.ScheduleRefresh, action.Kind);
        Assert.Equal(TimeSpan.FromSeconds(5), action.Delay);
    }

    [Fact]
    public void TestBackgroundIntervalBetweenRefreshes()
    {
        var scheduler = new RefreshScheduler(lastRefreshTime: At(1000));
        // 事件发生在上次刷新后 30s。默认后台间隔 60s → 1060 才能刷，延迟 30s。
        var action = scheduler.OnFileEvent(At(1030));
        Assert.Equal(30, (int)action.Delay.TotalSeconds);
        // 后续事件不把已经排好的刷新往后推。
        Assert.Equal(RefreshActionKind.None, scheduler.OnFileEvent(At(1040)).Kind);

        var slow = new RefreshScheduler(lastRefreshTime: At(1000), backgroundInterval: TimeSpan.FromSeconds(600));
        Assert.Equal(570, (int)slow.OnFileEvent(At(1030)).Delay.TotalSeconds);
    }

    [Fact]
    public void TestIntervalChangeReschedulesArmedRefresh()
    {
        var scheduler = new RefreshScheduler(lastRefreshTime: At(1000));
        Assert.Equal(RefreshActionKind.None,
            scheduler.OnBackgroundIntervalChanged(TimeSpan.FromSeconds(300), At(1010)).Kind);
        Assert.Equal(270, (int)scheduler.OnFileEvent(At(1030)).Delay.TotalSeconds);

        var action = scheduler.OnBackgroundIntervalChanged(TimeSpan.FromSeconds(30), At(1040));
        Assert.Equal(RefreshActionKind.ScheduleRefresh, action.Kind);
        Assert.Equal(TimeSpan.Zero, action.Delay);
    }

    [Fact]
    public void TestSystemBusyDefersUntilIdle()
    {
        var scheduler = new RefreshScheduler(lastRefreshTime: At(0));
        Assert.Equal(RefreshActionKind.None, scheduler.OnSystemBusyChanged(true, At(100)).Kind);
        Assert.Equal(RefreshActionKind.None, scheduler.OnFileEvent(At(200)).Kind);
        Assert.Equal(RefreshActionKind.None, scheduler.OnFallbackTimerFired(At(5000)).Kind);
        Assert.True(scheduler.PendingWakeRefresh);
        Assert.Equal(RefreshActionKind.RefreshNow, scheduler.OnSystemBusyChanged(false, At(5060)).Kind);
    }

    [Fact]
    public void TestBackgroundIntervalChoices()
    {
        Assert.Equal([30, 60, 300, 600], BackgroundRefreshInterval.Choices);
        Assert.Equal(60, BackgroundRefreshInterval.Resolve(45));
        Assert.Equal(300, BackgroundRefreshInterval.Resolve(300));
        var settings = AppSettings.InMemory();
        Assert.Equal(TimeSpan.FromSeconds(60), BackgroundRefreshInterval.From(settings));
        settings.Set(SettingsKeys.BackgroundRefreshSeconds, 30);
        Assert.Equal(TimeSpan.FromSeconds(30), BackgroundRefreshInterval.From(settings));
    }

    [Fact]
    public void TestBusyCpuThreshold()
    {
        Assert.True(SystemBusy.IsBusy(idleDelta: 5, totalDelta: 100));
        Assert.False(SystemBusy.IsBusy(idleDelta: 50, totalDelta: 100));
        Assert.False(SystemBusy.IsBusy(idleDelta: 0, totalDelta: 0));
    }

    [Fact]
    public void TestCoalesceEventsDuringRunningRefresh()
    {
        var scheduler = new RefreshScheduler(lastRefreshTime: At(800));
        scheduler.OnRefreshStarted(At(1000));

        Assert.Equal(RefreshActionKind.None, scheduler.OnFileEvent(At(1005)).Kind);
        Assert.True(scheduler.HasPendingEventWhileRefreshing);
        Assert.Equal(RefreshActionKind.None, scheduler.OnFileEvent(At(1010)).Kind);

        // 合并后的后续刷新从这次完成（1015）起再等一个后台间隔。
        var finishAction = scheduler.OnRefreshFinished(At(1015));
        Assert.Equal(60, (int)finishAction.Delay.TotalSeconds);
        Assert.False(scheduler.HasPendingEventWhileRefreshing);
    }

    [Fact]
    public void TestShouldRefreshOnOpen()
    {
        // Mac 的规则：打开面板只在显示启动缓存旧报告时刷新；从没刷成过也刷。
        Assert.True(new RefreshScheduler(lastRefreshTime: null).ShouldRefreshOnOpen());
        Assert.False(new RefreshScheduler(lastRefreshTime: At(950)).ShouldRefreshOnOpen());
        Assert.False(new RefreshScheduler(lastRefreshTime: At(0)).ShouldRefreshOnOpen());
        Assert.True(new RefreshScheduler(lastRefreshTime: At(950)).ShouldRefreshOnOpen(isStaleReport: true));

        var refreshing = new RefreshScheduler(lastRefreshTime: At(500));
        refreshing.OnRefreshStarted(At(1000));
        Assert.False(refreshing.ShouldRefreshOnOpen(isStaleReport: true));
    }

    [Fact]
    public void TestSleepAndWakeHandling()
    {
        var scheduler = new RefreshScheduler(lastRefreshTime: At(500));
        scheduler.OnSleep();
        Assert.True(scheduler.IsAsleep);

        Assert.Equal(RefreshActionKind.None, scheduler.OnFileEvent(At(600)).Kind);
        Assert.True(scheduler.PendingWakeRefresh);

        var wakeAction = scheduler.OnWake(At(1000));
        Assert.Equal(RefreshActionKind.RefreshNow, wakeAction.Kind);
        Assert.False(scheduler.IsAsleep);
        Assert.False(scheduler.PendingWakeRefresh);
    }

    [Fact]
    public void TestLowPowerModeHandling()
    {
        var scheduler = new RefreshScheduler(lastRefreshTime: At(500));
        scheduler.OnLowPowerModeChanged(true, At(600));
        Assert.True(scheduler.IsLowPowerMode);

        Assert.Equal(RefreshActionKind.None, scheduler.OnFallbackTimerFired(At(3000)).Kind);
        Assert.True(scheduler.PendingWakeRefresh);

        Assert.Equal(RefreshActionKind.RefreshNow,
            scheduler.OnLowPowerModeChanged(false, At(3100)).Kind);
    }

    /// <summary>节电模式下睡眠再唤醒：仍在节电，不能立刻跑一次完整导出（Mac：onWake 在低电量时返回 none）。</summary>
    [Fact]
    public void TestWakeDuringLowPowerModeDefers()
    {
        var scheduler = new RefreshScheduler(lastRefreshTime: At(0));
        scheduler.OnLowPowerModeChanged(true, At(100));
        scheduler.OnFileEvent(At(200));
        scheduler.OnSleep();

        Assert.Equal(RefreshActionKind.None, scheduler.OnWake(At(800)).Kind);
        Assert.True(scheduler.PendingWakeRefresh);
        Assert.Equal(RefreshActionKind.RefreshNow, scheduler.OnLowPowerModeChanged(false, At(900)).Kind);
    }

    /// <summary>已安排的防抖刷新遇到睡眠：唤醒后要补上，而不是丢掉。</summary>
    [Fact]
    public void TestSleepKeepsScheduledRefreshForWake()
    {
        var scheduler = new RefreshScheduler(lastRefreshTime: At(0));
        Assert.Equal(RefreshActionKind.ScheduleRefresh, scheduler.OnFileEvent(At(1000)).Kind);
        scheduler.OnSleep();

        Assert.Equal(RefreshActionKind.RefreshNow, scheduler.OnWake(At(2800)).Kind);
    }

    /// <summary>开启节电时已安排的刷新：转成「恢复后再刷」，关掉节电时补上。</summary>
    [Fact]
    public void TestLowPowerKeepsScheduledRefreshForResume()
    {
        var scheduler = new RefreshScheduler(lastRefreshTime: At(0));
        Assert.Equal(RefreshActionKind.ScheduleRefresh, scheduler.OnFileEvent(At(1000)).Kind);
        Assert.Equal(RefreshActionKind.None, scheduler.OnLowPowerModeChanged(true, At(1010)).Kind);
        Assert.True(scheduler.PendingWakeRefresh);

        Assert.Equal(RefreshActionKind.RefreshNow, scheduler.OnLowPowerModeChanged(false, At(2000)).Kind);
    }

    /// <summary>睡眠 / 节电中结束的刷新带着补刷：记成唤醒后刷新，而不是丢掉。</summary>
    [Fact]
    public void TestFollowUpFinishedWhileAsleepIsKeptForWake()
    {
        var scheduler = new RefreshScheduler(lastRefreshTime: At(0));
        scheduler.OnRefreshStarted(At(1000));
        scheduler.OnFileEvent(At(1005));
        scheduler.OnSleep();
        Assert.Equal(RefreshActionKind.None, scheduler.OnRefreshFinished(At(1010)).Kind);
        Assert.True(scheduler.PendingWakeRefresh);

        Assert.Equal(RefreshActionKind.RefreshNow, scheduler.OnWake(At(2000)).Kind);
    }

    /// <summary>唤醒时还有刷新在跑：补刷留给 OnRefreshFinished，不直接丢掉。</summary>
    [Fact]
    public void TestWakeWhileRefreshingKeepsFollowUp()
    {
        var scheduler = new RefreshScheduler(lastRefreshTime: At(0));
        scheduler.OnSleep();
        scheduler.OnFileEvent(At(500));
        scheduler.OnRefreshStarted(At(900));

        Assert.Equal(RefreshActionKind.None, scheduler.OnWake(At(1000)).Kind);
        Assert.True(scheduler.HasPendingEventWhileRefreshing);
        Assert.Equal(RefreshActionKind.ScheduleRefresh, scheduler.OnRefreshFinished(At(1010)).Kind);
    }

    [Fact]
    public void TestFallbackTimerFiresWhenDue()
    {
        var scheduler = new RefreshScheduler(30, At(0));
        Assert.Equal(RefreshActionKind.None, scheduler.OnFallbackTimerFired(At(20 * 60)).Kind);
        Assert.Equal(RefreshActionKind.RefreshNow, scheduler.OnFallbackTimerFired(At(30 * 60)).Kind);
    }

    [Fact]
    public void TestContinuousEventsRefreshOncePerInterval()
    {
        var scheduler = new RefreshScheduler(lastRefreshTime: null);
        var t0 = At(1000);
        var refreshStartTimes = new List<DateTimeOffset>();
        DateTimeOffset? scheduledRefreshTime = null;

        // 连续 10 分钟每 5s 一个事件（120 个间隔）
        for (var step = 0; step <= 120; step++)
        {
            var currentTime = t0.AddSeconds(step * 5);

            if (scheduledRefreshTime is { } scheduled && currentTime >= scheduled)
            {
                refreshStartTimes.Add(scheduled);
                scheduler.OnRefreshStarted(scheduled);
                scheduledRefreshTime = null;

                var finishTime = scheduled.AddSeconds(1);
                var finishAction = scheduler.OnRefreshFinished(finishTime);
                if (finishAction.Kind == RefreshActionKind.ScheduleRefresh)
                {
                    scheduledRefreshTime = finishTime + finishAction.Delay;
                }
            }

            var action = scheduler.OnFileEvent(currentTime);
            if (action.Kind == RefreshActionKind.ScheduleRefresh)
            {
                scheduledRefreshTime = currentTime + action.Delay;
            }
        }

        // 第一个事件 5s 后就刷一次
        Assert.NotEmpty(refreshStartTimes);
        Assert.Equal(TimeSpan.FromSeconds(5), refreshStartTimes[0] - t0);

        // 之后约每个后台间隔一次（>= 60s，<= 70s 因 5s 步长）
        Assert.True(refreshStartTimes.Count >= 8);
        for (var i = 1; i < refreshStartTimes.Count; i++)
        {
            var interval = refreshStartTimes[i] - refreshStartTimes[i - 1];
            Assert.True(interval >= TimeSpan.FromSeconds(60));
            Assert.True(interval <= TimeSpan.FromSeconds(70));
        }
    }

    [Fact]
    public void TestStaleScheduledTimerCallbackIsIgnoredAfterCancelOrReplace()
    {
        var timers = new FakeBackgroundScheduler();
        var watchers = new FakeLogWatcherFactory();
        var power = new FakePowerMonitor();
        var now = At(1_000);
        using var engine = new RefreshEngine(timers, () => now);
        var refreshes = new List<RefreshTrigger>();
        engine.RefreshRequested += trigger => refreshes.Add(trigger);
        engine.Attach(watchers, power);
        engine.StartWatcher(["/tmp/kanjo-logs"]);

        // 1. 替换旧定时器后，即使旧回调因并发竞态晚到，也不能触发刷新或清空新定时器。
        watchers.RaiseFileEvent();
        var first = timers.LastPending!;
        now = now.AddSeconds(1);
        engine.SetBackgroundInterval(TimeSpan.FromSeconds(30));
        var second = timers.LastPending!;
        Assert.NotSame(first, second);

        first.Callback();
        Assert.Empty(refreshes);
        Assert.True(engine.HasScheduledRefresh);

        // 2. 进入睡眠后，即使已排队的旧定时器回调晚到，也不能触发刷新。
        power.RaiseSuspend();
        second.Callback();
        Assert.Empty(refreshes);

        // 3. 唤醒并安排新定时器后再开节电模式，晚到回调同样被忽略。
        power.RaiseResume();
        Assert.Equal([RefreshTrigger.Background], refreshes);
        refreshes.Clear();
        engine.BeginRefresh();
        engine.EndRefresh();

        now = now.AddSeconds(5);
        watchers.RaiseFileEvent();
        var third = timers.LastPending!;
        power.RaiseLowPowerMode(true);
        third.Callback();
        Assert.Empty(refreshes);
    }

    [Fact]
    public void TestClockSetBackDoesNotStopRefreshes()
    {
        RefreshScheduler New() => new(lastRefreshTime: At(1_000_000), backgroundInterval: TimeSpan.FromSeconds(60));
        Assert.Equal(TimeSpan.FromSeconds(60), New().OnFileEvent(At(1000)).Delay);
        Assert.Equal(RefreshActionKind.RefreshNow, New().OnFallbackTimerFired(At(1000)).Kind);
        var asleep = New();
        asleep.OnSleep();
        asleep.OnFileEvent(At(1000));
        Assert.Equal(TimeSpan.FromSeconds(60), asleep.OnWake(At(1000)).Delay);
    }
}
