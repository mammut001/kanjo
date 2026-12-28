using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Media.Transformation;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>截图模式：页面交出内部内容（不含滚动容器），由面板按整页高度渲染。</summary>
public interface ISnapshotPage
{
    Control SnapshotBody { get; }
}

/// <summary>
/// 数据 / 设置变了但路由没变时，能在原实例里重画的页面。展开的分区、排序、选中项和
/// 滚动位置都留在实例上（对应 Mac 的 <c>@State</c>：刷新保留，导航离开才清掉）。
/// </summary>
public interface IRefreshablePage
{
    /// <summary>用当前数据原地重画；返回 false 表示这个实例已经代表不了当前数据，面板要换一页。</summary>
    bool TryRefresh();
}

/// <summary>
/// 前导内容 + 靠右的尾部内容：放得下就同一行；挤不下但尾部单独一行放得下时换行（仍靠右）。
/// 连单独一行都放不下时保持同一行，由尾部自己处理（胶囊条横向滚动）。
/// </summary>
public sealed class TrailingFitRow : Panel
{
    private readonly Control _leading;
    private readonly Control _trailing;
    private readonly double _gap;
    private readonly double _lineGap;
    private bool _stacked;

    public TrailingFitRow(Control leading, Control trailing, double gap, double lineGap)
    {
        _leading = leading;
        _trailing = trailing;
        _gap = gap;
        _lineGap = lineGap;
        Children.Add(leading);
        Children.Add(trailing);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var unbounded = new Size(double.PositiveInfinity, availableSize.Height);
        _leading.Measure(unbounded);
        _trailing.Measure(unbounded);
        var lead = _leading.DesiredSize;
        var tail = _trailing.DesiredSize;
        var both = lead.Width + _gap + tail.Width;
        _stacked = both > availableSize.Width && tail.Width <= availableSize.Width;
        if (_stacked)
            return new Size(Math.Max(lead.Width, tail.Width), lead.Height + _lineGap + tail.Height);

        if (both > availableSize.Width)
        {
            // 尾部按剩下的宽度再量一次，让它知道自己的视口。
            _trailing.Measure(new Size(Math.Max(0, availableSize.Width - lead.Width - _gap), availableSize.Height));
            tail = _trailing.DesiredSize;
            both = Math.Min(availableSize.Width, lead.Width + _gap + tail.Width);
        }
        return new Size(both, Math.Max(lead.Height, tail.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var lead = _leading.DesiredSize;
        var tail = _trailing.DesiredSize;
        var room = _stacked ? finalSize.Width : Math.Max(0, finalSize.Width - lead.Width - _gap);
        var tailWidth = Math.Min(tail.Width, room);
        var x = finalSize.Width - tailWidth;
        if (_stacked)
        {
            _leading.Arrange(new Rect(0, 0, Math.Min(lead.Width, finalSize.Width), lead.Height));
            _trailing.Arrange(new Rect(x, lead.Height + _lineGap, tailWidth, tail.Height));
        }
        else
        {
            _leading.Arrange(new Rect(0, (finalSize.Height - lead.Height) / 2, lead.Width, lead.Height));
            _trailing.Arrange(new Rect(x, (finalSize.Height - tail.Height) / 2, tailWidth, tail.Height));
        }
        return finalSize;
    }
}

/// <summary>
/// 范围选择器（Mac <c>RangePicker</c>）：All · Today · 7d · 30d · Last week · Since reset · Cycle。
/// 紧凑的小胶囊：9.5pt，外圈前景色 6%，选中项一层 13% + 半粗正文色，没有描边和强调色；
/// 不可用的范围是禁用色文字、不可点。
///
/// 和 Mac 的 <c>fixedSize</c> 一样按内容收窄、整条靠右。某种语言放不下时横向滚动
/// （滚动条隐藏），并把选中项滚进视口。
/// </summary>
public sealed class RangePicker : Border
{
    private const double ChipFontSize = 9.5;
    private const double TrackAlpha = 0.06;

    private readonly ScrollViewer _scroller;
    private Border? _selected;
    private bool _scrolledToSelected;

    public RangePicker(string rangeRaw, TimeRange effective, bool resetAvailable, bool cycleAvailable,
        Action<string> onChange)
    {
        Padding = new Thickness(1.5);
        CornerRadius = new CornerRadius(11);
        Background = Palette.Tint(TrackAlpha);
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Center;

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var range in TimeRanges.All)
        {
            var selected = range == effective;
            var label = Ui.Text(range.ShortLabel(), ChipFontSize,
                selected ? FontWeight.SemiBold : FontWeight.Normal,
                selected ? Palette.Foreground : Palette.Secondary, maxLines: 1);
            label.TextWrapping = TextWrapping.NoWrap;
            var chip = new Pressable
            {
                Selected = selected,
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(4, 2.5),
                Background = selected ? Palette.Tint(0.13) : Brushes.Transparent,
                Child = label,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var unavailable = Unavailable(range, resetAvailable, cycleAvailable);
            if (unavailable is not null)
            {
                label.Foreground = Palette.Disabled;
                ToolTip.SetTip(chip, unavailable);
            }
            else
            {
                ToolTip.SetTip(chip, range.LongLabel());
                chip.Press = () => onChange(range.RawValue());
                chip.PointerReleased += (_, e) =>
                {
                    if (PointerClick.Released(chip, e)) chip.Press();
                };
                chip.PointerEntered += (_, _) =>
                {
                    if (!selected) chip.Background = Palette.RowHover;
                };
                chip.PointerExited += (_, _) =>
                {
                    if (!selected) chip.Background = Brushes.Transparent;
                };
            }
            if (selected) _selected = chip;
            row.Children.Add(chip);
        }

        // ScrollViewer 明确 Stretch + 左对齐内容：视口跟父级宽度走（不按内容撑宽），
        // 内容更宽时出现横向滚动（滚动条隐藏，滚轮 / 触摸板 / 拖动都能挪）。
        _scroller = new ScrollViewer
        {
            Content = row,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            IsScrollChainingEnabled = false,
            MinWidth = 0,
        };

        // 视口右缘的淡出：内容还有没滚出来的部分时，最后一个胶囊是「渐隐」而不是
        // 「被切掉半个词」。起止色取胶囊底混在页面底色上的颜色，深色模式也不会露出一条浅色。
        var fill = Palette.Blend(Palette.ForegroundColor, Palette.BackgroundColor, TrackAlpha);
        var fade = new Border
        {
            Width = 18,
            HorizontalAlignment = HorizontalAlignment.Right,
            IsHitTestVisible = false,
            IsVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0, fill.R, fill.G, fill.B), 0),
                    new GradientStop(fill, 1),
                },
            },
        };
        void UpdateFade()
        {
            var more = Math.Max(0, _scroller.Extent.Width - _scroller.Viewport.Width);
            fade.IsVisible = more > 0.5 && _scroller.Offset.X < more - 0.5;
        }
        _scroller.ScrollChanged += (_, _) =>
        {
            UpdateFade();
            ScrollSelectedIntoView();
        };
        _scroller.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ExtentProperty || e.Property == ScrollViewer.ViewportProperty)
                UpdateFade();
        };
        _scroller.SizeChanged += (_, _) => ScrollSelectedIntoView();

        Child = new Panel { Children = { _scroller, fade } };
    }

    /// <summary>测试 / 调试用：胶囊那一行的横向滚动条（内容放不下时可滚到最后一个）。</summary>
    public ScrollViewer? PillsScroller => _scroller;

    /// <summary>只自动滚一次，避免和用户之后的滚动抢位置。</summary>
    private void ScrollSelectedIntoView()
    {
        if (_scrolledToSelected || _selected is null) return;
        if (_scroller.Viewport.Width <= 1 || _selected.Bounds.Width <= 1) return;
        var x = _selected.Bounds.X;
        var right = x + _selected.Bounds.Width;
        var max = Math.Max(0, _scroller.Extent.Width - _scroller.Viewport.Width);
        var offset = _scroller.Offset.X;
        var viewRight = offset + _scroller.Viewport.Width;
        _scrolledToSelected = true;
        if (x >= offset - 0.5 && right <= viewRight + 0.5) return;
        var target = right > viewRight ? right - _scroller.Viewport.Width : x;
        target = Math.Clamp(target, 0, max);
        if (Math.Abs(target - offset) > 0.5)
            _scroller.Offset = new Vector(target, _scroller.Offset.Y);
    }

    private static string? Unavailable(TimeRange r, bool resetAvailable, bool cycleAvailable)
    {
        if (r == TimeRange.SinceReset && !resetAvailable) return L10n.Tr("timerange.tooltip.no_reset_info");
        if (r == TimeRange.BillingCycle && !cycleAvailable) return L10n.Tr("timerange.tooltip.no_subscription_info");
        return null;
    }
}

