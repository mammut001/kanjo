using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>点击拖出去算取消、禁用态提示、清理确认卡的布局和滚动位置：都和 Mac 一致。</summary>
public sealed class ClickCancelAndDiskCardTests : KanjoTestCase
{
    [Fact]
    public void ASegmentOrRangeChipCancelsWhenDraggedOff()
    {
        OnUi(() =>
        {
            int? picked = null;
            var segmented = new SegmentedControl(["a", "b"], 0, i => picked = i) { Width = 200 };
            var window = TestWindows.Show(segmented, 240, 80);
            Settle(window);
            var inside = Center(window, ((Grid)segmented.Child!).Children[1]);
            Drag(window, inside, inside.WithY(inside.Y + 30));
            Assert.Null(picked);
            Click(window, inside);
            Assert.Equal(1, picked);

            string? raw = null;
            var picker = new RangePicker(TimeRange.All.RawValue(), TimeRange.All, true, true, value => raw = value);
            var pickerWindow = TestWindows.Show(picker, 600, 80);
            Settle(pickerWindow);
            var other = TimeRanges.All.First(r => r != TimeRange.All);
            var chip = picker.GetVisualDescendants().OfType<Border>()
                .Single(b => ToolTip.GetTip(b) as string == other.LongLabel());
            var onChip = Center(pickerWindow, chip);
            Drag(pickerWindow, onChip, onChip.WithY(onChip.Y + 30));
            Assert.Null(raw);
            Click(pickerWindow, onChip);
            Assert.Equal(other.RawValue(), raw);
        });
    }

    [Fact]
    public void AProjectRowOnlyOpensWhenPressedAndReleasedOnIt()
    {
        OnUi(() =>
        {
            var services = NewServices();
            services.LoadQuietly();
            var panel = new PanelView(services, AppRoute.Overview);
            var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            Settle(window);
            var ids = services.Report!.Projects.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            Border ProjectRow()
            {
                var found = panel.GetVisualDescendants().OfType<Border>()
                    .First(b => b is not Clickable && ToolTip.GetTip(b) is string tip && ids.Contains(tip));
                found.BringIntoView();
                Settle(window);
                return found;
            }

            // 按在行上、拖出去松开。
            var row = ProjectRow();
            var inside = At(window, row, 30, 10);
            Drag(window, inside, At(window, row, 30, -30));
            Assert.Equal(AppRouteKind.Overview, panel.Route.Kind);

            // 按在置顶按钮上、拖到行的别处松开。
            window.MouseMove(inside);
            Settle(window);
            var pinTips = new[] { L10n.Tr("overview.action.pin"), L10n.Tr("overview.action.unpin") };
            var pin = row.GetVisualDescendants().OfType<Clickable>()
                .First(c => pinTips.Contains(ToolTip.GetTip(c) as string ?? ""));
            Drag(window, Center(window, pin), inside);
            Assert.Equal(AppRouteKind.Overview, panel.Route.Kind);

            Click(window, At(window, ProjectRow(), 30, 10));
            Assert.Equal(AppRouteKind.Project, panel.Route.Kind);
        });
    }

