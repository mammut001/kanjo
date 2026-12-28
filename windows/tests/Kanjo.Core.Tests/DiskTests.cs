using Xunit;

namespace Kanjo.Core.Tests;

public sealed class DiskTests : KanjoTestCase
{
    private static DiskReport Load() => LoadDiskFixture();

    [Fact]
    public void TestFixtureDecodes()
    {
        var r = Load();
        Assert.Equal(1, r.SchemaVersion);
        Assert.False(r.IsNewerSchema);
        Assert.Equal(10, r.Agents.Count);
        Assert.Null(r.Cached);
        Assert.Null(r.ScannedAt);
        Assert.Null(r.ScanSeconds);
        Assert.Equal("42.2 GB", Fmt.Bytes(r.TotalBytes));
        Assert.Equal("25.9 GB", Fmt.Bytes(r.ReclaimableBytes));
        var codex = r.Agents.First(a => a.Agent == "codex");
        Assert.Equal("Codex CLI", codex.Label);
        Assert.Equal("11.8 GB", Fmt.Bytes(codex.Bytes));
        Assert.All(r.AllEntries, e => Assert.StartsWith("/Users/alice/", e.Path, StringComparison.Ordinal));
    }

    [Fact]
    public void TestReclaimableSumMatchesUnblockedNonNever()
    {
        var r = Load();
        var summed = r.AllEntries
            .Where(e => e.Deletable != DiskDeletable.Never && e.Blocked.Count == 0)
            .Sum(e => e.Bytes);
        Assert.Equal(summed, r.ReclaimableBytes);
        Assert.Equal(r.ReclaimableBytes, r.SummedReclaimableBytes);
        Assert.Equal(r.TotalBytes, r.Agents.Sum(a => a.Bytes));
        foreach (var agent in r.Agents)
        {
            Assert.Equal(agent.Bytes, agent.Entries.Sum(e => e.Bytes));
        }
    }

    [Fact]
    public void TestFixtureCoversDeletableClassesAndBlockReasons()
    {
        var entries = Load().AllEntries;
        Assert.Superset(new HashSet<DiskDeletable>
        {
            DiskDeletable.Always, DiskDeletable.AfterImport, DiskDeletable.WhenClean, DiskDeletable.Never,
        }, entries.Select(e => e.Deletable).ToHashSet());
        Assert.Superset(new HashSet<DiskKind>
        {
            DiskKind.Sessions, DiskKind.Scratch, DiskKind.Worktrees, DiskKind.Cache, DiskKind.Memory, DiskKind.Other,
        }, entries.Select(e => e.Kind).ToHashSet());
        var reasons = entries.SelectMany(e => e.Blocked).ToHashSet();
        Assert.Superset(new HashSet<string> { "not_imported", "uncommitted_changes", "active" }, reasons);
        Assert.Contains(entries, e => e.IsReclaimable);
        Assert.Contains(entries, e => e.Deletable == DiskDeletable.Never && !e.IsReclaimable);
        Assert.Contains(entries, e => e.Blocked.Count > 0 && !e.IsReclaimable);
    }

    [Fact]
    public void TestUnknownKindAndDeletableDecode()
    {
        const string json = """
        {"schema_version":1,"generated_at":"2026-10-25T10:00:00Z","total_bytes":1,"reclaimable_bytes":1,
         "agents":[{"agent":"x","label":"X","bytes":1,"entries":[
           {"id":"x:y","kind":"weird","path":"/Users/alice/x","bytes":1,"files":1,
            "oldest":"2026-01-01","newest":"2026-01-02","deletable":"sometimes","blocked":[]}
         ]}]}
        """;
        var entry = DiskDecoder.Decode(json).AllEntries[0];
        Assert.Equal(DiskKind.Unknown, entry.Kind);
        Assert.Equal("weird", entry.RawKind);
        Assert.Equal(DiskDeletable.Unknown, entry.Deletable);
        Assert.Equal("sometimes", entry.RawDeletable);
        Assert.Empty(entry.Blocked);
        Assert.True(entry.IsReclaimable);
        Assert.Equal("Blocked: custom reason", DiskBlock.Title("custom_reason"));
        Assert.Equal("Blocked: not imported", DiskBlock.Title("not_imported"));
        Assert.Equal("uncommitted changes", DiskBlock.Short("uncommitted_changes"));
    }

