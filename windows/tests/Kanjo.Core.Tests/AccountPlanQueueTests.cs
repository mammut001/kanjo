using Avalonia.Threading;
using Kanjo.App;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>Antigravity 账号套餐的写入是串行的，同一账号排着的只写最后一次（Mac 的 WriteQueue）。</summary>
public sealed class AccountPlanQueueTests : KanjoTestCase
{
    /// <summary>假 CLI：先记下 config 调用，再磨蹭约一秒才返回。</summary>
    private static (AppServices Services, string ConfigLog) NewSlowCliServices(Func<UsageReport>? report = null)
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
        var python = SlowPython(dir, log);

        var services = new AppServices(settings, ["--snapshot"], dir,
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            familyTokens: new InMemoryFamilyTokenStorage(), loadCliReport: _ => report?.Invoke() ?? LoadFixture());
        services.Config.Runner = () => new CliRunner
        {
            PythonExecutable = python,
            WorkingDirectory = cli,
        };
        services.LoadQuietly();
        return (services, log);
    }

    private static string SlowPython(string dir, string log)
    {
        if (OperatingSystem.IsWindows())
        {
            var cmd = Path.Combine(dir, "python.cmd");
            File.WriteAllText(cmd,
                $"""
                 @echo off
                 if "%~3"=="config" (
                   echo %*>>"{log}"
                   ping -n 2 127.0.0.1 >nul
                   echo ok
                   exit /b 0
                 )
                 exit /b 9
                 """);
            return cmd;
        }

        var sh = Path.Combine(dir, "python");
        File.WriteAllText(sh,
            $"""
             #!/bin/sh
             if [ "$3" = "config" ]; then
               echo "$*" >> "{log}"
               sleep 1
               echo ok
               exit 0
             fi
             exit 9
             """);
        File.SetUnixFileMode(sh,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        return sh;
    }

    private static string[] PlanWrites(string log)
    {
        try
        {
            return File.Exists(log)
                ? File.ReadAllLines(log).Where(l => l.Contains("antigravity_accounts", StringComparison.Ordinal))
                    .ToArray()
                : [];
        }
        catch (IOException)
        {
            return [];
        }
    }

    private static void WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && !condition())
        {
            Thread.Sleep(20);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(condition());
    }

    [Fact]
    public void AClearedPlanIsForgottenEvenWhenTheReportHasNoAntigravityAccountsLeft()
    {
        OnUi(() =>
        {
            var (services, _) = NewSlowCliServices(() => LoadFixture() with { AntigravityAccounts = null });
            services.AccountPlanIdleDelay = TimeSpan.FromMilliseconds(50);

            services.SetAntigravityAccountPlan("alex@example.com", "none");
            // 还在写：这时到的报告不能核销它。
            services.LoadQuietly();
            Assert.True(services.PendingAntigravityAccountPlans.ContainsKey("alex@example.com"));

            WaitFor(() => !services.PendingAntigravityAccountPlans.ContainsKey("alex@example.com"));
        });
    }

    /// <summary>移除时写入失败：账号不能一直显示「无套餐」，否则再点移除会跳过它们。</summary>
    [Fact]
    public void AFailedRemovalShowsTheReportedPlansAgain()
    {
        OnUi(() =>
        {
            var (services, log) = NewSlowCliServices();
            services.Config.Runner = () => throw new InvalidOperationException("no CLI");

            Assert.ThrowsAny<Exception>(() =>
                services.ClearAntigravityAccountPlansSync(["alex@example.com", "Bob@Example.com"]));

            Assert.Empty(services.PendingAntigravityAccountPlans);
            Assert.Empty(PlanWrites(log));
        });
    }

    [Fact]
    public void RapidPicksAreWrittenOneAtATimeAndTheLastOneWins()
    {
        OnUi(() =>
        {
            var (services, log) = NewSlowCliServices();
            services.AccountPlanIdleDelay = TimeSpan.FromMilliseconds(50);

            services.SetAntigravityAccountPlan("alex@example.com", "google_ai_pro");
            WaitFor(() => PlanWrites(log).Length == 1);
            // 第一个写入还没返回：后面两次并成一次，只写最后的选择。
            services.SetAntigravityAccountPlan("alex@example.com", "google_ai_ultra");
            services.SetAntigravityAccountPlan("Alex@Example.com", "none");
            Assert.Equal("", services.PendingAntigravityAccountPlans["alex@example.com"]);
            WaitFor(() => PlanWrites(log).Length == 2);
            // 再等过一次写入的时长：没有第三次。
            Thread.Sleep(1500);

            var writes = PlanWrites(log);
            Assert.Equal(2, writes.Length);
            Assert.Contains("google_ai_pro", writes[0]);
            Assert.Contains("antigravity_accounts.alex@example.com.plan", writes[1]);
            Assert.Contains("none", writes[1]);
        });
    }
}
