using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>磁盘页的已合并工作树、启动缓存、静默后台刷新、中部省略（和 Mac 对齐的部分）。</summary>
public sealed class DiskShellParityTests : KanjoTestCase
{
    private static DiskEntry Worktree(string id, long bytes, bool? merged, params string[] blocked) =>
        new(id, DiskKind.Worktrees, "/tmp/wt/" + id, bytes, 1, "", "", DiskDeletable.WhenClean,
            blocked.ToList(), null, "worktrees", "when_clean", merged, merged == true ? "main" : null);

    private static DiskReport Report(params DiskEntry[] entries) =>
        new(1, "2026-07-01T00:00:00Z", entries.Sum(e => e.Bytes), 0,
            new List<DiskAgent> { new("claude", "Claude Code", entries.Sum(e => e.Bytes), entries.ToList()) },
            null, null, null);

    [Fact]
    public void MergedSummaryOnlyOffersMergedAndUnblockedWorktrees()
    {
        var report = Report(
            Worktree("ready", 100, true),
            Worktree("dirty", 50, true, "uncommitted_changes"),
            Worktree("unmerged", 30, false),
            Worktree("unknown", 20, null));

        var summary = new MergedWorktreeSummary(report);

        Assert.Equal(2, summary.MergedCount);
        Assert.Equal(["ready"], summary.ReclaimableIds);
        Assert.Equal(100, summary.ReclaimableBytes);
    }

    [Fact]
    public void AutoCleanCandidatesSkipDisabledEmptyAndRepeatedSets()
    {
        var report = Report(Worktree("ready", 100, true));
        var none = new HashSet<string>(StringComparer.Ordinal);

        Assert.Null(MergedWorktreeAutoClean.Candidates(false, report, none));
        Assert.Null(MergedWorktreeAutoClean.Candidates(true, Report(Worktree("open", 1, false)), none));
        var ids = MergedWorktreeAutoClean.Candidates(true, report, none);
        Assert.NotNull(ids);
        Assert.Null(MergedWorktreeAutoClean.Candidates(true, report, ids));
    }

    [Fact]
    public void MergedCleanArgumentsKeepDryRunAndConfirmationFlags()
    {
        Assert.Equal(["disk", "clean", "--merged-worktrees", "--dry-run"],
            CliRunner.DiskCleanArguments([], null, confirmed: false, mergedWorktrees: true));
        Assert.Equal(["disk", "clean", "--merged-worktrees", "--only-paths", "-", "--yes"],
            CliRunner.DiskCleanArguments([], null, confirmed: true, onlyPaths: ["/tmp/a"], mergedWorktrees: true));
    }

    [Fact]
    public void DiskJsonKeepsMergedFields()
    {
        var json = DiskJson.Write(Report(Worktree("ready", 100, true), Worktree("old", 1, null)));

        var decoded = DiskDecoder.Decode(System.Text.Encoding.UTF8.GetBytes(json));

        var entries = decoded.AllEntries;
        Assert.True(entries[0].IsMergedWorktree);
        Assert.Equal("main", entries[0].MergedInto);
        Assert.Null(entries[1].Merged);
    }

    private sealed class MergedSource(DiskReport report) : IDiskSource
    {
        public int Cleans;
        public DiskReport Load() => report;

        public CleanResult Clean(IReadOnlyList<string> ids, string? olderThan, bool confirmed,
            IReadOnlyList<string>? onlyPaths = null) => throw new NotSupportedException();

        public CleanResult CleanMergedWorktrees(bool confirmed, IReadOnlyList<string>? onlyPaths = null)
        {
            Assert.True(confirmed);
            Interlocked.Increment(ref Cleans);
            return new CleanResult(["/tmp/wt/ready"], 100, []);
        }
    }

    [Fact]
    public void DiskStoreAutoCleanRunsOnceAndReportsTheResult()
    {
        var source = new MergedSource(Report(Worktree("ready", 100, true)));
        var store = new DiskStore(_ => (source, "test"), autoCleanMerged: () => true);

        store.RefreshBlocking();
        Assert.True(SpinWait.SpinUntil(() => store.AutoCleanRecord is not null, TimeSpan.FromSeconds(10)));
        store.RefreshBlocking();

        Assert.Equal(1, source.Cleans);
        Assert.Equal(100, store.AutoCleanRecord!.Result.FreedBytes);
        store.DismissAutoCleanRecord();
        Assert.Null(store.AutoCleanRecord);
    }

