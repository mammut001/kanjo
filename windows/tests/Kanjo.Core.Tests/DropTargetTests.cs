using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Kanjo.App.Views;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>订阅行拖拽排序：指针被按下的那一行捕获，落点由源头按指针位置自己找。</summary>
public sealed class DropTargetTests : KanjoTestCase
{
    private static (Window Window, List<string> Drops) NewRig()
    {
        var drops = new List<string>();
        var first = new Border { Height = 30, Background = Brushes.Transparent };
        var second = new Border { Height = 30, Background = Brushes.Transparent };
        new DropTarget(first, "claude").Dropped += source => drops.Add($"{source}>claude");
        new DropTarget(second, "codex").Dropped += source => drops.Add($"{source}>codex");
        var panel = new StackPanel { Children = { first, second } };
        var window = TestWindows.Show(panel, 200, 100);
        Dispatcher.UIThread.RunJobs();
        return (window, drops);
    }

    [Fact]
    public void DraggingARowOntoAnotherReportsTheDraggedRow()
    {
        OnUi(() =>
        {
            var (window, drops) = NewRig();
            window.MouseDown(new Point(20, 10), MouseButton.Left);
            window.MouseMove(new Point(20, 20), RawInputModifiers.LeftMouseButton);
            Assert.Equal("claude", DropTarget.DraggingId);
            window.MouseMove(new Point(20, 45), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(20, 45), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["claude>codex"], drops);
            Assert.Null(DropTarget.DraggingId);
        });
    }

    [Fact]
    public void PointerJitterWhileClickingIsNotADrag()
    {
        OnUi(() =>
        {
            var (window, drops) = NewRig();
            window.MouseDown(new Point(20, 10), MouseButton.Left);
            window.MouseMove(new Point(22, 11), RawInputModifiers.LeftMouseButton);
            Assert.Null(DropTarget.DraggingId);
            window.MouseUp(new Point(22, 11), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(drops);
        });
    }
}
