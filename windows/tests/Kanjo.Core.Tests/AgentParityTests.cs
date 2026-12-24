using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation.Peers;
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

/// <summary>Agents 页 / 分享图 / Antigravity 账号这几处对齐 Mac 的规则。</summary>
public sealed class AgentParityTests : KanjoTestCase
{
    private static AntigravityAccount Account(string email, bool savedLogin) =>
        new(email, 0, 0, 0, null, savedLogin, null, null);

    [Fact]
    public void AccountButtonStateFollowsCurrentEmailAndSavedLogin()
    {
        Assert.Equal(AntigravityAccountButtonState.Current,
            AntigravityAccountLogic.ButtonState(Account("Alex@Example.com", false), "alex@example.com"));
        Assert.Equal(AntigravityAccountButtonState.CanSwitch,
            AntigravityAccountLogic.ButtonState(Account("sam@example.com", true), "alex@example.com"));
        Assert.Equal(AntigravityAccountButtonState.NeedSignInOnce,
            AntigravityAccountLogic.ButtonState(Account("sam@example.com", false), null));
    }

    [Fact]
    public void DisplaySharesListsConfiguredAccountsAtZeroOnlyWhenThereIsNoUsage()
    {
        var alex1 = Account("alex@example.com", true);
        var alex2 = Account("alex@work.com", false);
        var bob = Account("bob@example.com", true);

        // 没有用量：配置过的账号按零用量列出，同名的显示完整邮箱。
        var zero = AntigravityAccountLogic.DisplayShares([], [alex1, alex2, bob]);
        Assert.Equal(new[] { "alex@example.com", "alex@work.com", "bob@example.com" }, zero.Select(s => s.Email));
        Assert.Equal(new[] { "alex@example.com", "alex@work.com", "bob" }, zero.Select(s => s.DisplayName));
        Assert.All(zero, s => Assert.Equal((0L, 0.0, 0L, 0.0), (s.Tokens, s.CostUsd, s.Messages, s.Share)));

        // 邮箱大小写不敏感地去重，第一次出现的那个留下。
        var upper = Account("ALEX@EXAMPLE.COM", true);
        var deduped = AntigravityAccountLogic.DisplayShares([], [alex1, upper, bob]);
        Assert.Equal(new[] { "alex@example.com", "bob@example.com" }, deduped.Select(s => s.Email));
        Assert.Equal(new[] { "alex", "bob" }, deduped.Select(s => s.DisplayName));

        // 有用量的（即使和账号对不上）原样返回。
        var existing = new[] { new AntigravityAccountShare("custom@example.com", "custom", 42, 1.5, 3, 1.0) };
        Assert.Equal(existing, AntigravityAccountLogic.DisplayShares(existing, [alex1, bob]));

        // 没有用量也没有账号：空。
        Assert.Empty(AntigravityAccountLogic.DisplayShares([], null));
        Assert.Empty(AntigravityAccountLogic.DisplayShares([], []));
    }

    [Theory]
    [InlineData("quota_week", "overview.agy.title_quota_week")]
    [InlineData("billing_cycle", "overview.agy.title_billing_cycle")]
    [InlineData("last_7_days", "overview.agy.title_last_7_days")]
    public void AccountSectionTitleSaysWhereTheWindowStarts(string kind, string key)
    {
        Assert.Equal(L10n.TrL("en", key, "11/10"), AntigravityAccountLogic.SectionTitle(kind, "11/10", "en"));
    }

