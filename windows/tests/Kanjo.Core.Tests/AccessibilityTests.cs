using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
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

/// <summary>键盘和讲述人能不能用：每个可点的东西都要能走到、触发，并且读得出名称。</summary>
public sealed class AccessibilityTests : KanjoTestCase
{
    [Fact]
    public void EveryClickableControlHasANameAndCanBeInvoked()
    {
        OnUi(() =>
        {
            var report = LoadFixture();
            var routes = new List<AppRoute>
            {
                AppRoute.Overview, AppRoute.Agents, AppRoute.Disk, AppRoute.BucketDetail("unattributed"),
                AppRoute.Project(report.Projects.OrderByDescending(p => p.Cost).First().Id, 0),
            };
            routes.AddRange(SettingsTabs.All.Select(tab => AppRoute.Settings with { Anchor = tab.Anchor() }));
            foreach (var route in routes)
            {
                var (panel, _) = Open(route);
                var controls = panel.GetVisualDescendants().OfType<Pressable>()
                    .Where(c => c.IsEffectivelyVisible && c.Press is not null).ToList();
                Assert.NotEmpty(controls);
                foreach (var control in controls)
                {
                    var peer = ControlAutomationPeer.CreatePeerForElement(control);
                    Assert.True(peer.GetName().Any(char.IsLetterOrDigit),
                        $"no name on {route.Kind} {route.Anchor}: {ToolTip.GetTip(control)}");
                    Assert.True(control.Focusable);
                    Assert.NotNull(peer.GetProvider<IInvokeProvider>());
                    Assert.True(peer.IsControlElement());
                }
                TestWindows.CloseAll();
            }
        });
    }

