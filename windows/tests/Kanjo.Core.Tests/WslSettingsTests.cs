using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>「统计 WSL 里的工具」开关：装了 WSL 才显示，写的是 CLI 的 <c>wsl.enabled</c>。</summary>
public sealed class WslSettingsTests : KanjoTestCase
{
    private static UsageReport Report(bool? wsl)
    {
        var report = LoadFixture();
        return report with { Config = report.Config with { Wsl = wsl } };
    }

    /// <summary>假 CLI：记下 config 调用；<paramref name="fails"/> 时报错退出。</summary>
    private static (AppServices Services, string Log) NewServices(Func<UsageReport> report, bool fails = false)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        settings.Set(SettingsKeys.SourceKind, "cli");
        L10n.Store = settings;
        L10n.ResetCache();

        var dir = TempDir();
        var log = Path.Combine(dir, "config.log");
        var cli = Path.Combine(dir, "cli");
        Directory.CreateDirectory(Path.Combine(cli, "kanjo"));
        File.WriteAllText(Path.Combine(cli, "kanjo", "__init__.py"), "");
        string python;
        if (OperatingSystem.IsWindows())
        {
            python = Path.Combine(dir, "python.cmd");
            File.WriteAllText(python, fails
                ? "@echo off\r\necho no such key 1>&2\r\nexit /b 2\r\n"
                : $"@echo off\r\necho %*>>\"{log}\"\r\necho ok\r\n");
        }
        else
        {
            python = Path.Combine(dir, "python");
            File.WriteAllText(python, fails
                ? "#!/bin/sh\necho no such key >&2\nexit 2\n"
                : $"#!/bin/sh\necho \"$*\" >> \"{log}\"\necho ok\n");
            File.SetUnixFileMode(python, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var services = new AppServices(settings, ["--snapshot"], dir,
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            familyTokens: new InMemoryFamilyTokenStorage(), loadCliReport: _ => report());
        services.Config.Runner = () => new CliRunner { PythonExecutable = python, WorkingDirectory = cli };
        services.LoadQuietly();
        return (services, log);
    }

    private static (SettingsPage Page, Window Window) Open(AppServices services)
    {
        var page = new SettingsPage(services, SettingsTab.Data.Anchor(), null, snapshot: false, onBack: () => { });
        var window = TestWindows.Show(page, Metrics.PanelWidth, Metrics.PanelHeight);
        LayOut(window);
        return (page, window);
    }

    private static void LayOut(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static bool Shows(Visual page, string text) =>
        page.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains(text, StringComparison.Ordinal) == true);

    /// <summary>和「WSL」这行文字同一行的开关。</summary>
    private static ToggleSwitch? WslToggle(Visual page)
    {
        var label = page.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(t => t.Text == WindowsL10n.Tr("settings.wsl"));
        return label?.GetVisualAncestors()
            .Select(a => a.GetVisualDescendants().OfType<ToggleSwitch>().FirstOrDefault())
            .FirstOrDefault(t => t is not null);
    }

    private static void WaitFor(Window window, Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < until, "timed out");
            Thread.Sleep(10);
            LayOut(window);
        }
    }

    private static string[] Written(string log)
    {
        try
        {
            return File.Exists(log) ? File.ReadAllLines(log).Select(l => l.Trim()).ToArray() : [];
        }
        catch (IOException)
        {
            return [];
        }
    }

    [Theory]
    [InlineData("""{"dominant_threshold": 0.8}""", null)]
    [InlineData("""{"dominant_threshold": 0.8, "wsl": {"enabled": false}}""", false)]
    [InlineData("""{"dominant_threshold": 0.8, "wsl": {"enabled": true}}""", true)]
    [InlineData("""{"dominant_threshold": 0.8, "wsl": {}}""", null)]
    public void TheReportSaysWhetherWslIsRead(string config, bool? expected)
    {
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FixturePath))!;
        json["config"] = System.Text.Json.Nodes.JsonNode.Parse(config);
        Assert.Equal(expected, ReportDecoder.Decode(json.ToJsonString()).Config.Wsl);
    }

    [Fact]
    public void TheCommandWritesBothValues()
    {
        // 关掉时写 false：attribution.toml 里可能开着，unset 关不掉它。
        Assert.Equal(["config", "set", "wsl.enabled", "true"], ConfigCommand.WslArguments(true));
        Assert.Equal(["config", "set", "wsl.enabled", "false"], ConfigCommand.WslArguments(false));
    }

    [Fact]
    public void TheSwitchIsShownOnlyWhereWslIsInstalled()
    {
        OnUi(() =>
        {
            Assert.Null(WslToggle(Open(NewServices(() => Report(null)).Services).Page));
            Assert.False(WslToggle(Open(NewServices(() => Report(false)).Services).Page)!.IsChecked);
            Assert.True(WslToggle(Open(NewServices(() => Report(true)).Services).Page)!.IsChecked);

            // 数据来自文件时改不了 CLI 的配置。
            var (services, _) = NewServices(() => Report(true));
            services.Settings.Set(SettingsKeys.SourceKind, "file");
            Assert.Null(WslToggle(Open(services).Page));
        });
    }

    [Fact]
    public void SwitchingItOnWritesTheSettingAndReadsTheReportAgain()
    {
        OnUi(() =>
        {
            var on = false;
            var loads = 0;
            var (services, log) = NewServices(() =>
            {
                Interlocked.Increment(ref loads);
                return Report(Volatile.Read(ref on));
            });
            var (page, window) = Open(services);
            var before = Volatile.Read(ref loads);

            Volatile.Write(ref on, true);
            WslToggle(page)!.IsChecked = true;
            page.Rebuild(); // 报告还没回来时的重建不能把开关弹回去
            LayOut(window);
            Assert.True(WslToggle(page)!.IsChecked);

            WaitFor(window, () => services.Report?.Config.Wsl == true && Volatile.Read(ref loads) > before);
            Assert.Equal(["-m kanjo config set wsl.enabled true"], Written(log));
            Assert.True(WslToggle(page)!.IsChecked);
        });
    }

    [Fact]
    public void AFailedWriteTurnsItBackAndSaysWhy()
    {
        OnUi(() =>
        {
            var (services, _) = NewServices(() => Report(false), fails: true);
            var (page, window) = Open(services);

            WslToggle(page)!.IsChecked = true;
            WaitFor(window, () => Shows(page, "no such key"));
            Assert.False(WslToggle(page)!.IsChecked);
        });
    }
}