    [Fact]
    public void DiskStoreAutoCleanStaysOffByDefault()
    {
        var source = new MergedSource(Report(Worktree("ready", 100, true)));
        var store = new DiskStore(_ => (source, "test"), autoCleanMerged: () => false);

        store.RefreshBlocking();

        Assert.Equal(0, source.Cleans);
        Assert.Null(store.AutoCleanRecord);
    }

    private static string WriteLastExport(string directory, double scannedAt)
    {
        var doc = File.ReadAllText(FixturePath);
        var path = Path.Combine(directory, LastExportCache.FileName);
        File.WriteAllText(path,
            "{\"scanned_at\":" + JsonSerializer.Serialize(scannedAt) + ",\"doc\":" + doc + "}");
        return path;
    }

    private static double Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    [Fact]
    public void LastExportCacheReadsOnlyRecentReadableExports()
    {
        var dir = TempDir();
        var cache = new LastExportCache(dir);
        Assert.Null(cache.Load());

        WriteLastExport(dir, Now - 60);
        Assert.Equal(LoadFixture().GeneratedAt, cache.Load()?.GeneratedAt);

        WriteLastExport(dir, Now - 8 * 86400);
        Assert.Null(cache.Load());

        WriteLastExport(dir, Now + 3600);
        Assert.Null(cache.Load());

        File.WriteAllText(cache.FilePath, "{ not json");
        Assert.Null(cache.Load());
    }

    [Fact]
    public void LastExportCacheDirectoryFollowsTheCli()
    {
        var env = new Dictionary<string, string> { ["LOCALAPPDATA"] = "/local", ["XDG_CACHE_HOME"] = "/xdg" };
        string? Read(string key) => env.GetValueOrDefault(key);

        Assert.Equal(Path.Combine("/local", "kanjo", "cache"), LastExportCache.DefaultDirectory(Read, isWindows: true));
        Assert.Equal(Path.Combine("/xdg", "kanjo"), LastExportCache.DefaultDirectory(Read, isWindows: false));
        env["KANJO_CACHE_DIR"] = "/explicit";
        Assert.Equal("/explicit", LastExportCache.DefaultDirectory(Read, isWindows: true));
    }

    [Fact]
    public void StaleFooterShowsTimeAndAddsTheDateForOlderDays()
    {
        var zone = TimeZoneInfo.Utc;
        var now = Ts("2026-07-03T12:00:00Z");

        Assert.Equal(L10n.TrL("en", "menu.stale_updating", "09:12"),
            StaleReportText.FooterStatus("2026-07-03T09:12:00Z", zone, isLoading: true, now, "en"));
        var older = StaleReportText.FooterStatus("2026-07-01T18:00:00Z", zone, isLoading: false, now, "en");
        Assert.Contains("18:00", older);
        Assert.Contains("1", older.Replace("18:00", "", StringComparison.Ordinal));
        Assert.Equal(L10n.TrL("en", "menu.not_refreshed_yet"),
            StaleReportText.FooterStatus(null, zone, isLoading: false, now, "en"));
    }