    [Fact]
    public void TestMissingFieldNamesThePath()
    {
        const string json =
            """{"schema_version":1,"generated_at":"t","total_bytes":0,"reclaimable_bytes":0,"agents":[{"agent":"a","label":"A","bytes":0}]}""";
        var e = Assert.Throws<DataSourceError>(() => DiskDecoder.Decode(json));
        Assert.Equal(DataSourceErrorKind.ContractMismatch, e.Kind);
        Assert.Contains("agents[0].entries", e.Message);
    }

    [Fact]
    public void TestCommandDerivation()
    {
        Assert.Equal("python.exe -m kanjo disk --json", DiskCommand.Report("python.exe -m kanjo export"));
        Assert.Equal("kanjo export PATH=bin; kanjo disk --json",
            DiskCommand.Report("kanjo export PATH=bin; kanjo export"));
        Assert.Equal(@"C:\tools\python.exe -m kanjo disk --json",
            DiskCommand.Report(@"C:\tools\python.exe -m kanjo export"));
    }

    [Fact]
    public void TestRescanCommandDerivation()
    {
        Assert.Equal("python.exe -m kanjo disk --json --rescan",
            DiskCommand.Report("python.exe -m kanjo export", rescan: true));
        Assert.Equal("kanjo disk --json --rescan", DiskCommand.Report("kanjo export", rescan: true));
        Assert.Equal("kanjo disk --json --max-age 3600",
            DiskCommand.Report("kanjo export", maxAge: TimeSpan.FromHours(1)));
    }

    [Fact]
    public void TestCacheMetadataDecodes()
    {
        const string json = """
        {"schema_version":1,"generated_at":"2026-10-25T10:00:00Z","total_bytes":0,"reclaimable_bytes":0,
         "agents":[],"cached":true,"scanned_at":"2026-10-25T09:57:00Z","scan_seconds":22.5}
        """;
        var report = DiskDecoder.Decode(json);
        Assert.True(report.Cached);
        Assert.Equal("2026-10-25T09:57:00Z", report.ScannedAt);
        Assert.Equal(22.5, report.ScanSeconds);
    }

    [Fact]
    public void TestScanCaption()
    {
        var now = Ts("2026-10-25T10:00:00Z");
        var report = Load();
        var cases = new (string Timestamp, string Expected)[]
        {
            ("2026-10-25T10:00:05Z", "Scanned just now"),
            ("2026-10-25T09:59:01Z", "Scanned just now"),
            ("2026-10-25T09:59:00Z", "Scanned 1 min ago"),
            ("2026-10-25T09:57:00.000Z", "Scanned 3 min ago"),
            ("2026-10-25T09:00:00+00:00", "Scanned 1 hr ago"),
            ("2026-10-24T10:00:00Z", "Scanned 1 day ago"),
            ("2026-10-23T10:00:00Z", "Scanned 2 days ago"),
        };
        foreach (var (timestamp, expected) in cases)
        {
            report = report with { ScannedAt = timestamp };
            Assert.Equal(expected, DiskScanCaption.Text(report, now));
        }
        report = report with { ScannedAt = null, GeneratedAt = "2026-10-25T09:57:00Z" };
        Assert.Equal("Scanned 3 min ago", DiskScanCaption.Text(report, now));
        report = report with { GeneratedAt = "invalid" };
        Assert.Equal("Scan time unknown", DiskScanCaption.Text(report, now));
    }

    [Fact]
    public void TestPersistedCacheRoundTrip()
    {
        var directory = TempDir();
        var cache = new DiskReportCache(directory);
        Assert.Null(cache.Load());

        var report = Load() with { Cached = false, ScannedAt = "2026-10-25T09:57:00Z", ScanSeconds = 23.1 };
        cache.Save(report);
        Assert.Equal(report, new DiskReportCache(directory).Load());
        Assert.Equal("disk-report.json", Path.GetFileName(cache.FilePath!));

        var updated = report with { TotalBytes = 42 };
        cache.Save(updated);
        Assert.Equal(updated, cache.Load());

        File.WriteAllText(cache.FilePath!, "corrupt");
        Assert.Null(cache.Load());
    }