/// <summary>
/// 自选日期（Mac <c>CustomRangeButton</c> / <c>CustomRangeRow</c>）的几个控件。
/// 存储值和胶囊条共用 <see cref="SettingsKeys.TimeRange"/>，所以切换只写这一个键（再记住 <see cref="SettingsKeys.LastCustomRange"/>）。
/// </summary>
public static class CustomRangeControls
{
    /// <summary>切到这一段自选日期（只写当前范围）。日历按钮用它（Mac 的 <c>CustomRangeButton</c> 同样不记上次的值）。</summary>
    public static void Select(AppSettings settings, CustomRange range) =>
        settings.Set(SettingsKeys.TimeRange, range.Raw);

    /// <summary>在 From / To 框里改了日期：写当前范围，并记住这一段（下次点日历按钮时沿用，Mac 的 <c>lastCustomRaw</c>）。</summary>
    public static void Edit(AppSettings settings, CustomRange range)
    {
        Select(settings, range);
        settings.Set(SettingsKeys.LastCustomRange, range.Raw);
    }

    /// <summary>自选日期的 From / To 一行，改动写进范围设置并通知页面刷新（Mac <c>CustomRangeRow</c>）。</summary>
    public static Control Fields(AppSettings settings, CustomRange custom, Action changed) =>
        new CustomRangeFields(custom, next =>
        {
            Edit(settings, next);
            changed();
        }) { Margin = new Thickness(0, 4, 0, 0) };

