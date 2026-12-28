using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Threading;
using Kanjo.App.Views;
using Kanjo.Core;

namespace Kanjo.App;

/// <summary>
/// 面板窗口：无边框、不在任务栏显示、失焦自动隐藏（开着自己的系统对话框时除外，见 <see cref="HoldOpen"/>）。
/// 托盘点击时把它放在托盘图标上方（任务栏所在的那个角，默认屏幕右下角）。
///
/// 表面：Windows 11 有 Mica 就用 Mica（窗口背景透明，由系统画材质）；
/// Windows 10 / Server 2022 没有 Mica，退回实色 #F3F3F3 / #202020（<see cref="Palette.BackgroundColor"/>）。
/// 两种情况下内容都是卡片，视觉一致。
/// </summary>
public sealed class PanelWindow : Window
{
    private readonly PanelView _panel;
    private readonly Border _surface;
    private readonly bool _taskbar;
    private long _lastDeactivatedTicks = long.MinValue;
    private int _holds;
    private DispatcherTimer? _unfocusedWatch;

    public PanelWindow(AppServices services, bool taskbar = false, AppRoute? route = null)
    {
        _taskbar = taskbar;
        FindDialog = OwnDialog;
        FocusPanel = Activate;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = taskbar;
        Topmost = !taskbar;
        WindowStartupLocation = WindowStartupLocation.Manual;
        TransparencyLevelHint =
        [
            WindowTransparencyLevel.Mica, WindowTransparencyLevel.Blur, WindowTransparencyLevel.None,
        ];
        // Mica 可用时这里会透出系统材质；不可用时它就是退回的实色。
        Background = Brushes.Transparent;

        // 不设的话是 Avalonia 的默认标题 Window，任务管理器和讲述人都会读到它。
        Title = "Kanjo";
        Width = PanelView.PanelWidth;
        Height = PanelView.PanelHeight;

        _panel = new PanelView(services, route ?? AppRoute.Overview);
        _surface = new Border
        {
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            // 没有 Mica 时（Windows 10 / Server）这一层就是底：实色 + 一圈描边，边界清楚。
            Background = Palette.PanelBackground,
            BorderBrush = Palette.CardBorder,
            BorderThickness = new Thickness(1),
            Child = _panel,
        };
        Content = _surface;

        // 换外观：窗口表面那一层（没有 Mica 时的实色底 + 描边）也是构造时取色的。
        Appearance.Changed += OnAppearanceChanged;
        Action<string> clipboardWriter = text => _ = WriteClipboardAsync(text);
        ProjectActions.ClipboardWriter = clipboardWriter;
        Closed += (_, _) =>
        {
            Appearance.Changed -= OnAppearanceChanged;
            _unfocusedWatch?.Stop();
            if (ReferenceEquals(ProjectActions.ClipboardWriter, clipboardWriter))
            {
                ProjectActions.ClipboardWriter = null;
            }
        };

        // 强调色按钮只在活动窗口里是蓝的：面板弹出时算活动窗口，收起 / 失焦算非活动。
        Activated += (_, _) => WindowActivation.SetActive(true);
        Deactivated += (_, _) => OnFocusLost();
        KeyDown += (_, e) =>
        {
            if (_panel.FindDiskPage()?.HandleKey(e.Key) == true) e.Handled = true;
        };
    }

    public PanelView Panel => _panel;

    /// <summary>
    /// 不显示，先把样式、模板和布局都做一遍（托盘应用启动后空闲时调用）。第一次做这些要现场编译很多代码、
    /// 加载主题和字体，留到用户点图标时才做的话，面板要等两秒多才出来。真正画到屏幕上那一步仍然要等第一次弹出。
    /// </summary>
    public void Prepare()
    {
        _panel.TreatAsHidden();
        ApplyStyling();
        ApplyTemplate();
        // 没显示的窗口不参与布局，内容要自己挂上、自己量。
        foreach (var presenter in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<ContentPresenter>().ToList())
        {
            presenter.ApplyTemplate();
            presenter.UpdateChild();
        }
        var size = new Size(Width, Height);
        _surface.Measure(size);
        _surface.Arrange(new Rect(size));
    }

    /// <summary>失焦：面板收起（<c>--window</c> 预览和开着自己的系统对话框时除外）。</summary>
    public void OnFocusLost()
    {
        WindowActivation.SetActive(false);
        if (_taskbar || !IsVisible || IsHeldOpen) return;
        _lastDeactivatedTicks = Environment.TickCount64;
        Hide();
    }