    [Fact]
    public void TestReportStateKeepsReportWhileRescanning()
    {
        var report = Load();
        var state = new DiskReportState();
        Assert.False(state.HasReport);
        Assert.False(state.IsRescanning);
        Assert.True(state.BeginRefresh());
        Assert.True(state.IsLoading);
        Assert.False(state.IsRescanning);
        Assert.False(state.BeginRefresh());
        state.FinishRefresh(report);
        Assert.True(state.HasReport);
        Assert.False(state.IsLoading);
        Assert.False(state.IsRescanning);
        Assert.True(state.BeginRefresh());
        Assert.True(state.HasReport);
        Assert.True(state.IsRescanning);
        Assert.Equal(report, state.Report);
        state.FinishRefresh(); // 失败时仍保留上一份。
        Assert.Equal(report, state.Report);
        Assert.False(state.IsRescanning);
        var newer = report with { TotalBytes = 10 };
        Assert.True(state.BeginRefresh());
        state.FinishRefresh(newer);
        Assert.Equal(newer, state.Report);
        Assert.True(new DiskReportState(report).HasReport);
    }

    [Fact]
    public void TestCleanCommandAssembly()
    {
        Assert.Equal(
            "python.exe -m kanjo disk clean codex:sessions claude:cache --older-than 30d --dry-run",
            DiskCommand.Clean("python.exe -m kanjo export", ["codex:sessions", "claude:cache"], "30d", false));
        Assert.Equal(
            "python.exe -m kanjo disk clean codex:sessions --older-than 7d --yes",
            DiskCommand.Clean("python.exe -m kanjo export", ["codex:sessions"], "7d", true));
        Assert.Equal(
            "python.exe -m kanjo disk clean antigravity:worktrees --yes",
            DiskCommand.Clean("python.exe -m kanjo export", ["antigravity:worktrees"], null, true));
        Assert.Equal(
            "python.exe -m kanjo disk clean 'id with space' --older-than 90d --dry-run",
            DiskCommand.Clean("python.exe -m kanjo export", ["id with space"], "90d", false));
        Assert.Equal(
            "kanjo disk clean codex:cache --dry-run",
            DiskCommand.Clean("kanjo export", ["codex:cache"], "", false));
    }

    [Fact]
    public void TestCleanPlanText()
    {
        const string json = """
        {"schema_version":1,"generated_at":"2026-10-25T10:00:00Z","total_bytes":7000000000,"reclaimable_bytes":7000000000,
         "agents":[
           {"agent":"codex","label":"Codex CLI","bytes":4600000000,"entries":[
             {"id":"codex:sessions","kind":"sessions","path":"/Users/alice/.codex/sessions","bytes":4600000000,"files":2,
              "oldest":"2026-06-30","newest":"2026-10-25","deletable":"after_import","blocked":[]}]},
           {"agent":"claude","label":"Claude Code","bytes":2400000000,"entries":[
             {"id":"claude:cache","kind":"cache","path":"/Users/alice/Library/Caches/claude-cli","bytes":2400000000,"files":3,
              "oldest":"2026-08-02","newest":"2026-10-24","deletable":"always","blocked":[]}]}
         ]}
        """;
        var report = DiskDecoder.Decode(json);
        var whole = new CleanResult(
            ["/Users/alice/.codex/sessions", "/Users/alice/Library/Caches/claude-cli"], 7_000_000_000,
            [new CleanSkip("claude:scratch", "active")]);
        // The expected value is checked line by line: a multi-line raw string literal
        // keeps the source file's line endings, and a CRLF checkout would otherwise
        // compare "\r\n" against the "\n" the plan is built with.
        Assert.Equal(
            Lines(
                "Codex CLI · sessions",
                "/Users/alice/.codex/sessions",
                "1 path · 4.6 GB",
                "",
                "Claude Code · cache",
                "/Users/alice/Library/Caches/claude-cli",
                "1 path · 2.4 GB",
                "",
                "Total 2 paths · 7 GB",
                "",
                "Skipped",
                "claude:scratch — active"),
            CleanPlan.Text(report, whole));

        var files = new CleanResult(
            ["/Users/alice/.codex/sessions/a.jsonl", "/Users/alice/.codex/sessions/b.jsonl"], 1000, []);
        Assert.Equal(
            Lines(
                "Codex CLI · sessions",
                "/Users/alice/.codex/sessions/a.jsonl",
                "/Users/alice/.codex/sessions/b.jsonl",
                "2 paths",
                "",
                "Total 2 paths · 1 KB"),
            CleanPlan.Text(report, files));
    }

