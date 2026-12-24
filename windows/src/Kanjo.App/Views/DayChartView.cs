using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// by_day 时间线（DayChart.swift）：每个活跃日一根柱，x 轴是真实时间（空白日自然留空）。
/// 悬停显示当天金额与 token（其他柱子变淡），0.35 秒后浮出按 agent 的悬停卡。
/// 轴：左侧 3 档金额网格线，下方约 4 个日期标签。一天数据都没有时只写「No daily data.」。
/// </summary>
public sealed class DayChartView : Panel
{
    private const double ChartHeight = 110;
    private const double AxisLabelHeight = 12;
    private const double MinYAxisWidth = 30;
    private const int YTicks = 3;

    /// <summary>柱宽占一天那一格的比例（Swift Charts 的自动宽度：随天数变化）。</summary>
    private const double BarFill = 0.8;

    /// <summary>离柱子中心多远（按天）还算指着这一天：和 Mac 一样 ±0.6 天。</summary>
    private const double HitDays = 0.6;

    public sealed record DayPoint(string Day, DateOnly Date, double Cost, long Tokens,
        IReadOnlyDictionary<string, double>? ByAgent, IReadOnlyDictionary<string, long>? ByAgentTokens);

    private readonly List<DayPoint> _points;
    private readonly string _currency;
    private readonly IReadOnlyDictionary<string, string> _labels;
    private readonly string _pinnedId;
    private readonly TextBlock _summaryText;
    private readonly BarArea? _area;

    public DayChartView(IReadOnlyList<DayCost> days, string currency, IBrush color,
        IReadOnlyDictionary<string, string> labels, string? pinnedId = null)
    {
        _currency = currency;
        _labels = labels;
        _pinnedId = pinnedId ?? "";
        _points = days
            .Select(d => ReportDates.ParseDay(d.Day) is { } date
                ? new DayPoint(d.Day, date, d.Cost, d.Tokens, d.ByAgent?.ToDictionary(), d.ByAgentTokens?.ToDictionary())
                : null)
            .Where(p => p is not null)
            .Select(p => p!)
            .OrderBy(p => p.Date)
            .ToList();

        var box = Ui.V(6);
        _summaryText = Ui.Text("", 10.5);
        box.Children.Add(_summaryText);
        if (_points.Count == 0)
        {
            box.Children.Add(Ui.Text(L10n.Tr("chart.no_data"), 11, null, Palette.Secondary));
        }
        else
        {
            _area = new BarArea(_points, color, this) { Height = ChartHeight };
            box.Children.Add(_area);
        }
        Children.Add(box);
        UpdateSummary(null);
    }

    public IReadOnlyList<DayPoint> Points => _points;

    /// <summary>某一天的悬停卡 id（Mac：<c>"\(pinnedId ?? "day"):\(day)"</c>）。</summary>
    public string CardId(string day) => $"{(_pinnedId.Length > 0 ? _pinnedId : "day")}:{day}";

    private void UpdateSummary(DayPoint? highlight)
    {
        var runs = _summaryText.Inlines!;
        runs.Clear();
        if (highlight is { } h)
        {
            // Mac：指着某一天时，金额那一段是半粗。
            _summaryText.Text = null;
            runs.Add(new Run($"{Fmt.Day(h.Day)} · "));
            runs.Add(new Run(Fmt.Money(h.Cost, _currency)) { FontWeight = FontWeight.SemiBold });
            runs.Add(new Run(" · " + L10n.TrL(null, "overview.tokens_count", Fmt.Tokens(h.Tokens))));
            _summaryText.Foreground = Palette.Foreground;
            if (_area is not null) _area.Highlight = h;
            return;
        }
        _summaryText.Text = _points.Count == 1
            ? L10n.TrL(null, "chart.active_day.singular", _points.Count)
            : L10n.TrL(null, "chart.active_day.plural", _points.Count);
        _summaryText.Foreground = Palette.Secondary;
        if (_area is not null) _area.Highlight = null;
    }

    /// <summary>`--route` 里固定的悬停卡：高亮最近一个有花费的柱子并展开卡片。</summary>
    public void PinHover()
    {
        if (_area is null) return;
        var point = _points.LastOrDefault(p => p.Cost > 0 || p.Tokens > 0) ?? _points[^1];
        UpdateSummary(point);
        _area.ShowCard(point);
    }

    /// <summary>柱子区域：底层自绘网格 / 柱子 / 竖线，上层是悬停卡的透明锚点。</summary>
    private sealed class BarArea : Panel
    {
        private readonly List<DayPoint> _points;
        private readonly DayChartView _owner;
        private readonly Surface _surface;
        private readonly Dictionary<Control, DayPoint> _anchors = [];
        private readonly double _yAxisWidth;
        private DayPoint? _highlight;