    /// <summary>
    /// 系统不一定让后台进程抢到前台（比如被脚本或浏览器再次打开时），这时面板浮在最上层却没有焦点，
    /// 永远等不到 <c>Deactivated</c>。拿到焦点之前自己盯着鼠标：在面板外按下就当作失焦。
    /// </summary>
    private void WatchUntilFocused()
    {
        if (_taskbar || !OperatingSystem.IsWindows()) return;
        MouseJustPressed(); // 打开面板的那一下不算。
        if (_unfocusedWatch is null)
        {
            _unfocusedWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _unfocusedWatch.Tick += (_, _) => UnfocusedTick(IsForeground(), MouseJustPressed() && !ContainsCursor());
        }
        _unfocusedWatch.Start();
    }

    /// <summary><see cref="WatchUntilFocused"/> 的一次检查。</summary>
    public void UnfocusedTick(bool focused, bool pressedOutside)
    {
        if (focused || !IsVisible) _unfocusedWatch?.Stop();
        else if (pressedOutside) OnFocusLost();
    }

    // 不看 IsActive：没抢到前台的窗口也会收到 WM_ACTIVATE。
    private bool IsForeground() => TryGetPlatformHandle()?.Handle is { } handle && GetForegroundWindow() == handle;

    /// <summary>
    /// 鼠标在面板上，或者在面板弹出的悬停卡片、菜单上：那些是另外的系统窗口，会伸到面板外面。
    /// Kanjo 自己的其它窗口（账单、欢迎）算外面。
    /// </summary>
    private bool ContainsCursor()
    {
        const uint root = 2;
        if (!GetCursorPos(out var at)) return false;
        var windows = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows;
        return IsPanelOrPopup(GetAncestor(WindowFromPoint(at), root),
            windows?.Where(w => w != this).Select(w => w.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero) ?? []);
    }

    /// <summary>本进程的窗口，但不是 <paramref name="others"/> 里的。仅 Windows。</summary>
    public static bool IsPanelOrPopup(IntPtr window, IEnumerable<IntPtr> others)
    {
        _ = GetWindowThreadProcessId(window, out var process);
        return process == Environment.ProcessId && !others.Contains(window);
    }

    /// <summary>左键或右键正按着，或者上次问过之后按过。</summary>
    private static bool MouseJustPressed()
    {
        const int left = 1, right = 2;
        // 两个都要问，否则另一个键的「按过」会留到下次。
        return GetAsyncKeyState(left) != 0 | GetAsyncKeyState(right) != 0;
    }

    /// <summary>自己弹出的系统对话框还开着。</summary>
    public bool IsHeldOpen => _holds > 0;

    /// <summary>
    /// 托盘点击 / 托盘菜单 / 第二次启动时把面板拉到前面。开着自己的系统对话框时面板是禁用的，
    /// 激活它只会把键盘焦点从对话框上拿走，这时改为把对话框拉到前面。
    /// </summary>
    public void BringForward()
    {
        var dialog = IsHeldOpen ? FindDialog() : IntPtr.Zero;
        if (dialog != IntPtr.Zero) FocusDialog(dialog);
        else FocusPanel();
    }

    /// <summary><see cref="BringForward"/> 找对话框（没有时返回 0）。测试里换掉。</summary>
    public Func<IntPtr> FindDialog { get; set; }

    /// <summary><see cref="BringForward"/> 把对话框拉到前面。测试里换掉。</summary>
    public Action<IntPtr> FocusDialog { get; set; } = dialog => SetForegroundWindow(dialog);

    /// <summary><see cref="BringForward"/> 激活面板自己。测试里换掉。</summary>
    public Action FocusPanel { get; set; }

    private IntPtr OwnDialog() =>
        OperatingSystem.IsWindows() && TryGetPlatformHandle()?.Handle is { } handle ? ModalPopup(handle) : IntPtr.Zero;

    /// <summary><paramref name="owner"/> 名下还能操作的弹窗（模态对话框）；没有时返回 0。仅 Windows。</summary>
    public static IntPtr ModalPopup(IntPtr owner)
    {
        const uint gwEnabledPopup = 6;
        var popup = GetWindow(owner, gwEnabledPopup);
        // 没有弹窗时 GetWindow 返回 owner 自己。
        return popup == owner ? IntPtr.Zero : popup;
    }