    /// <summary>
    /// 日历按钮：不在自选时点它，用上次的自选日期（没有就是最近 30 天）；已经在自选时点它不动。
    /// 只有图标，tooltip 和无障碍名称都是 <c>timerange.custom</c>。
    /// </summary>
    public static Clickable CalendarButton(AppSettings settings, UsageReport report, TimeRange effective, Action changed)
    {
        var selected = effective == TimeRange.Custom;
        var tip = L10n.Tr("timerange.custom");
        var glyph = Icons.Calendar(11, selected ? Palette.Foreground : Palette.Secondary);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var face = new Border
        {
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(7, 4),
            Background = Palette.Tint(selected ? 0.16 : 0.05),
            Child = glyph,
        };
        var button = new Clickable(face, () =>
        {
            if (selected) return;
            var range = CustomRange.Parse(settings.Str(SettingsKeys.LastCustomRange, SettingsDefaults.LastCustomRange))
                        ?? CustomRange.RecentMonth(report);
            Select(settings, range);
            changed();
        }, tip, radius: 11)
        {
            VerticalAlignment = VerticalAlignment.Center,
            HoverBrush = Palette.Tint(0.07),
            PressedBrush = Palette.Tint(0.12),
        };
        AutomationProperties.SetName(button, tip);
        return button;
    }
}

/// <summary>
/// 起止两个日期框，两端都含（Mac <c>CustomRangeFields</c>）：「From 〔日期〕 – To 〔日期〕」，一行放下、不折行。
/// 日期框是紧凑的数字短日期（应用语言），From / To 只作为无障碍名称，不画出来（Mac 的 <c>labelsHidden()</c>）。
/// 改起点时终点不会早于它，改终点时起点不会晚于它（<see cref="CustomRange.WithFirst"/> / <see cref="CustomRange.WithLast"/>）。
/// 日期按报告时区的公历日处理，日期框本身只存一个零偏移的日期。
/// </summary>
public sealed class CustomRangeFields : StackPanel
{
    public CustomRangeFields(CustomRange range, Action<CustomRange> onChange)
    {
        Orientation = Orientation.Horizontal;
        Spacing = 5;
        Children.Add(Field(L10n.Tr("timerange.custom.from"), range.First, day => onChange(range.WithFirst(day))));
        var dash = Ui.Text("–", 11, null, Palette.Secondary, maxLines: 1);
        dash.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(dash);
        Children.Add(Field(L10n.Tr("timerange.custom.to"), range.Last, day => onChange(range.WithLast(day))));
    }

