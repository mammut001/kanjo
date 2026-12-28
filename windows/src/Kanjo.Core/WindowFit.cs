namespace Kanjo.Core;

/// <summary>
/// 屏幕放不下时把窗口缩小（纯计算）。显示缩放会吃掉高度：1080p 在 150% 下工作区只有 672 DIP 高，
/// 1366×768 在 125% 下只有 574，固定高度的窗口底部会被任务栏挡住。
/// </summary>
public static class WindowFit
{
    /// <summary>系统标题栏的高度（DIP）。</summary>
    public const double TitleBarDip = 32;

    /// <summary>
    /// 一条边的长度：想要的 <paramref name="wantedDip"/>，但不超过工作区（<paramref name="availablePx"/>，物理像素）
    /// 扣掉 <paramref name="reservedDip"/>（边距、标题栏）之后剩下的。
    /// </summary>
    public static double Length(double wantedDip, int availablePx, double scaling, double reservedDip)
    {
        var s = scaling <= 0 ? 1 : scaling;
        return Math.Max(1, Math.Min(wantedDip, Math.Floor(availablePx / s - reservedDip)));
    }

    /// <summary>带标题栏的窗口在工作区里居中：内容尺寸（DIP）和窗口左上角（物理像素，含标题栏）。</summary>
    public static (double Width, double Height, int X, int Y) Center(
        ScreenRect workingArea, double widthDip, double heightDip, double scaling)
    {
        var s = scaling <= 0 ? 1 : scaling;
        var width = Length(widthDip, workingArea.Width, s, 0);
        var height = Length(heightDip, workingArea.Height, s, TitleBarDip);
        var x = workingArea.X + (int)((workingArea.Width - width * s) / 2);
        var y = workingArea.Y + (int)((workingArea.Height - (height + TitleBarDip) * s) / 2);
        return (width, height, x, y);
    }

    /// <summary>
    /// 带标题栏的窗口放哪、多大。没有以前的位置（<paramref name="current"/>，物理像素），或那里已经没有屏幕了：
    /// 在 <paramref name="preferred"/> 上居中。否则留在原来的屏幕上；屏幕变小、缩放变大之后放不下的部分挪回工作区。
    /// </summary>
    public static (double Width, double Height, int X, int Y) Place(
        IReadOnlyList<ScreenArea> screens, ScreenArea preferred, double widthDip, double heightDip, ScreenRect? current)
    {
        if (current is not { } old) return Center(preferred.Work, widthDip, heightDip, preferred.Scaling);
        var home = screens.Append(preferred).MaxBy(s => Overlap(s.Work, old));
        if (Overlap(home.Work, old) == 0) return Center(preferred.Work, widthDip, heightDip, preferred.Scaling);

        var work = home.Work;
        var scale = home.Scaling <= 0 ? 1 : home.Scaling;
        var width = Length(widthDip, work.Width, scale, 0);
        var height = Length(heightDip, work.Height, scale, TitleBarDip);
        var right = work.Right - (int)Math.Ceiling(width * scale);
        var bottom = work.Bottom - (int)Math.Ceiling((height + TitleBarDip) * scale);
        return (width, height, Math.Max(work.X, Math.Min(old.X, right)), Math.Max(work.Y, Math.Min(old.Y, bottom)));
    }

    private static long Overlap(ScreenRect a, ScreenRect b)
    {
        long width = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X);
        long height = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y);
        return width > 0 && height > 0 ? width * height : 0;
    }
}

/// <summary>一块屏幕的工作区（物理像素）和它的显示缩放。</summary>
public readonly record struct ScreenArea(ScreenRect Work, double Scaling);