    /// <summary>
    /// 打开系统对话框（设置页的文件 / 目录选择框）前调用：对话框一出来面板就失焦，这期间不收起。
    /// 释放返回值时把面板重新激活，之后点到别处照常收起。
    /// </summary>
    public IDisposable HoldOpen()
    {
        _holds++;
        return new Hold(this);
    }

    private sealed class Hold(PanelWindow window) : IDisposable
    {
        private bool _released;

        public void Dispose()
        {
            if (_released) return;
            _released = true;
            window._holds--;
            if (window._holds == 0 && window.IsVisible) window.Activate();
        }
    }

    /// <summary>窗口是否刚因失焦被自动隐藏（用于托盘点击防抖：避免点图标收起时又立刻弹开）。</summary>
    public bool WasRecentlyDismissed(long debounceMilliseconds = 250)
    {
        if (_lastDeactivatedTicks == long.MinValue) return false;
        var elapsed = Environment.TickCount64 - _lastDeactivatedTicks;
        return elapsed >= 0 && elapsed < debounceMilliseconds;
    }

    private async Task WriteClipboardAsync(string text)
    {
        try
        {
            if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text);
            }
        }
        catch (Exception)
        {
            // 没有剪贴板（headless / 被占用）时静默忽略，避免未观察的任务异常。
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _lastDeactivatedTicks = long.MinValue;
        // 面板一出现就是活动窗口（SwiftUI 的 borderedProminent 这时才是蓝的）。
        WindowActivation.SetActive(true);
        if (ShowInTaskbar) return;
        PlaceAboveTray();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // 重新弹出时页面会整页重建（PanelView 盯着 IsVisible）：要在那之前就算活动窗口。
        if (change.Property == IsVisibleProperty && change.NewValue is true)
        {
            WindowActivation.SetActive(true);
            WatchUntilFocused();
        }
        // Mica 真的套上了：把不透明的那层底去掉，让系统材质露出来。
        if (change.Property == TopLevel.ActualTransparencyLevelProperty &&
            ActualTransparencyLevel == WindowTransparencyLevel.Mica)
        {
            _surface.Background = Brushes.Transparent;
            _surface.BorderThickness = new Thickness(0);
        }
    }

    /// <summary>外观切换：没有 Mica 时那层实色底 / 描边要换成新色板（Mica 下保持透明）。</summary>
    private void OnAppearanceChanged()
    {
        if (ActualTransparencyLevel == WindowTransparencyLevel.Mica) return;
        _surface.Background = Palette.PanelBackground;
        _surface.BorderBrush = Palette.CardBorder;
    }

    /// <summary>
    /// 靠托盘一侧摆放：任务栏在下面 / 右边 / 自动隐藏时在工作区右下角，任务栏在上面时在右上角，在左边时在左下角。
    /// 边的判断和坐标算法在 <see cref="TrayPanelPlacement"/>（Kanjo.Core，有单元测试）。
    /// </summary>
    public void PlaceAboveTray()
    {
        var cursor = TryGetCursorPosition();
        var screen = (cursor is { } pt ? Screens.ScreenFromPoint(pt) : null)
                     ?? Screens.Primary
                     ?? Screens.ScreenFromWindow(this);
        if (screen is null) return;
        var bounds = screen.Bounds;
        var work = screen.WorkingArea;
        PlaceOn(new ScreenRect(bounds.X, bounds.Y, bounds.Width, bounds.Height),
            new ScreenRect(work.X, work.Y, work.Width, work.Height), screen.Scaling);
    }

    /// <summary>摆到指定的屏幕上；放不下时变矮。</summary>
    public void PlaceOn(ScreenRect bounds, ScreenRect work, double scaling)
    {
        Height = _panel.Height = WindowFit.Length(
            PanelView.PanelHeight, work.Height, scaling, 2 * TrayPanelPlacement.EdgeMarginDip);
        var (x, y) = TrayPanelPlacement.Place(bounds, work, Width, Height, scaling);
        Position = new PixelPoint(x, y);
    }

    internal static PixelPoint? TryGetCursorPosition()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            if (GetCursorPos(out var point)) return new PixelPoint(point.X, point.Y);
        }
        catch (Exception)
        {
            // 拿不到光标位置时回落到主屏 / 当前屏。
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint which);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
