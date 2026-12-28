using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>几处版式和 Mac 对齐（DayChart / AgentsView / DiskView / MenuPanelView / Settings）。</summary>
public sealed class PageLayoutParityTests : KanjoTestCase
{
    private const double Width = Metrics.PanelWidth;
    /// <summary>面板高减掉底栏。</summary>
    private const double ContentHeight = 576;

    private AppServices NewServices(string language = "en", params string[] extra)
    {
        Settings.Set(SettingsKeys.AppLanguage, language);
        L10n.ResetCache();
        var services = new AppServices(Settings, ["--snapshot", "--data", FixturePath, .. extra], TempDir(),
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            familyTokens: new InMemoryFamilyTokenStorage());
        services.LoadQuietly();
        return services;
    }

    private static Window Show(Control page, double height = Metrics.PanelHeight)
    {
        var window = TestWindows.Show(page, Width, height);
        Settle(window);
        return window;
    }

    private static void Settle(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static Rect In(Control control, Visual root) =>
        new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    private static TextBlock Find(Visual root, string text) =>
        root.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == text);

    private static Clickable BackButton(Visual root, string title) =>
        Find(root, title).GetVisualAncestors().OfType<Clickable>().First();

    /// <summary>看得见的 chevron 左缘：图标框里左边空着 4/12。</summary>
    private static double ChevronLeft(Clickable back, Visual root)
    {
        var box = back.GetVisualDescendants().OfType<Viewbox>().First();
        return box.TranslatePoint(default, root)!.Value.X + 4 * box.Bounds.Width / 12;
    }

    [Fact]
    public void DateLabelsThatCollideOrRunPastTheEdgeAreLeftOut()
    {
        OnUi(() =>
        {
            // 末尾刻度就在右边缘：放不下，不能往左挪到前一个标签上。
            Assert.Equal(new double?[] { 102, 172, 242, null },
                DayChartView.PlaceDateLabels([(100, 37), (170, 37), (240, 37), (300, 37)], 300));
            // 太密时后一个让位，再下一个照常。
            Assert.Equal(new double?[] { 102, null, 162 },
                DayChartView.PlaceDateLabels([(100, 37), (130, 37), (160, 37)], 300));
        });
    }

    /// <summary>几个月到好几年的图：刻度最多 6 个，最早一段也要有日期。</summary>
    [Theory]
    [InlineData(5)]
    [InlineData(40)]
    [InlineData(330)]
    [InlineData(400)]
    [InlineData(1200)]
    [InlineData(4000)]
    public void DateTicksCoverTheWholeRange(int span)
    {
        const int lo = 739_000;
        var ticks = DayChartView.DateTicks(lo, lo + span);

        Assert.InRange(ticks.Count, 2, 6);
        Assert.All(ticks, day => Assert.InRange(day, lo + 1, lo + span));
        Assert.True(ticks[0] - lo <= span * 0.6, $"first tick is {ticks[0] - lo} days into {span}");
        var step = ticks[1] - ticks[0];
        Assert.True(ticks[0] - step <= lo, "there is room for an earlier tick");
    }

    [Fact]
    public void LongTokenNamesAreTrimmedInsideTheirColumn()
    {
        OnUi(() =>
        {
            var services = NewServices("de");
            var panel = new PanelView(services, AppRoute.Agents);
            var window = Show(panel);
            Assert.True(panel.Hover.ShowRegistered(RouteAnchors.AgentsExpandedPrefix + "claude"));
            Settle(window);

            var label = Find(panel.Hover.SideCardContent!, L10n.Tr("project.token.cache_write"));
            var row = (Grid)label.Parent!;
            var cell = (Control)row.Parent!;

            Assert.Equal(TextTrimming.CharacterEllipsis, label.TextTrimming);
            Assert.True(In(label, cell).Right <= cell.Bounds.Width + 0.5,
                $"label ends at {In(label, cell).Right}, column is {cell.Bounds.Width}");
        });
    }

