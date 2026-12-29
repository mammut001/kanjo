using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>字号 / 字重和几处版式细节对齐 Mac（HoverCard.swift、MenuPanelView.swift、DiskView.swift、AgentsView.swift）。</summary>
public sealed class TypeParityTests : KanjoTestCase
{
    private static AppServices NewServices(string? dataPath = null)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        L10n.Store = settings;
        L10n.ResetCache();
        var services = new AppServices(settings, ["--snapshot", "--data", dataPath ?? FixturePath], TempDir(),
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            familyTokens: new InMemoryFamilyTokenStorage());
        services.LoadQuietly();
        return services;
    }

    /// <summary>挂进窗口后按树序收集文字。</summary>
    private static List<TextBlock> Texts(Control control)
    {
        var window = TestWindows.Show(control, Metrics.PanelWidth, Metrics.PanelHeight);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return control.GetVisualDescendants().OfType<TextBlock>().ToList();
    }

    private static void Has(IEnumerable<TextBlock> texts, string text, double size,
        FontWeight weight = FontWeight.Normal)
    {
        var block = texts.FirstOrDefault(t => t.Text == text);
        Assert.True(block is not null, $"no text '{text}'");
        Assert.True(block!.FontSize == size && block.FontWeight == weight,
            $"'{text}' is {block.FontSize} {block.FontWeight}, expected {size} {weight}");
    }

    [Fact]
    public void SummaryAndReconciliationCardsUseTheMacSizes()
    {
        OnUi(() =>
        {
            var summary = Texts(HoverCards.Summary("range", ["daily"], "failed"));
            Has(summary, "range", 12, FontWeight.SemiBold);
            Has(summary, "daily", 11);
            Has(summary, "failed", 11);

            var reconciliation = Texts(HoverCards.Reconciliation(true, "title", [("line", true)]));
            Has(reconciliation, "title", 12, FontWeight.SemiBold);
            Has(reconciliation, "line", 10.5);
            Has(reconciliation, L10n.Tr("reconcile.contract_invariant"), 10);
        });
    }

    [Fact]
    public void AgentAndTokenCardsUseTheMacSizes()
    {
        OnUi(() =>
        {
            var rows = Enumerable.Range(0, 7)
                .Select(i => new HoverCardRowItem("claude", $"row{i}", 2, 300, 1))
                .ToList();
            var agents = Texts(HoverCards.AgentRows("head", null, 9, 4000, "USD", rows, "sub"));
            Has(agents, "head", 12, FontWeight.SemiBold);
            Has(agents, Fmt.Money(9, "USD"), 12, FontWeight.SemiBold);
            Has(agents, L10n.TrL(null, "overview.tokens_count", Fmt.Tokens(4000)), 10);
            Has(agents, "sub", 10);
            Has(agents, "row0", 11);
            Has(agents, Fmt.Money(2, "USD"), 11, FontWeight.Medium);
            Has(agents, L10n.TrL(null, "overview.tokens_count", Fmt.Tokens(300)), 10);
            Has(agents, "+1", 10);

            var tokens = new Tokens(100, 200, 300, 400, 50, 1000);
            var model = Texts(HoverCards.Model("model-x", "claude", 3, tokens, "USD"));
            Has(model, "model-x", 12, FontWeight.SemiBold);
            Has(model, Fmt.Money(3, "USD"), 12, FontWeight.SemiBold);
            Has(model, L10n.TrL(null, "overview.tokens_count", Fmt.Tokens(1000)), 10);
            var first = HoverCardRowBuilder.TokenRows(tokens)[0];
            Has(model, L10n.Tr(first.LabelKey), 11);
            Has(model, Fmt.Tokens(first.Count), 10.5, FontWeight.Medium);
            Has(model, Fmt.Percent(first.Fraction), 10);

            var breakdown = Texts(HoverCards.TokensBreakdown(tokens));
            Has(breakdown, L10n.Tr("project.section.tokens"), 12, FontWeight.SemiBold);
            Has(breakdown, L10n.Tr("project.token.thinking") + ": " + Fmt.Tokens(50), 10);
        });
    }

    [Fact]
    public void SubscriptionValueCardUsesTheMacSizes()
    {
        OnUi(() =>
        {
            var row = new SubscriptionRow("claude", "Max", 100, 250, 2.5, false,
                new SubscriptionAccount("alex@example.com", null));
            var texts = Texts(HoverCards.Subscription(row, "USD"));
            Has(texts, "Max", 12, FontWeight.SemiBold);
            Has(texts, Fmt.Multiple(2.5), 12, FontWeight.SemiBold);
            Has(texts, L10n.Tr("overview.account"), 10.5);
            Has(texts, "alex@example.com", 10.5);
            Has(texts, L10n.Tr("overview.cycle_usage"), 10.5);
            Has(texts, Fmt.Money(250, "USD"), 10.5);
            Assert.DoesNotContain(texts, t => t.FontSize > 12);
        });
    }

    [Fact]
    public void LoadingAndErrorPagesUseTheMacSizes()
    {
        OnUi(() =>
        {
            var loading = Texts(new LoadingPage(simulatedSeconds: 10));
            Has(loading, L10n.Tr("common.loading"), 11, FontWeight.Medium);
            Has(loading, FirstScanHint.Explanation(), 11);
            Has(loading, FirstScanHint.ElapsedText(TimeSpan.FromSeconds(10)), 10.5);

            var broken = NewServices(Path.Combine(TempDir(), "missing.json"));
            var error = Texts(new OverviewPage(broken, null, snapshot: true));
            Has(error, L10n.Tr("menu.error_title"), 14, FontWeight.SemiBold);
            Has(error, broken.Error!, 11);
            Has(error, L10n.Tr("menu.expected_export_json"), 10.5);

            var missing = Texts(new PanelView(NewServices(), AppRoute.Project("no-such-project", 0)));
            Has(missing, L10n.Tr("menu.project_missing"), 12);
        });
    }

    [Fact]
    public void DiskFailurePageUsesTheMacSizes()
    {
        OnUi(() =>
        {
            var settings = AppSettings.InMemory();
            var services = new AppServices(settings,
                ["--snapshot", "--data", FixturePath, "--disk-data", Path.Combine(TempDir(), "missing.json")],
                TempDir(), new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor());
            var loading = Texts(new DiskPage(services, expandAll: false, snapshot: true, () => { }, () => { }));
            Has(loading, L10n.Tr("disk.loading"), 11);

            services.Disk.RefreshBlocking();
            var failure = Texts(new DiskPage(services, expandAll: false, snapshot: true, () => { }, () => { }));
            Has(failure, L10n.Tr("disk.error_title"), 14, FontWeight.SemiBold);
            Has(failure, services.Disk.Error!, 11);
            Has(failure, L10n.TrL(null, "settings.current_source", services.Disk.SourceDescription), 10.5);
            Has(failure, L10n.Tr("disk.expected_json"), 10.5);
        });
    }

    /// <summary>
    /// 报告时区决定「本周」从哪天算起。两个时区相差一整天以上，本机不管在哪个时区，至少有一个和它不同。
    /// </summary>
    [Theory]
    [InlineData("Pacific/Kiritimati", 7)] // UTC+14：生成时刻已经是周一 10-19
    [InlineData("Etc/GMT+12", 12)] // UTC-12：还是周日 10-18
    public void ThisWeekFollowsTheReportTimeZone(string zone, long expected)
    {
        OnUi(() =>
        {
            var root = JsonNode.Parse(File.ReadAllText(FixturePath))!.AsObject();
            root["timezone"] = zone;
            root["generated_at"] = "2026-10-18T20:00:00Z";
            var projects = root["projects"]!.AsArray();
            foreach (var project in projects) project!["by_day"] = new JsonArray();
            projects[0]!["by_day"] = JsonNode.Parse(
                """[{"day":"2026-10-12","cost":0,"tokens":5},{"day":"2026-10-19","cost":0,"tokens":7}]""");
            foreach (var name in new[] { "unattributed", "excluded" })
                root["buckets"]![name]!["sessions_detail"] = new JsonArray();
            var path = Path.Combine(TempDir(), "report.json");
            File.WriteAllText(path, root.ToJsonString());

            var texts = Texts(new OverviewPage(NewServices(path), null, snapshot: true));

            Assert.Contains(L10n.TrL(null, "overview.this_week_tokens", Fmt.Tokens(expected)),
                texts.Select(t => t.Text));
        });
    }

    [Fact]
    public void AgentsHeaderFallsBackToTwoLinesWithoutATrailingDot()
    {
        OnUi(() =>
        {
            TextBlock Tokens(AppServices services, out List<TextBlock> all)
            {
                all = Texts(new AgentsPage(services, null, snapshot: true));
                var total = AgentSummary.Build(services.Report!,
                    new RangeContext(services.Report!, "all", services.Now).Filtered()).TotalTokens;
                var text = L10n.TrL(null, "overview.tokens_count", Fmt.Tokens(total));
                return all.First(t => t.Text == text);
            }

            // 短的一组：一行，13.5 号。
            var root = JsonNode.Parse(File.ReadAllText(FixturePath))!.AsObject();
            root["totals"]!["credits"] = 0;
            var shortPath = Path.Combine(TempDir(), "short.json");
            File.WriteAllText(shortPath, root.ToJsonString());
            var oneLine = Tokens(NewServices(shortPath), out _);
            Assert.Equal(13.5, oneLine.FontSize);
            var line = Assert.IsType<StackPanel>(oneLine.Parent);
            Assert.Equal(3, line.Children.Count); // 金额 · token

            // 加上 credits 放不下：金额在上，token · credits 用 12.5 号在下。
            var project = root["projects"]!.AsArray()[0]!.AsObject();
            project["credits"] = 123456789.5;
            project["by_agent"]!.AsArray().Add(JsonNode.Parse(
                """{"agent":"qoder_ide","label":"Qoder IDE","cost":0,"credits":123456789.5,"tokens":{"input":0,"output":0,"cache_read":0,"cache_write":0,"thinking":0,"total":0},"sessions":1}"""));
            root["totals"]!["credits"] = 123456789.5;
            var longPath = Path.Combine(TempDir(), "long.json");
            File.WriteAllText(longPath, root.ToJsonString());
            var twoLines = Tokens(NewServices(longPath), out var texts);
            Assert.Equal(12.5, twoLines.FontSize);
            var below = Assert.IsType<StackPanel>(twoLines.Parent);
            Assert.Equal(3, below.Children.Count); // token · credits
            Assert.Same(twoLines, below.Children[0]);
            Has(texts, L10n.TrL(null, "overview.credits_count", Fmt.Credits(123456789.5)), 12.5, FontWeight.Medium);
        });
    }

    [Fact]
    public void ProjectWithoutModelsAddsNoEmptySentence()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var project = services.Report!.Projects[0] with
            {
                ByModel = new RoList<ModelCost>([]),
                SessionsDetail = new RoList<Session>([]),
            };
            var texts = Texts(new ProjectDetailPage(services, project, 0, null, () => { }));

            Assert.Contains(L10n.Tr("project.model"), texts.Select(t => t.Text));
            Assert.DoesNotContain(L10n.Tr("overview.models.no_usage_range"), texts.Select(t => t.Text));
        });
    }

    [Fact]
    public void UntitledSessionsHaveNoTooltip()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var sample = services.Report!.Projects.SelectMany(p => p.SessionsDetail).First();

            object? Tip(string? title, string shown)
            {
                var row = new SessionRowView(services, sample with { Title = title }, 0.8, "USD", null);
                return ToolTip.GetTip(Texts(row).First(t => t.Text == shown));
            }

            Assert.Null(Tip(null, L10n.Tr("session.untitled")));
            Assert.Null(Tip("", L10n.Tr("session.untitled")));
            Assert.Equal("Fix the parser", Tip("Fix the parser", "Fix the parser"));
        });
    }
}
