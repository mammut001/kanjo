using Kanjo.App;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// <see cref="AppServices"/> 的后台接线（用假计时器 / 假电源 / 假监听器，绝不碰真实时钟和真实设置）。
/// </summary>
public sealed class AppServicesBackgroundTests : KanjoTestCase
{
    private AppServices NewServices(FakeBackgroundScheduler timers, FakeLogWatcherFactory watchers,
        FakePowerMonitor power, params string[] args)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        return new AppServices(settings, args, TempDir(), timers, watchers, power);
    }

    [Fact]
    public void TestRefreshLoadsReportAndRecordsTime()
    {
        var services = NewServices(new FakeBackgroundScheduler(), new FakeLogWatcherFactory(),
            new FakePowerMonitor(), "--data", FixturePath);

        Assert.Null(services.Report);
        services.Refresh();
        Assert.NotNull(services.Report);
        Assert.Null(services.Error);
        Assert.NotNull(services.LastRefresh);
        Assert.False(services.IsLoading);
        Assert.False(services.Background.IsRefreshing);
    }

    [Fact]
    public void TestRefreshFailureKeepsPreviousReport()
    {
        var path = Path.Combine(TempDir(), "usage.json");
        File.Copy(FixturePath, path);
        var services = NewServices(new FakeBackgroundScheduler(), new FakeLogWatcherFactory(),
            new FakePowerMonitor(), "--data", path);

        services.Refresh();
        Assert.NotNull(services.Report);

        File.Delete(path);
        services.Refresh();
        Assert.NotNull(services.Report); // 和 Mac 一样保留上一份
        Assert.NotNull(services.Error);
        Assert.Contains("not found", services.Error, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>系统时区换了：面板和托盘跟着 Changed 重画，不用重启。</summary>
    [Fact]
    public void TestRefreshFailureDoesNotUpdateLastRefresh()
    {
        var path = Path.Combine(TempDir(), "usage.json");
        var services = NewServices(new FakeBackgroundScheduler(), new FakeLogWatcherFactory(),
            new FakePowerMonitor(), "--data", path);

        // 首次刷新就失败：LastRefresh 应保持为 null（底栏显示「not refreshed yet」）。
        services.Refresh();
        Assert.NotNull(services.Error);
        Assert.Null(services.LastRefresh);

        File.Copy(FixturePath, path);
        services.Refresh();
        Assert.Null(services.Error);
        var previous = services.LastRefresh;
        Assert.NotNull(previous);

        // 确保时钟已经前进，避免失败时误写入同一 tick 让断言假通过。
        Assert.True(SpinWait.SpinUntil(() => DateTimeOffset.UtcNow > previous!.Value, TimeSpan.FromSeconds(1)));

        File.Delete(path);
        services.Refresh();
        Assert.NotNull(services.Error);
        Assert.Equal(previous, services.LastRefresh);
    }

    [Fact]
    public void TestTimeZoneChangeRedraws()
    {
        var power = new FakePowerMonitor();
        var services = NewServices(new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), power,
            "--data", FixturePath);
        services.DispatchAction = action => action();
        var changed = 0;
        services.Changed += () => changed++;

        power.RaiseTimeZoneChanged();

        Assert.Equal(1, changed);
    }

    private sealed class CountingDiskSource : IDiskSource
    {
        public int Loads;

        public DiskReport Load()
        {
            Interlocked.Increment(ref Loads);
            return LoadDiskFixture();
        }

        public CleanResult Clean(IReadOnlyList<string> ids, string? olderThan, bool confirmed,
            IReadOnlyList<string>? onlyPaths = null) => throw new NotSupportedException();
    }

    /// <summary>用量刷新不扫磁盘（Mac 只在打开磁盘页或用户要求时扫），所以也不会在背后触发自动清理。</summary>
    [Fact]
    public void TestUsageRefreshNeverScansTheDisk()
    {
        var timers = new FakeBackgroundScheduler();
        var source = new CountingDiskSource();
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        var services = new AppServices(settings, ["--data", FixturePath], TempDir(), timers,
            new FakeLogWatcherFactory(), new FakePowerMonitor(), diskSource: source);

        services.Refresh();
        services.Refresh();

        Assert.DoesNotContain(timers.Entries, e => !e.IsPeriodic);
        Assert.False(services.Disk.IsLoading);
        Assert.Equal(0, source.Loads);
    }

    /// <summary>启动时仍先读上一次的磁盘报告缓存（和 Mac 一样），不为此扫一遍。</summary>
    [Fact]
    public void TestCachedDiskReportIsLoadedAtStartup()
    {
        var directory = TempDir();
        new DiskReportCache(directory).Save(LoadDiskFixture());
        var source = new CountingDiskSource();
        var services = new AppServices(Settings, ["--data", FixturePath], directory,
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(), diskSource: source);

        Assert.Equal(LoadDiskFixture(), services.Disk.Report);
        Assert.Equal(0, source.Loads);
    }

    [Fact]
    public void TestWatcherNotCreatedForFileSource()
    {
        var watchers = new FakeLogWatcherFactory();
        var services = NewServices(new FakeBackgroundScheduler(), watchers, new FakePowerMonitor());
        services.Settings.Set(SettingsKeys.SourceKind, "file");

        services.SetupWatcher();
        Assert.Empty(watchers.Created);
        Assert.False(services.Background.IsWatching);
        Assert.Empty(services.LogPaths);
    }

    [Fact]
    public void TestLatePathsDoNotStartWatcherAfterSourceChange()
    {
        foreach (var switchAway in new[] { false, true })
        {
            var watchers = new FakeLogWatcherFactory();
            var settings = AppSettings.InMemory();
            settings.Set(SettingsKeys.SourceKind, "cli");
            // No such command: the paths come from the fallback.
            settings.Set(SettingsKeys.CliCommand, "kanjo-command-that-does-not-exist export");
            var services = new AppServices(settings, [], TempDir(), new FakeBackgroundScheduler(), watchers,
                new FakePowerMonitor(), logPathsFallback: [TempDir()]);
            Action? late = null;
            services.DispatchAction = action => Volatile.Write(ref late, action);

            services.SetupWatcher();
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref late) is not null, TimeSpan.FromSeconds(30)));
            if (switchAway)
            {
                settings.Set(SettingsKeys.SourceKind, "file");
                services.SetupWatcher();
            }
            late!();
            Assert.Equal(!switchAway, services.Background.IsWatching);
            Assert.Equal(switchAway ? 0 : 1, services.LogPaths.Count);
        }
    }

    [Fact]
    public void TestWatcherNotCreatedWithDataOverride()
    {
        var watchers = new FakeLogWatcherFactory();
        var services = NewServices(new FakeBackgroundScheduler(), watchers, new FakePowerMonitor(),
            "--data", FixturePath);
        services.Settings.Set(SettingsKeys.SourceKind, "cli");

        services.SetupWatcher();
        Assert.Empty(watchers.Created);
    }

    [Fact]
    public void TestFallbackTimerFromSettingAndRestart()
    {
        var timers = new FakeBackgroundScheduler();
        var services = NewServices(timers, new FakeLogWatcherFactory(), new FakePowerMonitor(),
            "--data", FixturePath);
        services.Settings.Set(SettingsKeys.RefreshMinutes, 30);

        services.RestartFallbackTimer();
        Assert.Equal(TimeSpan.FromMinutes(30), timers.Periodic!.Interval);

        services.Settings.Set(SettingsKeys.RefreshMinutes, 60);
        services.RestartFallbackTimer();
        Assert.Equal(TimeSpan.FromMinutes(60), timers.Periodic!.Interval);
        Assert.Equal(60, services.Background.FallbackMinutes);

        services.Settings.Set(SettingsKeys.RefreshMinutes, 0);
        services.RestartFallbackTimer();
        Assert.False(services.Background.HasFallbackTimer);
    }

    [Fact]
    public void TestPanelOpenedRefreshesThroughEngine()
    {
        var services = NewServices(new FakeBackgroundScheduler(), new FakeLogWatcherFactory(),
            new FakePowerMonitor(), "--data", FixturePath);

        services.OnPanelOpened();
        Assert.NotNull(services.Report);
        Assert.NotNull(services.LastRefresh);
        Assert.False(services.Background.IsRefreshing);
    }

    [Fact]
    public void TestPowerEventsReachScheduler()
    {
        var timers = new FakeBackgroundScheduler();
        var power = new FakePowerMonitor();
        var services = NewServices(timers, new FakeLogWatcherFactory(), power, "--data", FixturePath);
        Assert.True(power.IsStarted);

        power.RaiseSuspend();
        Assert.True(services.Background.IsAsleep);

        power.RaiseLowPowerMode(true);
        Assert.True(services.Background.IsLowPowerMode);
        power.RaiseLowPowerMode(false);
        Assert.False(services.Background.IsLowPowerMode);

        power.RaiseResume();
        Assert.False(services.Background.IsAsleep);
    }

    [Fact]
    public void TestSnapshotModeDisablesBackground()
    {
        var power = new FakePowerMonitor();
        var services = NewServices(new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), power,
            "--snapshot", Path.Combine(TempDir(), "x.png"), "--data", FixturePath);

        Assert.True(services.SnapshotMode);
        Assert.False(services.RunsBackground);
        Assert.False(power.IsStarted);
    }

    [Fact]
    public void TestWindowModeRunsBackground()
    {
        var services = NewServices(new FakeBackgroundScheduler(), new FakeLogWatcherFactory(),
            new FakePowerMonitor(), "--window", "--data", FixturePath);
        Assert.True(services.RunsBackground);
    }

    [Fact]
    public async Task TestApplySettingsRearrangesTimer()
    {
        var timers = new FakeBackgroundScheduler();
        var services = NewServices(timers, new FakeLogWatcherFactory(), new FakePowerMonitor(),
            "--data", FixturePath);
        services.Settings.Set(SettingsKeys.RefreshMinutes, 15);

        // 刷新放到后台线程：等它通知「加载完成」（用信号等待，不用真实时钟）。
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        services.Changed += () =>
        {
            if (!services.IsLoading && services.Report is not null) done.TrySetResult(true);
        };

        services.ApplySettings();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromMinutes(15), timers.Periodic!.Interval);
    }

    [Fact]
    public void TestReportRunnerOverrideIsUsed()
    {
        var services = NewServices(new FakeBackgroundScheduler(), new FakeLogWatcherFactory(),
            new FakePowerMonitor(), "--data", FixturePath);
        var fake = new FakeReportRunner();
        services.UseReportRunner(fake);
        Assert.Same(fake, services.ReportRunnerOrNull());

        // 注入之后，发布 / 家庭上报都走假实现（不会起真实进程）。
        services.Settings.Set(SettingsKeys.PublishEnabled, true);
        services.Settings.Set(SettingsKeys.PublishRepoPath, "/repo");
        services.Publish.ReportDidRefresh(LoadFixture());
        Assert.Single(fake.Calls);
        Assert.Equal("publish-usage", fake.Calls[0].Kind);
    }
}

