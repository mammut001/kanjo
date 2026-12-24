using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>同一组的悬停卡（趋势图的各天）原地换内容；面板里的纯文字提示让开底栏。</summary>
public sealed class HoverGroupAndTipTests : KanjoTestCase
{
    private static void Enter(Control target) => Send(target, InputElement.PointerEnteredEvent);

    private static void Leave(Control target) => Send(target, InputElement.PointerExitedEvent);

    private static void Send(Control target, Avalonia.Interactivity.RoutedEvent<PointerEventArgs> ev) =>
        target.RaiseEvent(new PointerEventArgs(ev, target, null!, (Window?)TopLevel.GetTopLevel(target) ?? new Window(),
            new Point(), 0, new PointerPointProperties(), KeyModifiers.None));

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        using var stop = DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(milliseconds));
        Dispatcher.UIThread.PushFrame(frame);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>窗口里真正画着的文字（测试里的弹出层画在同一个窗口里）。</summary>
    private static List<string?> OnScreen(Window window) =>
        window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();

    [Fact]
    public void AGroupedCardSwapsInPlaceAndClosesAsSoonAsThePointerLeavesTheGroup()
    {
        OnUi(() =>
        {
            var layer = new HoverLayer();
            var first = new Border { Width = 40, Height = 20, HorizontalAlignment = HorizontalAlignment.Left };
            var second = new Border { Width = 40, Height = 20 };
            var root = new Grid { Width = 380, Children = { first, second, layer } };
            var window = TestWindows.Show(root, 380, 600);
            var days = new HoverCardOptions(Group: "days");
            layer.Register(first, "first", () => new TextBlock { Text = "one" }, days);
            layer.Register(second, "second", () => new TextBlock { Text = "two" }, days);
            // 记下报「关掉了」那一刻开着的是谁：原地换是 second，关了再开是 null。
            var closed = new List<(string Id, string? ShownThen)>();
            layer.CardClosed += id => closed.Add((id, layer.ShownId));

            Enter(first);
            Pump(600);
            Assert.Equal("first", layer.ShownId);
            Assert.Equal(new[] { "one" }, OnScreen(window));
            var card = layer.SideCard;

            Leave(first);
            Enter(second);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("first", layer.ShownId);
            Pump(600);
            Assert.Equal("second", layer.ShownId);
            Assert.Equal(new[] { ("first", (string?)"second") }, closed);
            // 弹出窗口没换，屏幕上画的是第二天（不只是属性换了）。
            Assert.Same(card, layer.SideCard);
            Assert.NotNull(layer.SideCardContent!.GetVisualRoot());
            Assert.Equal(new[] { "two" }, OnScreen(window));

            Leave(second);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(layer.ShownId);
        });
    }

    [Fact]
    public void ATipJustAboveTheFooterFlipsUpInsteadOfCoveringIt()
    {
        OnUi(() =>
        {
            var layer = new HoverLayer { FooterHeight = () => 100 };
            var anchor = new Border
            {
                Width = 40,
                Height = 20,
                Margin = new Thickness(20, 460, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            var root = new Grid { Width = 360, Height = 600, Children = { anchor, layer } };
            TestWindows.Show(root, 360, 600);
            HoverLayer.SetHost(root, layer);
            ToolTip.SetTip(anchor, "tip");

            Enter(anchor);
            Pump(600);

            Assert.Equal("tip", layer.ShownTip);
            var tip = layer.Children.Single();
            Assert.True(tip.Bounds.Bottom <= 460, $"tip {tip.Bounds}");
        });
    }
}
