using Avalonia;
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

/// <summary>
/// 悬停卡的行为（对应 Mac 的 SideCardHost）：旁边的弹出卡片指针能移进去、钉住、关掉，
/// 页面重建时接到新锚点；纯文字提示走同一层，不叠系统 tooltip。
/// </summary>
public sealed class HoverCardTests : KanjoTestCase
{
    private sealed record Rig(HoverLayer Layer, Grid Root, Window Window, Border First, Border Second);

    private static Rig NewRig(double windowWidth = 380)
    {
        var layer = new HoverLayer();
        var first = new Border { Width = 40, Height = 20, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        var second = new Border { Width = 40, Height = 20 };
        var root = new Grid
        {
            Width = 380,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            Children = { first, second, layer },
        };
        var window = TestWindows.Show(root, windowWidth, 600);
        return new Rig(layer, root, window, first, second);
    }

    private static void Enter(Control target) => Send(target, InputElement.PointerEnteredEvent);

    private static void Leave(Control target) => Send(target, InputElement.PointerExitedEvent);

    private static void Send(Control target, Avalonia.Interactivity.RoutedEvent<PointerEventArgs> ev) =>
        target.RaiseEvent(new PointerEventArgs(ev, target, null!, (Window?)TopLevel.GetTopLevel(target) ?? new Window(),
            new Point(), 0, new PointerPointProperties(), KeyModifiers.None));

    /// <summary>跑一会儿真正的消息循环，让 DispatcherTimer 到点。</summary>
    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        using var stop = DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(milliseconds));
        Dispatcher.UIThread.PushFrame(frame);
        Dispatcher.UIThread.RunJobs();
    }

    private static string? Text(Control? content) => (content as TextBlock)?.Text;

    /// <summary>窗口里真正画着的文字（测试里的弹出层画在同一个窗口里）。</summary>
    private static List<string?> OnScreen(Window window) =>
        window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();

    [Fact]
    public void SideCardLetsThePointerCrossIntoItAndClosesAfterTheGracePeriod()
    {
        OnUi(() =>
        {
            var rig = NewRig();
            rig.Layer.Register(rig.First, "first", () => new TextBlock { Text = "card" });

            Enter(rig.First);
            Pump(600);
            Assert.Equal("first", rig.Layer.ShownId);
            Assert.Equal("card", Text(rig.Layer.SideCardContent));
            Assert.NotNull(rig.Layer.SideCardFrame);
            Assert.False(rig.Layer.IsPinned);

            var card = rig.Layer.SideCard!;
            Leave(rig.First);
            Enter(card);
            Pump(500);
            Assert.Equal("first", rig.Layer.ShownId);

            Leave(card);
            Pump(500);
            Assert.Null(rig.Layer.ShownId);
            Assert.Null(rig.Layer.SideCard);
        });
    }

    [Fact]
    public void RealPointerCanEnterTheCardAndClickInIt()
    {
        OnUi(() =>
        {
            // 测试里的弹出层画在同一个窗口里，窗口要宽到装得下「面板旁边」的卡片。
            var rig = NewRig(windowWidth: 800);
            rig.First.Background = Avalonia.Media.Brushes.Red;
            var clicks = 0;
            var button = new Button { Content = "go", Width = 80, Height = 30 };
            button.Click += (_, _) => clicks++;
            rig.Layer.Register(rig.First, "first", () => button);

            rig.Window.MouseMove(rig.First.TranslatePoint(new Point(5, 5), rig.Window)!.Value);
            Pump(600);
            Assert.Equal("first", rig.Layer.ShownId);

            // 弹出窗口（或覆盖层）是卡片自己的顶层：真实的命中测试要能走到按钮上。
            var top = TopLevel.GetTopLevel(rig.Layer.SideCard!)!;
            top.UpdateLayout();
            var target = button.TranslatePoint(new Point(10, 10), top)!.Value;
            rig.Window.MouseMove(new Point(300, 500));
            top.MouseMove(target);
            Pump(500);
            Assert.Equal("first", rig.Layer.ShownId);

            top.MouseDown(target, MouseButton.Left);
            top.MouseUp(target, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, clicks);
        });
    }

    [Fact]
    public void PinnedCardIsNotStolenByHoverAndDismissTellsThePage()
    {
        OnUi(() =>
        {
            var rig = NewRig();
            var dismissed = 0;
            rig.Layer.Register(rig.First, "pinned", () => new TextBlock { Text = "pinned" },
                new HoverCardOptions(Pinned: true, OnDismiss: () => dismissed++));
            rig.Layer.Register(rig.Second, "other", () => new TextBlock { Text = "other" });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("pinned", rig.Layer.ShownId);
            Assert.True(rig.Layer.IsPinned);

            Enter(rig.Second);
            Pump(600);
            Leave(rig.Second);
            Pump(400);
            Assert.Equal("pinned", rig.Layer.ShownId);
            Assert.Equal(0, dismissed);

            rig.Layer.Dismiss();
            Assert.Null(rig.Layer.ShownId);
            Assert.Equal(1, dismissed);
        });
    }

    [Fact]
    public void RebuiltAnchorTakesOverTheOpenCardWithFreshContent()
    {
        OnUi(() =>
        {
            var rig = NewRig();
            var dismissed = 0;
            var options = new HoverCardOptions(Pinned: true, OnDismiss: () => dismissed++);
            rig.Layer.Register(rig.First, "row", () => new TextBlock { Text = "old" }, options);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("old", Text(rig.Layer.SideCardContent));

            rig.Root.Children.Remove(rig.First);
            var replacement = new Border { Width = 40, Height = 20 };
            rig.Root.Children.Insert(0, replacement);
            rig.Layer.Register(replacement, "row", () => new TextBlock { Text = "new" }, options);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("row", rig.Layer.ShownId);
            Assert.Equal("new", Text(rig.Layer.SideCardContent));
            Assert.Equal(new[] { "new" }, OnScreen(rig.Window));

            // 那一行没了（比如换了时间范围）：卡片关掉并告诉页面。
            rig.Root.Children.Remove(replacement);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(rig.Layer.ShownId);
            Assert.Equal(1, dismissed);
        });
    }

    [Fact]
    public void ARefreshedCardIsRedrawnOnScreenAndStillTakesThePointer()
    {
        OnUi(() =>
        {
            var rig = NewRig();
            var text = "old";
            rig.Layer.Register(rig.First, "row", () => new TextBlock { Text = text });
            Enter(rig.First);
            Pump(600);
            Assert.Equal(new[] { "old" }, OnScreen(rig.Window));
            var card = rig.Layer.SideCard!;

            // 指针已经在卡片里（切换账号的进度、后台刷新）。
            Leave(rig.First);
            Enter(card);
            text = "new";
            rig.Layer.RefreshCard("row");
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(new[] { "new" }, OnScreen(rig.Window));
            // 屏幕上的还是同一张卡：它的移进移出照样算数。
            Assert.Same(card, rig.Layer.SideCard);
            Leave(card);
            Pump(500);
            Assert.Null(rig.Layer.ShownId);
            Assert.Empty(OnScreen(rig.Window));
        });
    }

    [Fact]
    public void AfterARefreshTheRealPointerHitsTheNewControlsAndCanStillLeave()
    {
        OnUi(() =>
        {
            var rig = NewRig(windowWidth: 800);
            rig.First.Background = Avalonia.Media.Brushes.Red;
            var builds = 0;
            var clicked = new List<int>();
            rig.Layer.Register(rig.First, "first", () =>
            {
                var build = ++builds;
                var button = new Button { Content = "go", Width = 80, Height = 30 };
                button.Click += (_, _) => clicked.Add(build);
                return button;
            });

            rig.Window.MouseMove(rig.First.TranslatePoint(new Point(5, 5), rig.Window)!.Value);
            Pump(600);
            var top = TopLevel.GetTopLevel(rig.Layer.SideCard!)!;
            top.UpdateLayout();
            var target = rig.Layer.SideCardContent!.TranslatePoint(new Point(10, 10), top)!.Value;

            void Click()
            {
                top.MouseDown(target, MouseButton.Left);
                top.MouseUp(target, MouseButton.Left);
                Pump(100);
            }

            rig.Window.MouseMove(new Point(300, 500));
            top.MouseMove(target);
            Click();
            // 点完卡片按新状态重画（切换账号就是这样），接着点到的是新画出来的按钮。
            rig.Layer.RefreshCard("first");
            Pump(100);
            Click();
            Assert.Equal(new[] { 1, 2 }, clicked);

            Pump(500);
            Assert.Equal("first", rig.Layer.ShownId);
            top.MouseMove(new Point(300, 500));
            Pump(500);
            Assert.Null(rig.Layer.ShownId);
        });
    }

    [Fact]
    public void ACardOpenOverARebuiltRowCanStillBeEntered()
    {
        OnUi(() =>
        {
            var rig = NewRig(windowWidth: 800);
            var text = "old";
            Border Row()
            {
                var row = new Border
                {
                    Width = 40,
                    Height = 20,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                    Background = Avalonia.Media.Brushes.Red,
                };
                rig.Layer.Register(row, "row", () => new TextBlock { Text = text });
                return row;
            }

            rig.Root.Children.Remove(rig.First);
            var before = Row();
            rig.Root.Children.Insert(0, before);
            Dispatcher.UIThread.RunJobs();
            rig.Window.UpdateLayout();
            rig.Window.MouseMove(before.TranslatePoint(new Point(5, 5), rig.Window)!.Value);
            Pump(600);
            Assert.Equal(new[] { "old" }, OnScreen(rig.Window));

            // 指针停在行上不动，页面重建（分钟时钟、后台刷新）。
            text = "new";
            rig.Root.Children.Remove(before);
            var after = Row();
            rig.Root.Children.Insert(0, after);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Pump(500);
            Assert.Equal("row", rig.Layer.ShownId);
            Assert.Equal(new[] { "new" }, OnScreen(rig.Window));

            // 然后走进卡片：卡片认得指针，离开行的宽限期过了也不收。
            var top = TopLevel.GetTopLevel(rig.Layer.SideCard!)!;
            var inCard = rig.Layer.SideCardContent!.TranslatePoint(new Point(5, 5), top)!.Value;
            top.MouseMove(inCard);
            Pump(500);
            Assert.Equal("row", rig.Layer.ShownId);
            Assert.True(rig.Layer.IsPointerInCard);
        });
    }

    [Fact]
    public void ATipInsideACardGoesAwayWithTheContentItBelongsTo()
    {
        OnUi(() =>
        {
            var rig = NewRig();
            var builds = 0;
            rig.Layer.Register(rig.First, "row", () =>
            {
                var inner = new Border { Height = 20 };
                ToolTip.SetTip(inner, $"tip {++builds}");
                return inner;
            });
            Enter(rig.First);
            Pump(600);
            // 卡片自己的提示层和卡片并排挂在弹出窗口里。
            var tips = ((Panel)rig.Layer.SideCard!.Parent!).Children.OfType<HoverLayer>().Single();
            Enter(rig.Layer.SideCardContent!);
            Pump(600);
            Assert.Equal("tip 1", tips.ShownTip);

            rig.Layer.RefreshCard("row");
            Pump(100);

            Assert.Null(tips.ShownTip);
            Assert.Empty(tips.Children);
        });
    }

    [Fact]
    public void RefreshingATallCardKeepsItsScrollPosition()
    {
        OnUi(() =>
        {
            var rig = NewRig();
            var builds = 0;
            rig.Layer.Register(rig.First, "tall", () => new Border
            {
                Height = 5000,
                Child = new TextBlock { Text = $"build {++builds}" },
            }, new HoverCardOptions(Pinned: true));
            Pump(100);
            var scroll = rig.Layer.SideCard!.GetVisualDescendants().OfType<ScrollViewer>().Single();
            scroll.Offset = new Vector(0, 200);
            Pump(100);
            Assert.Equal(200, scroll.Offset.Y);

            rig.Layer.RefreshCard("tall");
            Pump(100);

            Assert.Equal(new[] { "build 2" }, OnScreen(rig.Window));
            var shown = rig.Layer.SideCard!.GetVisualDescendants().OfType<ScrollViewer>().Single();
            Assert.Equal(200, shown.Offset.Y);
        });
    }

    /// <summary>
    /// 按钮要挂进树拿到主题模板才有高度：卡片得按真实高度定尺寸，
    /// 放得下屏幕的卡不能被裁掉一截、冒出滚动条。
    /// </summary>
    [Fact]
    public void ACardWithButtonsIsTallEnoughForThemWhenShownAndWhenRefreshed()
    {
        OnUi(() =>
        {
            var rig = NewRig();
            var buttons = 1;
            rig.Layer.Register(rig.First, "row", () =>
            {
                var box = new StackPanel { Children = { new TextBlock { Text = "title" } } };
                for (var i = 0; i < buttons; i++) box.Children.Add(new Button { Content = $"button {i}" });
                return box;
            }, new HoverCardOptions(Pinned: true));
            Pump(100);
            AssertNothingIsCutOff();

            // 确认框出来（多几个按钮）、卡片原地变高。
            buttons = 4;
            rig.Layer.RefreshCard("row");
            Pump(100);
            AssertNothingIsCutOff();

            void AssertNothingIsCutOff()
            {
                var scroll = rig.Layer.SideCard!.GetVisualDescendants().OfType<ScrollViewer>().Single();
                var last = rig.Layer.SideCardContent!.GetVisualDescendants().OfType<Button>().Last();
                Assert.True(last.Bounds.Height > 0);
                Assert.False(rig.Layer.SideCardFrame!.Value.NeedsScroll);
                Assert.True(scroll.Extent.Height <= scroll.Viewport.Height + 0.01,
                    $"extent {scroll.Extent.Height} > viewport {scroll.Viewport.Height}");
                // 摆放用的高度就是排完版的高度（上下各 1 的描边）。
                Assert.Equal(scroll.Extent.Height + 2, rig.Layer.SideCardFrame!.Value.Height, 2);
            }
        });
    }

    /// <summary>
    /// 缩放不是 100% 时，进弹出窗口前量的高度和排版取整后的对不上（150% 差二十来个点）：
    /// 要按排完版的高度再摆一次。
    /// </summary>
    [Theory]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void ACardFitsAtDisplayScalesAbove100Percent(double scale)
    {
        OnUi(() =>
        {
            var rig = NewRig(windowWidth: 800);
            // 测试里的弹出层受窗口高度限制。
            rig.Window.Height = 900;
            TestWindows.SetScaling(rig.Window, scale);
            rig.Layer.Register(rig.First, "row", () =>
            {
                var box = new StackPanel { Spacing = 7 };
                for (var i = 0; i < 12; i++)
                {
                    box.Children.Add(new TextBlock
                    {
                        Text = "A fairly long sentence that wraps onto a second line inside the side card, " + i,
                        FontSize = 10,
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                    });
                    box.Children.Add(new Button { Content = "go", FontSize = 9.5, Padding = new Thickness(6, 1), MinHeight = 0 });
                }
                return box;
            }, new HoverCardOptions(Pinned: true));
            Pump(100);

            var scroll = rig.Layer.SideCard!.GetVisualDescendants().OfType<ScrollViewer>().Single();
            Assert.False(rig.Layer.SideCardFrame!.Value.NeedsScroll);
            Assert.True(scroll.Extent.Height <= scroll.Viewport.Height + 0.01,
                $"extent {scroll.Extent.Height} > viewport {scroll.Viewport.Height}");
        });
    }

    [Fact]
    public void ControlsInsideACardDoNotOpenASecondCard()
    {
        OnUi(() =>
        {
            var rig = NewRig();
            var inner = new Border();
            var innerBuilds = 0;
            rig.Layer.Register(rig.First, "outer", () =>
            {
                rig.Layer.Register(inner, "inner", () =>
                {
                    innerBuilds++;
                    return new TextBlock();
                });
                return new TextBlock { Text = "outer" };
            });
            Dispatcher.UIThread.RunJobs();

            Assert.True(rig.Layer.ShowRegistered("outer"));
            Assert.False(rig.Layer.ShowRegistered("inner"));
            Assert.Equal(0, innerBuilds);
        });
    }

    [Fact]
    public void PlainTipsUseTheCardLayerAndTheNativeTooltipIsOff()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var panel = new PanelView(services, AppRoute.Overview);
            TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            Dispatcher.UIThread.RunJobs();
            var button = panel.GetVisualDescendants().OfType<Clickable>()
                .First(c => ToolTip.GetTip(c) as string == "Refresh now");

            var opening = new CancelRoutedEventArgs(ToolTip.ToolTipOpeningEvent);
            button.RaiseEvent(opening);
            Assert.True(opening.Cancel);
            Enter(button);
            Pump(600);
            Assert.Equal("Refresh now", panel.Hover.ShownTip);
            Assert.Null(panel.Hover.ShownId);
            Leave(button);
            Assert.Null(panel.Hover.ShownTip);
        });
    }

    [Fact]
    public void RealHoverOpensTheSystemTooltipOnlyOutsideAHoverLayer()
    {
        OnUi(() =>
        {
            Rig Hovered(bool hosted)
            {
                var rig = NewRig();
                if (hosted) HoverLayer.SetHost(rig.Root, rig.Layer);
                // 没有底色的 Border 不参与命中测试，真实的指针碰不到它。
                rig.First.Background = Avalonia.Media.Brushes.Red;
                ToolTip.SetTip(rig.First, "tip");
                ToolTip.SetShowDelay(rig.First, 0);
                rig.Window.MouseMove(rig.First.TranslatePoint(new Point(5, 5), rig.Window)!.Value);
                Pump(600);
                return rig;
            }

            var plain = Hovered(hosted: false);
            Assert.True(ToolTip.GetIsOpen(plain.First));
            ToolTip.SetIsOpen(plain.First, false);

            var hosted = Hovered(hosted: true);
            Assert.False(ToolTip.GetIsOpen(hosted.First));
            Assert.Equal("tip", hosted.Layer.ShownTip);

            // 从树上摘掉带提示的控件不能出错。
            hosted.Root.Children.Remove(hosted.First);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(hosted.Layer.ShownTip);
        });
    }

    [Fact]
    public void AnchorWithACardShowsNoPlainTipOnTopOfIt()
    {
        OnUi(() =>
        {
            var rig = NewRig();
            HoverLayer.SetHost(rig.Root, rig.Layer);
            ToolTip.SetTip(rig.First, "tip");
            rig.Layer.Register(rig.First, "card", () => new TextBlock { Text = "card" });

            Enter(rig.First);
            Pump(600);

            Assert.Equal("card", rig.Layer.ShownId);
            Assert.Null(rig.Layer.ShownTip);
        });
    }

    [Fact]
    public void EscapeClosesTheCardOpenedFromThePanel()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var panel = new PanelView(services, AppRoute.Overview);
            var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            Dispatcher.UIThread.RunJobs();
            Assert.True(panel.Hover.ShowRegistered("overview:hover:legend"));
            Assert.NotNull(panel.Hover.SideCard);

            var escape = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            window.RaiseEvent(escape);

            Assert.True(escape.Handled);
            Assert.Null(panel.Hover.ShownId);
        });
    }

    [Fact]
    public void TallPinnedCardsScrollAndCloseWhenThePageUnpins()
    {
        OnUi(() =>
        {
            var rig = NewRig();
            Func<Control> tall = () => new Border { Height = 5000 };
            rig.Layer.Register(rig.First, "tall", tall, new HoverCardOptions(Pinned: true));
            Dispatcher.UIThread.RunJobs();
            Assert.True(rig.Layer.IsPinned);
            var frame = rig.Layer.SideCardFrame!.Value;
            Assert.True(frame.NeedsScroll);
            Assert.True(frame.Height < 5000);
            var scroll = rig.Layer.SideCard!.GetVisualDescendants().OfType<ScrollViewer>().Single();
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);

            Leave(rig.First);
            Pump(500);
            Assert.Equal("tall", rig.Layer.ShownId);

            // 页面不再声明钉住（重建时照实挂载）：卡片收起。
            rig.Layer.Register(rig.First, "tall", tall);
            Assert.Null(rig.Layer.ShownId);
        });
    }

    [Fact]
    public void NoCardAnchorAlsoCarriesATooltip()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var project = services.Report!.Projects.OrderByDescending(p => p.Cost).First();
            foreach (var route in new[] { AppRoute.Overview, AppRoute.Project(project.Id, 0) })
            {
                var panel = new PanelView(services, route);
                TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
                Dispatcher.UIThread.RunJobs();

                var anchors = CardAnchors(panel.Hover);
                Assert.NotEmpty(anchors);
                Assert.All(anchors, a => Assert.Null(ToolTip.GetTip(a.Anchor)));
                TestWindows.CloseAll();
            }
        });
    }

    [Fact]
    public void AgentHoverCardHasTheCopyButtonAndProjectLinks()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var panel = new PanelView(services, AppRoute.Agents);
            var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var id = CardAnchors(panel.Hover).Select(a => a.Id)
                .First(i => i == RouteAnchors.AgentsExpandedPrefix + "claude");

            Assert.True(panel.Hover.ShowRegistered(id));
            Dispatcher.UIThread.RunJobs();

            var tips = panel.Hover.SideCard!.GetVisualDescendants().OfType<Clickable>()
                .Select(c => ToolTip.GetTip(c) as string ?? "")
                .ToList();
            Assert.Contains(L10n.Tr("menu.copy_usage_image"), tips);
            var project = services.Report!.Projects.OrderByDescending(p => p.Cost).First();
            Assert.Contains(tips, t => t.Contains(
                L10n.TrL(null, "agents.detail.open_project_help", project.Name), StringComparison.Ordinal));
        });
    }

    /// <summary>Mac 的马赛克卡把各行直接排在间距 8 的那一列里。</summary>
    [Fact]
    public void MosaicCardRowsAreSpacedLikeTheMac()
    {
        OnUi(() =>
        {
            var projects = LoadFixture().Projects.Take(2).ToList();
            var tile = new MosaicLayout.Tile(MosaicLayout.MoreId, null, projects, projects.Sum(p => p.Cost), default);

            var card = (StackPanel)HoverCards.Mosaic(tile, Avalonia.Media.Colors.Gray, "USD");

            var list = (StackPanel)card.Children[1];
            Assert.Equal(2, list.Children.Count);
            Assert.Equal(8, list.Spacing);
        });
    }

    [Fact]
    public void ALongAccountIsCutOffWithAnEllipsisNotThePrice()
    {
        OnUi(() =>
        {
            var account = new SubscriptionAccount(new string('a', 40) + "@example.com", "Somebody With A Long Name");
            var card = HoverCards.Subscription(
                new SubscriptionRow("claude", "Max", 200, 12.5, 0.1, false, account), "USD");
            card.Width = 280;
            var window = TestWindows.Show(card, 280, 400);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var value = card.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Text is { } text && text.StartsWith(account.Email, StringComparison.Ordinal));
            var row = (Grid)value.Parent!;
            var label = (TextBlock)row.Children[0];

            Assert.Equal(Avalonia.Media.TextTrimming.CharacterEllipsis, value.TextTrimming);
            Assert.True(label.Bounds.Width >= label.DesiredSize.Width && label.Bounds.Width > 0);
            Assert.True(value.Bounds.Left >= label.Bounds.Right);
            Assert.True(value.Bounds.Right <= row.Bounds.Width + 0.5);
        });
    }

    /// <summary>悬停层里登记过的锚点（私有表，反射读）。</summary>
    private static List<(string Id, Control Anchor)> CardAnchors(HoverLayer layer)
    {
        var table = (System.Collections.IDictionary)typeof(HoverLayer)
            .GetField("_registered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(layer)!;
        var anchors = new List<(string, Control)>();
        foreach (System.Collections.DictionaryEntry pair in table)
        {
            var weak = (WeakReference<Control>)pair.Value!.GetType().GetProperty("Anchor")!.GetValue(pair.Value)!;
            if (weak.TryGetTarget(out var anchor)) anchors.Add(((string)pair.Key, anchor));
        }
        return anchors;
    }

    private static AppServices NewServices()
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        L10n.Store = settings;
        L10n.ResetCache();
        var services = new AppServices(settings, ["--snapshot", "--data", FixturePath], TempDir(),
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor());
        services.LoadQuietly();
        return services;
    }
}
