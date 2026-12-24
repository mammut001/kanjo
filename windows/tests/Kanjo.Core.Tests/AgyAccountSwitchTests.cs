using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// Antigravity 账号切换（默认关闭）。CLI 和进程计数一律是假的：这里不碰任何凭据、不结束任何进程。
/// </summary>
public sealed class AgyAccountSwitchTests : KanjoTestCase
{
    private const string CardId = RouteAnchors.QuotaPrefix + "antigravity";
    private const string Other = "work@company.com";

    /// <summary>记下收到的参数列表，返回预设结果。</summary>
    private sealed class FakeCli
    {
        public List<IReadOnlyList<string>> Calls { get; } = [];

        public CliResult Result { get; set; } = Json(0, """{"status":"ok","account":"work@company.com","running_agy":0}""");

        public CliResult Run(IReadOnlyList<string> arguments)
        {
            Calls.Add(arguments);
            return Result;
        }
    }

    private static CliResult Json(int exitCode, string stdout, string stderr = "") =>
        new(exitCode, stdout, stderr, false, "python");

    private static (AgyAccountSwitcher Switcher, FakeCli Cli) Switcher(int? running)
    {
        var cli = new FakeCli();
        return (new AgyAccountSwitcher(cli.Run, () => running) { Background = work => work() }, cli);
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("0", false)]
    [InlineData("true", false)]
    [InlineData(" 1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyTheExactValueOneTurnsSwitchingOn(string? value, bool expected)
    {
        Assert.Equal(expected, AgyAccountSwitcher.IsEnabled(name =>
        {
            Assert.Equal("KANJO_AGY_WINDOWS_SWITCH", name);
            return value;
        }));
    }

    /// <summary>只读进程列表：读得到时是个数（没装 agy 的机器上是 0），不是 null。</summary>
    [Fact]
    public void RunningAgyCountIsReadFromTheProcessList()
    {
        Assert.True(AgyAccountSwitcher.CountRunningAgy() >= 0);
    }

    [Fact]
    public void OnlySessionsKnownToBeAnotherUsersAreLeftOut()
    {
        // 1 是自己的，2 是别人的，3 读不出（可能是自己以管理员身份开的）。
        static string? OwnerOf(int id) => id switch { 1 => "S-me", 2 => "S-other", _ => null };

        Assert.Equal(2, AgyAccountSwitcher.CountOwn([1, 2, 3], OwnerOf, "S-me"));
        // 连自己是谁都读不出时全算。
        Assert.Equal(3, AgyAccountSwitcher.CountOwn([1, 2, 3], OwnerOf, null));
    }

    /// <summary>真的读一次属主（只读自己这个进程）。</summary>
    [Fact]
    public void TheOwnerOfAProcessIsReallyRead()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();

        Assert.Equal(me.User!.Value, AgyAccountSwitcher.OwnerSid(Environment.ProcessId));
    }

    [Fact]
    public void SessionsAlreadyEndedAreNotReportedAsNothingChanged()
    {
        var result = Json(1,
            """{"status":"error","error":"agy_still_running","message":"raw","running_agy":1,"quit_agy":1}""");

        foreach (var language in new[] { "en", "zh-Hans", "fr", "ja", "de", "es", "hi" })
        {
            var message = AgyAccountSwitcher.Describe(result, language).Message;
            Assert.Equal(WindowsL10n.TrL(language, "overview.agy.partly_ended"), message);
            Assert.NotEqual("overview.agy.partly_ended", message);
        }
    }

    [Fact]
    public void SwitchArgumentsAreAList()
    {
        Assert.Equal(["agy-account", "switch", "a b@x.com", "--json"],
            AgyAccountCommand.SwitchArguments("  a b@x.com "));
        Assert.Equal(["agy-account", "switch", "a@x.com", "--json", "--quit-running"],
            AgyAccountCommand.SwitchArguments("a@x.com", quitRunning: true));
    }

    [Theory]
    [InlineData("""{"status":"ok","running_agy":0}""", "overview.agy.switched_note")]
    [InlineData("""{"status":"ok","running_agy":null}""", "overview.agy.switched_note")]
    [InlineData("""{"status":"ok"}""", "overview.agy.switched_note")]
    public void SuccessWithoutRunningSessionsSaysSwitched(string stdout, string key)
    {
        var status = AgyAccountSwitcher.Describe(Json(0, stdout), "en");

        Assert.True(status.Success);
        Assert.Equal(L10n.TrL("en", key), status.Message);
    }

    [Fact]
    public void SuccessWithRunningSessionsSaysHowMany()
    {
        var status = AgyAccountSwitcher.Describe(Json(0, """{"status":"ok","running_agy":3}""" + "\n"), "en");

        Assert.True(status.Success);
        Assert.Equal(L10n.TrL("en", "overview.agy.running_note", 3), status.Message);
        Assert.StartsWith("3 ", status.Message);
    }

    [Theory]
    [InlineData("no_saved_login")]
    [InlineData("unsaved_login")]
    [InlineData("unsupported_storage")]
    [InlineData("unrecognized_login")]
    [InlineData("login_too_large")]
    [InlineData("credential_error")]
    [InlineData("agy_list_unavailable")]
    public void ErrorCodesFromStdoutBecomeLocalizedMessages(string code)
    {
        var result = Json(1, $$"""{"status":"error","error":"{{code}}","message":"raw english"}""");

        foreach (var language in new[] { "en", "zh-Hans", "fr", "ja", "de", "es", "hi" })
        {
            var status = AgyAccountSwitcher.Describe(result, language);
            Assert.False(status.Success);
            Assert.Equal(WindowsL10n.TrL(language, "overview.agy." + code), status.Message);
            // 缺译文时 TrL 会退回 key 本身。
            Assert.DoesNotContain("overview.agy.", status.Message);
        }
    }

    [Fact]
    public void OtherFailuresShowWhatTheCliSaid()
    {
        static string Message(CliResult result)
        {
            var status = AgyAccountSwitcher.Describe(result, "en");
            Assert.False(status.Success);
            return status.Message;
        }

        Assert.Equal(L10n.TrL("en", "overview.agy.still_running"),
            Message(Json(1, """{"status":"error","error":"agy_still_running","message":"1 left","running_agy":1}""")));
        Assert.Equal(L10n.TrL("en", "overview.agy.unsaved_login"),
            Message(Json(1, """{"status":"error","message":"current login is not saved yet; run agy once"}""")));
        Assert.Equal("read-back mismatch",
            Message(Json(1, """{"status":"error","error":"verification_failed","message":"read-back mismatch"}""")));
        Assert.Equal("only supported on macOS",
            Message(Json(1, """{"status":"error","message":"only supported on macOS"}""")));
        // JSON 在 stderr 上也认。
        Assert.Equal(L10n.TrL("en", "overview.agy.no_saved_login"),
            Message(Json(1, "", """{"status":"error","error":"no_saved_login"}""")));
        Assert.Equal("Traceback: boom", Message(Json(2, "", "Traceback: boom")));
        Assert.Equal("not json", Message(Json(0, "not json")));
        Assert.Equal("[1]", Message(Json(0, "[1]")));
        Assert.Equal(L10n.TrL("en", "overview.agy.switch_failed"), Message(Json(1, "")));
        // 退出码不是 0 就不算成功，不管 JSON 怎么说。
        Assert.Equal("""{"status":"ok"}""", Message(Json(1, """{"status":"ok"}""")));
        Assert.Equal("Command timed out after 40s", Message(new CliResult(-1, "", "", true, "python")));
    }

    [Fact]
    public void SwitchesStraightAwayWhenNoAgyIsRunning()
    {
        var (switcher, cli) = Switcher(running: 0);
        var switched = 0;
        switcher.Switched += () => switched++;

        switcher.Request(Other);

        Assert.Equal(["agy-account", "switch", Other, "--json"], Assert.Single(cli.Calls));
        Assert.Null(switcher.Confirmation);
        Assert.Null(switcher.SwitchingEmail);
        Assert.True(switcher.Status!.Success);
        Assert.Equal(1, switched);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AsksBeforeSwitchingWhileAgyIsRunning(bool quit)
    {
        var (switcher, cli) = Switcher(running: 2);

        switcher.Request(Other);

        Assert.Empty(cli.Calls);
        Assert.Equal(new AgySwitchConfirmation(Other, 2), switcher.Confirmation);
        Assert.Equal(Other, switcher.SwitchingEmail);
        // 确认框开着时别的「切换」不起作用。
        switcher.Request("backup@gmail.com");
        Assert.Equal(Other, switcher.Confirmation!.Email);

        switcher.Confirm(quit);

        Assert.Equal(AgyAccountCommand.SwitchArguments(Other, quit), Assert.Single(cli.Calls));
        Assert.Equal(quit, cli.Calls[0].Contains("--quit-running"));
        Assert.Null(switcher.Confirmation);
        Assert.Null(switcher.SwitchingEmail);
    }

    [Fact]
    public void CancelRunsNothing()
    {
        var (switcher, cli) = Switcher(running: 1);

        switcher.Request(Other);
        switcher.Cancel();

        Assert.Empty(cli.Calls);
        Assert.Null(switcher.Confirmation);
        Assert.Null(switcher.SwitchingEmail);
        Assert.Null(switcher.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnreadableProcessListIsNotZeroAndNeverQuits(bool throws)
    {
        var cli = new FakeCli();
        var switcher = new AgyAccountSwitcher(cli.Run,
            () => throws ? throw new InvalidOperationException("no list") : null)
        {
            Background = work => work(),
        };

        switcher.Request(Other);

        Assert.Empty(cli.Calls);
        Assert.Equal(new AgySwitchConfirmation(Other, null), switcher.Confirmation);
        switcher.Confirm(quitRunning: true);
        Assert.Empty(cli.Calls);
        Assert.NotNull(switcher.Confirmation);

        switcher.Confirm(quitRunning: false);
        Assert.DoesNotContain("--quit-running", Assert.Single(cli.Calls));
    }

    [Fact]
    public void ARunnerThatThrowsLeavesAMessageAndNothingInFlight()
    {
        var switcher = new AgyAccountSwitcher(_ => throw DataSourceError.LaunchFailed("Python not found"), () => 0)
        {
            Background = work => work(),
        };
        var switched = 0;
        switcher.Switched += () => switched++;

        switcher.Request(Other);

        Assert.False(switcher.Status!.Success);
        Assert.Contains("Python not found", switcher.Status.Message);
        Assert.Null(switcher.SwitchingEmail);
        Assert.Equal(0, switched);
    }

    [Fact]
    public void ClosingTheCardDropsTheAnswerButNotAnInFlightSwitch()
    {
        var queued = new Queue<Action>();
        var cli = new FakeCli();
        var switcher = new AgyAccountSwitcher(cli.Run, () => 0) { Background = queued.Enqueue };

        switcher.Request(Other);
        queued.Dequeue()();
        switcher.CardClosed();
        Assert.Equal(Other, switcher.SwitchingEmail);

        queued.Dequeue()();
        Assert.Null(switcher.SwitchingEmail);
        Assert.NotNull(switcher.Status);

        switcher.CardClosed();
        Assert.Null(switcher.Status);
    }

    /// <summary>默认执行器：自定义 CLI 命令照样推导，参数原样传到，出错（退出码 1）也读得到 JSON。</summary>
    [Fact]
    public void TheDefaultRunnerDerivesTheCommandFromTheConfiguredExport()
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = TempDir();
        var script = Path.Combine(directory, "fake-kanjo.cmd");
        File.WriteAllText(script, string.Join("\r\n",
            "@echo off",
            "echo %*> \"%~dp0args.txt\"",
            "echo {\"status\":\"error\",\"error\":\"no_saved_login\",\"message\":\"none\"}",
            "exit /b 1"));
        Settings.Set(SettingsKeys.CliCommand, $"\"{script}\" export");
        Settings.Set(SettingsKeys.CliWorkingDirectory, directory);
        var services = new AppServices(Settings, ["--snapshot"], TempDir());
        var switcher = services.EnableAgySwitch(countRunning: () => 0, background: work => work());
        services.DispatchAction = work => work();

        switcher.Request("a@x.com");

        Assert.Equal("agy-account switch \"a@x.com\" --json", File.ReadAllText(Path.Combine(directory, "args.txt")).Trim());
        Assert.Equal(new AgySwitchStatus(false, L10n.Tr("overview.agy.no_saved_login")), switcher.Status);
        Assert.Equal(AgyAccountSwitcher.Timeout,
            services.BuildRunner(timeout: AgyAccountSwitcher.Timeout).Timeout);
    }

    // MARK: - 界面

    private static AppServices Services()
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        L10n.Store = settings;
        L10n.ResetCache();
        var services = new AppServices(settings, ["--snapshot", "--data", FixturePath], TempDir(),
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            familyTokens: new InMemoryFamilyTokenStorage());
        services.LoadQuietly();
        return services;
    }

    private sealed class Panel(AppServices services, AppRoute? route = null)
    {
        public PanelView View { get; } = new(services, route ?? AppRoute.Overview);
        public Window Window { get; private set; } = null!;

        public Panel Show()
        {
            Window = TestWindows.Show(View, Metrics.PanelWidth, Metrics.PanelHeight);
            Settle();
            return this;
        }

        public void Settle()
        {
            for (var i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                Window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }

        /// <summary>点一下 Antigravity 订阅行（钉住 / 收起额度卡）。</summary>
        public void ClickRow() =>
            ClickText(services.Report!.Subscriptions!["antigravity"].PlanLabel);

        /// <summary>点一下 Agents 页的 Antigravity 行（钉住 / 收起详情卡）。</summary>
        public void ClickAgentRow() =>
            ClickText(services.Report!.AgentLabels()["antigravity"]);

        private void ClickText(string text)
        {
            var label = ((Control)View.CurrentPage!).GetVisualDescendants().OfType<TextBlock>()
                .First(t => t.Text == text);
            label.BringIntoView();
            Settle();
            var at = label.TranslatePoint(new Point(3, 3), Window)!.Value;
            Window.MouseDown(at, MouseButton.Left);
            Window.MouseUp(at, MouseButton.Left);
            Settle();
        }

        public List<string?> Texts =>
            View.Hover.SideCardContent!.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();

        public List<Button> Buttons(string text) => View.Hover.SideCardContent!.GetVisualDescendants()
            .OfType<Button>().Where(b => b.Content as string == text).ToList();

        public void Press(string text)
        {
            var peer = new ButtonAutomationPeer(Buttons(text).First());
            ((IInvokeProvider)peer).Invoke();
            Settle();
        }
    }

    private static (Panel Panel, FakeCli Cli) SwitchingPanel(int? running, AppRoute? route = null)
    {
        var services = Services();
        var cli = new FakeCli();
        services.EnableAgySwitch(cli.Run, () => running, work => work());
        return (new Panel(services, route).Show(), cli);
    }

    [Fact]
    public void WithSwitchingOffTheCardHasNoButtons()
    {
        OnUi(() =>
        {
            var services = Services();
            Assert.Null(services.AgySwitch);
            var panel = new Panel(services).Show();
            panel.ClickRow();

            Assert.Empty(panel.View.Hover.SideCardContent!.GetVisualDescendants().OfType<Button>());
            Assert.DoesNotContain(L10n.Tr("overview.agy.sign_in_once"), panel.Texts);
            Assert.Contains(WindowsL10n.Tr("overview.agy.switch_mac_only"), panel.Texts);
        });
    }

    [Fact]
    public void WithSwitchingOnOtherAccountsGetTheMacButtons()
    {
        OnUi(() =>
        {
            var (panel, cli) = SwitchingPanel(running: 0);
            panel.ClickRow();

            // 当前账号没有按钮；存过登录的给「切换」，没存过的给灰着的说明。
            Assert.Single(panel.Buttons(L10n.Tr("overview.agy.switch")));
            Assert.Contains(L10n.Tr("overview.agy.sign_in_once"), panel.Texts);
            Assert.DoesNotContain(WindowsL10n.Tr("overview.agy.switch_mac_only"), panel.Texts);
            var holder = panel.View.Hover.SideCardContent!.GetVisualDescendants().OfType<Border>()
                .Single(b => ToolTip.GetTip(b) as string == L10n.Tr("overview.agy.sign_in_once_tip"));
            Assert.False(((Control)holder.Child!).IsEnabled);
            Assert.Empty(cli.Calls);

            panel.Press(L10n.Tr("overview.agy.switch"));

            Assert.Equal(AgyAccountCommand.SwitchArguments(Other), Assert.Single(cli.Calls));
            Assert.Equal(CardId, panel.View.Hover.ShownId);
            Assert.Contains(L10n.Tr("overview.agy.switched_note"), panel.Texts);
        });
    }

    [Fact]
    public void RunningSessionsAreConfirmedInsideTheCard()
    {
        OnUi(() =>
        {
            var (panel, cli) = SwitchingPanel(running: 2);
            // 只是悬停打开（没点行钉住）：点「切换」之后卡要钉住，不能指针一走就没了。
            Assert.True(panel.View.Hover.ShowRegistered(CardId));
            panel.Settle();
            Assert.False(panel.View.Hover.IsPinned);

            panel.Press(L10n.Tr("overview.agy.switch"));

            Assert.True(panel.View.Hover.IsPinned);
            Assert.Empty(cli.Calls);
            Assert.Contains(L10n.Tr("overview.agy.quit_confirm_title", 2), panel.Texts);
            Assert.Contains(WindowsL10n.Tr("overview.agy.quit_confirm_body"), panel.Texts);
            Assert.Single(panel.Buttons("Force quit all and switch"));
            Assert.Single(panel.Buttons("Switch only"));
            Assert.Single(panel.Buttons("Cancel"));
            // 正在切换的那一行换成转圈。
            Assert.Empty(panel.Buttons(L10n.Tr("overview.agy.switch")));
            Assert.Single(panel.View.Hover.SideCardContent!.GetVisualDescendants().OfType<Kanjo.App.Spinner>());

            panel.Press("Cancel");

            Assert.Empty(cli.Calls);
            Assert.DoesNotContain(L10n.Tr("overview.agy.quit_confirm_title", 2), panel.Texts);
            Assert.Single(panel.Buttons(L10n.Tr("overview.agy.switch")));

            panel.Press(L10n.Tr("overview.agy.switch"));
            panel.Press("Force quit all and switch");

            Assert.Equal(AgyAccountCommand.SwitchArguments(Other, quitRunning: true), Assert.Single(cli.Calls));
            Assert.Contains(L10n.Tr("overview.agy.switched_note"), panel.Texts);
        });
    }

    /// <summary>切换按钮和确认框的三个按钮都要整个露在卡片里，不用滚动。</summary>
    [Fact]
    public void TheCardIsNotCutOffByItsSwitchButtons()
    {
        OnUi(() =>
        {
            var (panel, _) = SwitchingPanel(running: 2);
            // 测试里的弹出层画在同一个窗口里、高度受它限制：窗口要比带确认框的卡高。
            panel.Window.Height = 900;
            panel.ClickRow();
            AssertFits();

            panel.Press(L10n.Tr("overview.agy.switch"));
            Assert.Single(panel.Buttons("Cancel"));
            AssertFits();

            void AssertFits()
            {
                var scroll = panel.View.Hover.SideCard!.GetVisualDescendants().OfType<ScrollViewer>().Single();
                Assert.False(panel.View.Hover.SideCardFrame!.Value.NeedsScroll);
                Assert.True(scroll.Extent.Height <= scroll.Viewport.Height + 0.01,
                    $"extent {scroll.Extent.Height} > viewport {scroll.Viewport.Height}");
            }
        });
    }

    [Fact]
    public void AnUnreadableProcessListOffersNoQuitButton()
    {
        OnUi(() =>
        {
            var (panel, cli) = SwitchingPanel(running: null);
            panel.ClickRow();

            panel.Press(L10n.Tr("overview.agy.switch"));

            Assert.Contains(WindowsL10n.Tr("overview.agy.count_unknown_title"), panel.Texts);
            Assert.Empty(panel.Buttons("Force quit all and switch"));
            panel.Press("Switch only");
            Assert.DoesNotContain("--quit-running", Assert.Single(cli.Calls));
        });
    }

    /// <summary>状态放在卡片外面：页面整个重建，结果还在；卡收起后再打开就没有了。</summary>
    [Fact]
    public void TheResultSurvivesARebuildAndIsForgottenWithTheCard()
    {
        OnUi(() =>
        {
            var services = Services();
            var cli = new FakeCli
            {
                Result = Json(1, """{"status":"error","error":"unsupported_storage","message":"raw"}"""),
            };
            services.EnableAgySwitch(cli.Run, () => 0, work => work());
            var panel = new Panel(services).Show();
            panel.ClickRow();
            panel.Press(L10n.Tr("overview.agy.switch"));
            var message = WindowsL10n.Tr("overview.agy.unsupported_storage");
            Assert.Contains(message, panel.Texts);

            // 数据变了（用量刷新）：页面原地重建，卡片重画。
            services.NotifyChanged();
            panel.Settle();
            Assert.Contains(message, panel.Texts);

            // 点一下行收起，再点一下重新钉住。
            panel.ClickRow();
            Assert.Null(panel.View.Hover.ShownId);
            panel.ClickRow();
            Assert.Equal(CardId, panel.View.Hover.ShownId);
            Assert.DoesNotContain(message, panel.Texts);
        });
    }

    [Fact]
    public void ClosingThePanelCancelsAnUnansweredConfirmation()
    {
        OnUi(() =>
        {
            var (panel, cli) = SwitchingPanel(running: 1);
            panel.ClickRow();
            panel.Press(L10n.Tr("overview.agy.switch"));

            panel.View.Hover.Dismiss();
            panel.Settle();
            panel.ClickRow();

            Assert.Empty(cli.Calls);
            Assert.Single(panel.Buttons(L10n.Tr("overview.agy.switch")));
            Assert.DoesNotContain(L10n.Tr("overview.agy.quit_confirm_title", 1), panel.Texts);
        });
    }

    // MARK: - Agents 页的详情卡（和概览的额度卡共用同一套切换）

    private const string AgentsCardId = RouteAnchors.AgentsExpandedPrefix + "antigravity";

    [Fact]
    public void AgentsCardWithSwitchingOffShowsWhatTheOverviewCardShows()
    {
        OnUi(() =>
        {
            var services = Services();
            Assert.Null(services.AgySwitch);
            var panel = new Panel(services, AppRoute.Agents).Show();
            panel.ClickAgentRow();

            Assert.Equal(AgentsCardId, panel.View.Hover.ShownId);
            Assert.Empty(panel.View.Hover.SideCardContent!.GetVisualDescendants().OfType<Button>());
            Assert.Contains(WindowsL10n.Tr("overview.agy.switch_mac_only"), panel.Texts);
            Assert.DoesNotContain(L10n.Tr("overview.agy.switch"), panel.Texts);
        });
    }

    [Fact]
    public void AgentsCardGetsTheSwitchButtonsBadgeAndAPinnedConfirmation()
    {
        OnUi(() =>
        {
            var (panel, cli) = SwitchingPanel(running: 2, AppRoute.Agents);
            // 只是悬停打开（没点行钉住）：点「切换」之后卡要钉住，确认框才不会随指针一走就没了。
            Assert.True(panel.View.Hover.ShowRegistered(AgentsCardId));
            panel.Settle();
            Assert.False(panel.View.Hover.IsPinned);

            // 当前账号有徽标、没有按钮；存过登录的给「切换」，没存过的给灰着的说明。
            Assert.Contains(L10n.Tr("overview.agy.current_badge"), panel.Texts);
            Assert.Single(panel.Buttons(L10n.Tr("overview.agy.switch")));
            Assert.Contains(L10n.Tr("overview.agy.sign_in_once"), panel.Texts);
            Assert.DoesNotContain(WindowsL10n.Tr("overview.agy.switch_mac_only"), panel.Texts);

            panel.Press(L10n.Tr("overview.agy.switch"));

            Assert.True(panel.View.Hover.IsPinned);
            Assert.Empty(cli.Calls);
            Assert.Contains(L10n.Tr("overview.agy.quit_confirm_title", 2), panel.Texts);
            Assert.Single(panel.Buttons("Cancel"));
            Assert.Empty(panel.Buttons(L10n.Tr("overview.agy.switch")));

            panel.Press("Cancel");
            Assert.Empty(cli.Calls);
            Assert.Single(panel.Buttons(L10n.Tr("overview.agy.switch")));

            panel.Press(L10n.Tr("overview.agy.switch"));
            panel.Press("Force quit all and switch");

            Assert.Equal(AgyAccountCommand.SwitchArguments(Other, quitRunning: true), Assert.Single(cli.Calls));
            Assert.Contains(L10n.Tr("overview.agy.switched_note"), panel.Texts);
        });
    }

    [Fact]
    public void ClosingTheAgentsCardDropsAnUnansweredConfirmation()
    {
        OnUi(() =>
        {
            var (panel, cli) = SwitchingPanel(running: 1, AppRoute.Agents);
            panel.ClickAgentRow();
            panel.Press(L10n.Tr("overview.agy.switch"));
            Assert.Contains(L10n.Tr("overview.agy.quit_confirm_title", 1), panel.Texts);

            panel.View.Hover.Dismiss();
            panel.Settle();
            panel.ClickAgentRow();

            Assert.Empty(cli.Calls);
            Assert.DoesNotContain(L10n.Tr("overview.agy.quit_confirm_title", 1), panel.Texts);
            Assert.Single(panel.Buttons(L10n.Tr("overview.agy.switch")));
        });
    }

    /// <summary>分享图是导出的图片：详情卡里的账号分区不能有按钮和「当前」徽标。</summary>
    [Fact]
    public void TheShareImageHasNoSwitchButtonsOrBadges()
    {
        OnUi(() =>
        {
            var services = Services();
            services.EnableAgySwitch(new FakeCli().Run, () => 0, work => work());
            var panel = new Panel(services, AppRoute.Agents).Show();
            panel.ClickAgentRow();
            Assert.Single(panel.Buttons(L10n.Tr("overview.agy.switch")));

            var share = AgentShareView.Prepare(services.Report!, "all", "antigravity", services.Now)!();
            var texts = share.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Empty(share.GetVisualDescendants().OfType<Button>());
            Assert.DoesNotContain(L10n.Tr("overview.agy.current_badge"), texts);
            Assert.DoesNotContain(L10n.Tr("overview.agy.switch"), texts);
            Assert.DoesNotContain(WindowsL10n.Tr("overview.agy.switch_mac_only"), texts);
            Assert.Contains(L10n.Tr("agents.detail.by_account").ToUpperInvariant(), texts);
        });
    }
}
