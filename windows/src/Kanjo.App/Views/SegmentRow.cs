using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Kanjo.App.Views;

/// <summary>分段条（token 条、Agents 页的比例条、分享卡的比例条）里各段从左到右的排法。</summary>
internal static class SegmentRow
{
    /// <summary>
    /// 第 i 个子控件宽 <c>widths[i]</c>，相邻两段空 <paramref name="gap"/>；宽度为 0 的段不占位置、不占空隙。
    /// 每段两端各自对齐到设备像素：交给布局取整的话位置就近取整、宽度向上取整，
    /// 段间的空隙会被吃掉，末段还会伸出条外 1 像素。
    /// </summary>
    public static void Arrange(Panel bar, Size finalSize, IReadOnlyList<double> widths, double gap)
    {
        var scale = LayoutHelper.GetLayoutScale(bar);
        double Snap(double value) => Math.Floor(value * scale + 0.5) / scale;
        var x = 0.0;
        for (var i = 0; i < bar.Children.Count; i++)
        {
            // Arrange 的宽度为负会直接抛异常。
            var width = Math.Max(0, Math.Min(widths[i], finalSize.Width - x));
            if (width <= 0)
            {
                bar.Children[i].Arrange(default);
                continue;
            }
            var left = Snap(x);
            bar.Children[i].Arrange(new Rect(left, 0, Math.Max(0, Snap(x + width) - left), finalSize.Height));
            x += width + gap;
        }
    }
}