    private static Control Field(string label, string day, Action<string> set)
    {
        var picker = DatePickerCulture.Create(L10n.CurrentLanguage, label, DayValue(day));
        // 先写初值（Create 里已经写好）再挂事件；挂到树上时控件可能重新解析自己的文字并再次报告同一天，
        // 那不是用户改动，所以只有真的换了一天才回调（否则会把当前范围当成「改过」写进设置）。
        picker.SelectedDateChanged += (_, _) =>
        {
            if (picker.SelectedDate is not { } date) return;
            var next = date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (next == day) return;
            set(next);
        };
        picker.VerticalAlignment = VerticalAlignment.Center;
        return picker;
    }

    private static DateTime? DayValue(string day)
    {
        var parsed = ReportDates.ParseDay(day);
        return parsed is { } d ? d.ToDateTime(TimeOnly.MinValue) : null;
    }
}

/// <summary>范围说明行：caption 字号、次要色、可折行。</summary>
public sealed class RangeCaptionLine : Grid
{
    public RangeCaptionLine(RangeCaptionResult caption)
    {
        // 「图标 | 文字」两列：文字那列有确定的宽度才能折行（横向 StackPanel 给的是无限宽）。
        ColumnDefinitions = new ColumnDefinitions("Auto,*");
        ColumnSpacing = 4;
        VerticalAlignment = VerticalAlignment.Center;
        var icon = Icons.Calendar(10, Palette.Secondary);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 0, 0);
        Children.Add(icon);
        var text = Ui.Text(caption.Text, 10.5, null, Palette.Secondary, wrap: true);
        Grid.SetColumn(text, 1);
        Children.Add(text);
        if (!string.IsNullOrEmpty(caption.Help)) ToolTip.SetTip(this, caption.Help);
    }
}

/// <summary>
/// 8 周燃烧热力条：每格一周（周一到周日）。
/// 每格按那周各 agent 的 cost 份额纵向分成最多 3 段色带（上到下按 cost 降序，份额 &lt; 10% 的并进最大那段），
/// 段间不留缝；整格深浅按该周花费 / 8 周最大周花费分 5 档（opacity 作用在整格上），0 档是中性底。
/// </summary>
public sealed class HeatStripView : StackPanel
{
    /// <summary>档位 1…4 的不透明度；0 档用中性 8% 底色。</summary>
    private static readonly double[] Opacities = [0, 0.3, 0.52, 0.76, 1];

    public const double DefaultCellWidth = 8;
    public const double DefaultCellHeight = 16;
    public const double DefaultSpacing = 2;

    public HeatStripView(
        IReadOnlyList<WeekCost> weeks,
        string currency = "USD",
        IReadOnlyDictionary<string, string>? agentLabels = null,
        double cellWidth = DefaultCellWidth,
        double cellHeight = DefaultCellHeight,
        double radius = 2,
        double spacing = DefaultSpacing,
        string? idPrefix = null)
    {
        Orientation = Orientation.Horizontal;
        Spacing = spacing;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Center;

        var labels = agentLabels ?? new Dictionary<string, string>();
        var peak = weeks.Count == 0 ? 0 : weeks.Max(w => w.Cost);
        for (var i = 0; i < weeks.Count; i++)
        {
            var cell = Cell(weeks[i], HeatStrip.Level(weeks[i].Cost, peak), cellWidth, cellHeight, radius,
                currency, labels);
            // 每一格都有悬停卡（和 Mac 一样），不再另挂 tooltip。
            var week = weeks[i];
            var copy = labels;
            HoverLayer.Attach(cell, $"{idPrefix ?? "heat"}:{i}",
                () => HoverCards.AgentRows(HeatStrip.WeekLabel(week.Start), null, week.Cost, week.Tokens,
                    currency, HoverCardRowBuilder.AgentRows(week.RankedWithTokens.Select(t =>
                        (t.Agent, copy.GetValueOrDefault(t.Agent) ?? AgentColors.Label(t.Agent), t.Cost,
                            t.Tokens)))));
            Children.Add(cell);
        }
    }

    /// <summary>整条宽度（行里用来给悬停按钮留位置）。</summary>
    public static double WidthFor(int weeks, double cellWidth = DefaultCellWidth, double spacing = DefaultSpacing) =>
        weeks * cellWidth + Math.Max(weeks - 1, 0) * spacing;