public sealed class SupersededProcessTests : KanjoTestCase
{
    [Fact]
    public async Task NewRefreshCancelsPreviousCliProcess()
    {
        var dir = TempDir();
        Directory.CreateDirectory(Path.Combine(dir, "kanjo"));
        var marker = Path.Combine(dir, "started");
        var script = $"""
            import os, pathlib, sys, time
            marker = pathlib.Path({System.Text.Json.JsonSerializer.Serialize(marker)})
            try:
                with marker.open('x') as f: f.write(str(os.getpid()))
                time.sleep(30)
            except FileExistsError:
                print(pathlib.Path({System.Text.Json.JsonSerializer.Serialize(FixturePath)}).read_text(encoding='utf-8'))
            """;
        File.WriteAllText(Path.Combine(dir, "kanjo", "__init__.py"), "");
        File.WriteAllText(Path.Combine(dir, "kanjo", "__main__.py"), script);
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.CliWorkingDirectory, dir);
        var services = new AppServices(settings, [], TempDir(), new FakeBackgroundScheduler(),
            new FakeLogWatcherFactory(), new FakePowerMonitor());
        var first = Task.Run(services.Refresh);
        var pid = 0;
        Assert.True(SpinWait.SpinUntil(() => TryReadPid(marker, out pid), TimeSpan.FromSeconds(10)));
        var second = Task.Run(services.Refresh);
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(services.Report);
        try
        {
            using var child = System.Diagnostics.Process.GetProcessById(pid);
            Assert.True(child.HasExited);
        }
        catch (ArgumentException) { }
    }

    // The child writes the marker while holding it open, so on Windows a read can race the
    // write and throw "being used by another process". Treat that as "not ready yet".
    private static bool TryReadPid(string path, out int pid)
    {
        pid = 0;
        try
        {
            return File.Exists(path) && int.TryParse(File.ReadAllText(path), out pid);
        }
        catch (IOException)
        {
            return false;
        }
    }
}