    private AppServices CliServices(string cacheDirectory, Func<CancellationToken, UsageReport> load)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        settings.Set(SettingsKeys.SourceKind, "cli");
        // 指向不存在的目录：刷新后的 `kanjo paths` 就起不了真的 CLI，测试不碰本机数据。
        settings.Set(SettingsKeys.CliWorkingDirectory, Path.Combine(TempDir(), "no-cli"));
        var services = new AppServices(settings, [], TempDir(), new FakeBackgroundScheduler(),
            new FakeLogWatcherFactory(), new FakePowerMonitor(), familyTokens: new InMemoryFamilyTokenStorage(),
            loadCliReport: load)
        {
            LastExport = new LastExportCache(cacheDirectory),
        };
        services.Config.Runner = () => throw new InvalidOperationException("No CLI in tests");
        services.UseReportRunner(new FakeReportRunner());
        return services;
    }

    [Fact]
    public void LaunchCacheIsShownAsStaleUntilALiveRefreshSucceeds()
    {
        var dir = TempDir();
        WriteLastExport(dir, Now - 60);
        var fail = true;
        var services = CliServices(dir, _ => fail ? throw new InvalidOperationException("boom") : LoadFixture());

        services.ShowLastExport();
        Assert.NotNull(services.Report);
        Assert.True(services.IsStaleReport);
        Assert.Equal(services.Report!.GeneratedAt, services.StaleReportGeneratedAt);

        services.Refresh();
        Assert.True(services.IsStaleReport);
        Assert.NotNull(services.Error);
        Assert.NotNull(services.Report);

        fail = false;
        services.Refresh();
        Assert.False(services.IsStaleReport);
        Assert.Null(services.StaleReportGeneratedAt);
        Assert.Null(services.Error);
    }

    [Fact]
    public void LaunchCacheIsIgnoredForADataOverride()
    {
        var dir = TempDir();
        WriteLastExport(dir, Now - 60);
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.SourceKind, "cli");
        var services = new AppServices(settings, ["--data", FixturePath], TempDir(), new FakeBackgroundScheduler(),
            new FakeLogWatcherFactory(), new FakePowerMonitor())
        {
            LastExport = new LastExportCache(dir),
        };

        services.ShowLastExport();

        Assert.Null(services.Report);
        Assert.False(services.IsStaleReport);
    }

    [Fact]
    public void BackgroundRefreshIsQuietAndUserRefreshIsNot()
    {
        var services = CliServices(TempDir(), _ => LoadFixture());
        var sawLoading = false;
        services.Changed += () => sawLoading |= services.IsLoading;

        services.Refresh(RefreshTrigger.Background);
        Assert.True(sawLoading); // 第一次加载是看得见的

        sawLoading = false;
        services.Refresh(RefreshTrigger.Background);
        Assert.False(sawLoading);

        services.Refresh(RefreshTrigger.UserInitiated);
        Assert.True(sawLoading);
        Assert.False(services.IsLoading);
        Assert.Null(services.LoadingStartedAt);
    }

    [Fact]
    public void StaleCacheShowsLoadingOnlyForThePanelOpenRefresh()
    {
        var dir = TempDir();
        WriteLastExport(dir, Now - 60);
        var services = CliServices(dir, _ => throw new InvalidOperationException("boom"));
        services.ShowLastExport();
        var sawLoading = false;
        services.Changed += () => sawLoading |= services.IsLoading;

        // Mac 的后台重试即使还在显示旧报告也是静默的。
        services.Refresh(RefreshTrigger.Background);
        Assert.False(sawLoading);
        Assert.True(services.IsStaleReport);

        services.OnPanelOpened();
        Assert.True(sawLoading);
        Assert.False(services.IsLoading);
    }

    /// <summary>勾选框整个落在 16×16 的槽位里（曾经只露出左上角）。</summary>
    [Fact]
    public void EntryCheckBoxIsDrawnInsideItsSlot()
    {
        OnUi(() =>
        {
            var settings = AppSettings.InMemory();
            settings.Set(SettingsKeys.AppLanguage, "en");
            L10n.Store = settings;
            L10n.ResetCache();
            var services = new AppServices(settings, ["--snapshot"], TempDir(), new FakeBackgroundScheduler(),
                new FakeLogWatcherFactory(), new FakePowerMonitor(),
                diskSource: new MergedSource(Report(Worktree("ready", 100, true))));
            services.Disk.RefreshBlocking();
            var page = new DiskPage(services, expandAll: true, snapshot: false, () => { }, () => { });
            var window = new Window { Width = Metrics.PanelWidth, Height = Metrics.PanelHeight, Content = page };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                // 第一个是「自动清理」开关，它没有包在槽位里。
                var check = page.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Content is null);
                var slot = check.GetVisualAncestors().OfType<Viewbox>().First();
                var square = check.GetVisualDescendants().OfType<Border>().First(b => b.Name == "NormalRectangle");
                var drawn = new Rect(square.Bounds.Size).TransformToAABB(square.TransformToVisual(slot)!.Value);

                Assert.Equal(16, slot.Bounds.Width);
                Assert.Equal(16, slot.Bounds.Height);
                Assert.True(drawn.Left >= -0.5 && drawn.Top >= -0.5 && drawn.Right <= 16.5 && drawn.Bottom <= 16.5,
                    $"check square {drawn} must sit inside the 16x16 slot");
                Assert.True(drawn.Width > 14 && drawn.Height > 14, $"check square {drawn} is too small");
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MiddleTruncationKeepsBothEndsAndCopiesTheFullText()
    {
        const string text = "/Users/someone/projects/kanjo/worktree";

        var fitted = MiddleTruncation.Fit(text, 15, s => s.Length);

        Assert.True(fitted.Truncated);
        Assert.True(fitted.Display.Length <= 15);
        Assert.StartsWith("/Users", fitted.Display);
        Assert.EndsWith("worktree"[^6..], fitted.Display);
        Assert.Equal(text, MiddleTruncation.SourceText(text, fitted, 0, fitted.Display.Length));
        Assert.Equal(text, MiddleTruncation.Fit(text, 100, s => s.Length).Display);
    }
}