    private static Control Cell(WeekCost week, int level, double width, double height, double radius,
        string currency, IReadOnlyDictionary<string, string> labels)
    {
        var segments = HeatStrip.Segments(week);
        var shape = new HeatStripCell(
            level <= 0 || segments.Count == 0
                ? null
                : segments.Select(s => (Palette.AgentColor(s.Agent), s.Share)).ToList(),
            Opacities[Math.Clamp(level, 0, Opacities.Length - 1)],
            width, height, radius);

        AutomationProperties.SetHelpText(shape, TooltipBuilder.WeekTooltip(
            HeatStrip.WeekLabel(week.Start), week.Cost, week.Tokens, week.ByAgent, week.ByAgentTokens,
            labels, currency));
        return shape;
    }
}

/// <summary>
/// 热力条的一格：按 Swift 的 ZStack(alignment: .top) 叠色带 —— 第 i 段矩形高度 = 该段与上方各段份额之和，
/// 从下往上画（后面的盖住前面的），整格最后裁成圆角并按档位透明度绘制。
/// 直接自绘（而不是摆子控件）：Avalonia 的 Panel 里子矩形都铺在顶部，会互相覆盖出错误的颜色。
/// </summary>
public sealed class HeatStripCell : Control
{
    private readonly IReadOnlyList<(Color Color, double Share)>? _bands;
    private readonly double _opacity;
    private readonly double _radius;

    public HeatStripCell(IReadOnlyList<(Color Color, double Share)>? bands, double opacity,
        double width, double height, double radius)
    {
        _bands = bands;
        _opacity = bands is null ? 1 : opacity;
        _radius = radius;
        Width = width;
        Height = height;
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0) return;

        if (_bands is not { Count: > 0 } bands)
        {
            context.DrawRectangle(Palette.HeatEmpty, null,
                new RoundedRect(new Rect(0, 0, width, height), _radius));
            return;
        }

        // 份额换算成累计高度（第 i 段到顶部的距离），再从下往上把每段的可见区域填满。
        // 颜色提前和面板底色混合（等价于 Swift 的 compositingGroup + opacity）：
        // 自绘时逐块 PushOpacity 会和下面的色带叠加，颜色会明显变暗变脏。
        var background = ((ISolidColorBrush)Palette.PanelBackground).Color;
        var cumulative = 0.0;
        var heights = new double[bands.Count];
        for (var i = 0; i < bands.Count; i++)
        {
            cumulative += bands[i].Share;
            heights[i] = i == bands.Count - 1 ? height : height * cumulative;
        }
        using (context.PushClip(new RoundedRect(new Rect(0, 0, width, height), _radius)))
        {
            for (var i = bands.Count - 1; i >= 0; i--)
            {
                var top = i > 0 ? heights[i - 1] : 0;
                var bottom = heights[i];
                var color = Blend(bands[i].Color, background, _opacity);
                context.DrawRectangle(new SolidColorBrush(color), null,
                    new Rect(0, top, width, Math.Max(bottom - top, 0.5)));
            }
        }
    }

    /// <summary>把颜色按不透明度压到底色上（和 Swift 的 group opacity 结果一致）。</summary>
    private static Color Blend(Color color, Color background, double opacity)
    {
        byte Channel(byte fg, byte bg) =>
            (byte)Math.Clamp(Math.Round(fg * opacity + bg * (1 - opacity)), 0, 255);
        return Color.FromRgb(Channel(color.R, background.R), Channel(color.G, background.G),
            Channel(color.B, background.B));
    }
}

/// <summary>
/// 单行、中部省略的文字（Swift 的 `truncationMode(.middle)`）。Avalonia 的 TextTrimming 只有尾部省略，
/// 所以这里按可用宽度二分出「前缀…后缀」再自绘。
/// </summary>
public sealed class MiddleTruncatedText : Control
{
    private const string Ellipsis = "\u2026";

    private readonly string _text;
    private readonly double _size;
    private readonly IBrush _foreground;
    private readonly FontFamily _family;
    private string? _fitted;
    private double _fittedWidth = -1;