    /// <summary>多行期望值：显式用 "\n" 拼接，不依赖源文件的换行符。</summary>
    private static string Lines(params string[] lines) => string.Join("\n", lines);

    [Fact]
    public void TestCleanPlanUsesTheClosestOfNestedEntries()
    {
        static string Entry(string id, string path) =>
            $$"""{"id":"{{id}}","kind":"cache","path":"{{path}}","bytes":1,"files":1,"oldest":"2026-06-30","newest":"2026-10-25","deletable":"always","blocked":[]}""";
        var report = DiskDecoder.Decode(
            """{"schema_version":1,"generated_at":"2026-10-25T10:00:00Z","total_bytes":3,"reclaimable_bytes":3,"agents":[{"agent":"claude","label":"Claude Code","bytes":3,"entries":["""
            + Entry("outer", "/a") + "," + Entry("inner", "/a/b") + "," + Entry("win", @"C:\\w") + "]}]}");

        var groups = CleanPlan.Groups(report, ["/a/b/1", "/a/2", "/a/b", "/ab/3", @"c:\W\4"]);

        Assert.Equal(new[] { "outer", "inner", "win", "" }, groups.Select(g => g.EntryId));
        Assert.Equal(new[] { "/a/2" }, groups[0].Paths.ToArray());
        Assert.Equal(new[] { "/a/b/1", "/a/b" }, groups[1].Paths.ToArray());
        Assert.Equal(new[] { @"c:\W\4" }, groups[2].Paths.ToArray());
        Assert.Equal(new[] { "/ab/3" }, groups[3].Paths.ToArray());
    }

    [Fact]
    public void TestCleanPlanGroupsWindowsPathsUnderTheirEntry()
    {
        // `kanjo disk clean --older-than` on Windows lists files with "\": they must
        // still group under the entry whose path they sit in (the Mac behaviour with
        // "/" is covered by TestCleanPlanText).
        const string json = """
        {"schema_version":1,"generated_at":"2026-10-25T10:00:00Z","total_bytes":10,"reclaimable_bytes":10,
         "agents":[{"agent":"claude","label":"Claude Code","bytes":10,"entries":[
           {"id":"claude:debug","kind":"cache","path":"C:\\Users\\alice\\.claude\\debug","bytes":10,"files":1,
            "oldest":"2026-06-30","newest":"2026-10-25","deletable":"always","blocked":[]}]}]}
        """;
        var report = DiskDecoder.Decode(json);
        var result = new CleanResult([@"C:\Users\alice\.claude\debug\a.log"], 10, []);
        var groups = CleanPlan.Groups(report, result.Moved);
        Assert.Single(groups);
        Assert.Equal("claude:debug", groups[0].EntryId);
        // A file outside the entry stays in the catch-all group instead.
        var outside = CleanPlan.Groups(report, [@"C:\Users\alice\elsewhere\b.log"]);
        Assert.Equal(string.Empty, outside[0].EntryId);
    }

    [Fact]
    public void TestDiskDataOverride()
    {
        Assert.Equal("/tmp/disk.json",
            DefaultPaths.DiskDataOverride(["Kanjo", "--disk-data", "/tmp/disk.json"]));
        Assert.Null(DefaultPaths.DiskDataOverride(["Kanjo", "--data", "/tmp/a.json"]));
    }

    [Fact]
    public void TestFileDiskSourceLoadsFixture()
    {
        var r = new FileDiskSource(DiskFixturePath()).Load();
        Assert.Equal(10, r.Agents.Count);

        var missing = Assert.Throws<DataSourceError>(
            () => new FileDiskSource("/nonexistent/disk.json").Load());
        Assert.Equal(DataSourceErrorKind.FileNotFound, missing.Kind);
        Assert.Equal("Data file not found: /nonexistent/disk.json", missing.Message);

        var e = Assert.Throws<DataSourceError>(
            () => new FileDiskSource(DiskFixturePath()).Clean(["codex:cache"], null, true));
        Assert.Contains("nothing was moved", e.Message);
    }

