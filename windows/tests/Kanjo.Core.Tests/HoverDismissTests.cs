using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Kanjo.App;
using Xunit;

namespace Kanjo.Core.Tests;

public sealed class HoverDismissTests : KanjoTestCase
{
    [Fact]
    public void LeavingBeforeDelayCancelsOnlyThatTargetsTimer()
    {
        OnUi(() =>
        {
            var layer = new HoverLayer();
            var first = new Border { Width = 20, Height = 20 };
            var second = new Border { Width = 20, Height = 20 };
            var root = new Grid { Children = { first, second, layer } };
            var window = TestWindows.Show(root, 200, 200);
            layer.Register(first, "first", () => new TextBlock { Text = "first" });
            layer.Register(second, "second", () => new TextBlock { Text = "second" });

            void Send(Control target, Avalonia.Interactivity.RoutedEvent<PointerEventArgs> ev)
            {
                target.RaiseEvent(new PointerEventArgs(ev, target, null!, window, new Point(), 0,
                    new PointerPointProperties(), KeyModifiers.None));
            }
            DispatcherTimer Timer() => (DispatcherTimer)typeof(HoverLayer)
                .GetField("_timer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(layer)!;

            Send(first, InputElement.PointerEnteredEvent);
            Assert.True(Timer().IsEnabled);
            Send(first, InputElement.PointerExitedEvent);
            Assert.False(Timer().IsEnabled);

            Send(first, InputElement.PointerEnteredEvent);
            Send(second, InputElement.PointerEnteredEvent);
            Send(first, InputElement.PointerExitedEvent);
            Assert.True(Timer().IsEnabled);
            Send(second, InputElement.PointerExitedEvent);
            Assert.False(Timer().IsEnabled);
        });
    }

    [Fact]
    public void HideStopsPendingTimerAndDetachCleansRegisteredAnchors()
    {
        OnUi(() =>
        {
            var layer = new HoverLayer();
            var first = new Border { Width = 20, Height = 20 };
            var replacement = new Border { Width = 20, Height = 20 };
            var stale = new Border { Width = 20, Height = 20 };
            var root = new Grid { Children = { first, replacement, stale, layer } };
            var window = TestWindows.Show(root, 200, 200);

            layer.Register(first, "first", () => new TextBlock { Text = "first" });
            layer.Register(stale, "shared", () => new TextBlock { Text = "old" });
            layer.Register(replacement, "shared", () => new TextBlock { Text = "new" });

            first.RaiseEvent(new PointerEventArgs(InputElement.PointerEnteredEvent, first, null!, window,
                new Point(), 0, new PointerPointProperties(), KeyModifiers.None));

            var timerField = typeof(HoverLayer).GetField("_timer", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var pendingField = typeof(HoverLayer).GetField("_pendingId", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var registeredField = typeof(HoverLayer).GetField("_registered", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var registered = (System.Collections.IDictionary)registeredField.GetValue(layer)!;

            Assert.True(((DispatcherTimer)timerField.GetValue(layer)!).IsEnabled);
            Assert.Equal("first", (string?)pendingField.GetValue(layer));

            layer.Hide();
            Assert.False(((DispatcherTimer)timerField.GetValue(layer)!).IsEnabled);
            Assert.Null(pendingField.GetValue(layer));

            // 摘下已注册锚点：应清理对应表项，避免闭包长期泄漏。
            root.Children.Remove(first);
            Dispatcher.UIThread.RunJobs();
            Assert.False(registered.Contains("first"));

            // 旧锚点晚于同名新锚点摘下时，不能误删新锚点的注册。
            root.Children.Remove(stale);
            Dispatcher.UIThread.RunJobs();
            Assert.True(registered.Contains("shared"));

            root.Children.Remove(replacement);
            Dispatcher.UIThread.RunJobs();
            Assert.False(registered.Contains("shared"));
        });
    }
}