    [Fact]
    public void DiskLoadingCentresTheSpinnerAndTheBackButton()
    {
        OnUi(() =>
        {
            var page = new DiskPage(NewServices(), expandAll: false, snapshot: true, () => { }, () => { });
            var window = Show(page, ContentHeight);

            var back = In(BackButton(page, L10n.Tr("disk.navigation.overview")), window);
            var spinner = In(page.GetVisualDescendants().OfType<Kanjo.App.Spinner>().Single(), window);
            var text = In(Find(page, L10n.Tr("disk.loading")), window);

            Assert.InRange(back.Center.X, Width / 2 - 4, Width / 2 + 4);
            var middle = (spinner.Top + text.Bottom) / 2;
            var expected = (back.Bottom + ContentHeight) / 2;
            Assert.InRange(middle, expected - 2, expected + 2);
        });
    }

    [Fact]
    public void DiskFailureKeepsTheMacInsets()
    {
        OnUi(() =>
        {
            var services = NewServices("en", "--disk-data", Path.Combine(TempDir(), "missing.json"));
            services.Disk.RefreshBlocking();
            var page = new DiskPage(services, expandAll: false, snapshot: true, () => { }, () => { });
            var window = Show(page, ContentHeight);

            var back = BackButton(page, L10n.Tr("disk.navigation.overview"));

            Assert.InRange(In(back, window).Top, 25.5, 26.5);
            Assert.InRange(ChevronLeft(back, window), 20, 21);
        });
    }

    [Theory]
    [InlineData("project")]
    [InlineData("settings")]
    public void BackChevronSitsWhereTheMacHasIt(string page)
    {
        OnUi(() =>
        {
            var services = NewServices();
            var route = page == "project"
                ? AppRoute.Project(services.Report!.Projects[0].Id, 0)
                : AppRoute.Settings;
            var panel = new PanelView(services, route);
            var window = Show(panel);
            var title = page == "project" ? L10n.Tr("project.navigation.projects") : L10n.Tr("common.done");
            var back = ((Control)panel.CurrentPage!).GetVisualDescendants().OfType<Clickable>()
                .First(c => c.GetVisualDescendants().OfType<Viewbox>().Any() &&
                            c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == title));

            Assert.InRange(ChevronLeft(back, window), 20, 21);
        });
    }

    [Fact]
    public void MissingProjectIsCentredAtTheTop()
    {
        OnUi(() =>
        {
            var panel = new PanelView(NewServices(), AppRoute.Project("no-such-project", 0));
            var window = Show(panel);

            var message = In(Find(panel, L10n.Tr("menu.project_missing")), window);
            var back = In(BackButton(panel, L10n.Tr("menu.back_to_overview")), window);

            Assert.InRange(message.Center.X, Width / 2 - 1, Width / 2 + 1);
            Assert.InRange(back.Center.X, Width / 2 - 1, Width / 2 + 1);
            Assert.InRange(message.Top, 0, 1);
        });
    }

    [Fact]
    public void FirstScanHintIsInsetOnceLikeTheMac()
    {
        OnUi(() =>
        {
            var page = new LoadingPage(simulatedSeconds: 42);
            Show(page, ContentHeight);

            Assert.InRange(Find(page, FirstScanHint.Explanation()).Bounds.Width, 303.5, 304.5);
        });
    }

    [Theory]
    [InlineData(false, "settings.family.off_note")]
    [InlineData(true, "settings.family.note")]
    public void SyncNotesUseTheMacNoteSize(bool familyEnabled, string familyNote)
    {
        OnUi(() =>
        {
            Settings.Set(SettingsKeys.FamilyReportEnabled, familyEnabled);
            var panel = new PanelView(NewServices(), AppRoute.Settings with { Anchor = SettingsTab.Sync.Anchor() });
            Show(panel);

            Assert.Equal(10.5, Find(panel, L10n.Tr(familyNote)).FontSize);
            Assert.Equal(10.5, Find(panel, L10n.Tr("settings.publish.note")).FontSize);
        });
    }

    [Theory]
    [InlineData("en", "Open overview")]
    [InlineData("zh-Hans", "打开总览")]
    [InlineData("de", "Übersicht öffnen")]
    public void TrayMenuOpensTheOverviewInsteadOfGoingBack(string language, string expected)
    {
        OnUi(() =>
        {
            using var tray = new TrayController(NewServices(language));
            var menu = (NativeMenu)typeof(TrayController)
                .GetField("_menu", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(tray)!;

            Assert.Equal(expected, Assert.IsType<NativeMenuItem>(menu.Items[0]).Header);
        });
    }
}