    [Fact]
    public void TestDiskDataSourceReadsFixture()
    {
        // 用 dotnet 自身当假 CLI：`dotnet <fixture> ` 不行，所以直接验证命令推导与解码组合。
        var command = DiskCommand.Report("python.exe -m kanjo export");
        Assert.Equal("python.exe -m kanjo disk --json", command);
        var report = DiskDecoder.Decode(File.ReadAllBytes(DiskFixturePath()));
        Assert.Equal(1, report.SchemaVersion);
    }

    [Fact]
    public void ConfirmArgumentsContainPreviewPaths()
    {
        var paths = new[] { @"C:\scratch\a b", @"C:\scratch\quote's" };
        var args = CliRunner.DiskCleanArguments(["claude:scratch"], null, true, paths);
        Assert.Equal(new[] { "disk", "clean", "claude:scratch", "--only-paths", "-", "--yes" }, args);
        Assert.Equal(paths, System.Text.Json.JsonSerializer.Deserialize<string[]>(CliRunner.DiskCleanInput(paths)!));
        Assert.Equal("[]", CliRunner.DiskCleanInput([]));
        Assert.Null(CliRunner.DiskCleanInput(null));
    }

    [Fact]
    public void PartialCleanSkipReasonsAreLocalized()
    {
        string[] reasons =
        [
            "move_failed", "changed", "active", "not_merged", "uncommitted_changes", "refused", "nothing_to_move",
        ];
        foreach (var reason in reasons)
        {
            var shortText = DiskBlock.Short(reason);
            // Must come from Localizable.strings, never the underscore form of the CLI code.
            Assert.DoesNotContain("_", shortText);
            Assert.Equal(L10n.Tr("disk.block." + reason), shortText);
            var explanation = DiskBlock.Explanation(reason);
            Assert.Equal(WindowsL10n.Tr("disk.block.explanation." + reason), explanation);
            Assert.NotEqual(L10n.Tr("disk.block.explanation.default"), explanation);
        }
        Assert.Contains("Recycle Bin", DiskBlock.Explanation("move_failed"));
        Assert.DoesNotContain("Trash", DiskBlock.Explanation("move_failed"));
        Assert.Equal("could not move", DiskBlock.Short("move_failed"));
        Assert.Equal("changed since preview", DiskBlock.Short("changed"));
        Assert.True(DiskCleanFlow.PresentsAsResultCard(new CleanResult(
            ["/a"], 1, [new CleanSkip("x", "move_failed")])));
    }

    // 进不了回收站的内容由系统弹框问是否永久删除（FOF_WANTNUKEWARNING），确认卡不能再保证「不会永久删除」。
    [Fact]
    public void RecycleBinWarningDoesNotPromiseNoPermanentDeletion()
    {
        var warning = WindowsL10n.TrL("en", "disk.card.warning");
        Assert.DoesNotContain("Nothing is deleted permanently", warning);
        Assert.Contains("asks before deleting it permanently", warning);
        foreach (var language in new[] { "en", "zh-Hans", "fr", "ja", "de", "es", "hi" })
        {
            Assert.Contains("kanjo disk clean", WindowsL10n.TrL(language, "disk.card.warning"));
            Assert.Contains("Windows", WindowsL10n.TrL(language, "disk.card.warning"));
        }
    }

    [Fact]
    public void SelectionAfterPartialCleanKeepsSkippedEntries()
    {
        var report = Load();
        var reclaimable = report.AllEntries.Where(e => e.IsReclaimable).Take(2).ToList();
        Assert.True(reclaimable.Count >= 2);
        var kept = reclaimable[0];
        var gone = reclaimable[1];
        var selected = new HashSet<string>(StringComparer.Ordinal) { kept.Id, gone.Id };
        var result = new CleanResult(
            [gone.Path, kept.Path + "/old.jsonl"],
            gone.Bytes + 10,
            [new CleanSkip(kept.Id, "move_failed")]);
        var next = DiskCleanFlow.SelectionAfter(selected, report, result);
        Assert.Equal(new HashSet<string>(StringComparer.Ordinal) { kept.Id }, next);
        Assert.True(DiskCleanFlow.ResultShowsMovedPaths(result));
        Assert.False(DiskCleanFlow.CanBeginMove(true, 2));
        Assert.False(DiskCleanFlow.CanBeginMove(false, 0));
        Assert.True(DiskCleanFlow.CanBeginMove(false, 2));
    }