    public MiddleTruncatedText(string text, double size, IBrush? foreground = null,
        FontFamily? family = null, FontWeight? weight = null)
    {
        _text = text;
        _size = size;
        _foreground = foreground ?? Palette.Foreground;
        _family = family ?? Type.Mono;
        FontWeight = weight ?? FontWeight.Normal;
    }

    public FontWeight FontWeight { get; }

    /// <summary>完整文字（画出来的可能中间省略了）。</summary>
    public string Text => _text;

    protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer() =>
        new DrawnTextPeer(this, () => _text);

    public TextDecorationCollection? TextDecorations { get; set; }

    /// <summary>
    /// 同一行里还有界面字体的文字时打开：行高按 <see cref="Ui.Text"/> 的算法，
    /// 基线对到同字号界面字体的基线上（等宽字体自己的基线偏高）。
    /// </summary>
    public bool UiBaseline { get; init; }

    private double LineHeight => Math.Round(_size * (UiBaseline ? 1.35 : 1.2), 1);

    /// <summary>画字时的竖直偏移。</summary>
    private double TextTop(TextLayout layout)
    {
        if (!UiBaseline) return Math.Max((Bounds.Height - layout.Height) / 2, 0);
        var reference = new TextLayout("0", new Typeface(Type.Font), _size, _foreground, lineHeight: LineHeight);
        return (Bounds.Height - LineHeight) / 2 + reference.TextLines[0].Baseline - layout.TextLines[0].Baseline;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var full = Type.MeasureWidth(_text, _size, FontWeight, _family);
        var width = double.IsFinite(availableSize.Width) && availableSize.Width > 0
            ? Math.Min(full, availableSize.Width)
            : full;
        return new Size(width, LineHeight);
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        if (width <= 0 || _text.Length == 0) return;

        if (_fitted is null || Math.Abs(_fittedWidth - width) > 0.5)
        {
            _fitted = Fit(width);
            _fittedWidth = width;
        }
        if (_fitted.Length == 0) return;

        var layout = new TextLayout(_fitted,
            new Typeface(_family, FontStyle.Normal, FontWeight), _size, _foreground,
            TextAlignment.Left, TextWrapping.NoWrap, TextTrimming.None,
            maxWidth: double.PositiveInfinity, maxHeight: UiBaseline ? double.PositiveInfinity : LineHeight);
        using (context.PushTransform(Matrix.CreateTranslation(0, TextTop(layout))))
        {
            layout.Draw(context, new Point(0, 0));
            if (TextDecorations is { Count: > 0 })
            {
                var pen = new Pen(_foreground, Math.Max(_size / 14, 0.8));
                context.DrawLine(pen, new Point(0, layout.Height * 0.62),
                    new Point(layout.Width, layout.Height * 0.62));
            }
        }
    }

    /// <summary>能塞进 <paramref name="width"/> 的最长「前段…后段」。</summary>
    private string Fit(double width)
    {
        double Measure(string s) => Type.MeasureWidth(s, _size, FontWeight, _family);
        if (Measure(_text) <= width) return _text;

        var best = Ellipsis;
        // 二分保留的总字符数，再按 2:1 分给前段和后段（后缀更重要：路径尾部是文件名/目录名）。
        var lo = 0;
        var hi = _text.Length;
        while (lo <= hi)
        {
            var keep = (lo + hi) / 2;
            var head = Math.Max(keep - keep / 3, 0);
            var tail = keep - head;
            var candidate = _text[..head] + Ellipsis + _text[(_text.Length - tail)..];
            if (Measure(candidate) <= width)
            {
                best = candidate;
                lo = keep + 1;
            }
            else
            {
                hi = keep - 1;
            }
        }
        return best;
    }
}

/// <summary>
/// 一行左对齐的内容（Mac 的 HStack + lineLimit(1)）：<c>flexible</c> 那个子控件在放不下时缩短
/// （尾部 / 中部省略），其它子控件保持原宽。横向 StackPanel 量子控件时给无限宽，省略号永远不会出现。
/// </summary>
public sealed class ShrinkRow : Panel
{
    private readonly double _spacing;
    private readonly Control _flexible;

    /// <param name="children">按显示顺序排列，里面要包含 <paramref name="flexible"/>。</param>
    public ShrinkRow(double spacing, Control flexible, IEnumerable<Control> children)
    {
        _spacing = spacing;
        _flexible = flexible;
        Children.AddRange(children);
    }

