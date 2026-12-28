using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Kanjo.App;

/// <summary>
/// 没有任何窗口可见时，让 Avalonia 的渲染线程歇着。
/// 它按屏幕刷新率不停地转（每秒 60 次以上），不管有没有东西要画；Kanjo 整天待在托盘里，绝大部分时间面板是收起的，
/// 这样会一直占着一点 CPU、不让笔记本进入省电状态。Mac 的菜单栏应用收起后完全不转。
///
/// Avalonia 11 没有公开的开关，但渲染线程每一拍都会同步调用 <c>IRenderTimer.Tick</c> 的订阅者，
/// 所以在那里等一会儿就能把它放慢。只等 <see cref="PauseMilliseconds"/> 就放行一拍、从不停死：
/// 就算漏了一处唤醒，最坏也只是慢半秒，不会卡住。
/// </summary>
public static class IdleRendering
{
    /// <summary>歇着的时候每一拍等多久（每秒 2 拍）。</summary>
    public const int PauseMilliseconds = 500;

    /// <summary>最后一个窗口收起后再正常转一会儿，让收尾的画面提交完。</summary>
    public const int LingerMilliseconds = 2000;

    private static readonly HashSet<Window> Visible = [];
    private static readonly AutoResetEvent WakeUp = new(false);

    /// <summary>从这个时刻（<see cref="Environment.TickCount64"/>）起可以歇；<see cref="long.MaxValue"/> 表示有窗口开着。</summary>
    private static long _idleFrom = long.MaxValue;
    private static bool _installed;

    /// <summary>托盘应用启动时调用一次（界面线程，平台初始化之后）。</summary>
    public static bool Install()
    {
        if (_installed) return true;
        if (Timer() is not { } timer || !Subscribe(timer, OnTick)) return false;
        _installed = true;
        Visual.IsVisibleProperty.Changed.AddClassHandler<Window>((window, _) => OnVisibilityChanged(window));
        Wake();
        return true;
    }

    /// <summary>
    /// 有窗口出现或收起：叫醒渲染线程，再按现在有没有窗口开着决定什么时候可以歇。
    /// 退出前也要叫醒：关掉一个收起着的窗口要等渲染线程走完一两拍，歇着的话每个窗口会卡近一秒。
    /// </summary>
    public static void Wake()
    {
        Volatile.Write(ref _idleFrom, Visible.Count > 0 ? long.MaxValue : Environment.TickCount64 + LingerMilliseconds);
        WakeUp.Set();
    }

    /// <summary>现在是不是该歇着。</summary>
    public static bool IsIdle(long now) => now >= Volatile.Read(ref _idleFrom);

    private static void OnVisibilityChanged(Window window)
    {
        if (window.IsVisible) Visible.Add(window);
        else Visible.Remove(window);
        Wake();
    }

    private static void OnTick(TimeSpan elapsed)
    {
        // 只有专门的渲染线程可以等。退到线程池计时器的机器（没有合成的老系统）上，每一拍都会再占住一个线程；
        // 界面线程更不能等。
        if (Thread.CurrentThread.IsThreadPoolThread || Dispatcher.UIThread.CheckAccess()) return;
        if (IsIdle(Environment.TickCount64)) WakeUp.WaitOne(PauseMilliseconds);
    }

    /// <summary>Avalonia 的渲染计时器。类型不公开，用反射拿；拿不到就不省电，别的照常。</summary>
    public static object? Timer()
    {
        try
        {
            var avalonia = typeof(AvaloniaObject).Assembly;
            var locator = avalonia.GetType("Avalonia.AvaloniaLocator")
                ?.GetProperty("Current", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            var contract = avalonia.GetType("Avalonia.Rendering.IRenderTimer");
            if (locator is null || contract is null) return null;
            return locator.GetType().GetMethod("GetService", [typeof(System.Type)])?.Invoke(locator, [contract]);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static bool Subscribe(object timer, Action<TimeSpan> tick)
    {
        try
        {
            var contract = typeof(AvaloniaObject).Assembly.GetType("Avalonia.Rendering.IRenderTimer");
            if (contract?.GetEvent("Tick") is not { } ticks) return false;
            ticks.AddEventHandler(timer, tick);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
