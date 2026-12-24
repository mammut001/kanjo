namespace Kanjo.Core;

/// <summary>屏幕矩形（物理像素，y 向下）。和 Avalonia 的 PixelRect 是同一套坐标。</summary>
public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;
}

/// <summary>任务栏在屏幕的哪一边。<see cref="None"/> 表示没有缩进的边（自动隐藏、或工作区与屏幕相同）。</summary>
public enum TaskbarEdge
{
    None,
    Bottom,
    Top,
    Left,
    Right,
}

/// <summary>
/// 托盘点击时面板摆在屏幕的哪个角（纯计算，不依赖 Avalonia；窗口那边把 <c>Screen.Bounds</c> 和
/// <c>Screen.WorkingArea</c> 传进来）。
/// 任务栏在上面 → 右上角；在左边 → 左下角；在下面、在右边、自动隐藏 → 右下角（和以前一样）。
/// </summary>
public static class TrayPanelPlacement
{
    /// <summary>离屏幕工作区边缘的距离（DIP，乘上缩放后取整）。</summary>
    public const double EdgeMarginDip = 12;

    /// <summary>
    /// 由工作区和屏幕边界的差算出任务栏边。每条边缩进的像素数就是那条边上任务栏的厚度；
    /// 多条边都有缩进时取最厚的那条，全都没有（自动隐藏）时返回 <see cref="TaskbarEdge.None"/>。
    /// </summary>
    public static TaskbarEdge TaskbarEdgeOf(ScreenRect bounds, ScreenRect workingArea)
    {
        var candidates = new (TaskbarEdge Edge, int Inset)[]
        {
            (TaskbarEdge.Top, workingArea.Y - bounds.Y),
            (TaskbarEdge.Left, workingArea.X - bounds.X),
            (TaskbarEdge.Right, bounds.Right - workingArea.Right),
            (TaskbarEdge.Bottom, bounds.Bottom - workingArea.Bottom),
        };
        var best = (Edge: TaskbarEdge.None, Inset: 0);
        foreach (var candidate in candidates)
        {
            if (candidate.Inset > best.Inset) best = candidate;
        }
        return best.Edge;
    }

    /// <summary>
    /// 面板左上角的屏幕坐标（物理像素）。<paramref name="panelWidthDip"/> / <paramref name="panelHeightDip"/> 是面板的 DIP 尺寸，
    /// 乘上 <paramref name="scaling"/> 后按物理像素摆放。
    /// </summary>
    public static (int X, int Y) Place(
        ScreenRect bounds, ScreenRect workingArea, double panelWidthDip, double panelHeightDip, double scaling)
    {
        var s = scaling <= 0 ? 1 : scaling;
        var width = (int)(panelWidthDip * s);
        var height = (int)(panelHeightDip * s);
        var margin = (int)(EdgeMarginDip * s);
        var edge = TaskbarEdgeOf(bounds, workingArea);

        var x = edge == TaskbarEdge.Left
            ? workingArea.X + margin
            : workingArea.Right - width - margin;
        var y = edge == TaskbarEdge.Top
            ? workingArea.Y + margin
            : workingArea.Bottom - height - margin;
        return (Math.Max(workingArea.X, x), Math.Max(workingArea.Y, y));
    }
}