    [Fact]
    public void TheOtherModelsRowHasNoCreditsCellAndModelNamesHaveNoTooltip()
    {
        OnUi(() =>
        {
            var report = LoadFixture();
            var models = Enumerable.Range(0, 10)
                .Select(i => new ModelCost($"claude-test-{i}", "claude", 100_000 - i,
                    Tokens.WithTotal(1_000_000 - i), false, 5))
                .ToList();
            report = report with
            {
                Projects = new RoList<Project>(report.Projects.Select((p, i) =>
                    p with { ByModel = i == 0 ? new RoList<ModelCost>(models) : RoList<ModelCost>.Empty })),
            };
            var now = ReportDates.ParseTimestamp(report.GeneratedAt)!.Value;
            var view = AgentShareView.Prepare(report, "all", "claude", now)!();
            var window = TestWindows.ShowSizedToContent(view);
            Settle(window);
            var grid = view.GetVisualDescendants().OfType<Grid>()
                .Single(g => g.Children.OfType<TextBlock>().Any(t => t.Text == L10n.Tr("project.model")));
            List<int> Columns(int r) => grid.Children.Where(c => Grid.GetRow(c) == r)
                .Select(c => Grid.GetColumn(c)).Order().ToList();

            // 表头 + 8 个模型 + Others；Others 行没有第 6 格。
            Assert.Equal(10, grid.RowDefinitions.Count);
            Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, Columns(0));
            Assert.Equal(new[] { 0, 1, 2, 3, 4 }, Columns(9));

            var names = grid.GetVisualDescendants().OfType<MiddleTruncatedText>().ToList();
            Assert.Equal(8, names.Count);
            Assert.All(names, n => Assert.Null(ToolTip.GetTip(n)));
        });
    }

    [Fact]
    public void EntryCheckboxesAreNamedForScreenReadersWithoutATooltip()
    {
        OnUi(() =>
        {
            var services = NewServices(new LongPlanDiskSource(LoadDiskFixture()));
            services.Disk.RefreshBlocking();
            var page = new DiskPage(services, true, true, () => { }, () => { });
            var window = TestWindows.Show(page, Metrics.PanelWidth, Metrics.PanelHeight);
            Settle(window);
            var names = services.Disk.Report!.AllEntries
                .Select(e => L10n.TrL(null, "disk.clean_path", e.Path)).ToHashSet(StringComparer.Ordinal);
            var checks = page.GetVisualDescendants().OfType<CheckBox>().Where(c => c.Content is null).ToList();
            Assert.NotEmpty(checks);
            Assert.All(checks, c =>
            {
                Assert.Null(ToolTip.GetTip(c));
                Assert.Contains(AutomationProperties.GetName(c) ?? "", names);
            });
        });
    }

    [Fact]
    public void DisabledControlsStillShowTheirTooltip()
    {
        OnUi(() =>
        {
            // --data 下订阅和额度重置不能改，控件全是禁用的。
            var row = new QuotaResetRow(NewServices(), "claude", LoadFixture());
            var window = TestWindows.Show(row, Metrics.PanelWidth, 480);
            Settle(window);
            var combo = row.GetVisualDescendants().OfType<ComboBox>().First();
            Assert.False(combo.IsEffectivelyEnabled);
            var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(Center(window, combo)));
            Assert.Contains(hit.GetSelfAndVisualAncestors().OfType<Control>(),
                c => ToolTip.GetTip(c) as string == L10n.Tr("settings.renews_day_disabled_help"));

            // 确认卡打开时，下面的清理按钮和年龄档是禁用的，提示挂在外面启用着的一层上。
            var services = NewServices(new LongPlanDiskSource(LoadDiskFixture()));
            services.Disk.RefreshBlocking();
            var (page, _) = OpenPlanCard(services);
            var clean = Assert.IsType<Border>(page.GetVisualDescendants().OfType<Control>()
                .Single(c => ToolTip.GetTip(c) as string == WindowsL10n.Tr("disk.clean_help")));
            Assert.True(clean.IsEffectivelyEnabled);
            Assert.False(clean.Child!.IsEnabled);
            var age = Assert.IsType<Border>(page.GetVisualDescendants().OfType<Control>()
                .Single(c => ToolTip.GetTip(c) as string == L10n.Tr("disk.age_help")));
            Assert.True(age.IsEffectivelyEnabled);
            Assert.False(Assert.IsType<SegmentedControl>(age.Child).IsEnabled);
        });
    }

    [Fact]
    public void ThePlanCardKeepsItsButtonsInsideAShortPanel()
    {
        OnUi(() =>
        {
            var source = new LongPlanDiskSource(LoadDiskFixture());
            var services = NewServices(source);
            services.Disk.RefreshBlocking();
            var (page, window) = OpenPlanCard(services);

            AssertInside(MoveButton(page), page);
            var list = CardList(page);
            Assert.True(list.Bounds.Height < 320);
            Assert.True(list.Extent.Height > list.Viewport.Height);

            // 命令失败的长错误信息出来以后，按钮仍然在面板里。
            source.Fail = true;
            MoveButton(page).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(window, () => HasText(page, LongPlanDiskSource.Error));
            AssertInside(MoveButton(page), page);
        });
    }

    [Fact]
    public void TheCardListStaysWhereItWasAcrossRebuilds()
    {
        OnUi(() =>
        {
            var source = new LongPlanDiskSource(LoadDiskFixture());
            var services = NewServices(source);
            services.Disk.RefreshBlocking();
            var (page, window) = OpenPlanCard(services);
            var list = CardList(page);
            list.Offset = new Vector(0, 60);
            Settle(window);
            Assert.Equal(60.0, list.Offset.Y, 1.0);

            // 后台重扫完：整页重建，同一份计划的列表停在原处。
            services.Disk.RefreshBlocking();
            Settle(window);
            Assert.NotSame(list, CardList(page));
            Assert.Equal(60.0, CardList(page).Offset.Y, 1.0);

            // 确认那一步失败也一样。
            source.Fail = true;
            MoveButton(page).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(window, () => HasText(page, LongPlanDiskSource.Error));
            Assert.Equal(60.0, CardList(page).Offset.Y, 1.0);

            // 换一份计划从顶部开始。
            Assert.True(page.HandleKey(Key.Escape));
            Settle(window);
            RequestPlan(page, window);
            Assert.Equal(0.0, CardList(page).Offset.Y, 1.0);
        });
    }

    [Fact]
    public void AVeryLongPlanOnlyCreatesTheRowsInView()
    {
        OnUi(() =>
        {
            var services = NewServices(new LongPlanDiskSource(LoadDiskFixture()) { Count = 20_000 });
            services.Disk.RefreshBlocking();
            var (page, window) = OpenPlanCard(services);
            List<string?> Shown() => CardList(page).GetVisualDescendants().OfType<MiddleCopyText>()
                .Select(t => ToolTip.GetTip(t) as string).ToList();

            Assert.Contains("/tmp/fake/session-0.jsonl", Shown());
            Assert.InRange(Shown().Count, 1, 200);

            // 最后一条也能滚到。
            for (var i = 0; i < 3; i++)
            {
                CardList(page).ScrollToEnd();
                Settle(window);
            }
            Assert.Contains("/tmp/fake/session-19999.jsonl", Shown());
            Assert.InRange(Shown().Count, 1, 200);
        });
    }

    /// <summary>计划默认列出 40 个路径（卡里的列表一定要滚）；<see cref="Fail"/> 时确认那一步报一条很长的错。</summary>
    private sealed class LongPlanDiskSource(DiskReport report) : IDiskSource
    {
        private static readonly string Why = string.Join(" ", Enumerable.Repeat("session-id-0123456789", 200));

        public static string Error => DataSourceError.LaunchFailed(Why).Message;

        public bool Fail;

        public int Count = 40;

        public DiskReport Load() => report;

        public CleanResult Clean(IReadOnlyList<string> ids, string? olderThan, bool confirmed,
            IReadOnlyList<string>? onlyPaths = null)
        {
            if (confirmed && Fail) throw DataSourceError.LaunchFailed(Why);
            var paths = Enumerable.Range(0, Count).Select(i => $"/tmp/fake/session-{i}.jsonl").ToList();
            return new CleanResult(paths, 123, RoList<CleanSkip>.Empty);
        }
    }

    private static AppServices NewServices(IDiskSource? diskSource = null)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        L10n.Store = settings;
        L10n.ResetCache();
        return new AppServices(settings, ["--snapshot", "--data", FixturePath], TempDir(),
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            familyTokens: new InMemoryFamilyTokenStorage(), diskSource: diskSource);
    }

    private static void Settle(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            // 命中测试走的是上一帧合成结果。
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static void WaitFor(Window window, Func<bool> condition)
    {
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && timeout.Elapsed < TimeSpan.FromSeconds(5))
        {
            Settle(window);
            Thread.Yield();
        }
        Assert.True(condition(), "UI state did not arrive");
        Settle(window);
    }

    private static Point At(Window window, Visual control, double x, double y) =>
        control.TranslatePoint(new Point(x, y), window)!.Value;

    private static Point Center(Window window, Visual control) =>
        At(window, control, control.Bounds.Width / 2, control.Bounds.Height / 2);

    private static void Click(Window window, Point point)
    {
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Settle(window);
    }

    /// <summary>按下、拖到别处、松开。</summary>
    private static void Drag(Window window, Point from, Point to)
    {
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        window.MouseUp(to, MouseButton.Left);
        Settle(window);
    }

    /// <summary>勾第一项、点清理，等到确认卡出来。面板故意比卡片内容矮。</summary>
    private static (DiskPage Page, Window Window) OpenPlanCard(AppServices services)
    {
        var page = new DiskPage(services, true, true, () => { }, () => { });
        var window = TestWindows.Show(page, Metrics.PanelWidth, 480);
        Settle(window);
        page.GetVisualDescendants().OfType<CheckBox>().First(c => c.Content is null).IsChecked = true;
        Settle(window);
        RequestPlan(page, window);
        return (page, window);
    }

    private static void RequestPlan(DiskPage page, Window window)
    {
        page.GetVisualDescendants().OfType<Button>()
            .Single(b => ToolTip.GetTip(b) as string == WindowsL10n.Tr("disk.clean_help"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(window, () => HasText(page, WindowsL10n.Tr("disk.card.confirm_title")));
    }

    private static bool HasText(Visual page, string text) =>
        page.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text);

    private static ScrollViewer CardList(Visual page) =>
        page.GetVisualDescendants().OfType<ScrollViewer>().Single(v => v.MaxHeight == 320);

    private static Button MoveButton(Visual page) => page.GetVisualDescendants().OfType<Button>()
        .Single(b => b.Content as string == WindowsL10n.Tr("disk.card.move_button"));

    private static void AssertInside(Control control, Control page)
    {
        Assert.True(control.Bounds.Height > 0);
        var bottom = control.TranslatePoint(new Point(0, control.Bounds.Height), page)!.Value.Y;
        Assert.InRange(bottom, 0, page.Bounds.Height);
    }
}