    private double OthersWidth()
    {
        var width = 0.0;
        var count = 0;
        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            // 空面板（没有色点时）不占间距。
            if (!ReferenceEquals(child, _flexible) && child.DesiredSize.Width <= 0) continue;
            count++;
            if (!ReferenceEquals(child, _flexible)) width += child.DesiredSize.Width;
        }
        return width + _spacing * Math.Max(count - 1, 0);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var height = 0.0;
        foreach (var child in Children)
        {
            if (ReferenceEquals(child, _flexible)) continue;
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        var others = OthersWidth();
        var room = double.IsFinite(availableSize.Width)
            ? Math.Max(availableSize.Width - others, 0)
            : double.PositiveInfinity;
        _flexible.Measure(new Size(room, availableSize.Height));
        height = Math.Max(height, _flexible.DesiredSize.Height);
        var total = others + _flexible.DesiredSize.Width;
        return new Size(double.IsFinite(availableSize.Width) ? Math.Min(total, availableSize.Width) : total,
            height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var room = Math.Max(finalSize.Width - OthersWidth(), 0);
        var x = 0.0;
        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            var flexible = ReferenceEquals(child, _flexible);
            if (!flexible && child.DesiredSize.Width <= 0) continue;
            var width = flexible ? Math.Min(child.DesiredSize.Width, room) : child.DesiredSize.Width;
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width + _spacing;
        }
        return finalSize;
    }
}

/// <summary>
/// 整行按钮的手感（Mac 的 <c>RowButtonStyle</c>）：悬停放大到 1.01，按下缩到 0.98。
/// </summary>
public static class RowScale
{
    public const double Hover = 1.01;
    public const double Pressed = 0.98;

    /// <param name="includeHandled">
    /// 控件自己把按下 / 松开标成已处理时（<see cref="Clickable"/>）要设 true；
    /// 行里还套着别的按钮时设 false，点那些按钮不让整行缩。
    /// </param>
    /// <param name="changed">状态变了（悬停、按下）时再通知一次，给行自己换底色和阴影。</param>
    /// <param name="highlighted">外部强制高亮（钉住详情卡的行）：没有悬停时也保持放大。</param>
    public static void Attach(Control target, bool includeHandled, Action<bool, bool>? changed = null,
        bool highlighted = false)
    {
        var hovered = false;
        var pressed = false;
        target.RenderTransform = TransformOperations.Parse(highlighted ? "scale(1.01)" : "scale(1)");
        if (!Motion.Snapshot)
        {
            target.Transitions ??= new Avalonia.Animation.Transitions();
            target.Transitions.Add(new Avalonia.Animation.TransformOperationsTransition
            {
                Property = Visual.RenderTransformProperty,
                Duration = TimeSpan.FromMilliseconds(100),
                Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
            });
        }

        void Update()
        {
            target.RenderTransform = TransformOperations.Parse(
                pressed ? "scale(0.98)" : hovered || highlighted ? "scale(1.01)" : "scale(1)");
            changed?.Invoke(hovered, pressed);
        }

        target.PointerEntered += (_, _) =>
        {
            hovered = true;
            Update();
        };
        target.PointerExited += (_, _) =>
        {
            hovered = false;
            pressed = false;
            Update();
        };
        target.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(target).Properties.IsLeftButtonPressed) return;
            pressed = true;
            Update();
        }, RoutingStrategies.Bubble, includeHandled);
        target.AddHandler(InputElement.PointerReleasedEvent, (_, _) =>
        {
            if (!pressed) return;
            pressed = false;
            Update();
        }, RoutingStrategies.Bubble, includeHandled);
    }
}

/// <summary>
/// 总览的马赛克：每个项目一块，面积 = 花费，颜色 = 主力 agent（全饱和）。
/// 布局与合并逻辑在 <see cref="MosaicLayout"/>（Core），这里只负责画。
/// </summary>
public sealed class MosaicView : Panel
{
    /// <summary>悬停项目块时盖的白色蒙层（Mac MosaicWash）。</summary>
    public const double HoverWashOpacity = 0.18;

