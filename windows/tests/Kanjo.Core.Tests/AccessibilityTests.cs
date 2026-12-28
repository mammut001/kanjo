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
                foreach (var row in panel.GetVisualDescendants().OfType<SubscriptionSettingsRow>().ToList())
                    row.Expanded = true;
                Settle(panel);
                AssertNamed(panel, $"{route.Kind} {route.Anchor}");
                var controls = panel.GetVisualDescendants().OfType<Pressable>()
                    .Where(c => c.IsEffectivelyVisible && c.Press is not null).ToList();
                Assert.NotEmpty(controls);
                foreach (var control in controls)
                {
                    var peer = ControlAutomationPeer.CreatePeerForElement(control);
                    Assert.True(control.Focusable);
                    Assert.NotNull(peer.GetProvider<IInvokeProvider>());
                    Assert.True(peer.IsControlElement());
                }
                TestWindows.CloseAll();
            }
        });
    }

    [Fact]
    public void TheSubscriptionFormReadsItsLabelsAndKeepsTheFocusOnItsStepper()
    {
        OnUi(() =>
        {
            var (_, services) = Open(AppRoute.Overview);
            var (agent, plan) = services.Report!.Subscriptions!.First(s => s.Value.AnchorDay is null or < 28);
            var row = new SubscriptionSettingsRow(services, agent, agent, plan, "USD", initiallyEditing: true);
            TestWindows.Show(row, Metrics.PanelWidth, 600);
            Settle(row);
            AssertNamed(row, "subscription form");
            Assert.Equal(L10n.Tr("settings.plan"),
                ControlAutomationPeer.CreatePeerForElement(row.GetVisualDescendants().OfType<ComboBox>().First()).GetName());

            Clickable Up() => row.GetVisualDescendants().OfType<Clickable>()
                .Single(c => c.Tag is Ui.FieldTag { Key: var key } && key.EndsWith(":up", StringComparison.Ordinal));
            var before = AccessibleName.Of(Up());
            Assert.True(Up().Focus(NavigationMethod.Tab));
            Press(Up(), Key.Enter);
            // 名称跟着日子变，焦点仍在同一个箭头上，可以接着按。
            Assert.NotEqual(before, AccessibleName.Of(Up()));
            Assert.True(Up().IsFocused);
        });
    }

    [Fact]
    public void TheRecapWindowReadsItsLabelsAndKeepsTheKeyboardFocus()
    {
        OnUi(() =>
        {
            var (_, services) = Open(AppRoute.Overview);
            var view = new RecapStudioView(services);
            TestWindows.Show(view, RecapStudioView.ViewSize.Width, RecapStudioView.ViewSize.Height);
            WaitFor(() => view.IsReady);
            Settle(view);
            AssertNamed(view, "recap");

            CheckBox Second() => view.GetVisualDescendants().OfType<CheckBox>().ElementAt(1);
            var box = Second();
            var name = AccessibleName.Of(box);
            Assert.True(box.Focus(NavigationMethod.Tab));
            box.IsChecked = false;
            WaitFor(() => !ReferenceEquals(Second(), box));
            Settle(view);
            Assert.Equal(name, AccessibleName.Of(Second()));
            Assert.True(Second().IsFocused);
        });
    }

    [Fact]
    public void KeyboardFocusStaysOnTheModeSwitch()
    {
        OnUi(() =>
        {
            var (panel, _) = Open(AppRoute.Overview);
            Clickable Agents() => panel.GetVisualDescendants().OfType<Clickable>()
                .Single(c => c.Selected is not null && AccessibleName.Of(c) == PanelViewMode.Agents.Label());
            Assert.True(Agents().Focus(NavigationMethod.Tab));
            Press(Agents(), Key.Enter);
            Assert.IsType<AgentsPage>(panel.CurrentPage);
            Assert.True(Agents().Selected);
            Assert.True(Agents().IsFocused);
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

    /// <summary>有 agent 在工作时每次刷新金额都会变，行也会换位置：焦点跟着项目走。</summary>
    [Fact]
    public void KeyboardFocusFollowsAProjectWhoseNumbersChange()
    {
        OnUi(() =>
        {
            var report = LoadFixture();
            var (panel, services) = Open(AppRoute.Overview, () => report);
            var second = report.Projects.OrderByDescending(p => p.Cost).ElementAt(1);
            Pressable Row() => Rows(panel).Single(r => AccessibleName.Of(r).StartsWith(second.Name + ", ", StringComparison.Ordinal));
            var before = AccessibleName.Of(Row());
            Assert.True(Row().Focus(NavigationMethod.Tab));
            Settle(panel);

            foreach (var more in new[] { 0.37, 100000 })
            {
                report = report with
                {
                    Projects = new RoList<Project>(report.Projects
                        .Select(p => p.Id == second.Id ? p with { Cost = p.Cost + more } : p).ToList()),
                };
                services.LoadQuietly();
                services.NotifyChanged();
                Settle(panel);
                Assert.NotEqual(before, AccessibleName.Of(Row()));
                Assert.True(Row().IsFocused);
            }
            Assert.Same(Row(), Rows(panel)[0]);
        });
    }

    [Fact]
    public void KeyboardFocusFindsARowWhoseNumbersChanged()
    {
        OnUi(() =>
        {
            var host = new StackPanel();
            void Fill(params string[] names)
            {
                host.Children.Clear();
                foreach (var name in names)
                    host.Children.Add(new Pressable { Height = 20, Child = new TextBlock { Text = name }, Press = () => { } });
                Settle(host);
            }
            TestWindows.Show(host, 300, 200);
            string? Focused(string[] before, int index, string[] after)
            {
                Fill(before);
                Assert.True(host.Children[index].Focus(NavigationMethod.Tab));
                var focus = KeyboardFocus.Capture(host);
                Assert.NotNull(focus);
                Fill(after);
                focus.Restore(host);
                return host.Children.FirstOrDefault(c => c.IsFocused) is { } found ? AccessibleName.Of(found) : null;
            }

            string[] rows = ["Claude Code $12.40 31 %", "Codex $3.10 8 %", "Dec 27 $4", "Dec 28 $5"];
            Assert.Equal("Codex $3.95 9 %",
                Focused(rows, 1, ["Claude Code $12.40 30 %", "Codex $3.95 9 %", "Dec 27 $4", "Dec 28 $5"]));
            Assert.Equal("Dec 28 $1,006",
                Focused(rows, 3, ["Claude Code $12.40 31 %", "Codex $3.10 8 %", "Dec 27 $4", "Dec 28 $1,006"]));
            // 原来那一行没了，或者说不准是哪一行：不放到别的行上。
            Assert.Null(Focused(rows, 1, ["Claude Code $12.40 31 %", "Dec 27 $4", "Dec 28 $5"]));
            Assert.Null(Focused(rows, 3, ["Claude Code $12.40 31 %", "Codex $3.10 8 %", "Dec 27 $4"]));
        });
    }

    [Fact]
    public void TypingGoesOnWhenThePlansArrive()
    {
        OnUi(() =>
        {
            var report = LoadFixture();
            var (_, services) = Open(AppRoute.Overview, () => report);
            var (agent, plan) = services.Report!.Subscriptions!.First(s => s.Value.AnchorDay is null or < 28);
            var row = new SubscriptionSettingsRow(services, agent, agent, plan, "USD", initiallyEditing: false);
            var window = TestWindows.Show(row, Metrics.PanelWidth, 600);
            Settle(row);
            row.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == L10n.Tr("settings.edit"))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Settle(row);
            TextBox Price() => row.GetVisualDescendants().OfType<TextBox>()
                .Single(b => b.Tag is Ui.FieldTag { Key: var key } && key.EndsWith(":price", StringComparison.Ordinal));
            var first = Price();
            Assert.True(first.Focus(NavigationMethod.Tab));
            window.KeyTextInput("1");
            window.KeyTextInput("2");
            Settle(row);

            row.PlansLoaded();
            Settle(row);
            Assert.NotSame(first, Price());
            window.KeyTextInput("5");
            Settle(row);
            Assert.Equal("125", Price().Text);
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

    /// <summary>能聚焦的控件（模板内部的除外）都读得出名称，不是空的，也不是类型名。</summary>
    private static void AssertNamed(Control root, string where)
    {
        var controls = root.GetVisualDescendants().OfType<Control>()
            .Where(c => c is Pressable { Press: not null } or Button or ComboBox or TextBox or CalendarDatePicker &&
                        c.TemplatedParent is null && c.IsEffectivelyVisible).ToList();
        Assert.NotEmpty(controls);
        var bad = controls.Where(c =>
        {
            var name = ControlAutomationPeer.CreatePeerForElement(c).GetName();
            return !name.Any(char.IsLetterOrDigit) || name.StartsWith("Avalonia.", StringComparison.Ordinal);
        }).Select(c => $"{c.GetType().Name} (tooltip: {ToolTip.GetTip(c)})").ToList();
        Assert.True(bad.Count == 0, $"no name on {where}: {string.Join("; ", bad)}");
    }

    private static void Settle(Control control)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            TopLevel.GetTopLevel(control)?.UpdateLayout();
        }
    }

    private static void WaitFor(Func<bool> done)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!done() && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Assert.True(done());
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

    private static (PanelView Panel, AppServices Services) Open(AppRoute route, Func<UsageReport>? live = null)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        if (live is not null) settings.Set(SettingsKeys.SourceKind, "cli");
        var disk = Path.Combine(DefaultPaths.RepoRoot!, "ui", "fixtures", "disk-sample.json");
        string[] data = live is null ? ["--data", FixturePath] : [];
        var services = new AppServices(settings, ["--snapshot", .. data, "--disk-data", disk],
            TempDir(), new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            loadCliReport: live is null ? null : _ => live(),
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