    [Fact]
    public void AProjectRowReadsAsOneButtonAndOpensFromTheKeyboard()
    {
        OnUi(() =>
        {
            var (panel, services) = Open(AppRoute.Overview);
            var project = services.Report!.Projects.OrderByDescending(p => p.Cost).First();
            var row = Rows(panel).First();
            var peer = ControlAutomationPeer.CreatePeerForElement(row);
            Assert.Equal(AutomationControlType.Button, peer.GetAutomationControlType());
            Assert.StartsWith(project.Name + ", ", peer.GetName());
            Assert.Contains(Fmt.Money(project.Cost, services.Report.Currency), peer.GetName());
            // 里面的文字已经并进名称，不再单独念一遍。
            peer.GetChildren();
            Assert.All(row.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible),
                t => Assert.False(ControlAutomationPeer.CreatePeerForElement(t).IsControlElement()));

            Press(row, Key.Enter);
            Assert.Equal(AppRouteKind.Project, panel.Route.Kind);
            Assert.Equal(project.Id, panel.Route.ProjectId);
        });
    }

    [Fact]
    public void KeyboardFocusShowsTheRowButtonsAndTheyDoNotOpenTheRow()
    {
        OnUi(() =>
        {
            var (panel, services) = Open(AppRoute.Overview);
            var row = Rows(panel).First();
            Clickable Hide() => row.GetVisualDescendants().OfType<Clickable>()
                .Single(c => ToolTip.GetTip(c) as string == L10n.Tr("overview.action.hide"));
            Assert.False(Hide().IsEffectivelyVisible);
            var height = row.Bounds.Height;

            Assert.True(row.Focus(NavigationMethod.Tab));
            Dispatcher.UIThread.RunJobs();
            TopLevel.GetTopLevel(row)!.UpdateLayout();
            Assert.True(Hide().IsEffectivelyVisible);
            // 按钮露出来时行高不变，下面的行不会跳。
            Assert.Equal(height, row.Bounds.Height);
            // 焦点进到按钮上时还在这一行里，不能把按钮收掉。
            Assert.True(Hide().Focus(NavigationMethod.Tab));
            Dispatcher.UIThread.RunJobs();
            Assert.True(Hide().IsEffectivelyVisible);

            var hide = Hide();
            Press(hide, Key.Enter);
            Assert.Equal(AppRouteKind.Overview, panel.Route.Kind);
            Assert.NotEmpty(services.Settings.Str(SettingsKeys.HiddenProjects, ""));
        });
    }

    [Fact]
    public void RangePillsReportTheSelectionAndUnavailableOnesAreDisabled()
    {
        OnUi(() =>
        {
            var (panel, services) = Open(AppRoute.Overview);
            var pills = Pills(panel);
            Assert.Equal(TimeRanges.All.Count, pills.Count);
            foreach (var pill in pills)
            {
                var peer = ControlAutomationPeer.CreatePeerForElement(pill);
                Assert.Equal(AutomationControlType.RadioButton, peer.GetAutomationControlType());
                Assert.Equal(pill.Selected, peer.GetProvider<ISelectionItemProvider>()!.IsSelected);
                Assert.Equal(pill.Press is not null, peer.IsEnabled());
                Assert.Equal(pill.Press is not null, pill.Focusable);
            }
            Assert.Single(pills, p => p.Selected == true);

            var week = pills[TimeRanges.All.ToList().IndexOf(TimeRange.Days7)];
            ControlAutomationPeer.CreatePeerForElement(week).GetProvider<ISelectionItemProvider>()!.Select();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(TimeRange.Days7.RawValue(),
                services.Settings.Str(SettingsKeys.TimeRange, SettingsDefaults.TimeRange));
        });
    }

    [Fact]
    public void KeyboardFocusStaysOnThePillAfterThePageIsRebuilt()
    {
        OnUi(() =>
        {
            var (panel, _) = Open(AppRoute.Overview);
            var index = TimeRanges.All.ToList().IndexOf(TimeRange.Days30);
            var pill = Pills(panel)[index];
            Assert.True(pill.Focus(NavigationMethod.Tab));
            Press(pill, Key.Enter);

            var rebuilt = Pills(panel)[index];
            Assert.NotSame(pill, rebuilt);
            Assert.True(rebuilt.Selected);
            Assert.True(rebuilt.IsFocused);
        });
    }

    [Fact]
    public void AMouseClickDoesNotMoveTheFocusAfterARebuild()
    {
        OnUi(() =>
        {
            var (panel, _) = Open(AppRoute.Overview);
            var index = TimeRanges.All.ToList().IndexOf(TimeRange.Days30);
            var pill = Pills(panel)[index];
            Assert.True(pill.Focus(NavigationMethod.Pointer));
            Press(pill, Key.Enter);
            Assert.False(Pills(panel)[index].IsFocused);
        });
    }

    /// <summary>鼠标点露出一半的行：拿到焦点不能让页面滚走，不然松开时已经不在这一行上了。</summary>
    [Fact]
    public void ClickingAPartlyVisibleRowDoesNotScrollItAway()
    {
        OnUi(() =>
        {
            var clicks = 0;
            var rows = Enumerable.Range(0, 6).Select(i => new Pressable
            {
                Height = 60,
                Background = Brushes.Transparent,
                Child = new TextBlock { Text = $"row {i}" },
                Press = () => clicks++,
            }).ToList();
            var stack = new StackPanel();
            stack.Children.AddRange(rows);
            var scroll = new ScrollViewer { Content = stack };
            var window = TestWindows.Show(scroll, 300, 100);
            window.UpdateLayout();
            var half = rows[1];
            half.PointerReleased += (_, e) =>
            {
                if (PointerClick.Released(half, e)) half.Press!();
            };

            var at = half.TranslatePoint(new Point(20, 20), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            window.MouseUp(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, clicks);
            Assert.Equal(0, scroll.Offset.Y);

            // 键盘走到时照样滚进视口。
            Assert.True(rows[4].Focus(NavigationMethod.Tab));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(scroll.Offset.Y > 0);
        });
    }

    [Fact]
    public void APressableWithoutAnActionIsNotAButton()
    {
        OnUi(() =>
        {
            var plain = new Pressable { Child = new TextBlock { Text = "just text" } };
            TestWindows.Show(plain, 300, 100);
            Assert.False(plain.Focusable);
            Assert.False(ControlAutomationPeer.CreatePeerForElement(plain).IsControlElement());
        });
    }

    private static void Press(Control control, Key key)
    {
        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
        Dispatcher.UIThread.RunJobs();
        (TopLevel.GetTopLevel(control) as Window)?.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static List<Pressable> Pills(PanelView panel) =>
        panel.GetVisualDescendants().OfType<RangePicker>().Single()
            .GetVisualDescendants().OfType<Pressable>().ToList();

    private static List<Pressable> Rows(PanelView panel) =>
        panel.GetVisualDescendants().OfType<Pressable>()
            .Where(c => c is not Clickable && c.Selected is null && c.ContextMenu is not null).ToList();

    private static (PanelView Panel, AppServices Services) Open(AppRoute route)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        var disk = Path.Combine(DefaultPaths.RepoRoot!, "ui", "fixtures", "disk-sample.json");
        var services = new AppServices(settings, ["--snapshot", "--data", FixturePath, "--disk-data", disk],
            TempDir(), new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            familyTokens: new InMemoryFamilyTokenStorage());
        services.Config.Runner = () => throw new InvalidOperationException("No CLI in UI tests");
        services.UseReportRunner(new FakeReportRunner());
        services.LoadQuietly();
        services.Disk.RefreshBlocking();
        var panel = new PanelView(services, route);
        var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return (panel, services);
    }
}