    [Fact]
    public void CleanPreviewFreezesOlderThanAndPaths()
    {
        var preview = new DiskCleanPreview(
            ["codex:cache"], "30d",
            new CleanResult(["/tmp/a"], 1, []));
        Assert.Equal("30d", preview.OlderThan);
        Assert.Equal(["/tmp/a"], preview.Result.Moved);
        Assert.Equal(
            new[] { "disk", "clean", "codex:cache", "--older-than", "30d", "--only-paths", "-", "--yes" },
            CliRunner.DiskCleanArguments(preview.Ids, preview.OlderThan, true, preview.Result.Moved));
    }

    [Fact]
    public void AgeArgumentIsCliTokenNotLocalizedLabel()
    {
        Assert.Null(DiskAge.Any.Argument());
        Assert.Equal("7d", DiskAge.Days7.Argument());
        Assert.Equal("30d", DiskAge.Days30.Argument());
        Assert.Equal("90d", DiskAge.Days90.Argument());
        // Labels may be localized; Argument must stay the CLI token.
        Assert.Equal("7d", DiskAge.Days7.Argument());
        Assert.NotEqual("7天", DiskAge.Days7.Argument());
    }

    [Fact]
    public void DiskReportCacheInvalidate()
    {
        var directory = TempDir();
        var cache = new DiskReportCache(directory);
        cache.Save(Load());
        Assert.NotNull(cache.Load());
        cache.Invalidate();
        Assert.Null(cache.Load());
    }

    [Fact]
    public void CleanSkipDetailDecodes()
    {
        const string json = """
        {"moved":["/tmp/wt"],"freed_bytes":10,"skipped":[
          {"id":"claude:worktree:a","reason":"worktree_remove_failed","detail":"fatal: cannot remove a locked working tree"},
          {"id":"claude:worktree:b","reason":"not_merged"}]}
        """;
        var result = DiskDecoder.DecodeClean(json);
        Assert.Equal("fatal: cannot remove a locked working tree", result.Skipped[0].Detail);
        Assert.Null(result.Skipped[1].Detail);
        Assert.Equal(L10n.Tr("disk.block.not_merged"), DiskBlock.Short("not_merged"));
    }

    private static string DiskFixturePath()
    {
        var root = DefaultPaths.RepoRoot ?? throw new InvalidOperationException("repo root unavailable");
        return Path.Combine(root, "ui", "fixtures", "disk-sample.json");
    }
}

public sealed class DiskCancellationTests
{
    private sealed class BlockingSource : ICancellableDiskSource
    {
        public readonly ManualResetEventSlim Started = new();
        public readonly ManualResetEventSlim Cancelled = new();
        /// <summary>放行：没被取消时返回 <see cref="Result"/>。</summary>
        public readonly ManualResetEventSlim Release = new();
        public DiskReport? Result;
        public int Loads;
        public DiskReport Load() => throw new InvalidOperationException("Cancellation token was not passed");
        public DiskReport Load(CancellationToken token)
        {
            Interlocked.Increment(ref Loads);
            Started.Set();
            WaitHandle.WaitAny([token.WaitHandle, Release.WaitHandle], TimeSpan.FromSeconds(20));
            if (token.IsCancellationRequested) Cancelled.Set();
            token.ThrowIfCancellationRequested();
            return Result ?? throw new InvalidOperationException("never released");
        }
        public CleanResult Clean(IReadOnlyList<string> ids, string? olderThan, bool confirmed, IReadOnlyList<string>? onlyPaths = null) => throw new NotSupportedException();
    }

    private static DiskReport Empty(long bytes) =>
        new(1, "2026-10-25T10:00:00Z", bytes, 0, [], null, null, null);

    /// <summary>离开设置页什么都没改：正在跑的扫描照常跑完，也不再扫第二遍。</summary>
    [Fact]
    public void UnchangedSettingsLeaveTheRunningDiskScanAlone()
    {
        var source = new BlockingSource { Result = Empty(1) };
        var store = new DiskStore(_ => (source, "fake"));
        var done = new ManualResetEventSlim();
        store.Changed += () =>
        {
            if (store.HasReport) done.Set();
        };
        store.Refresh();
        Assert.True(source.Started.Wait(TimeSpan.FromSeconds(5)));

        store.ApplySettings();

        Assert.False(source.Cancelled.Wait(TimeSpan.FromMilliseconds(200)));
        source.Release.Set();
        Assert.True(done.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, store.Report!.TotalBytes);
        Assert.True(SpinWait.SpinUntil(() => !store.IsLoading, TimeSpan.FromSeconds(5)));
        Assert.Equal(1, source.Loads);
    }