    [Fact]
    public void LastSeenQuotaIsOneLineWithFiveHourFirst()
    {
        var quota = new AntigravityAccountQuota("2026-11-17T21:30:00Z", new RoList<ExtraQuotaWindow>(
        [
            new ExtraQuotaWindow("weekly", "Weekly", 4, null, 168),
            new ExtraQuotaWindow("five_hour", "5-hour", 10, null, 5),
        ]));

        var expected = string.Join(" · ",
            L10n.TrL("en", "overview.quota.five_hour") + " 10%",
            L10n.TrL("en", "overview.quota.weekly") + " 4%",
            L10n.TrL("en", "overview.agy.as_of", "11/17, 21:30"));
        Assert.Equal(expected, AntigravityAccountLogic.CompactQuotaText(quota, TimeZoneInfo.Utc, "en"));

        var empty = new AntigravityAccountQuota("2026-11-17T21:30:00Z", RoList<ExtraQuotaWindow>.Empty);
        Assert.Null(AntigravityAccountLogic.CompactQuotaText(empty, TimeZoneInfo.Utc, "en"));
    }

    [Theory]
    [InlineData("en", "11/17, 21:30")]
    [InlineData("zh-Hans", "11/17 21:30")]
    [InlineData("ja", "11/17 21:30")]
    [InlineData("de", "17.11., 21:30")]
    [InlineData("fr", "17/11 21:30")]
    [InlineData("es", "17/11, 21:30")]
    [InlineData("hi", "17/11, 21:30")]
    public void NumericDayTimeFollowsTheLanguage(string language, string expected)
    {
        var date = new DateTimeOffset(2026, 11, 17, 21, 30, 0, TimeSpan.Zero);
        Assert.Equal(expected, Fmt.NumericDayTime(date, TimeZoneInfo.Utc, language));
    }

    [Theory]
    [InlineData("en", "11/17/26, 9:30 PM")]
    [InlineData("zh-Hans", "2026/11/17 21:30")]
    [InlineData("de", "17.11.26, 21:30")]
    public void ShortDateTimeMatchesTheMacShortStyle(string language, string expected)
    {
        Assert.Equal(expected, Fmt.ShortDateTime("2026-11-17T21:30:00Z", TimeZoneInfo.Utc, language));
        Assert.Equal("not a date", Fmt.ShortDateTime("not a date", TimeZoneInfo.Utc, language));
    }

    [Fact]
    public void ExtraWindowsUseLocalizedNamesForTheThirdPartyBuckets()
    {
        Assert.Equal(L10n.TrL("de", "overview.quota.claude_gpt_weekly"), SubscriptionValue.ExtraWindowTitle(
            new ExtraQuotaWindow("3p-weekly", "Claude/GPT weekly (raw)", 1, null, 168), "de"));
        Assert.Equal(L10n.TrL("de", "overview.quota.claude_gpt_five_hour"), SubscriptionValue.ExtraWindowTitle(
            new ExtraQuotaWindow("3p-5h", "raw", 1, null, 5), "de"));
        Assert.Equal("Sonnet only", SubscriptionValue.ExtraWindowTitle(
            new ExtraQuotaWindow("sonnet", "Sonnet only", 1, null, 168), "de"));
        Assert.Equal(L10n.TrL("de", "overview.quota.monthly"), SubscriptionValue.WindowName(720, "de"));
    }

    /// <summary>按剩余时长而不是日历日决定带不带星期：跨午夜但不到 24 小时只给时刻。</summary>
    [Fact]
    public void ResetTextAddsTheWeekdayOnlyFromTwentyFourHoursOn()
    {
        var now = new DateTimeOffset(2026, 11, 17, 23, 0, 0, TimeSpan.Zero);

        var soon = SubscriptionValue.CompactResetText(now.AddHours(2), TimeZoneInfo.Utc, now, "en");
        Assert.EndsWith("· 1:00 AM", soon);

        var tomorrow = SubscriptionValue.CompactResetText(now.AddHours(24), TimeZoneInfo.Utc, now, "en");
        Assert.EndsWith("· Wed 11:00 PM", tomorrow);
    }

