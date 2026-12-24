using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App;

/// <summary>
/// 按比例填充的细条（无底轨）：宽度 = 可用宽度 × <see cref="Fraction"/>，最小 3pt；比例为 0 时什么都不画。
/// 自绘（不依赖子元素的测量结果），离屏渲染也稳定。
/// </summary>
public sealed class FractionBar : Control
{
    private readonly IBrush _brush;
    private readonly double _height;

    public FractionBar(IBrush brush, double fraction = 0, double height = 3, double minWidth = 3)
    {
        _brush = brush;
        _height = height;
        MinWidth = minWidth;
        Fraction = fraction;
        Height = height;
        HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    public double Fraction { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) && availableSize.Width > 0 ? availableSize.Width : 200;
        return new Size(width, _height);
    }

    /// <summary>
    /// 填充部分的宽度（Mac 的 <c>LayoutMath.barWidth</c>）：比例 ≤ 0 或不是有限数时为 0，
    /// 0 花费 / 0 字节的行不留「幽灵条」；最小 3pt 只给大于 0 的比例。
    /// </summary>
    public static double FilledWidth(double available, double fraction)
    {
        if (!double.IsFinite(available) || available <= 0 || !double.IsFinite(fraction) || fraction <= 0) return 0;
        return Math.Max(available * Math.Min(fraction, 1), Math.Min(3, available));
    }

    public override void Render(DrawingContext context)
    {
        var filled = FilledWidth(Bounds.Width <= 0 ? 200 : Bounds.Width, Fraction);
        if (filled <= 0) return;
        context.DrawRectangle(_brush, null,
            new RoundedRect(new Rect(0, 0, filled, _height), _height / 2));
    }
}

/// <summary>细进度条：浅底轨 + 彩色填充（悬停卡里的 QuotaBar）。</summary>
public sealed class QuotaBar : Control
{
    private readonly double _fraction;
    private readonly IBrush _brush;
    private readonly double _height;

    public QuotaBar(double fraction, IBrush color, double height = 4)
    {
        _fraction = Math.Clamp(fraction, 0, 1);
        _brush = color;
        _height = height;
        Height = height;
        HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) && availableSize.Width > 0 ? availableSize.Width : 200;
        return new Size(width, _height);
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width <= 0 ? 200 : Bounds.Width;
        var radius = _height / 2;
        // 底轨用卡片描边色（1.5:1 以上，能看见轨道本身）。
        context.DrawRectangle(Palette.CardBorder, null,
            new RoundedRect(new Rect(0, 0, width, _height), radius));
        if (_fraction > 0)
        {
            var filled = Math.Max(_height, width * _fraction);
            context.DrawRectangle(_brush, null, new RoundedRect(new Rect(0, 0, filled, _height), radius));
        }
    }
}

/// <summary>
/// 转圈（rescanning / 检查中 / 首次加载）：一段弧。正常运行时旋转（Mac 的 ProgressView），
/// 截图 / headless 测试（<see cref="Motion.Snapshot"/>）静止绘制。
/// </summary>
public sealed class Spinner : Viewbox
{
    private Avalonia.Threading.DispatcherTimer? _timer;

    public Spinner(double size = 10, IBrush? brush = null)
    {
        Width = size;
        Height = size;
        Stretch = Stretch.Uniform;
        var arc = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M6,1.2 A4.8,4.8 0 1 1 1.2,6"),
            Stroke = brush ?? Palette.Secondary,
            StrokeThickness = 1.6,
            StrokeLineCap = PenLineCap.Round,
        };
        Child = arc;
        // 固定 12×12，旋转中心才是圆心；截图里也固定，否则圆弧右下缺一截。
        arc.Width = 12;
        arc.Height = 12;
        if (Motion.Snapshot) return;

        var rotate = new RotateTransform();
        arc.RenderTransform = rotate;
        AttachedToVisualTree += (_, _) =>
        {
            _timer?.Stop();
            _timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _timer.Tick += (_, _) => rotate.Angle = (rotate.Angle + 12) % 360;
            _timer.Start();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _timer?.Stop();
            _timer = null;
        };
    }
}

