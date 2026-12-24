using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media.Transformation;
using Kanjo.Core;

namespace Kanjo.App;

/// <summary>
/// 动效。和 Mac 一样：换页和面板弹出都不做动画；顶部 Projects | Agents 切换、刚展开的内容 150ms 淡入，
/// 用户改范围 / 隐藏项目 / 拖动订阅行后列表在 200ms 内滑到新位置、总额滑入。
/// 「减少动画」：系统关掉动画（<see cref="AnimationsEnabled"/> 为 false）或 `--snapshot` 时一律不动。
/// </summary>
public static class Motion
{
    /// <summary>
    /// 是否允许动画。截图模式（可复现）和系统「关闭动画」都为 false。
    /// Windows 上读 <c>UISettings.AnimationsEnabled</c>；其它平台 / headless 默认允许。
    /// </summary>
    public static bool AnimationsEnabled
    {
        get
        {
            if (Snapshot) return false;
            if (_override is { } forced) return forced;
            return PlatformAnimationsEnabled();
        }
    }

    private static bool? _override;

    /// <summary>测试 / 预览用：强制打开或关闭动画。</summary>
    public static void Override(bool? enabled) => _override = enabled;

    /// <summary>`--snapshot` 模式：动画一律关掉，截图才是确定的。</summary>
    public static bool Snapshot { get; set; }

    private static bool PlatformAnimationsEnabled()
    {
        // Windows 的「辅助功能 → 视觉效果 → 动画效果」会写进 UISettings.AnimationsEnabled。
        // Avalonia 11 没有把它暴露到 IPlatformSettings，所以直接读 WinRT 的 UISettings（best effort）。
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            var type = System.Type.GetType("Windows.UI.ViewManagement.UISettings, Microsoft.Windows.SDK.NET");
            if (type?.GetProperty("AnimationsEnabled")?.GetValue(
                    Activator.CreateInstance(type)) is bool value) return value;
        }
        catch (Exception)
        {
            // 拿不到就用系统默认（有动画）。
        }
        return true;
    }

    /// <summary>淡入（Mac 切换视图时的 <c>.easeOut(duration: 0.15)</c>），不位移、不改变布局。</summary>
    public static void FadeIn(Control target)
    {
        if (!AnimationsEnabled) return;

        // 先清除旧过渡再设初值，避免初值本身反向过渡。
        var previous = target.Transitions;
        target.Transitions = null;
        target.Opacity = 0;
        target.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = Visual.OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(Metrics.TransitionMilliseconds),
                Easing = new CubicEaseOut(),
            },
        };
        // 下一帧再赋终值，过渡才会跑起来；之后把控件原有的过渡还回去。
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            target.Opacity = 1;
            Avalonia.Threading.DispatcherTimer.RunOnce(() => target.Transitions = previous,
                TimeSpan.FromMilliseconds(Metrics.TransitionMilliseconds * 2));
        }, Avalonia.Threading.DispatcherPriority.Render);
    }

    /// <summary>列表换位置的时长（Mac 的 <c>.easeOut(duration: 0.2)</c>）。</summary>
    public const int MoveMilliseconds = 200;

    /// <summary>
    /// 从 <paramref name="offsetY"/> 处滑回原位（重排 / 增删行之后的过渡）。只改渲染位置，不改布局；
    /// <paramref name="fade"/> 为 true 时同时淡入。用在没有别的 RenderTransform 的控件上。
    /// </summary>
    public static void SlideFrom(Control target, double offsetY, bool fade = false)
    {
        if (!AnimationsEnabled || (Math.Abs(offsetY) < 0.5 && !fade)) return;

        var previous = target.Transitions;
        target.Transitions = null;
        target.RenderTransform = TransformOperations.Parse(
            "translate(0px, " + offsetY.ToString("0.##", CultureInfo.InvariantCulture) + "px)");
        if (fade) target.Opacity = 0;

        var duration = TimeSpan.FromMilliseconds(MoveMilliseconds);
        var transitions = new Transitions
        {
            new TransformOperationsTransition
            {
                Property = Visual.RenderTransformProperty, Duration = duration, Easing = new CubicEaseOut(),
            },
        };
        if (fade)
        {
            transitions.Add(new DoubleTransition
            {
                Property = Visual.OpacityProperty, Duration = duration, Easing = new CubicEaseOut(),
            });
        }
        target.Transitions = transitions;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            target.RenderTransform = TransformOperations.Parse("translate(0px, 0px)");
            if (fade) target.Opacity = 1;
            Avalonia.Threading.DispatcherTimer.RunOnce(() => target.Transitions = previous,
                TimeSpan.FromMilliseconds(MoveMilliseconds * 2));
        }, Avalonia.Threading.DispatcherPriority.Render);
    }
}