        public BarArea(List<DayPoint> points, IBrush color, DayChartView owner)
        {
            _points = points;
            _owner = owner;
            ClipToBounds = false;
            // 没有底色的 Panel 不参与命中测试（画图层又关掉了命中），鼠标事件就永远到不了这里。
            Background = Brushes.Transparent;
            _yAxisWidth = Math.Max(MinYAxisWidth, Math.Ceiling(AxisLabelWidth()) + 6);
            _surface = new Surface(this, color);
            Children.Add(_surface);
            // 每个活跃日一列透明锚点：0.35 秒延迟、移开收起都交给 HoverLayer。
            // 各天是同一组（Mac 的 carded）：换到另一天时旧卡留到新卡出来，离开图表马上收。
            var days = new HoverCardOptions(Group: $"days:{owner._pinnedId}");
            foreach (var point in points)
            {
                var anchor = new Border { Background = Brushes.Transparent };
                _anchors[anchor] = point;
                Children.Add(anchor);
                HoverLayer.Attach(anchor, owner.CardId(point.Day), () => Card(point), days);
                AutomationProperties.SetHelpText(anchor, TooltipBuilder.DayTooltip(point.Day, point.Cost,
                    point.Tokens, point.ByAgent, point.ByAgentTokens, owner._labels, owner._currency));
            }
            PointerMoved += OnPointerMoved;
            PointerExited += (_, _) => Clear();
        }

        private double AxisLabelWidth()
        {
            var scaleMax = NiceMax(_points.Max(p => p.Cost));
            return Enumerable.Range(0, YTicks)
                .Max(i => Type.MeasureWidth(AxisMoney(scaleMax * i / (YTicks - 1), _owner._currency), 9));
        }

        public DayPoint? Highlight
        {
            get => _highlight;
            set
            {
                _highlight = value;
                _surface.InvalidateVisual();
            }
        }

        /// <summary>`--route` 钉住的卡：另挂一个用路由 id 的锚点。</summary>
        public void ShowCard(DayPoint point)
        {
            var anchor = new Border { Background = Brushes.Transparent };
            _anchors[anchor] = point;
            Children.Add(anchor);
            HoverLayer.Attach(anchor, _owner._pinnedId, () => Card(point));
            UpdateLayout();
            HoverLayer.Current?.ShowRegistered(_owner._pinnedId);
        }

        private Control Card(DayPoint point)
        {
            var rows = new List<HoverCardRowItem>();
            if (point.ByAgent is { Count: > 0 } byAgent)
            {
                rows = HoverCardRowBuilder.AgentRows(byAgent.Select(kv =>
                (
                    kv.Key,
                    _owner._labels.GetValueOrDefault(kv.Key) ?? AgentColors.Label(kv.Key),
                    kv.Value,
                    point.ByAgentTokens?.GetValueOrDefault(kv.Key) ?? 0
                ))).ToList();
            }
            return HoverCards.AgentRows(Fmt.Day(point.Day), null, point.Cost, point.Tokens,
                _owner._currency, rows);
        }

        private void OnPointerMoved(object? sender, PointerEventArgs e)
        {
            var point = Nearest(e.GetPosition(this).X);
            if (point?.Day == _highlight?.Day) return;
            _owner.UpdateSummary(point);
        }

        private void Clear()
        {
            if (_highlight is null) return;
            _owner.UpdateSummary(null);
        }

        private double PlotWidthFor(double width) => Math.Max(width - _yAxisWidth, 1);

        private double PlotWidth => PlotWidthFor(Bounds.Width);

        /// <summary>x 轴的定义域和 Mac 一样：第一天前一天到最后一天后一天。</summary>
        private (int Lo, int Span) Domain()
        {
            if (_points.Count == 0) return (0, 1);
            var lo = _points[0].Date.DayNumber - 1;
            var hi = _points[^1].Date.DayNumber + 1;
            return (lo, Math.Max(hi - lo, 1));
        }

        /// <summary>某天那根柱子的中心（柱子画在这一天那一格的正中）。</summary>
        private double XFor(DayPoint point, double width)
        {
            var (lo, span) = Domain();
            return _yAxisWidth + (point.Date.DayNumber - lo + 0.5) / span * PlotWidthFor(width);
        }

        public double XFor(DayPoint point) => XFor(point, Bounds.Width);

        private DayPoint? Nearest(double x)
        {
            if (_points.Count == 0) return null;
            DayPoint? best = null;
            var bestDistance = double.MaxValue;
            foreach (var point in _points)
            {
                var distance = Math.Abs(XFor(point) - x);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = point;
                }
            }
            return bestDistance <= HitRadius(Bounds.Width) ? best : null;
        }