    private static UsageReport CreditsOnlyReport()
    {
        var json = """
            {
                "schema_version": 1,
                "generated_at": "2026-11-18T10:00:00Z",
                "currency": "USD",
                "cost_note": "",
                "totals": {"cost": 3, "tokens": {"total": 300}, "sessions": 3, "credits": 5},
                "projects": [
                    {"id": "shown", "name": "Shown", "cost": 2, "tokens": {"total": 200}, "sessions": 2, "credits": 5,
                     "by_agent": [
                        {"agent": "claude", "label": "Claude Code", "cost": 2, "tokens": {"total": 200}, "sessions": 1},
                        {"agent": "qoder_ide", "label": "Qoder IDE", "cost": 0, "credits": 5, "tokens": {"total": 0}, "sessions": 1}
                     ],
                     "by_model": [], "by_day": [], "sessions_detail": []},
                    {"id": "secret", "name": "Secret", "cost": 1, "tokens": {"total": 100}, "sessions": 1,
                     "by_agent": [{"agent": "claude", "label": "Claude Code", "cost": 1, "tokens": {"total": 100}, "sessions": 1}],
                     "by_model": [], "by_day": [], "sessions_detail": []}
                ],
                "buckets": {
                    "unattributed": {"cost": 0, "tokens": {"total": 0}, "sessions": 0, "sessions_detail": []},
                    "excluded": {"cost": 0, "tokens": {"total": 0}, "sessions": 0, "sessions_detail": []},
                    "parse_failed": {"sessions": 0, "files": []}
                }
            }
            """;
        return ReportDecoder.Decode(json);
    }

    [Fact]
    public void ShareImageKeepsCreditsOnlyAgentsAndLeavesHiddenProjectsOutOfAgentRows()
    {
        var summary = ShareSummary.Build(CreditsOnlyReport(), "all",
            hiddenProjects: new HashSet<string>(StringComparer.Ordinal) { "secret" });

        Assert.Contains(summary.AgentRows, r => r.Agent == "qoder_ide");
        var claude = Assert.Single(summary.AgentRows, r => r.Agent == "claude");
        Assert.Equal(["Shown"], claude.ProjectShares.Select(p => p.Name));
        // 总额不受隐藏影响。
        Assert.Equal(300, summary.Totals.Tokens);
        Assert.Equal(3, summary.Totals.Cost, 2);
    }

