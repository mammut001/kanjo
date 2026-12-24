using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>总览 / 项目详情和 Mac 对齐的交互：点得开、指得到、状态不乱。</summary>
public sealed class OverviewParityTests : KanjoTestCase
{
    private static AppServices NewServices(Action<AppSettings>? configure = null)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        configure?.Invoke(settings);
        L10n.Store = settings;
        L10n.ResetCache();
        var services = new AppServices(settings, ["--snapshot", "--data", FixturePath], TempDir(),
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
        }
    }

    private static void Click(Window window, Control target)
    {
        var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Settle(window);
    }

    private static void Press(Control control) =>
        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });

    [Fact]
    public void ClickingAMosaicTileOpensThatProject()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var panel = new PanelView(services, AppRoute.Overview);
            var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            Settle(window);
            var mosaic = panel.GetVisualDescendants().OfType<MosaicView>().Single();
            var biggest = mosaic.Children.OfType<Clickable>().OrderByDescending(c => c.Width * c.Height).First();

            Click(window, biggest);

            Assert.Equal(AppRouteKind.Project, panel.Route.Kind);
            Assert.Equal(services.Report!.Projects.OrderByDescending(p => p.Cost).First().Id, panel.Route.ProjectId);
        });
    }

    [Fact]
    public void RightAndMiddleClicksActivateNothing()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var panel = new PanelView(services, AppRoute.Overview);
            var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            Settle(window);
            var tile = panel.GetVisualDescendants().OfType<MosaicView>().Single().Children.OfType<Clickable>()
                .OrderByDescending(c => c.Width * c.Height).First();
            var chip = panel.GetVisualDescendants().OfType<RangePicker>().Single()
                .GetVisualDescendants().OfType<Border>().Where(b => b.Child is TextBlock).ElementAt(3);
            var total = panel.GetVisualDescendants().OfType<TextBlock>().Single(t => t.FontSize == 34);
            var before = total.Text;

            foreach (var button in new[] { MouseButton.Right, MouseButton.Middle })
            foreach (var target in new Control[] { tile, chip })
            {
                var point = target.TranslatePoint(
                    new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, button);
                window.MouseUp(point, button);
                Settle(window);
                Assert.Equal(AppRouteKind.Overview, panel.Route.Kind);
                Assert.Equal(before, total.Text);
            }

            var picked = -1;
            var segments = new SegmentedControl(["a", "b"], 0, index => picked = index) { Width = 200 };
            var host = TestWindows.Show(segments, 200, 40);
            Settle(host);
            var second = new Point(150, segments.Bounds.Height / 2);
            host.MouseDown(second, MouseButton.Right);
            host.MouseUp(second, MouseButton.Right);
            Assert.Equal(-1, picked);
            host.MouseDown(second, MouseButton.Left);
            host.MouseUp(second, MouseButton.Left);
            Assert.Equal(1, picked);
        });
    }

    /// <summary>UI 用例默认按截图模式跑（不做动画）；验证过渡的用例临时打开。</summary>
    private static void WithAnimations(Action body)
    {
        var snapshot = Motion.Snapshot;
        Motion.Snapshot = false;
        Motion.Override(true);
        try
        {
            body();
        }
        finally
        {
            Motion.Override(null);
            Motion.Snapshot = snapshot;
        }
    }

    /// <summary>让时间真的走一段：过渡和还原过渡的定时器都要跑完。</summary>
    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        using var ticks = new CancelOnDispose(DispatcherTimer.Run(() =>
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            return true;
        }, TimeSpan.FromMilliseconds(16)));
        using var stop = DispatcherTimer.RunOnce(() => frame.Continue = false,
            TimeSpan.FromMilliseconds(milliseconds));
        Dispatcher.UIThread.PushFrame(frame);
    }

    private sealed class CancelOnDispose(IDisposable inner) : IDisposable
    {
        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public void ChangingTheRangeKeepsThePageAndSlidesTheNewTotalIn()
    {
        OnUi(() => WithAnimations(() =>
        {
            var services = NewServices();
            var panel = new PanelView(services, AppRoute.Overview);
            var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            Settle(window);
            var page = panel.GetVisualDescendants().OfType<OverviewPage>().Single();
            TextBlock Total() => page.GetVisualDescendants().OfType<TextBlock>().Single(t => t.FontSize == 34);
            var before = Total().Text;
            // All、Today、7d、30d……
            var chip = page.GetVisualDescendants().OfType<RangePicker>().Single()
                .GetVisualDescendants().OfType<Border>().Where(b => b.Child is TextBlock).ElementAt(3);

            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var point = chip.TranslatePoint(new Point(chip.Bounds.Width / 2, chip.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);

            Assert.Same(page, panel.GetVisualDescendants().OfType<OverviewPage>().Single());
            var total = Total();
            Assert.NotEqual(before, total.Text);
            Assert.Contains(total.Transitions!, t => t is TransformOperationsTransition);

            Pump(700);
            Assert.Equal(1, total.Opacity, 3);
        }));
    }

    [Fact]
    public void ShowingAllModelsFadesTheNewRowsInAndLeavesThemVisible()
    {
        OnUi(() => WithAnimations(() =>
        {
            var services = NewServices();
            var panel = new PanelView(services, AppRoute.Overview);
            var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            Settle(window);
            var page = panel.GetVisualDescendants().OfType<OverviewPage>().Single();
            var shown = page.GetVisualDescendants().OfType<MiddleTruncatedText>().Count();

            Press(page.GetVisualDescendants().OfType<Clickable>().Single(c =>
                (c.Child as TextBlock)?.Text is { } text && text.StartsWith('+') && text.EndsWith("more")));
            window.UpdateLayout();

            var names = page.GetVisualDescendants().OfType<MiddleTruncatedText>().ToList();
            Assert.True(names.Count > shown, $"{names.Count} model rows after expanding, {shown} before");
            var fading = names
                .Select(name => name.GetVisualAncestors().OfType<Control>()
                    .FirstOrDefault(c => c.Opacity < 1))
                .OfType<Control>()
                .ToList();
            Assert.Equal(names.Count - shown, fading.Count);

            Pump(700);
            Assert.All(fading, row => Assert.Equal(1, row.Opacity, 3));
        }));
    }

    [Fact]
    public void TheMergedMosaicTileIsNotClickable()
    {
        OnUi(() =>
        {
            var sample = LoadFixture().Projects[0];
            Project Of(string id, double cost) => sample with { Id = id, Name = id, Cost = cost };
            // 两个小项目各不到 1.5%（要合并），合起来仍宽到画得出来。
            var view = new MosaicView([Of("big", 1000), Of("tiny", 12), Of("tinier", 10)], 358,
                onSelect: _ => { });

            Assert.Equal(2, view.Children.Count);
            Assert.Single(view.Children.OfType<Clickable>());
        });
    }

    [Fact]
    public void AHiddenProjectRowOpensTheProjectAndHasTheContextMenu()
    {
        OnUi(() =>
        {
            var hidden = LoadFixture().Projects.OrderByDescending(p => p.Cost).First().Id;
            var services = NewServices(s => s.Set(SettingsKeys.HiddenProjects, hidden));
            var panel = new PanelView(services, AppRoute.Overview);
            var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            Settle(window);
            Press(panel.GetVisualDescendants().OfType<Clickable>()
                .First(c => (c.Child as TextBlock)?.Text == L10n.Tr("common.show")));
            Settle(window);

            var open = panel.GetVisualDescendants().OfType<Clickable>()
                .Single(c => ToolTip.GetTip(c) as string == hidden);
            Assert.NotNull(open.GetVisualAncestors().OfType<Grid>().First().ContextMenu);

            Press(open);
            Settle(window);
            Assert.Equal(AppRouteKind.Project, panel.Route.Kind);
            Assert.Equal(hidden, panel.Route.ProjectId);
        });
    }

    [Fact]
    public void TheRealPointerOverTheDayChartHighlightsTheDayAndShowsItsCard()
    {
        OnUi(() =>
        {
            var previous = HoverLayer.Current;
            try
            {
                var layer = new HoverLayer();
                HoverLayer.Current = layer;
                var days = LoadFixture().Projects.OrderByDescending(p => p.Cost).First().ByDay;
                var chart = new DayChartView(days, "USD", Brushes.Orange,
                    new Dictionary<string, string>(), "test:day");
                var window = TestWindows.Show(new Grid { Children = { chart, layer } }, 360, 400);
                Settle(window);

                // 每个活跃日一列锚点；指向最后一天那一列的正中。
                var anchor = chart.GetVisualDescendants().OfType<Border>().Last(b => b.Bounds.Width > 0);
                window.MouseMove(anchor.TranslatePoint(
                    new Point(anchor.Bounds.Width / 2, anchor.Bounds.Height / 2), window)!.Value);
                Settle(window);

                // Mac：10.5 号；指着某一天时只有金额那一段半粗。
                var summary = chart.GetVisualDescendants().OfType<TextBlock>().First();
                Assert.Equal(10.5, summary.FontSize);
                var runs = summary.Inlines!.OfType<Run>().ToList();
                Assert.StartsWith(Fmt.Day(chart.Points[^1].Day), runs[0].Text);
                Assert.Equal(Fmt.Money(chart.Points[^1].Cost, "USD"), runs[1].Text);
                Assert.Equal(new[] { FontWeight.Normal, FontWeight.SemiBold, FontWeight.Normal },
                    runs.Select(r => r.FontWeight));

                var frame = new DispatcherFrame();
                using var stop = DispatcherTimer.RunOnce(() => frame.Continue = false,
                    TimeSpan.FromMilliseconds(HoverLayer.DelayMilliseconds + 300));
                Dispatcher.UIThread.PushFrame(frame);
                Assert.Equal(chart.CardId(chart.Points[^1].Day), layer.ShownId);
                layer.Hide();
            }
            finally
            {
                HoverLayer.Current = previous;
            }
        });
    }

    [Fact]
    public void TheSessionSortControlFollowsTheSortAndKeepsShowAll()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var sample = services.Report!.Projects.SelectMany(p => p.SessionsDetail).First();
            var sessions = Enumerable.Range(0, 30).Select(i => sample with { Id = $"s{i}", Cost = i }).ToList();
            var state = new SessionListState();
            var list = new SessionList(services, sessions, 0.8, "USD", state: state);
            var window = TestWindows.Show(new ScrollViewer { Content = list }, 360, 600);
            Settle(window);

            TextBlock Segment(string key) => list.GetVisualDescendants().OfType<SegmentedControl>().Single()
                .GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == L10n.Tr(key));

            Press(list.GetVisualDescendants().OfType<Clickable>().Single(c => (c.Child as TextBlock)?.Text ==
                L10n.TrL(null, "common.show_all", sessions.Count, L10n.Tr("project.noun.sessions"))));
            Settle(window);
            Assert.True(state.ShowAll);

            Click(window, Segment("session.sort.cost"));
            Assert.Equal(SessionList.SortKey.Cost, state.Sort);
            Assert.True(state.ShowAll);
            Assert.Equal(FontWeight.SemiBold, Segment("session.sort.cost").FontWeight);

            // 默认选中的那一格换走之后要能点回来。
            Click(window, Segment("session.sort.started"));
            Assert.Equal(SessionList.SortKey.Started, state.Sort);
            Assert.Equal(FontWeight.SemiBold, Segment("session.sort.started").FontWeight);
        });
    }

    [Fact]
    public void TemporaryPathsCanBeCollapsedWhenTheyAreTheOnlyPaths()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var project = services.Report!.Projects[0] with
            {
                Paths = new RoList<string>(["/tmp/kanjo-a/app", "/tmp/kanjo-b/app"]),
            };
            var page = new ProjectDetailPage(services, project, 0, null, () => { }, openLocations: true);
            var window = TestWindows.Show(page, Metrics.PanelWidth, Metrics.PanelHeight);
            Settle(window);
            Assert.Equal(2, page.GetVisualDescendants().OfType<MiddleCopyText>()
                .Count(t => ToolTip.GetTip(t) is string tip && tip.StartsWith("/tmp/", StringComparison.Ordinal)));

            Press(page.GetVisualDescendants().OfType<Clickable>()
                .Single(c => ToolTip.GetTip(c) as string == L10n.Tr("project.locations.temporary_help")));
            Settle(window);

            Assert.DoesNotContain(page.GetVisualDescendants().OfType<MiddleCopyText>(),
                t => ToolTip.GetTip(t) is string tip && tip.StartsWith("/tmp/", StringComparison.Ordinal));
        });
    }
}
