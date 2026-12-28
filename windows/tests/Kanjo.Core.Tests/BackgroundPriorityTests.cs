using Kanjo.App;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// 用户没在等的 CLI 运行用低优先级（Mac 的 <c>qualityOfService: .background</c>），用户点的保持正常。
/// 假的 `kanjo` 模块把自己和它开的子进程的优先级写进文件，读的是系统里真实的值。
/// </summary>
public sealed class BackgroundPriorityTests : KanjoTestCase
{
    private const string Normal = "0x20";
    private const string BelowNormal = "0x4000";

    /// <summary>假 CLI：`export` 输出示例报告，`paths` / `disk` / 其它输出够用的 JSON。</summary>
    private static (string Cli, string Log) PriorityCli()
    {
        var cli = TempDir();
        var log = Path.Combine(cli, "priority.log");
        Directory.CreateDirectory(Path.Combine(cli, "kanjo"));
        File.WriteAllText(Path.Combine(cli, "kanjo", "__init__.py"), "");
        File.Copy(FixturePath, Path.Combine(cli, "report.json"));
        File.Copy(Path.Combine(DefaultPaths.RepoRoot!, "ui", "fixtures", "disk-sample.json"), Path.Combine(cli, "disk.json"));
        File.WriteAllText(Path.Combine(cli, "kanjo", "__main__.py"),
            """
            import subprocess, sys
            PROBE = ("import ctypes; k = ctypes.windll.kernel32; k.GetCurrentProcess.restype = ctypes.c_void_p; "
                     "k.GetPriorityClass.argtypes = [ctypes.c_void_p]; print(hex(k.GetPriorityClass(k.GetCurrentProcess())))")
            child = subprocess.run([sys.executable, "-c", PROBE], stdout=subprocess.PIPE, text=True).stdout.strip()
            import ctypes
            k = ctypes.windll.kernel32
            k.GetCurrentProcess.restype = ctypes.c_void_p
            k.GetPriorityClass.argtypes = [ctypes.c_void_p]
            own = hex(k.GetPriorityClass(k.GetCurrentProcess()))
            with open("priority.log", "a") as handle:
                handle.write("%s %s %s\n" % (sys.argv[1], own, child))
            name = {"export": "report.json", "disk": "disk.json"}.get(sys.argv[1])
            data = open(name, "rb").read() if name else b'{"status": "ok"}'
            sys.stdout.buffer.write(data)
            """);
        return (cli, log);
    }

    private static string[] Lines(string log)
    {
        var lines = File.ReadAllLines(log);
        File.Delete(log);
        return lines;
    }

    private static CliRunner Runner(string cli, bool background = false)
    {
        var python = CliRunner.ResolvePython();
        Assert.NotNull(python);
        return new CliRunner
        {
            PythonExecutable = python.Value.Executable,
            PythonPrefixArguments = python.Value.Prefix,
            WorkingDirectory = cli,
            Background = background,
        };
    }

    [Fact]
    public void ScheduledRunsAndTheirChildrenAreBelowNormal()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (cli, log) = PriorityCli();

        Runner(cli).Export();
        Assert.Equal([$"export {Normal} {Normal}"], Lines(log));

