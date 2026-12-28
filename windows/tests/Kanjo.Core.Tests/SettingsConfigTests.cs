using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>设置页配置写入（额度重置、Antigravity 账号套餐）回归测试。</summary>
public sealed class SettingsConfigTests : KanjoTestCase
{
    private static (AppServices Services, string ConfigLog) NewCliServices(bool failConfig = false)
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
        var python = ConfigPython(dir, log, failConfig);

        var services = new AppServices(settings, ["--snapshot"], dir,
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            loadCliReport: _ => LoadFixture());
        services.Config.Runner = () => new CliRunner
        {
            PythonExecutable = python,
            WorkingDirectory = cli,
        };
        services.LoadQuietly();
        return (services, log);
    }

    private static string ConfigPython(string dir, string log, bool failConfig = false)
    {
        var fixture = FixturePath;
        if (OperatingSystem.IsWindows())
        {
            var cmd = Path.Combine(dir, "python.cmd");
            File.WriteAllText(cmd,
                $"""
                 @echo off
                 if "%~3"=="export" (
                   type "{fixture}"
                   exit /b 0
                 )
                 if "%~3"=="config" (
                   echo %*>>"{log}"
                   {(failConfig ? "echo boom 1>&2" : "echo ok")}
                   exit /b {(failConfig ? 1 : 0)}
                 )
                 echo unknown 1>&2
                 exit /b 9
                 """);
            return cmd;
        }

        var sh = Path.Combine(dir, "python");
        File.WriteAllText(sh,
            $"""
             #!/bin/sh
             if [ "$3" = "export" ]; then
               cat "{fixture}"
               exit 0
             fi
             if [ "$3" = "config" ]; then
               echo "$*" >> "{log}"
               {(failConfig ? "echo boom >&2" : "echo ok")}
               exit {(failConfig ? 1 : 0)}
             fi
             echo unknown >&2
             exit 9
             """);
        File.SetUnixFileMode(sh,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        return sh;
    }

    private static int ConfigCallCount(string log)
    {
        try
        {
            return File.Exists(log) ? File.ReadAllLines(log).Count(l => l.Trim().Length > 0) : 0;
        }
        catch (IOException)
        {
            // 假 CLI 还开着日志在写：当作还没写完，调用方的轮询会再读一次。
            return 0;
        }
    }

    [Fact]
    public void TestQuotaResetPickerDoesNotWriteUntilApply()
    {
        OnUi(() =>
        {
            var (services, log) = NewCliServices();
            var page = new SettingsPage(services, SettingsTab.Subscriptions.Anchor(), null, snapshot: false,
                onBack: () => { });
            var window = TestWindows.Show(page, Metrics.PanelWidth, Metrics.PanelHeight);
            Dispatcher.UIThread.RunJobs();
            TestWindows.OpenQuotaSettings(page, window);

            var row = page.GetVisualDescendants().OfType<QuotaResetRow>().First();
            var weekdayPicker = row.GetVisualDescendants().OfType<ComboBox>().First();
            var before = weekdayPicker.SelectedIndex;
            weekdayPicker.SelectedIndex = before == 0 ? 1 : 0;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, ConfigCallCount(log));

            var apply = row.GetVisualDescendants().OfType<Control>()
                .First(c => c is ContentControl { Content: var t } && Equals(t, L10n.Tr("common.apply")));
            if (apply is Button btn) btn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && ConfigCallCount(log) == 0)
            {
                Thread.Sleep(20);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(1, ConfigCallCount(log));
            window.Close();
        });
    }

    /// <summary>用量百分比每次刷新都会变：不能因此清掉选好还没 Apply 的星期。</summary>
    [Fact]
    public void TestChosenResetDaySurvivesARefreshThatOnlyChangesUsage()
    {
        OnUi(() =>
        {
            var (services, _) = NewCliServices();
            var report = LoadFixture();
            UsageReport With(string resetsAt, double used) => report with
            {
                QuotaWindows = new RoDict<QuotaWindow>(new Dictionary<string, QuotaWindow>
                {
                    ["claude"] = new(resetsAt, 168, used, null, null, null, "live", null),
                }),
            };
            var row = new QuotaResetRow(services, "claude", With("2026-10-27T12:00:00Z", 10));
            var window = TestWindows.Show(row, Metrics.PanelWidth, 480);
            Dispatcher.UIThread.RunJobs();
            ComboBox Weekday() => row.GetVisualDescendants().OfType<ComboBox>().First();
            var shown = Weekday().SelectedIndex;
            Assert.True(Weekday().IsEffectivelyEnabled);
            Weekday().SelectedIndex = 6;
            Dispatcher.UIThread.RunJobs();

            // 服务端每次返回的时间差几毫秒，截到秒之后可能是前一秒。
            row.Update(With("2026-10-27T11:59:59Z", 11));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(6, Weekday().SelectedIndex);

            // 重置时间本身变了，才换成新的。
            row.Update(With("2026-10-28T12:00:00Z", 11));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(shown + 1, Weekday().SelectedIndex);
            window.Close();
        });
    }

    /// <summary>写额度重置失败：面板重建设置页之后，错误仍然要显示在那一行上。</summary>
    [Fact]
    public void TestQuotaResetSaveErrorIsShown()
    {
        OnUi(() =>
        {
            var (services, log) = NewCliServices(failConfig: true);
            var panel = new PanelView(services,
                AppRoute.Settings with { Anchor = SettingsTab.Subscriptions.Anchor() });
            var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            Dispatcher.UIThread.RunJobs();
            TestWindows.OpenQuotaSettings(panel, window);

            var row = panel.GetVisualDescendants().OfType<QuotaResetRow>().First();
            var apply = row.GetVisualDescendants().OfType<Button>()
                .First(b => Equals(b.Content, L10n.Tr("common.apply")));
            apply.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            bool ErrorShown() => panel.GetVisualDescendants().OfType<QuotaResetRow>()
                .SelectMany(r => r.GetVisualDescendants().OfType<TextBlock>())
                .Any(t => t.Text?.Contains("boom", StringComparison.Ordinal) == true);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !ErrorShown())
            {
                Thread.Sleep(20);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(1, ConfigCallCount(log));
            Assert.True(ErrorShown());
            window.Close();
        });
    }

    /// <summary>订阅续费日写入失败：同样要在重建后的那一行上看到错误。</summary>
    [Fact]
    public void TestSubscriptionSaveErrorSurvivesRebuild()
    {
        OnUi(() =>
        {
            var (services, _) = NewCliServices(failConfig: true);
            var agent = services.Report!.Subscriptions!.Keys.First();
            services.RecordConfigWriteError(ConfigWriteKind.Subscription, agent, "boom");
            // 错误写在展开的行里（Mac 同样），订阅行默认收起：按路由打开这一行。
            var page = new SettingsPage(services, SubscriptionSettingsRoute.Anchor(agent), null, snapshot: false,
                onBack: () => { });
            var window = TestWindows.Show(page, Metrics.PanelWidth, Metrics.PanelHeight);
            Dispatcher.UIThread.RunJobs();

            Assert.Contains(page.GetVisualDescendants().OfType<SubscriptionSettingsRow>()
                    .SelectMany(r => r.GetVisualDescendants().OfType<TextBlock>()),
                t => t.Text?.Contains("boom", StringComparison.Ordinal) == true);
            window.Close();
        });
    }

    [Fact]
    public void TestAntigravityAccountPlanUsesSingleConfigKeyArgument()
    {
        var args = ConfigCommand.AntigravityAccountPlanArguments("first.last+tag@company.co.uk", "google_ai_pro");
        Assert.Equal("antigravity_accounts.first.last+tag@company.co.uk.plan", args[2]);
        var cmd = ConfigCommand.Command("python -m kanjo export", args);
        Assert.Contains("'antigravity_accounts.first.last+tag@company.co.uk.plan'", cmd);
    }

    [Fact]
    public void TestAntigravityAccountsDecodeFromSampleFixture()
    {
        var report = LoadFixture();
        var reportAccounts = report.AntigravityAccounts;
        Assert.NotNull(reportAccounts);
        Assert.Equal(3, reportAccounts.Accounts.Count);
        Assert.Equal("alex@example.com", reportAccounts.Current);
        Assert.Equal("google_ai_ultra", reportAccounts.Accounts[0].Plan?.Plan);
    }

    [Fact]
    public void TestAntigravityAccountPlanLowercasesEmail()
    {
        var args = ConfigCommand.AntigravityAccountPlanArguments(
            "Alice.Doe+Work@Gmail.com", "google_ai_pro");
        Assert.Equal("antigravity_accounts.alice.doe+work@gmail.com.plan", args[2]);
    }

    [Fact]
    public void TestAntigravityAccountPickerRoundTripsPerEmail()
    {
        OnUi(() =>
        {
            var (services, log) = NewCliServices();
            File.WriteAllText(log, "");
            services.SetAntigravityAccountPlan("alex@example.com", "google_ai_pro");
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && ConfigCallCount(log) == 0)
            {
                Thread.Sleep(20);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(1, ConfigCallCount(log));
            var line = File.ReadAllLines(log)[0];
            Assert.Contains("antigravity_accounts.alex@example.com.plan", line);
            Assert.Contains("google_ai_pro", line);
            Assert.Equal("google_ai_pro", services.PendingAntigravityAccountPlans["alex@example.com"]);
        });
    }
}
