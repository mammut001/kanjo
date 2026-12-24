using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// Token 构成条：各段按比例、间距 1pt、整体裁成胶囊（Swift 的 `HStack(spacing: 1)` + `clipShape(Capsule)`）。
/// 段宽用 <see cref="AgentSummary.FittedSegmentWidths"/>（Mac 的 <c>LayoutMath.segmentWidths</c>），每段最少 2pt。
/// </summary>
public sealed class TokenBarControl : Panel
{
    private readonly List<double> _fractions = [];

    public TokenBarControl(IReadOnlyList<(double Fraction, IBrush Color, string Label, string Id)> parts, double height = 4)
    {
        Height = height;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        ClipToBounds = true;
        // 段间的空隙也算在条子上（整条的悬停卡）：没有底色的 Panel 不参与命中测试。
        Background = Brushes.Transparent;
        foreach (var part in parts)
        {
            if (part.Fraction <= 0) continue;
            _fractions.Add(part.Fraction);
            Children.Add(new Border { Background = part.Color, CornerRadius = new CornerRadius(height / 2) });
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsFinite(availableSize.Width) ? availableSize.Width : Metrics.PanelWidth - 40, Height);

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 0) return finalSize;
        var widths = AgentSummary.FittedSegmentWidths(finalSize.Width, _fractions, 1, 2);
        SegmentRow.Arrange(this, finalSize, widths, 1);
        return finalSize;
    }
}