    public MosaicView(IReadOnlyList<Project> projects, double width, string currency = "USD",
        IReadOnlyDictionary<string, string>? agentLabels = null, Action<Project>? onSelect = null)
    {
        Width = width;
        Height = MosaicLayout.DefaultHeight;
        ClipToBounds = false;
        _ = agentLabels;

        var tiles = MosaicLayout.Build(projects, width);
        // 悬停卡按花费名次编号（和 Mac 一样）。
        var ranked = tiles.OrderByDescending(t => t.Cost).Select(t => t.Id).ToList();
        foreach (var tile in tiles)
        {
            Children.Add(TileView(tile, currency, ranked.IndexOf(tile.Id), onSelect));
        }
    }

    private static Control TileView(MosaicLayout.Tile tile, string currency, int rank, Action<Project>? onSelect)
    {
        // 色块用 agent 的全饱和色；合并块是中性灰。
        var color = tile.AgentKey is { } agent
            ? Palette.AgentColor(agent)
            : ((ISolidColorBrush)Palette.Neutral).Color;

        var layers = new Panel();
        Border? wash = null;
        if (tile.Project is not null)
        {
            wash = new Border { Background = Brushes.White, Opacity = 0, IsHitTestVisible = false };
            if (!Motion.Snapshot)
            {
                wash.Transitions = new Avalonia.Animation.Transitions
                {
                    new Avalonia.Animation.DoubleTransition
                    {
                        Property = OpacityProperty,
                        Duration = TimeSpan.FromMilliseconds(120),
                        Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
                    },
                };
            }
            layers.Children.Add(wash);
        }
        if (Label(tile, currency) is { } label) layers.Children.Add(label);

        var shape = new Border
        {
            CornerRadius = new CornerRadius((double)MosaicLayout.CornerRadius),
            Background = new SolidColorBrush(color),
            ClipToBounds = true,
            Child = layers,
        };

        // 只有项目块可点（打开项目详情）；光标仍是箭头（Windows 只在链接上用手型）。
        Control view = shape;
        if (tile.Project is { } project && onSelect is not null)
        {
            view = new Clickable(shape, () => onSelect(project), radius: MosaicLayout.CornerRadius,
                hoverFill: false);
        }
        view.Width = tile.Rect.Width;
        view.Height = tile.Rect.Height;
        view.Margin = new Thickness(tile.Rect.X, tile.Rect.Y, 0, 0);
        view.HorizontalAlignment = HorizontalAlignment.Left;
        view.VerticalAlignment = VerticalAlignment.Top;
        if (wash is not null)
        {
            view.PointerEntered += (_, _) => wash.Opacity = HoverWashOpacity;
            view.PointerExited += (_, _) => wash.Opacity = 0;
        }

        // Mac：.accessibilityLabel(tile.help)。小块里放不下文字，名称不能靠画出来的字。
        AutomationProperties.SetName(view, tile.Tooltip(currency));
        HoverLayer.Attach(view, $"overview:tile:{rank}", () => HoverCards.Mosaic(tile, color, currency));
        return view;
    }

    /// <summary>
    /// 方块左上角的名字和金额。规则（绝不截断、不出现省略号）：
    /// 宽 ≥ 72 且高 ≥ 40：名字 + 金额；宽 ≥ 72 但高 &lt; 40：只画名字；更小：什么都不画。
    /// 和 Mac 一样：11 号半粗名字、10 号金额、92% 白字加一层淡黑阴影。
    /// </summary>
    private static Control? Label(MosaicLayout.Tile tile, string currency)
    {
        var amount = Fmt.Money(tile.Cost, currency);
        var fit = MosaicLayout.FitLabel(
            tile.Names, amount, tile.Rect.Width, tile.Rect.Height,
            s => Type.MeasureWidth(s, 11, FontWeight.SemiBold),
            s => Type.MeasureWidth(s, 10, FontWeight.Normal));
        if (fit.Name is null) return null;

        var ink = new SolidColorBrush(Colors.White, 0.92);

        var box = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 1,
            Margin = new Thickness(6, 5, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black, Opacity = 0.25, BlurRadius = 1, OffsetX = 0, OffsetY = 0.5,
            },
        };
        box.Children.Add(Ui.Text(fit.Name, 11, FontWeight.SemiBold, ink));
        if (fit.ShowAmount)
        {
            box.Children.Add(Ui.Text(amount, 10, FontWeight.Normal, ink));
        }
        return box;
    }
}
