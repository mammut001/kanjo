using Avalonia.Controls;
using Avalonia.Threading;
using Kanjo.App;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>面板收起时渲染线程歇着（<see cref="IdleRendering"/>）。真正省下的 CPU 只能在 Windows 桌面上量，这里守住它依赖的东西。</summary>
public sealed class IdleRenderingTests : KanjoTestCase
{
    /// <summary>用反射拿 Avalonia 的内部计时器：升级 Avalonia 后要是拿不到了，这里先失败，而不是悄悄变回空转。</summary>
    [Fact]
    public void TheRenderTimerCanStillBeReached()
    {
        OnUi(() =>
        {
            var timer = IdleRendering.Timer();
            Assert.NotNull(timer);
            Assert.True(IdleRendering.Subscribe(timer, _ => { }));
        });
    }

    /// <summary>Windows 上默认的合成方式自己带一个渲染线程，它就是那个计时器。</summary>
    [Fact]
    public void TheWindowsCompositorIsSuchATimer()
    {
        var contract = typeof(Avalonia.AvaloniaObject).Assembly.GetType("Avalonia.Rendering.IRenderTimer");
        var compositor = typeof(Avalonia.Win32PlatformOptions).Assembly
            .GetType("Avalonia.Win32.WinRT.Composition.WinUiCompositorConnection");
        Assert.NotNull(contract);
        Assert.NotNull(compositor);
        Assert.True(contract.IsAssignableFrom(compositor));
    }

    [Fact]
    public void ItRestsOnlyWhileNoWindowIsVisible()
    {
        OnUi(() =>
        {
            Assert.True(IdleRendering.Install());
            const long later = IdleRendering.LingerMilliseconds + 60_000;

            var first = TestWindows.Show(new TextBlock { Text = "1" }, 100, 50);
            var second = TestWindows.Show(new TextBlock { Text = "2" }, 100, 50);
            Assert.False(IdleRendering.IsIdle(Environment.TickCount64 + later));

            first.Hide();
            Dispatcher.UIThread.RunJobs();
            Assert.False(IdleRendering.IsIdle(Environment.TickCount64 + later));

            second.Close();
            Dispatcher.UIThread.RunJobs();
            // 最后一个收起后先留一会儿，再歇。
            Assert.False(IdleRendering.IsIdle(Environment.TickCount64));
            Assert.True(IdleRendering.IsIdle(Environment.TickCount64 + later));

            first.Show();
            Assert.False(IdleRendering.IsIdle(Environment.TickCount64 + later));
            first.Close();
        });
    }
}
