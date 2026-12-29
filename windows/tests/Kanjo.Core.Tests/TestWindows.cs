using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// 所有 UI 用例里建出来的窗口都在这里登记，用例结束（成功或失败）后统一关掉。
///
/// 为什么需要：headless 会话的每一次 <c>Dispatch</c> 都会新建一个 <see cref="Application"/>，
/// 而窗口挂在**上一个** Application 的树里。用例忘了关（断言失败提前抛异常最常见）时，
/// 那个窗口会活到下一轮：下一轮改全局资源 / 主题变体时，Avalonia 会遍历它的逻辑树，
/// 而那个 Application 正在被拆除 —— 这正是 CI 上偶发的 ArgumentOutOfRangeException /
/// "Call from invalid thread" 的来源。用例中间不必自己关窗口，收尾统一在
/// <see cref="KanjoTestCase.OnUi"/> 里做。
/// </summary>
internal static class TestWindows
{
    private static readonly List<Window> Live = [];

    private static bool _watching;

    /// <summary>
    /// 程序自己打开的窗口（点「显示欢迎窗口」、年度回顾）也登记。漏掉的话它会活到后面的用例里，
    /// 外观一变就在别人的收尾里重画，后面的用例跟着全挂。
    /// </summary>
    public static void Watch()
    {
        if (_watching) return;
        _watching = true;
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => Register(window));
    }

    /// <summary>还开着的窗口数（测试用）。</summary>
    public static int OpenCount => Live.Count;

    private static void Register(Window window)
    {
        if (Live.Contains(window)) return;
        // 用例自己关掉时就从名单里摘掉，收尾时不用再碰（重复 Close 会再走一遍关闭流程）。
        window.Closed += (_, _) => Live.Remove(window);
        Live.Add(window);
    }

    /// <summary>建窗口、显示、登记（必须在 UI 线程上调用）。</summary>
    public static Window Show(Control page, double width, double height)
    {
        var window = new Window { Width = width, Height = height, Content = page };
        return Show(window);
    }

    /// <summary>建按内容自适应尺寸的窗口、显示、登记（必须在 UI 线程上调用）。</summary>
    public static Window ShowSizedToContent(Control page)
    {
        var window = new Window { Content = page, SizeToContent = SizeToContent.WidthAndHeight };
        return Show(window);
    }

    /// <summary>
    /// 把窗口换到指定的显示缩放（必须在 UI 线程上调用）。
    /// headless 没有改缩放的接口：改掉窗口实现里的值，再走它自己的缩放通知。
    /// </summary>
    public static void SetScaling(Window window, double scaling)
    {
        var impl = window.PlatformImpl!;
        impl.GetType().GetField("<RenderScaling>k__BackingField",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(impl, scaling);
        ((Action<double>)impl.GetType().GetProperty("ScalingChanged")!.GetValue(impl)!).Invoke(scaling);
        window.UpdateLayout();
        Assert.Equal(scaling, window.RenderScaling);
    }

    private static Window Show(Window window)
    {
        window.Show();
        Register(window);
        return window;
    }

    /// <summary>展开设置页「额度重置」里默认收起的「Edit reset times」（和用户点一下那行一样）。</summary>
    public static void OpenQuotaSettings(Visual page, Window window)
    {
        var header = page.GetVisualDescendants().OfType<Kanjo.App.Clickable>()
            .First(c => c.Tag is Kanjo.App.Ui.FieldTag { Key: "quota:manage" });
        header.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    /// <summary>关掉所有还开着的窗口（必须在 UI 线程上调用）。</summary>
    public static void CloseAll()
    {
        foreach (var window in Live.ToList())
        {
            try
            {
                window.Close();
            }
            catch (Exception)
            {
                // 收尾：关不掉就算了，绝不能掩盖用例本身的断言失败。
            }
        }
        Live.Clear();
        Dispatcher.UIThread.RunJobs();
    }
}