    private static AppServices Services(string dataPath)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        L10n.Store = settings;
        L10n.ResetCache();
        var services = new AppServices(settings, ["--snapshot", "--data", dataPath], TempDir(),
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            familyTokens: new InMemoryFamilyTokenStorage());
        services.LoadQuietly();
        return services;
    }

    private static void Settle(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            // 命中测试走的是上一帧合成结果：页面重建之后不推一帧，新控件点不到（负载高时偶发失败）。
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static List<string?> CardTexts(PanelView panel) =>
        panel.Hover.SideCardContent!.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();

    /// <summary>点一下 Antigravity 订阅行把额度卡钉住（里面有每个账号的用量），再点一下收起。</summary>
    [Fact]
    public void ClickingTheAntigravityRowPinsTheAccountBreakdown()
    {
        OnUi(() =>
        {
            var services = Services(FixturePath);
            var panel = new PanelView(services, AppRoute.Overview);
            var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            Settle(window);
            var plan = services.Report!.Subscriptions!["antigravity"].PlanLabel;

            void Click()
            {
                var label = ((Control)panel.CurrentPage!).GetVisualDescendants().OfType<TextBlock>()
                    .First(t => t.Text == plan);
                label.BringIntoView();
                Settle(window);
                var at = label.TranslatePoint(new Point(3, 3), window)!.Value;
                window.MouseDown(at, MouseButton.Left);
                window.MouseUp(at, MouseButton.Left);
                Settle(window);
            }

            Click();
            Assert.Equal(RouteAnchors.QuotaPrefix + "antigravity", panel.Hover.ShownId);
            Assert.True(panel.Hover.IsPinned);
            var texts = CardTexts(panel);
            Assert.Contains("alex", texts);
            Assert.Contains("work", texts);
            Assert.Contains("backup", texts);
            Assert.Contains(L10n.Tr("overview.agy.current_badge"), texts);
            Assert.Contains(L10n.Tr("overview.agy.unattributed"), texts);
            Assert.Contains(WindowsL10n.Tr("overview.agy.switch_mac_only"), texts);

            Click();
            Assert.True(panel.Hover.ShownId is null, $"still shown: {panel.Hover.ShownId}, pinned={panel.Hover.IsPinned}");
        });
    }

    /// <summary>没有任何额度窗口时，只要有账号明细也照样出账号卡（不退回订阅说明卡）。</summary>
    [Fact]
    public void AccountCardShowsEvenWithoutQuotaWindows()
    {
        OnUi(() =>
        {
            var root = JsonNode.Parse(File.ReadAllText(FixturePath))!.AsObject();
            Assert.True(root["quota_windows"]!.AsObject().Remove("antigravity"));
            var path = Path.Combine(TempDir(), "report.json");
            File.WriteAllText(path, root.ToJsonString());

            var panel = new PanelView(Services(path),
                AppRoute.Overview with { Anchor = RouteAnchors.QuotaPrefix + "antigravity" });
            var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            Settle(window);

            Assert.Equal(RouteAnchors.QuotaPrefix + "antigravity", panel.Hover.ShownId);
            var texts = CardTexts(panel);
            Assert.Contains("alex", texts);
            Assert.DoesNotContain(L10n.Tr("overview.quota.weekly"), texts);
        });
    }

    /// <summary>月费框的读屏名称就是它的标题（Mac <c>TextField</c> 的标题），不靠悬停提示。</summary>
    [Fact]
    public void ThePriceFieldIsNamedForScreenReadersAndHasNoTooltip()
    {
        OnUi(() =>
        {
            var row = new SubscriptionSettingsRow(Services(FixturePath), "claude", "Claude", null, "USD",
                initiallyEditing: true);
            TestWindows.Show(row, Metrics.PanelWidth, Metrics.PanelHeight);

            var price = row.GetVisualDescendants().OfType<TextBox>()
                .Single(t => t.Tag is Ui.FieldTag { Key: "sub:claude:price" });

            Assert.Equal(L10n.Tr("settings.monthly_price_usd"),
                ControlAutomationPeer.CreatePeerForElement(price).GetName());
            Assert.Null(ToolTip.GetTip(price));
        });
    }

    /// <summary>还没有订阅的 Antigravity 行也给出每个账号的套餐下拉（Mac <c>displayEmpty</c>）。</summary>
    [Fact]
    public void EmptyAntigravityRowStillOffersAccountPlans()
    {
        OnUi(() =>
        {
            var services = Services(FixturePath);
            const string longName = "a-very-long-antigravity-account-name-that-cannot-fit-in-the-row";
            var accounts = new AntigravityAccounts("2026-11-10T00:00:00Z", "last_7_days", "alex@example.com",
                new RoList<AntigravityAccount>(
                    [Account("alex@example.com", false), Account(longName + "@example.com", false)]),
                new AntigravityUnknown(0, 0), null);

            var row = new SubscriptionSettingsRow(services, "antigravity", "Antigravity", null, "USD",
                initiallyEditing: false, accounts);
            var window = TestWindows.Show(row, Metrics.PanelWidth, Metrics.PanelHeight);
            try
            {
                // 账号名中部省略（Mac 的 truncationMode(.middle)），悬停仍给完整邮箱。
                var names = row.GetVisualDescendants().OfType<MiddleTruncatedText>().ToList();
                Assert.Equal(["alex", longName], names.Select(n => n.Text));
                Assert.Equal(longName + "@example.com", ToolTip.GetTip(names[1]));
                Assert.True(names[1].Bounds.Width < Metrics.PanelWidth, $"name width {names[1].Bounds.Width}");
            }
            finally
            {
                window.Close();
            }
        });
    }
}