/// <summary>
/// 分组的骨架（Mac 的 <c>PanelSection</c>）：小号全大写标题在上，内容直接放在页面上（扁平列表）
/// 或放在一层淡底分组里（没有描边）。带描边的 <see cref="Card"/> 只给浮层（悬停卡、弹出层）用。
/// </summary>
public static class Chrome
{
    /// <summary>浮层卡片：圆角、1px 描边、白 / 深灰实底。</summary>
    public static Border Card(Control content, double paddingH = Metrics.RowInset,
        double paddingV = Metrics.CardPaddingV)
    {
        return new Border
        {
            Child = content,
            Background = Palette.CardBackground,
            BorderBrush = Palette.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Metrics.GroupRadius),
            Padding = new Thickness(paddingH, paddingV, paddingH, paddingV),
        };
    }

    /// <summary>悬停卡外观：实底 + 描边 + 阴影 + 圆角 8。</summary>
    public static Control HoverCardChrome(Control content)
    {
        var card = Card(content, paddingH: 14, paddingV: 12);
        var shadow = new Border
        {
            CornerRadius = new CornerRadius(Metrics.GroupRadius + 1),
            Background = new SolidColorBrush(Colors.Black, Palette.IsDark ? 0.32 : 0.14),
            Margin = new Thickness(1, 3, -1, -1),
            IsHitTestVisible = false,
        };
        var stack = new Panel();
        stack.Children.Add(shadow);
        stack.Children.Add(card);
        return stack;
    }

    /// <summary>分组底：一层很淡的填充、圆角 10、没有描边（Mac <c>groupedBackground</c>）。</summary>
    public static Border Group(Control content, double paddingH = Metrics.RowInset,
        double paddingV = Metrics.CardPaddingV) => new()
    {
        Child = content,
        Background = Palette.GroupFill,
        CornerRadius = new CornerRadius(Metrics.GroupRadius),
        Padding = new Thickness(paddingH, paddingV, paddingH, paddingV),
    };

    /// <summary>
    /// 一节的标题行：标题 …… 右侧附加内容。<paramref name="inset"/> 是左右缩进
    /// （分组用 <see cref="Metrics.RowInset"/>，扁平列表用 <see cref="Metrics.ListInset"/>）。
    /// </summary>
    public static Grid SectionHeader(string title, double inset, Control? trailing = null)
    {
        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var label = Ui.SectionTitle(title);
        label.VerticalAlignment = VerticalAlignment.Bottom;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(label, 0);
        titleRow.Children.Add(label);
        if (trailing is not null)
        {
            trailing.VerticalAlignment = VerticalAlignment.Bottom;
            trailing.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(trailing, 1);
            titleRow.Children.Add(trailing);
        }
        titleRow.Margin = new Thickness(inset, 0, inset, 0);
        return titleRow;
    }

    /// <summary>分组节（Mac <c>PanelSection(inset: true)</c>）：标题 + 带内边距的淡底分组。</summary>
    public static Control Section(string title, Control content, Control? trailing = null)
    {
        var box = new StackPanel { Orientation = Orientation.Vertical, Spacing = 6 };
        box.Children.Add(SectionHeader(title, Metrics.RowInset, trailing));
        box.Children.Add(Group(content));
        return box;
    }

    /// <summary>扁平节（Mac <c>PanelSection(flat: true)</c>）：没有分组底色，行直接放在页面上。</summary>
    public static Control FlatSection(string title, Control content, Control? trailing = null)
    {
        var box = new StackPanel { Orientation = Orientation.Vertical, Spacing = 2 };
        var header = SectionHeader(title, Metrics.ListInset, trailing);
        header.Margin = new Thickness(Metrics.ListInset, 0, Metrics.ListInset, 2);
        box.Children.Add(header);
        box.Children.Add(content);
        return box;
    }
}
