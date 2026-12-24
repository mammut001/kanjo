using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// 年度账单图（Mac <c>RecapImage.swift</c> 的 <c>RecapCard</c> / <c>RecapReceipt</c>）：深色、浅色卡片，或小票。
/// 版心 540 pt（导出 2 倍 = 1080 px）；间距、内边距、字号角色、颜色和文案键都照 Mac 写。
/// 颜色全部写死，不跟应用外观走：同一份设置在谁的电脑上都导出同一张图。
/// 只画 <see cref="UsageRecap"/> 里有的数；为 null 的块整块不画。名字已经在 Core 里打码，这里拿不到真名。
/// </summary>
public sealed class RecapImageView : Border
{
    public const double CardWidth = 540;
    public const string Link = "github.com/mammut001/kanjo";

    private const double Pad = 28;
    private const double ContentWidth = CardWidth - Pad * 2;

    public RecapImageView(UsageRecap recap, RecapStyle style)
    {
        Width = CardWidth;
        Child = style switch
        {
            RecapStyle.Light => Card(recap, RecapTheme.Light),
            RecapStyle.Receipt => Receipt(recap),
            _ => Card(recap, RecapTheme.Dark),
        };
    }

    // MARK: - 颜色

    /// <summary>Mac 的 <c>RecapTheme</c>：深色 / 浅色两套写死的颜色。</summary>
    private sealed record RecapTheme(uint Background, uint Panel, uint Ink, uint Dim, uint Accent, uint Bar, bool IsDark)
    {
        public static readonly RecapTheme Dark = new(0x1C1C1C, 0x2A2A2A, 0xF2F2F2, 0xB4B4B4, 0xE99270, 0x6E6E6E, true);
        public static readonly RecapTheme Light = new(0xFFFFFF, 0xF3F3F1, 0x1D1D1D, 0x5E5E5E, 0xD97757, 0xB9B9B6, false);

        public IBrush AgentBrush(string agent)
        {
            var pair = AgentColors.Pair(agent);
            return Solid(IsDark ? pair.Dark : pair.Light);
        }
    }

    private static readonly uint ReceiptPaper = 0xFBF9F3;
    private static readonly uint ReceiptInk = 0x26231E;
    private static readonly uint ReceiptDim = 0x6A645A;
    private static readonly uint ReceiptOuter = 0xD9D3C6;

    private static SolidColorBrush Solid(uint hex, double opacity = 1) => new(Palette.FromHex(hex), opacity);

    // MARK: - 深色 / 浅色卡片

    private static Border Card(UsageRecap recap, RecapTheme t)
    {
        var copy = new Copy(recap);
        var ink = Solid(t.Ink);
        var dim = Solid(t.Dim);
        var body = Ui.V(18);
        body.Children.Add(CardHeader(copy, recap, t, ink, dim));
        body.Children.Add(CardHero(copy, recap, ink, dim));
        if (copy.Kinds.Count > 0) body.Children.Add(CardKinds(copy, t, ink, dim));
        if (recap.TopProjects.Count > 0) body.Children.Add(CardProjects(copy, recap, t, ink, dim));
        if (recap.Bars.Count > 1) body.Children.Add(CardChart(copy, recap, t, dim));
        if (HasFacts(recap)) body.Children.Add(CardFacts(copy, recap, t, ink, dim));
        body.Children.Add(CardFooter(copy, t, dim));
        return new Border
        {
            Width = CardWidth,
            Padding = new Thickness(Pad),
            Background = Solid(t.Background),
            Child = body,
        };
    }