        Runner(cli, background: true).Export();
        Assert.Equal([$"export {BelowNormal} {BelowNormal}"], Lines(log));
    }

    [Fact]
    public void ACustomCommandIsLoweredToo()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (cli, log) = PriorityCli();
        var python = CliRunner.ResolvePython()!.Value;
        var runner = new CliRunner
        {
            Command = string.Join(" ", new[] { $"\"{python.Executable}\"" }.Concat(python.Prefix)) + " -m kanjo export",
            WorkingDirectory = cli,
            Background = true,
        };

        runner.Export();

        Assert.Equal([$"export {BelowNormal} {BelowNormal}"], Lines(log));
    }

    /// <summary>磁盘扫描总是低优先级，清理是用户点的（Mac 的 DiskDataSource）。</summary>
    [Fact]
    public void DiskScansAreLoweredButCleaningIsNot()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (cli, log) = PriorityCli();

        Runner(cli).Disk();
        Assert.Equal([$"disk {BelowNormal} {BelowNormal}"], Lines(log));

        Runner(cli).Run(CliRunner.DiskCleanArguments(["x"], null, confirmed: false));
        Assert.Equal([$"disk {Normal} {Normal}"], Lines(log));

        Runner(cli).Run(CliRunner.DiskCleanArguments([], null, confirmed: true, mergedWorktrees: true));
        Assert.Equal([$"disk {BelowNormal} {BelowNormal}"], Lines(log));

        // 日志目录和手机快照也没有人在等（假 CLI 的目录输出不完整，解不开，这里只看优先级）。
        Assert.Throws<DecodeError>(() => Runner(cli).Paths());
        Runner(cli).ExportMobile(hideProjectNames: false);
        Assert.Equal([$"paths {BelowNormal} {BelowNormal}", $"export {BelowNormal} {BelowNormal}"], Lines(log));
    }

    /// <summary>第一次加载和用户点的刷新照常，之后的定时刷新才降低。</summary>
    [Fact]
    public void OnlyTheQuietRefreshIsLowered()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (cli, log) = PriorityCli();
        Settings.Set(SettingsKeys.SourceKind, "cli");
        Settings.Set(SettingsKeys.CliWorkingDirectory, cli);
        var services = new AppServices(Settings, ["--snapshot"], TempDir(),
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            familyTokens: new InMemoryFamilyTokenStorage());

        services.Refresh(RefreshTrigger.Background);
        Assert.Null(services.Error);
        Assert.Equal([$"export {Normal} {Normal}"], Lines(log));

        services.Refresh(RefreshTrigger.Background);
        Assert.Equal([$"export {BelowNormal} {BelowNormal}"], Lines(log));

        services.Refresh(RefreshTrigger.UserInitiated);
        Assert.Equal([$"export {Normal} {Normal}"], Lines(log));
    }

    /// <summary>用户刚选了账号套餐：之后那次静默刷新不降低（Mac 的 <c>refresh(quiet: true)</c>）。</summary>
    [Fact]
    public void TheRefreshAfterChoosingAPlanIsNotLowered()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (cli, log) = PriorityCli();
        Settings.Set(SettingsKeys.SourceKind, "cli");
        Settings.Set(SettingsKeys.CliWorkingDirectory, cli);
        var services = new AppServices(Settings, ["--snapshot"], TempDir(),
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            familyTokens: new InMemoryFamilyTokenStorage()) { AccountPlanIdleDelay = TimeSpan.FromMilliseconds(20) };
        services.Refresh(RefreshTrigger.UserInitiated);
        var loaded = services.LastRefresh;
        File.Delete(log);

        services.SetAntigravityAccountPlan("alex@example.com", "google_ai_pro");
        Assert.True(SpinWait.SpinUntil(() => services.LastRefresh != loaded, TimeSpan.FromSeconds(30)));

        Assert.Equal($"export {Normal} {Normal}", Lines(log).Last(l => l.StartsWith("export")));
    }

    /// <summary>到点自动发布 / 上报是后台的，按钮点的不是。</summary>
    [Fact]
    public void ScheduledReportsAreBackgroundAndButtonsAreNot()
    {
        Settings.Set(SettingsKeys.PublishEnabled, true);
        Settings.Set(SettingsKeys.PublishRepoPath, TempDir());
        Settings.Set(SettingsKeys.FamilyReportEnabled, true);
        Settings.Set(SettingsKeys.FamilyReportUrl, "https://family.example");
        var tokens = new InMemoryFamilyTokenStorage();
        tokens.SaveToken("test-token");
        var runner = new FakeReportRunner();
        var report = LoadFixture();
        var publish = new PublishStore(Settings, () => runner, () => null);
        var family = new FamilyReportStore(Settings, tokens, () => runner, () => null);

        publish.ReportDidRefresh(report);
        family.ReportDidRefresh(report);
        publish.PublishNow();
        family.ReportNow();

        Assert.Equal([("publish-usage", true), ("report-family", true), ("publish-usage", false), ("report-family", false)],
            runner.Calls.Select(c => (c.Kind, c.Background)));
    }
}