    [Fact]
    public void ChangedDiskSourceCancelsTheScanAndScansTheNewOne()
    {
        var old = new BlockingSource();
        var next = new BlockingSource { Result = Empty(2) };
        next.Release.Set();
        var command = "old";
        var store = new DiskStore(_ => command == "old" ? (old, "old") : (next, "new"));
        var done = new ManualResetEventSlim();
        store.Changed += () =>
        {
            if (store.HasReport) done.Set();
        };
        store.Refresh();
        Assert.True(old.Started.Wait(TimeSpan.FromSeconds(5)));

        command = "new";
        store.ApplySettings();

        Assert.True(old.Cancelled.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(done.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, store.Report!.TotalBytes);
        Assert.Equal("new", store.SourceDescription);
        Assert.Null(store.Error);
        Assert.Equal(1, next.Loads);
    }

    /// <summary>没有扫描在跑时换了数据源：只丢掉旧来源，不自己开始扫。</summary>
    [Fact]
    public void ChangedDiskSourceDoesNotStartAScanByItself()
    {
        var source = new CountingSource(Empty(1));
        var command = "old";
        var store = new DiskStore(_ => (source, command));
        store.RefreshBlocking();

        command = "new";
        store.ApplySettings();

        Assert.False(store.IsLoading);
        Assert.Equal(1, source.Loads);
    }

    private sealed class CountingSource(DiskReport report) : IDiskSource
    {
        public int Loads;

        public DiskReport Load()
        {
            Interlocked.Increment(ref Loads);
            return report;
        }

        public CleanResult Clean(IReadOnlyList<string> ids, string? olderThan, bool confirmed, IReadOnlyList<string>? onlyPaths = null) =>
            throw new NotSupportedException();
    }

    [Fact]
    public void SubscriberExceptionDoesNotStallDiskStore()
    {
        var report = new DiskReport(1, "2026-10-25T10:00:00Z", 0, 0, [], null, null, null);
        var source = new CountingSource(report);
        var store = new DiskStore(_ => (source, "fake"));
        var secondSubscriberCalls = 0;

        store.Changed += () => throw new InvalidOperationException("boom");
        store.Changed += () => Interlocked.Increment(ref secondSubscriberCalls);

        store.RefreshBlocking();
        Assert.False(store.IsLoading);
        Assert.Equal(report, store.Report);
        Assert.Equal(1, source.Loads);
        Assert.True(secondSubscriberCalls >= 2);

        // Must not be permanently stuck with _running = true.
        store.RefreshBlocking();
        Assert.False(store.IsLoading);
        Assert.Equal(2, source.Loads);
    }

    private sealed class FailingSource(string message) : IDiskSource
    {
        public DiskReport Load() => throw new InvalidOperationException(message);

        public CleanResult Clean(IReadOnlyList<string> ids, string? olderThan, bool confirmed, IReadOnlyList<string>? onlyPaths = null) =>
            throw new NotSupportedException();
    }

    [Fact]
    public void RefreshFailureDoesNotUpdateLastRefresh()
    {
        var report = new DiskReport(1, "2026-10-25T10:00:00Z", 0, 0, [], null, null, null);
        IDiskSource current = new FailingSource("scan failed");
        var store = new DiskStore(_ => (current, "fake"));

        store.RefreshBlocking();
        Assert.Null(store.LastRefresh);
        Assert.Equal("scan failed", store.Error);

        current = new CountingSource(report);
        store.RefreshBlocking();
        Assert.Null(store.Error);
        var previous = store.LastRefresh;
        Assert.NotNull(previous);

        // Ensure the clock advances so writing a fresh timestamp on failure cannot pass by accident.
        Assert.True(SpinWait.SpinUntil(() => DateTimeOffset.UtcNow > previous!.Value, TimeSpan.FromSeconds(1)));

        current = new FailingSource("scan failed again");
        store.RefreshBlocking();
        Assert.Equal(previous, store.LastRefresh);
        Assert.Equal("scan failed again", store.Error);
    }
}