    private static Control CardHeader(Copy copy, UsageRecap recap, RecapTheme t, IBrush ink, IBrush dim)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        var icon = ShareImageView.AppIcon();
        grid.ColumnDefinitions = icon is null ? new ColumnDefinitions("*,Auto") : new ColumnDefinitions("Auto,*,Auto");
        var title = Ui.Text("Kanjo · " + copy.Title, 16, FontWeight.Bold, ink, maxLines: 1);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var covered = Ui.Text(recap.Covered.Label(), 11, null, dim, maxLines: 1);
        covered.VerticalAlignment = VerticalAlignment.Center;
        var column = 0;
        if (icon is not null)
        {
            grid.Children.Add(new Image { Source = icon, Width = 24, Height = 24 });
            Grid.SetColumn(grid.Children[^1], column++);
        }
        grid.Children.Add(title);
        Grid.SetColumn(title, column++);
        grid.Children.Add(covered);
        Grid.SetColumn(covered, column);
        return grid;
    }

    private static Control CardHero(Copy copy, UsageRecap recap, IBrush ink, IBrush dim)
    {
        var tokens = Fmt.Tokens(recap.TotalTokens);
        var box = Ui.V(2);
        box.Children.Add(Ui.Text(L10n.Tr("recap.tokens_used"), 14, null, dim, maxLines: 1));
        // Mac 的 minimumScaleFactor(0.5)：数太长就缩字，不截断。
        box.Children.Add(Ui.Text(tokens, FitSize(tokens, 72, FontWeight.Bold, ContentWidth, 36, Type.Rounded),
            FontWeight.Bold, ink, family: Type.Rounded, maxLines: 1));
        box.Children.Add(Ui.Text(L10n.Tr("recap.api_cost", copy.Cost), 17, FontWeight.SemiBold, ink, maxLines: 1));
        var counts = Ui.Text(copy.Counts, 13, null, dim, maxLines: 1);
        counts.Margin = new Thickness(0, 3, 0, 0);
        box.Children.Add(counts);
        if (copy.RecordsStart is { } start) box.Children.Add(Ui.Text(start, 13, null, dim, maxLines: 1));
        return box;
    }

    private static Control CardKinds(Copy copy, RecapTheme t, IBrush ink, IBrush dim)
    {
        var grid = new Grid { ColumnSpacing = 8, ColumnDefinitions = Stars(copy.Kinds.Count) };
        for (var i = 0; i < copy.Kinds.Count; i++)
        {
            var kind = copy.Kinds[i];
            var cell = Ui.V(3);
            // 四列等宽，「Cache read」这类长标签在窄列里换行而不是被切掉。
            cell.Children.Add(Ui.Text(kind.Label, 11, null, dim, wrap: true, maxLines: 2));
            cell.Children.Add(Ui.Text(kind.Value, 17, FontWeight.Bold, ink, mono: true, maxLines: 1));
            grid.Children.Add(Panel(t, cell, new Thickness(10)));
            Grid.SetColumn(grid.Children[^1], i);
        }
        return grid;
    }

    private static Control CardProjects(Copy copy, UsageRecap recap, RecapTheme t, IBrush ink, IBrush dim)
    {
        var widest = recap.TopProjects.Max(p => p.Tokens);
        var box = Ui.V(9);
        box.Children.Add(Ui.Text(L10n.Tr("recap.top_projects"), 13, null, dim, maxLines: 1));
        for (var i = 0; i < recap.TopProjects.Count; i++)
        {
            var row = recap.TopProjects[i];
            var line = new Grid { ColumnSpacing = 10, ColumnDefinitions = new ColumnDefinitions("16,132,*,74,78") };
            line.Children.Add(Cell(Ui.Text($"{i + 1}", 13, null, dim, mono: true, maxLines: 1), 0));
            line.Children.Add(Cell(Ellipsis(Ui.Text(row.Name, 13, FontWeight.SemiBold, ink, maxLines: 1)), 1));
            line.Children.Add(Cell(new FractionBar(Solid(t.Accent), Share(row.Tokens, widest), height: 10, minWidth: 3), 2));
            line.Children.Add(Cell(RightAligned(Ui.Text(Fmt.Tokens(row.Tokens), 13, FontWeight.SemiBold, ink,
                mono: true, maxLines: 1)), 3));
            line.Children.Add(Cell(RightAligned(Ui.Text(copy.Money(row.Cost), 13, null, dim, mono: true, maxLines: 1)), 4));
            box.Children.Add(line);
        }
        if (recap.OtherProjects > 0)
        {
            var more = Ui.Text(L10n.Tr("share.more_agents", recap.OtherProjects), 12, null, dim, maxLines: 1);
            more.Margin = new Thickness(26, 0, 0, 0);
            box.Children.Add(more);
        }
        return Panel(t, box, new Thickness(16));
    }

    private static Control CardChart(Copy copy, UsageRecap recap, RecapTheme t, IBrush dim)
    {
        var peak = copy.PeakIndex;
        var highest = peak is { } p ? recap.Bars[p].Tokens : 0;
        var gap = recap.Bars.Count > 31 ? 2.0 : recap.Bars.Count > 12 ? 4.0 : 7.0;
        var box = Ui.V(8);

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        head.Children.Add(Cell(Ui.Text(copy.BarsTitle, 13, null, dim, maxLines: 1), 0));
        if (peak is { } at)
        {
            head.Children.Add(Cell(Ui.Text(L10n.Tr("recap.peak", copy.BarLabel(recap.Bars[at]), Fmt.Tokens(highest)),
                13, null, dim, maxLines: 1), 1));
        }
        box.Children.Add(head);

        // 没有用量的格子只留一条细底线，和「用得很少」区分开。
        var bars = new Grid { ColumnSpacing = gap, ColumnDefinitions = Stars(recap.Bars.Count), Height = 64 };
        for (var i = 0; i < recap.Bars.Count; i++)
        {
            var bar = recap.Bars[i];
            var has = bar.Tokens > 0;
            var block = new Border
            {
                Height = has ? Math.Max(3, 64 * Share(bar.Tokens, highest)) : 1,
                CornerRadius = new CornerRadius(has ? 3 : 0),
                Background = i == peak ? Solid(t.Accent) : Solid(t.Bar, has ? 1 : 0.4),
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            bars.Children.Add(block);
            Grid.SetColumn(block, i);
        }
        box.Children.Add(bars);

        // 12 根以内每根都标；更多就只标首尾。
        if (recap.Bars.Count <= 12)
        {
            var axis = new Grid { ColumnSpacing = gap, ColumnDefinitions = Stars(recap.Bars.Count) };
            for (var i = 0; i < recap.Bars.Count; i++)
            {
                var label = Ui.Text(copy.BarLabel(recap.Bars[i]), 10.5, null, dim, maxLines: 1);
                label.TextAlignment = TextAlignment.Center;
                axis.Children.Add(Cell(label, i));
            }
            box.Children.Add(axis);
        }
        else
        {
            box.Children.Add(FirstLast(copy.BarLabel(recap.Bars[0]), copy.BarLabel(recap.Bars[^1]), 10.5, dim));
        }
        return box;
    }

    private static bool HasFacts(UsageRecap recap) =>
        recap.BusiestDay is not null || recap.TopAgent is not null || recap.CacheHitRate is not null;

    private static Control CardFacts(Copy copy, UsageRecap recap, RecapTheme t, IBrush ink, IBrush dim)
    {
        var facts = new List<Control>();
        if (recap.BusiestDay is { } day)
        {
            facts.Add(Fact(L10n.Tr("recap.busiest_day"), copy.ShortDay(day.Day),
                L10n.Tr("overview.tokens_count", Fmt.Tokens(day.Tokens)), null, ink, dim));
        }
        if (recap.TopAgent is { } agent)
        {
            facts.Add(Fact(L10n.Tr("recap.top_agent"), agent.Label, L10n.Tr("recap.agent_share", Fmt.Percent(agent.Share)),
                t.AgentBrush(agent.Agent), ink, dim));
        }
        if (recap.CacheHitRate is { } rate)
        {
            facts.Add(Fact(L10n.Tr("share.cache_hit"), Fmt.Percent(rate), L10n.Tr("recap.cache_hit_note"), null, ink, dim));
        }

        var grid = new Grid { ColumnSpacing = 8, ColumnDefinitions = Stars(facts.Count) };
        for (var i = 0; i < facts.Count; i++)
        {
            grid.Children.Add(Panel(t, facts[i], new Thickness(12)));
            Grid.SetColumn(grid.Children[^1], i);
        }
        return grid;
    }

    private static Control Fact(string label, string value, string note, IBrush? dot, IBrush ink, IBrush dim)
    {
        var box = Ui.V(3);
        box.Children.Add(Ui.Text(label, 11, null, dim, wrap: true, maxLines: 2));
        var valueRow = Ui.H(6);
        if (dot is not null)
        {
            valueRow.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = dot, VerticalAlignment = VerticalAlignment.Center });
        }
        valueRow.Children.Add(Ui.Text(value, 18, FontWeight.Bold, ink, maxLines: 1));
        box.Children.Add(valueRow);
        box.Children.Add(Ui.Text(note, 11, null, dim, wrap: true, maxLines: 2));
        return box;
    }

    private static Control CardFooter(Copy copy, RecapTheme t, IBrush dim)
    {
        var box = Ui.V(6);
        if (copy.Plan is { } plan) box.Children.Add(Ui.Text(plan, 12, null, dim, wrap: true));
        box.Children.Add(Ui.Text(Link, 12, null, dim, mono: true, maxLines: 1));
        return box;
    }

    // MARK: - 小票

    /// <summary>Mac <c>RecapReceipt</c>：等宽字体，上下锯齿纸，虚线分隔。</summary>
    private static Border Receipt(UsageRecap recap)
    {
        var copy = new Copy(recap);
        var ink = Solid(ReceiptInk);
        var dim = Solid(ReceiptDim);
        var body = Ui.V(13);

        var head = Ui.V(4);
        head.Children.Add(Centered(Ui.Text("KANJO 勘定", 24, FontWeight.Bold, ink, mono: true, maxLines: 1)));
        head.Children.Add(Centered(Ui.Text(copy.Title, 14, null, ink, mono: true, maxLines: 1)));
        head.Children.Add(Centered(Ui.Text(recap.Covered.Label(), 12, null, dim, mono: true, maxLines: 1)));
        if (copy.RecordsStart is { } start) head.Children.Add(Centered(Ui.Text(start, 12, null, dim, mono: true, maxLines: 1)));
        body.Children.Add(head);

        if (recap.TopProjects.Count > 0)
        {
            body.Children.Add(new DashedRule(dim));
            var rows = Ui.V(7);
            for (var i = 0; i < recap.TopProjects.Count; i++)
            {
                var row = recap.TopProjects[i];
                var line = new Grid { ColumnSpacing = 8, ColumnDefinitions = new ColumnDefinitions("*,Auto,92") };
                line.Children.Add(Cell(Ellipsis(Ui.Text($"{i + 1}. {row.Name}", 13, null, ink, mono: true, maxLines: 1)), 0));
                line.Children.Add(Cell(Ui.Text(Fmt.Tokens(row.Tokens), 13, null, ink, mono: true, maxLines: 1), 1));
                line.Children.Add(Cell(RightAligned(Ui.Text(copy.Money(row.Cost), 13, null, ink, mono: true, maxLines: 1)), 2));
                rows.Children.Add(line);
            }
            if (recap.OtherProjects > 0)
            {
                rows.Children.Add(Ui.Text(L10n.Tr("share.more_agents", recap.OtherProjects), 13, null, dim, mono: true, maxLines: 1));
            }
            body.Children.Add(rows);
        }

        if (copy.Kinds.Count > 0)
        {
            body.Children.Add(new DashedRule(dim));
            var kinds = Ui.V(6);
            foreach (var kind in copy.Kinds) kinds.Children.Add(ReceiptLine(kind.Label, kind.Value, ink, false));
            body.Children.Add(kinds);
        }

        body.Children.Add(new DashedRule(dim));
        var total = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        total.Children.Add(Cell(Ui.Text(L10n.Tr("recap.tokens_used"), 15, FontWeight.Bold, ink, mono: true, maxLines: 1), 0));
        var tokens = Fmt.Tokens(recap.TotalTokens);
        total.Children.Add(Cell(RightAligned(Ui.Text(tokens,
            FitSize(tokens, 32, FontWeight.Bold, ContentWidth - 180, 19, Type.Mono), FontWeight.Bold, ink,
            mono: true, maxLines: 1)), 1));
        body.Children.Add(total);
        body.Children.Add(ReceiptLine(L10n.Tr("recap.api_cost_label"), copy.Cost, ink, true));
        body.Children.Add(Ui.Text(copy.Counts, 12, null, dim, mono: true, maxLines: 1));

        if (recap.Bars.Count > 1)
        {
            body.Children.Add(new DashedRule(dim));
            body.Children.Add(ReceiptChart(copy, recap, ink, dim));
        }

        if (HasFacts(recap))
        {
            body.Children.Add(new DashedRule(dim));
            var facts = Ui.V(6);
            if (recap.BusiestDay is { } day)
            {
                facts.Children.Add(ReceiptLine(L10n.Tr("recap.busiest_day"),
                    $"{copy.ShortDay(day.Day)} · {Fmt.Tokens(day.Tokens)}", ink, false));
            }
            if (recap.TopAgent is { } agent)
            {
                facts.Children.Add(ReceiptLine(L10n.Tr("recap.top_agent"), $"{agent.Label} · {Fmt.Percent(agent.Share)}", ink, false));
            }
            if (recap.CacheHitRate is { } rate)
            {
                facts.Children.Add(ReceiptLine(L10n.Tr("share.cache_hit"), Fmt.Percent(rate), ink, false));
            }
            body.Children.Add(facts);
        }

        if (copy.Plan is { } plan)
        {
            body.Children.Add(new DashedRule(dim));
            body.Children.Add(Centered(Ui.Text(plan, 12, null, ink, wrap: true, mono: true)));
        }

        body.Children.Add(new DashedRule(dim));
        body.Children.Add(Ui.Text(Link, 13, FontWeight.SemiBold, ink, mono: true, maxLines: 1));

        var paper = new Grid();
        paper.Children.Add(new ZigzagPaper(Solid(ReceiptPaper)));
        paper.Children.Add(new Border { Padding = new Thickness(34, 36), Child = body });
        return new Border
        {
            Width = CardWidth,
            Padding = new Thickness(26),
            Background = Solid(ReceiptOuter),
            Child = paper,
        };
    }

    private static Control ReceiptChart(Copy copy, UsageRecap recap, IBrush ink, IBrush dim)
    {
        var peak = copy.PeakIndex;
        var highest = peak is { } p ? recap.Bars[p].Tokens : 0;
        var box = Ui.V(6);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        head.Children.Add(Cell(Ui.Text(copy.BarsTitle, 12, null, ink, mono: true, maxLines: 1), 0));
        if (peak is { } at)
        {
            head.Children.Add(Cell(Ui.Text(L10n.Tr("recap.peak", copy.BarLabel(recap.Bars[at]), Fmt.Tokens(highest)),
                12, null, ink, mono: true, maxLines: 1), 1));
        }
        box.Children.Add(head);

        var bars = new Grid
        {
            ColumnSpacing = recap.Bars.Count > 31 ? 1 : 3,
            ColumnDefinitions = Stars(recap.Bars.Count),
            Height = 46,
        };
        for (var i = 0; i < recap.Bars.Count; i++)
        {
            var bar = recap.Bars[i];
            var block = new Border
            {
                Height = bar.Tokens > 0 ? Math.Max(2, 46 * (double)bar.Tokens / Math.Max(1, highest)) : 1,
                Background = i == peak ? ink : Solid(ReceiptDim, 0.55),
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            bars.Children.Add(block);
            Grid.SetColumn(block, i);
        }
        box.Children.Add(bars);
        box.Children.Add(FirstLast(copy.BarLabel(recap.Bars[0]), copy.BarLabel(recap.Bars[^1]), 12, dim, mono: true));
        return box;
    }

    /// <summary>Mac <c>RecapReceipt.line</c>：标签靠左、数字靠右，整行 13 pt 等宽，可加粗。</summary>
    private static Control ReceiptLine(string label, string value, IBrush ink, bool bold)
    {
        var weight = bold ? FontWeight.Bold : FontWeight.Normal;
        var grid = new Grid { ColumnSpacing = 8, ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(Cell(Ui.Text(label, 13, weight, ink, mono: true, maxLines: 1), 0));
        grid.Children.Add(Cell(RightAligned(Ui.Text(value, 13, weight, ink, mono: true, maxLines: 1)), 1));
        return grid;
    }

    // MARK: - 小工具

    private static Border Panel(RecapTheme t, Control content, Thickness padding) => new()
    {
        Background = Solid(t.Panel),
        CornerRadius = new CornerRadius(11),
        Padding = padding,
        Child = content,
    };

    private static Control Cell(Control child, int column)
    {
        Grid.SetColumn(child, column);
        return child;
    }

    private static Control RightAligned(TextBlock block)
    {
        block.TextAlignment = TextAlignment.Right;
        block.HorizontalAlignment = HorizontalAlignment.Stretch;
        return block;
    }

    private static Control Centered(TextBlock block)
    {
        block.TextAlignment = TextAlignment.Center;
        block.HorizontalAlignment = HorizontalAlignment.Center;
        return block;
    }

    private static TextBlock Ellipsis(TextBlock block)
    {
        block.TextTrimming = TextTrimming.CharacterEllipsis;
        return block;
    }

    /// <summary>首尾两个标签：左边一个，右边一个（Mac 的 <c>HStack { Text; Spacer; Text }</c>）。</summary>
    private static Grid FirstLast(string first, string last, double size, IBrush dim, bool mono = false)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var start = Ui.Text(first, size, null, dim, mono: mono, maxLines: 1);
        var end = Ui.Text(last, size, null, dim, mono: mono, maxLines: 1);
        end.TextAlignment = TextAlignment.Right;
        grid.Children.Add(Cell(start, 0));
        grid.Children.Add(Cell(end, 1));
        return grid;
    }

    private static ColumnDefinitions Stars(int count) =>
        new(string.Join(",", Enumerable.Repeat("*", Math.Max(1, count))));

    private static double Share(long part, long whole) => whole > 0 ? (double)part / whole : 0;

    /// <summary>字号按宽度缩小（不低于 <paramref name="minSize"/>），模拟 Mac 的 <c>minimumScaleFactor</c>。</summary>
    private static double FitSize(string text, double size, FontWeight weight, double maxWidth, double minSize,
        FontFamily family)
    {
        var width = Type.MeasureWidth(text, size, weight, family);
        return width <= maxWidth ? size : Math.Max(minSize, Math.Floor(size * maxWidth / width));
    }

    /// <summary>
    /// 小票的锯齿纸（Mac <c>ReceiptPaper</c>）：上下边是 13 pt 一齿、6 pt 深的锯齿，左右直边。
    /// </summary>
    private sealed class ZigzagPaper : Control
    {
        private const double Step = 13;
        private const double Depth = 6;
        private readonly IBrush _fill;

        public ZigzagPaper(IBrush fill)
        {
            _fill = fill;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Stretch;
        }

        public override void Render(DrawingContext context)
        {
            var w = Bounds.Width;
            var h = Bounds.Height;
            if (w <= 0 || h <= 0) return;
            var count = Math.Max(1, Math.Round(w / Step));
            var step = w / count;
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(new Point(0, Depth), true);
                for (var i = 0; i < (int)count; i++)
                {
                    var x = i * step;
                    g.LineTo(new Point(x + step / 2, 0));
                    g.LineTo(new Point(x + step, Depth));
                }
                for (var i = 0; i < (int)count; i++)
                {
                    var x = w - i * step;
                    g.LineTo(new Point(x, h - Depth));
                    g.LineTo(new Point(x - step / 2, h));
                }
                g.LineTo(new Point(0, h - Depth));
                g.EndFigure(true);
            }
            context.DrawGeometry(_fill, null, geometry);
        }
    }

    /// <summary>Mac 的 <c>Line</c>：1 pt 高、5 on / 4 off 的虚线。</summary>
    private sealed class DashedRule : Control
    {
        private readonly IBrush _brush;

        public DashedRule(IBrush brush)
        {
            _brush = brush;
            Height = 1;
            HorizontalAlignment = HorizontalAlignment.Stretch;
        }

        public override void Render(DrawingContext context)
        {
            var pen = new Pen(_brush, 1, new DashStyle(new double[] { 5, 4 }, 0));
            context.DrawLine(pen, new Point(0, 0.5), new Point(Bounds.Width, 0.5));
        }
    }

    /// <summary>Mac <c>RecapImage</c> 里所有文案的取值：标题、金额、计数、类别、小票行。</summary>
    private sealed class Copy
    {
        private readonly UsageRecap _recap;

        public Copy(UsageRecap recap) => _recap = recap;

        public string Title => _recap.Year is { } year
            ? L10n.Tr("recap.title.year", year)
            : L10n.Tr("recap.title.range");

        public string Cost => Money(_recap.Cost);

        public string Counts
        {
            get
            {
                var parts = new List<string>
                {
                    L10n.Tr(_recap.Sessions == 1 ? "overview.count.session.singular" : "overview.count.session.plural", _recap.Sessions),
                    L10n.Tr(_recap.ProjectCount == 1 ? "overview.count.project.singular" : "overview.count.project.plural", _recap.ProjectCount),
                };
                if (_recap.Credits > 0) parts.Add(L10n.Tr("overview.credits_count", Fmt.Credits(_recap.Credits)));
                return string.Join(" · ", parts);
            }
        }

        public string? RecordsStart => _recap.RecordsStart is { } start
            ? L10n.Tr("recap.records_start", Fmt.Day(start))
            : null;

        public IReadOnlyList<(string Label, string Value)> Kinds
        {
            get
            {
                if (_recap.Breakdown is not { } b) return [];
                return
                [
                    (L10n.Tr("share.input"), Fmt.Tokens(b.Input)),
                    (L10n.Tr("share.output"), Fmt.Tokens(b.Output)),
                    (L10n.Tr("share.cache_read"), Fmt.Tokens(b.CacheRead)),
                    (L10n.Tr("share.cache_write"), Fmt.Tokens(b.CacheWrite)),
                ];
            }
        }

        public string BarsTitle => L10n.Tr(_recap.Unit == UsageRecap.BarUnit.Month ? "recap.by_month" : "recap.by_day");

        /// <summary>第一个最大值（和 Swift 的 <c>max(by:)</c> 一样，平局取前面的）。</summary>
        public int? PeakIndex
        {
            get
            {
                int? best = null;
                for (var i = 0; i < _recap.Bars.Count; i++)
                {
                    if (best is not { } b || _recap.Bars[i].Tokens > _recap.Bars[b].Tokens) best = i;
                }
                return best;
            }
        }

        public string? Plan => _recap.Plan is { } p
            ? L10n.Tr("recap.plan", Money(p.Fees), Money(p.Value), Fmt.Multiple(p.Multiplier))
            : null;

        public string Money(double value) => Fmt.Money(value, _recap.Currency);

        public string BarLabel(UsageRecap.Bar bar) =>
            _recap.Unit == UsageRecap.BarUnit.Month ? Fmt.MonthOfDay(bar.Start) : Fmt.ShortDay(bar.Start);

        public string ShortDay(string day) => Fmt.ShortDay(day);
    }
}
