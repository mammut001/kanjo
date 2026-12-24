namespace Kanjo.Core;

/// <summary>侧边详情卡算出来的摆放结果（和输入同一套坐标，y 向下）。</summary>
public readonly record struct SideCardFrame(
    double X, double Y, double Width, double Height, bool NeedsScroll, bool OnLeft);

/// <summary>
/// 面板旁边那张详情卡摆在哪（对应 Mac 的 <c>SideCardPlacement.place</c>，这里换成 y 向下的屏幕坐标）：
/// 优先放面板左侧，放不下放右侧，两侧都放不下就挑空间大的一侧并夹进屏幕；
/// 卡片顶边和那一行的顶边对齐，再夹进屏幕；比屏幕还高就限高并滚动。
/// </summary>
public static class SideCardPlacement
{
    /// <summary>卡片宽度（Mac <c>SideCardController.cardWidth</c>）。</summary>
    public const double CardWidth = 340;

    /// <summary>卡片和面板之间的缝。</summary>
    public const double Gap = 8;

    public static SideCardFrame Place(
        HoverRect row, HoverRect panel, HoverSize card, HoverRect screen, double gap = Gap)
    {
        var needsScroll = card.Height > screen.Height;
        var height = Math.Min(card.Height, screen.Height);
        var width = card.Width;

        var leftX = panel.MinX - gap - width;
        var rightX = panel.MaxX + gap;
        double x;
        bool onLeft;
        if (leftX >= screen.MinX)
        {
            x = leftX;
            onLeft = true;
        }
        else if (rightX + width <= screen.MaxX)
        {
            x = rightX;
            onLeft = false;
        }
        else
        {
            onLeft = panel.MinX - screen.MinX >= screen.MaxX - panel.MaxX;
            x = onLeft ? leftX : rightX;
        }
        x = Math.Max(screen.MinX, Math.Min(x, screen.MaxX - width));
        var y = Math.Max(screen.MinY, Math.Min(row.MinY, screen.MaxY - height));
        return new SideCardFrame(x, y, width, height, needsScroll, onLeft);
    }
}