        private double HitRadius(double width)
        {
            var (_, span) = Domain();
            // 天数很多时一格不到 1px，留一点点余量才指得到。
            return Math.Max(PlotWidthFor(width) / span * HitDays, 1.5);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = double.IsFinite(availableSize.Width) ? availableSize.Width : Metrics.PanelWidth - 40;
            _surface.Measure(new Size(width, ChartHeight));
            foreach (var child in Children) child.Measure(new Size(width, ChartHeight));
            return new Size(width, ChartHeight);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _surface.Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height));
            // 锚点覆盖「指着这一天」的那一段：中心 ±0.6 天，和邻居之间以中点为界。
            var radius = HitRadius(finalSize.Width);
            foreach (var (anchor, point) in _anchors)
            {
                var index = _points.IndexOf(point);
                var x = XFor(point, finalSize.Width);
                var left = x - radius;
                var right = x + radius;
                if (index > 0) left = Math.Max(left, (XFor(_points[index - 1], finalSize.Width) + x) / 2);
                if (index < _points.Count - 1)
                    right = Math.Min(right, (XFor(_points[index + 1], finalSize.Width) + x) / 2);
                anchor.Arrange(new Rect(left, 0, Math.Max(right - left, 0), finalSize.Height - AxisLabelHeight));
            }
            return finalSize;
        }

        /// <summary>真正画图的那一层（Panel 的 Render 被封印，所以单独一层 Control）。</summary>
        private sealed class Surface : Control
        {
            private readonly BarArea _area;
            private readonly IBrush _color;

            public Surface(BarArea area, IBrush color)
            {
                _area = area;
                _color = color;
                HorizontalAlignment = HorizontalAlignment.Stretch;
                VerticalAlignment = VerticalAlignment.Stretch;
                IsHitTestVisible = false;
            }

            protected override Size MeasureOverride(Size availableSize) => new(
                double.IsFinite(availableSize.Width) && availableSize.Width > 0
                    ? availableSize.Width
                    : Metrics.PanelWidth - 40,
                ChartHeight);

            public override void Render(DrawingContext context)
            {
                var width = Bounds.Width;
                var height = Bounds.Height;
                if (width <= 0 || height <= 0) return;

                var points = _area._points;
                var plotHeight = height - AxisLabelHeight;
                var max = points.Count == 0 ? 0 : points.Max(p => p.Cost);
                var scaleMax = NiceMax(max);
                var foreground = Palette.ForegroundColor;

                var ticks = DateTicks(points);
                var tickPositions = ticks.Select(d => XForDay(points, d)).ToList();

                // 竖直网格线：和 Swift Charts 的 AxisGridLine 一样落在日期刻度上，用虚线。
                var gridPen = new Pen(new SolidColorBrush(foreground, 0.06), 1,
                    new DashStyle([2, 2], 0));
                foreach (var x in tickPositions)
                {
                    context.DrawLine(gridPen, new Point(Math.Round(x) + 0.5, 0),
                        new Point(Math.Round(x) + 0.5, plotHeight));
                }

                for (var i = 0; i < YTicks; i++)
                {
                    var value = scaleMax * i / (YTicks - 1);
                    var y = plotHeight - (scaleMax > 0 ? value / scaleMax * plotHeight : 0);
                    var pen = new Pen(new SolidColorBrush(foreground, i == 0 ? 0.10 : 0.08), 1);
                    context.DrawLine(pen, new Point(_area._yAxisWidth, Math.Round(y) + 0.5),
                        new Point(width, Math.Round(y) + 0.5));
                    // Mac 的 y 轴标签贴着卡片内容区左缘（左对齐），不右对齐到绘图区。
                    DrawText(context, AxisMoney(value, _area._owner._currency), 9, 0, y - 6, rightAligned: false);
                }

                // 柱宽跟着「绘图区宽 / 天数」走（Swift Charts 的自动宽度），天数很多时至少 1px。
                var (_, span) = _area.Domain();
                var barWidth = Math.Max(_area.PlotWidthFor(width) / span * BarFill, 1);
                var active = _area._highlight;
                foreach (var point in points)
                {
                    if (point.Cost <= 0 && point.Tokens <= 0) continue;
                    var x = _area.XFor(point) - barWidth / 2;
                    var h = scaleMax > 0 ? point.Cost / scaleMax * (plotHeight - 2) : 0;
                    if (h < 1) h = 1;
                    var opacity = active is null || active.Day == point.Day ? 0.9 : 0.45;
                    var brush = _color is ISolidColorBrush solid ? new SolidColorBrush(solid.Color, opacity) : _color;
                    context.DrawRectangle(brush, null,
                        new RoundedRect(new Rect(x, plotHeight - h, barWidth, h), Math.Min(1.5, barWidth / 2)));
                }

                if (active is { } highlighted)
                {
                    var x = _area.XFor(highlighted);
                    var pen = new Pen(new SolidColorBrush(foreground, 0.22), 1);
                    context.DrawLine(pen, new Point(x, 0), new Point(x, plotHeight));
                }

                // 日期标签画在刻度线右边一点，和 Swift Charts 的 centered: false 一致。
                var labels = ticks.Select(day => Fmt.MonthDay(
                    Time.AtDay(TimeZoneInfo.Utc, DateOnly.FromDayNumber(day)), TimeZoneInfo.Utc, null)).ToList();
                var places = PlaceDateLabels(
                    labels.Select((label, i) => (tickPositions[i], Type.MeasureWidth(label, 9))).ToList(), width);
                for (var i = 0; i < labels.Count; i++)
                {
                    if (places[i] is { } x) DrawText(context, labels[i], 9, x, plotHeight + 2, rightAligned: false);
                }
            }

            private double XForDay(List<DayPoint> points, int day)
            {
                if (points.Count == 0) return 0;
                var lo = points[0].Date.DayNumber - 1;
                var hi = points[^1].Date.DayNumber + 1;
                var span = Math.Max(hi - lo, 1);
                return _area._yAxisWidth + (day - lo) / (double)span * _area.PlotWidth;
            }

            /// <summary>和 Swift Charts 的自动刻度类似：选一个「整周」步长，刻度对齐到周日，从右往左排。</summary>
            private static List<int> DateTicks(List<DayPoint> points)
            {
                var ticks = new List<int>();
                if (points.Count == 0) return ticks;
                var lo = points[0].Date.DayNumber - 1;
                var hi = points[^1].Date.DayNumber + 1;
                var span = Math.Max(hi - lo, 1);

                int[] steps = [1, 2, 3, 7, 14, 28, 56];
                var step = steps[^1];
                foreach (var candidate in steps)
                {
                    step = candidate;
                    if (span / (double)candidate <= 6) break;
                }
                var last = DateOnly.FromDayNumber(hi);
                if (step % 7 == 0)
                {
                    var offset = ((int)last.DayOfWeek + 7) % 7;
                    last = last.AddDays(-offset);
                }
                for (var date = last; date.DayNumber > lo && ticks.Count < 6; date = date.AddDays(-step))
                {
                    ticks.Add(date.DayNumber);
                }
                ticks.Reverse();
                return ticks;
            }

            private static void DrawText(DrawingContext context, string text, double size, double x, double y,
                bool rightAligned)
            {
                var brush = Palette.Secondary is ISolidColorBrush b ? b : Brushes.Gray;
                var layout = new TextLayout(text,
                    new Typeface(Type.Font, FontStyle.Normal, FontWeight.Normal), size, brush,
                    TextAlignment.Left, TextWrapping.NoWrap, TextTrimming.None,
                    maxWidth: 200, maxHeight: 40);
                var drawX = rightAligned ? x - layout.Width : x;
                using (context.PushTransform(Matrix.CreateTranslation(drawX, Math.Max(y, 0))))
                {
                    layout.Draw(context, new Point(0, 0));
                }
            }
        }
    }

    /// <summary>
    /// 每个日期标签的左边 x；null = 这个标签不画（网格线照画）。标签从刻度线往右写，不往左挪：
    /// 伸出右边缘的（定义域终点那一格永远如此）或会压到前一个标签的整个省掉。
    /// </summary>
    public static IReadOnlyList<double?> PlaceDateLabels(
        IReadOnlyList<(double Tick, double TextWidth)> labels, double width)
    {
        const double offset = 2;
        const double minGap = 4;
        var places = new double?[labels.Count];
        var used = double.NegativeInfinity;
        for (var i = 0; i < labels.Count; i++)
        {
            var x = labels[i].Tick + offset;
            var right = x + labels[i].TextWidth;
            if (right > width || x < used + minGap) continue;
            places[i] = x;
            used = right;
        }
        return places;
    }

    /// <summary>金额轴的上界：取整到 1 / 2 / 5 × 10^n，让刻度好看（和 Swift Charts 的自动刻度类似）。</summary>
    internal static double NiceMax(double max)
    {
        if (max <= 0) return 1;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(max)));
        var normalized = max / magnitude;
        var nice = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10;
        return nice * magnitude;
    }

    internal static string AxisMoney(double v, string currency = "USD")
    {
        // 和 Mac 一样：非美元写货币代码。
        var symbol = currency.Equals("USD", StringComparison.OrdinalIgnoreCase)
            ? "$"
            : currency.ToUpperInvariant() + " ";
        if (Math.Abs(v - Math.Round(v)) < 1e-9)
        {
            return symbol + ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
        }
        return symbol + v.ToString("0.0", CultureInfo.InvariantCulture);
    }
}
