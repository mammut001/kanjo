using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// Agent 视图页（对应 Mac 版 <c>AgentsView.swift</c>）：
/// 顶部范围选择 + 总计与横向分段占比条 + 图例 + 每个活跃 agent 一行（含分段刻度额度条）。
/// 悬停在面板旁边浮出详情卡，点击固定，再点一次或按 Esc 收起（Token 构成、缓存命中率、Antigravity 账号分布、
/// Top 8 模型、花费去向）。
/// </summary>
public sealed class AgentsPage : ScrollPage, ISnapshotPage, IRefreshablePage
{
    /// <summary>构造次数（用于验证原地展开 / 收起与面板切换行为）。</summary>
    public static int ConstructionCount;

    private readonly AppServices _services;
    private readonly bool _snapshot;
    private string? _expandedAgent;

    public AgentsPage(AppServices services, string? anchor, bool snapshot) : base(snapshot)
    {
        ConstructionCount++;
        _services = services;
        _snapshot = snapshot;
        _expandedAgent = RouteAnchors.AgentsExpandedAgent(anchor);
        Content = _services.Report is null ? EmptyHost() : BuildLoadedContent();

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _expandedAgent is not null)
            {
                _expandedAgent = null;
                Rebuild();
                e.Handled = true;
            }
        };
    }

    /// <summary>当前展开详情的 agent id（测试 / 调试用）。</summary>
    public string? ExpandedAgent => _expandedAgent;

    /// <summary>原地重建内容，保留页面实例、展开状态与滚动位置。</summary>
    private void Rebuild()
    {
        var keepOffset = !_snapshot ? TargetOffset : 0;
        // 不在这里收悬停卡：同一个 id 的行重建后会重新接上（钉住的卡片不因刷新消失）。
        Content = _services.Report is null ? EmptyHost() : BuildLoadedContent();
        if (keepOffset > 0) RestoreOffsetLater(keepOffset);
    }

    bool IRefreshablePage.TryRefresh()
    {
        if (_services.Report is null) return false;
        Rebuild();
        return true;
    }

    private static Control EmptyHost() => new Panel();

    private Control BuildLoadedContent()
    {
        var report = _services.Report!;
        var now = _services.Now;
        var ctx = new RangeContext(report, _services.Settings.GetString(SettingsKeys.TimeRange), now);
        var filtered = ctx.Filtered();
        var quotaNow = AgentSummary.QuotaReference(report, now, _services.SnapshotMode);
        var summary = AgentSummary.Build(report, filtered, now: now, quotaNow: quotaNow);
        var currency = report.Currency;

        // Mac：没有卡片，扁平排版（VStack 14，页边距 8，内容缩进 16）。
        var root = Ui.V(14);
        root.Children.Add(Header(report, ctx, summary, currency));

        if (summary.Rows.Count == 0)
        {
            var emptyText = Ui.Text(L10n.Tr("agents.empty"), 11.5, null, Palette.Secondary, wrap: true);
            emptyText.Margin = new Thickness(Metrics.ListInset, 12);
            root.Children.Add(emptyText);
        }
        else
        {
            var quotaLabelWidth = SharedQuotaLabelWidth(summary.Rows);
            var list = Ui.V(0);
            for (var i = 0; i < summary.Rows.Count; i++)
            {
                if (i > 0) list.Children.Add(Widgets.RowDivider(Metrics.ListInset, Metrics.ListInset));
                list.Children.Add(AgentRow(report, summary.Rows[i], currency, quotaLabelWidth));
            }
            root.Children.Add(list);
        }

        var footer = Ui.Text(
            L10n.TrL(null, "overview.generated_footer", Fmt.Timestamp(report.GeneratedAt), report.SchemaVersion),
            10, null, Palette.Tertiary);
        footer.Margin = new Thickness(Metrics.ListInset, 2, Metrics.ListInset, 0);
        root.Children.Add(footer);

        root.Margin = new Thickness(Metrics.FlatPagePadding, 8, Metrics.FlatPagePadding, 10);
        return root;
    }

    // MARK: - 顶部汇总 + 占比条 + 图例

    private Control Header(UsageReport report, RangeContext ctx, AgentSummaryReport summary, string currency)
    {
        var box = Ui.V(8);
        var note = report.CostNoteDisplayText;

        // 第一行（Mac）：左边是成本说明的 info 图标，右边是按内容收窄的范围胶囊。
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6 };
        if (note is not null)
        {
            var info = new Border
            {
                Background = Brushes.Transparent,
                VerticalAlignment = VerticalAlignment.Center,
                Child = Icons.InfoCircle(10.5, Palette.Secondary),
            };
            ToolTip.SetTip(info, note);
            top.Children.Add(info);
        }
        var picker = new RangePicker(
            _services.Settings.Str(SettingsKeys.TimeRange, SettingsDefaults.TimeRange),
            ctx.Range, ctx.ResetAvailable, ctx.CycleAvailable,
            raw =>
            {
                _services.Settings.Set(SettingsKeys.TimeRange, raw);
                _services.NotifyChanged();
            });
        Grid.SetColumn(picker, 1);
        top.Children.Add(picker);
        box.Children.Add(top);
        if (ctx.Custom is { } custom)
        {
            box.Children.Add(CustomRangeControls.Fields(_services.Settings, custom, () => _services.NotifyChanged()));
        }

        // 日历按钮在总额那一块的右上角（Mac 的 overlay）：总额让出右边一列。
        var metrics = HeaderMetrics(summary, currency);
        if (note is not null) ToolTip.SetTip(metrics, note);
        var totals = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        totals.Children.Add(metrics);
        var calendar = CustomRangeControls.CalendarButton(_services.Settings, report, ctx.Range,
            () => _services.NotifyChanged());
        calendar.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(calendar, 1);
        totals.Children.Add(calendar);
        box.Children.Add(totals);

        if (ctx.CaptionResult is { } caption)
        {
            box.Children.Add(new RangeCaptionLine(caption));
        }

        if (summary.Rows.Count > 0)
        {
            var shareBlock = Ui.V(6);
            shareBlock.Children.Add(AgentProportionBar(summary.Rows));
            shareBlock.Children.Add(TopLegend(summary.Rows));
            box.Children.Add(shareBlock);
        }

        box.Margin = new Thickness(Metrics.ListInset, 0, Metrics.ListInset, 0);
        return box;
    }

    /// <summary>
    /// 总额那一行（Mac 的 <c>ViewThatFits</c>）：金额 · token · credits 放得下就一行；
    /// 放不下时金额独占一行，token 和 credits 用 12.5 号排在下面，行尾不会落单一个「·」。
    /// </summary>
    private static Control HeaderMetrics(AgentSummaryReport summary, string currency)
    {
        var cost = Fmt.Money(summary.TotalCost, currency);
        var tokens = L10n.TrL(null, "overview.tokens_count", Fmt.Tokens(summary.TotalTokens));
        var credits = summary.TotalCredits > 0
            ? L10n.TrL(null, "overview.credits_count", Fmt.Credits(summary.TotalCredits))
            : null;

        // 比内容宽度少 2px，避免刚好卡在边界上。
        const double width = Metrics.FlatContentWidth - 2;
        var costWidth = Type.MeasureWidth(cost, 22, FontWeight.SemiBold, Type.Rounded);
        var dotWidth = Type.MeasureWidth("·", 14, FontWeight.Medium);
        double Part(string text) => 6 + dotWidth + 6 + Type.MeasureWidth(text, 13.5, FontWeight.Medium, Type.Rounded);
        var oneLine = costWidth + Part(tokens) + (credits is null ? 0 : Part(credits));
        var fits = oneLine <= width;

        // 单独一行还放不下时金额最多缩到 0.75 倍（Mac 的 minimumScaleFactor）。
        var costText = Ui.Text(cost, fits ? 22 : 22 * Math.Clamp(width / costWidth, 0.75, 1), FontWeight.SemiBold,
            Palette.Foreground, maxLines: 1, family: Type.Rounded);
        costText.TextTrimming = TextTrimming.CharacterEllipsis;

        TextBlock Figure(string text)
        {
            var block = Ui.Text(text, fits ? 13.5 : 12.5, FontWeight.Medium, Palette.Secondary, maxLines: 1,
                family: Type.Rounded);
            block.VerticalAlignment = VerticalAlignment.Center;
            return block;
        }

        TextBlock Separator()
        {
            var dot = Ui.Text("·", fits ? 14 : 12.5, FontWeight.Medium, Palette.Tertiary, maxLines: 1);
            dot.VerticalAlignment = VerticalAlignment.Center;
            return dot;
        }

        var line = Ui.H(fits ? 6 : 5);
        if (fits)
        {
            costText.VerticalAlignment = VerticalAlignment.Bottom;
            line.Children.Add(costText);
            line.Children.Add(Separator());
        }
        line.Children.Add(Figure(tokens));
        if (credits is not null)
        {
            line.Children.Add(Separator());
            var creditsText = Figure(credits);
            ToolTip.SetTip(creditsText, L10n.Tr("common.credits_help"));
            line.Children.Add(creditsText);
        }
        if (fits) return line;

        var stack = Ui.V(2);
        stack.Children.Add(costText);
        stack.Children.Add(line);
        return stack;
    }

    private static Control AgentProportionBar(IReadOnlyList<AgentSummaryRow> rows)
    {
        var segments = rows.Select(r => (
            Weight: r.Share,
            Brush: Palette.Agent(r.Agent),
            Tip: (string?)$"{r.Label} · {Fmt.Tokens(r.Tokens)} ({Fmt.Percent(r.Share)})",
            OnClick: (Action?)null)).ToList();

        var bar = new ProportionBarControl(segments, height: 8, gap: 1.5, minWidth: 2);
        var host = new Border
        {
            Height = 8,
            CornerRadius = new CornerRadius(3.5),
            ClipToBounds = true,
            Child = bar,
        };
        // Mac 这里只给辅助功能一个名字；悬停提示在各段上。
        AutomationProperties.SetName(host, L10n.Tr("agents.tokens_share_help"));
        return host;
    }

    private static Control TopLegend(IReadOnlyList<AgentSummaryRow> rows)
    {
        const int maxShown = 4;
        var wrap = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var shownCount = Math.Min(rows.Count, maxShown);
        for (var i = 0; i < shownCount; i++)
        {
            var row = rows[i];
            var item = Ui.H(4);
            item.Margin = new Thickness(0, 0, 9, 3);
            item.Children.Add(new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(1.5),
                Background = Palette.Agent(row.Agent),
                VerticalAlignment = VerticalAlignment.Center,
            });
            item.Children.Add(Ui.Text($"{row.Label} {Fmt.Percent(row.Share)}", 10, null,
                Palette.Secondary, maxLines: 1));
            wrap.Children.Add(item);
        }

        var overflow = rows.Count - shownCount;
        if (overflow > 0)
        {
            var more = Ui.Text($"+{overflow}", 10, null, Palette.Tertiary, maxLines: 1);
            more.VerticalAlignment = VerticalAlignment.Center;
            more.Margin = new Thickness(0, 0, 0, 3);
            wrap.Children.Add(more);
        }
        return wrap;
    }

    // MARK: - 单个 Agent 行 + 旁边的详情卡

    private Control AgentRow(UsageReport report, AgentSummaryRow row, string currency, double quotaLabelWidth)
    {
        var agent = row.Agent;
        var isPinned = _expandedAgent == agent;
        var accent = Palette.Agent(agent);

        var headerBox = Ui.V(5);

        // 第一行：色点 + agent 名（+ 套餐·月费）…… token + 花费 + (credits) + (倍数)
        var identity = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 6,
            VerticalAlignment = VerticalAlignment.Top,
        };
        var dot = Ui.Dot(agent, 7);
        var label = Ui.Text(row.Label, NameSize, FontWeight.SemiBold, Palette.Foreground, maxLines: 1);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(label, 1);
        identity.Children.Add(dot);
        identity.Children.Add(label);

        var metrics = Ui.H(5);
        metrics.VerticalAlignment = VerticalAlignment.Top;
        void Metric(string text, double size, FontWeight weight, IBrush brush)
        {
            var block = Ui.Text(text, size, weight, brush, maxLines: 1, family: Type.Rounded);
            block.Margin = new Thickness(0, BaselineShift(size), 0, 0);
            metrics.Children.Add(block);
        }
        Metric(Fmt.Tokens(row.Tokens), 12, FontWeight.SemiBold, Palette.Foreground);
        Metric(Fmt.Money(row.Cost, currency), 11, FontWeight.Medium, Palette.Secondary);
        if (row.Credits > 0)
        {
            Metric(L10n.TrL(null, "overview.credits_count", Fmt.Credits(row.Credits)), 11, FontWeight.Medium,
                Palette.Secondary);
        }
        if (row.Multiplier is { } mult) Metric(Fmt.Multiple(mult), 11, FontWeight.SemiBold, accent);

        TextBlock? plan = null;
        if (row.Subscription is { } sub)
        {
            var price = Fmt.PerMonth(sub.MonthlyPriceUsd, currency);
            var planText = sub.MonthlyPriceUsd is not null ? $"{sub.PlanLabel} · {price}" : sub.PlanLabel;
            plan = Ui.Text(planText, 10, null, Palette.Secondary, maxLines: 1);
            plan.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        headerBox.Children.Add(new AgentHeadLine(identity, plan, metrics, BaselineShift(10)));

        // 分段刻度额度条
        if (row.QuotaRows.Count > 0)
        {
            var quotaList = Ui.V(3.5);
            quotaList.Margin = new Thickness(12, 0, 0, 0);
            foreach (var q in row.QuotaRows)
            {
                quotaList.Children.Add(QuotaTickRow(agent, q, quotaLabelWidth));
            }
            headerBox.Children.Add(quotaList);
        }

        // 外层的 1px 描边占掉一圈，内边距各减 1。
        var headerInner = new Border
        {
            Padding = new Thickness(Metrics.ListInset - 1, 7),
            Child = headerBox,
        };

        var rowClickable = new Clickable(
            headerInner,
            () =>
            {
                _expandedAgent = _expandedAgent == agent ? null : agent;
                Rebuild();
            },
            radius: Metrics.RowRadius,
            hoverFill: false);

        // Mac 的 RowButtonStyle：悬停 / 钉住时高亮 + 浅描边 + 淡阴影 + 放大，按下更深并缩小。
        rowClickable.BorderThickness = new Thickness(1);
        void Paint(bool hovered, bool pressed)
        {
            var lit = hovered || isPinned;
            rowClickable.Background = pressed ? Palette.RowPressed : lit ? Palette.RowHover : Brushes.Transparent;
            rowClickable.BorderBrush = lit ? new SolidColorBrush(Colors.White, 0.15) : Brushes.Transparent;
            // 截图走的是 RenderTargetBitmap 的即时渲染器，带阴影的 Border 会把子控件画丢（真机的合成器没这问题），
            // 所以截图里不挂阴影。
            rowClickable.BoxShadow = lit && !Motion.Snapshot ? BoxShadows.Parse("0 1 3 0 #1A000000") : default;
        }
        RowScale.Attach(rowClickable, includeHandled: true, Paint, highlighted: isPinned);
        Paint(false, false);

        // 悬停预览、点击钉住都是面板旁边那张卡（和 Mac 一样，页面里不做内联展开）；
        // 指针能移进卡里，复制按钮和项目跳转可用。
        HoverLayer.Attach(rowClickable, RouteAnchors.AgentsExpandedPrefix + agent,
            () => BuildDetailContent(report, row, currency, DetailMode.Card, OpenProjectAction(report),
                CopyButton(report, agent), _services.AgySwitch, () => PinAgent(agent)),
            new HoverCardOptions(Pinned: isPinned, OnDismiss: () => Unpin(agent)));
        return rowClickable;
    }

    /// <summary>钉住的卡被关掉（Esc、面板收起、那一行没了）：页面记的状态跟着清掉。</summary>
    private void Unpin(string agent)
    {
        if (_expandedAgent != agent) return;
        _expandedAgent = null;
        Rebuild();
    }

    /// <summary>
    /// 卡里点了「切换」就把卡钉住：确认框和结果不能因为指针移开就没了（和概览的额度卡一样，Mac 那边是模态框）。
    /// </summary>
    private void PinAgent(string agent)
    {
        if (_expandedAgent == agent) return;
        _expandedAgent = agent;
        Rebuild();
    }

    private const double NameSize = 12.5;

    /// <summary>不同字号按基线对齐：小字往下挪这么多（行内文字的基线大约在 1.09 倍字号处）。</summary>
    private static double BaselineShift(double size) => 1.09 * (NameSize - size);

    /// <summary>
    /// 行的第一行（Mac 的 <c>ViewThatFits</c>）：套餐·月费放得下就跟在名字后面，
    /// 放不下折到第二行，数字和倍数始终完整。
    /// </summary>
    private sealed class AgentHeadLine : Panel
    {
        private const double PlanGap = 6;
        /// <summary>单行时名字那组和数字之间至少留这么宽（Mac：间距 5 + Spacer 6 + 间距 5）。</summary>
        private const double MetricsGap = 16;
        private const double PlanIndent = 13;
        private const double LineGap = 2;

        private readonly Control _identity;
        private readonly Control? _plan;
        private readonly Control _metrics;
        private readonly double _planShift;
        private bool _inline = true;

        public AgentHeadLine(Control identity, Control? plan, Control metrics, double planShift)
        {
            _identity = identity;
            _plan = plan;
            _metrics = metrics;
            _planShift = planShift;
            Children.Add(identity);
            if (plan is not null) Children.Add(plan);
            Children.Add(metrics);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = double.IsFinite(availableSize.Width) ? availableSize.Width : Metrics.FlatContentWidth;
            var unbounded = new Size(double.PositiveInfinity, double.PositiveInfinity);
            _identity.Measure(unbounded);
            _plan?.Measure(unbounded);
            _metrics.Measure(unbounded);
            _inline = _plan is null ||
                _identity.DesiredSize.Width + PlanGap + _plan.DesiredSize.Width + MetricsGap +
                _metrics.DesiredSize.Width <= width;

            var room = Math.Max(width - _metrics.DesiredSize.Width - PlanGap, 0);
            if (_identity.DesiredSize.Width > room) _identity.Measure(new Size(room, double.PositiveInfinity));
            if (!_inline) _plan!.Measure(new Size(Math.Max(width - PlanIndent, 0), double.PositiveInfinity));

            var height = FirstLineHeight();
            if (!_inline) height += LineGap + _plan!.DesiredSize.Height;
            return new Size(width, height);
        }

        private double FirstLineHeight()
        {
            var height = Math.Max(_identity.DesiredSize.Height, _metrics.DesiredSize.Height);
            return _inline && _plan is not null ? Math.Max(height, _plan.DesiredSize.Height + _planShift) : height;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var first = FirstLineHeight();
            var metricsWidth = _metrics.DesiredSize.Width;
            var identityWidth = Math.Min(_identity.DesiredSize.Width,
                Math.Max(finalSize.Width - metricsWidth - PlanGap, 0));
            _identity.Arrange(new Rect(0, 0, identityWidth, first));
            _metrics.Arrange(new Rect(Math.Max(finalSize.Width - metricsWidth, 0), 0, metricsWidth, first));
            if (_plan is null) return finalSize;
            _plan.Arrange(_inline
                ? new Rect(identityWidth + PlanGap, _planShift, _plan.DesiredSize.Width, _plan.DesiredSize.Height)
                : new Rect(PlanIndent, first + LineGap, Math.Max(finalSize.Width - PlanIndent, 0),
                    _plan.DesiredSize.Height));
            return finalSize;
        }
    }

    // MARK: - 详情内容（旁边的详情卡和分享图共用）

    /// <summary>详情内容出现的两个地方：面板旁边的卡、复制出去的分享图。</summary>
    internal enum DetailMode { Card, Share }

    /// <param name="switcher">Antigravity 账号切换（没开时为 null）。分享图永远不传：没有按钮、徽标和确认框。</param>
    /// <param name="beforeSwitch">点了「切换」之前调用（把卡钉住）。</param>
    internal static Control BuildDetailContent(
        UsageReport report,
        AgentSummaryRow row,
        string currency,
        DetailMode mode,
        Action<string>? openProject = null,
        Control? trailing = null,
        AgyAccountSwitcher? switcher = null,
        Action? beforeSwitch = null)
    {
        var accent = Palette.Agent(row.Agent);
        var share = mode == DetailMode.Share;
        var box = Ui.V(9);

        // 套餐名占剩下的宽度、放不下就省略号（不能压到右边的复制按钮上）。
        var head = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"),
            ColumnSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        head.Children.Add(Ui.Dot(row.Agent, 7));
        var name = Ui.Text(row.Label, 12, FontWeight.SemiBold, Palette.Foreground, maxLines: 1);
        Grid.SetColumn(name, 1);
        head.Children.Add(name);
        if (row.Subscription is { } sub)
        {
            var plan = Ui.Text(sub.PlanLabel, 11, null, Palette.Secondary, maxLines: 1);
            plan.TextTrimming = TextTrimming.CharacterEllipsis;
            plan.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(plan, 2);
            head.Children.Add(plan);
        }
        box.Children.Add(trailing is null ? head : Ui.Row(head, trailing));

        // 1. Tokens & Cache hit rate
        box.Children.Add(TokensBlock(row));

        box.Children.Add(Ui.Hairline());
        box.Children.Add(PerfBlock(row));

        // 2. Antigravity account shares（卡片里没有用量时也列出配置过的账号，分享图不变）
        IReadOnlyList<AntigravityAccountShare> accountShares = share || row.Agent != "antigravity"
            ? row.AntigravityAccountShares
            : AntigravityAccountLogic.DisplayShares(row.AntigravityAccountShares, report.AntigravityAccounts?.Accounts);
        if (accountShares.Count > 0)
        {
            box.Children.Add(Ui.Hairline());
            // 分享图里不传账号信息：没有徽标、按钮和确认框。
            var agy = share || row.Agent != "antigravity" ? null : report.AntigravityAccounts;
            box.Children.Add(ByAccountBlock(accountShares, agy, currency, accent, share ? null : switcher,
                beforeSwitch));
        }

        // 3. Top models (up to 8 + Others)
        if (row.Models.Count > 0)
        {
            box.Children.Add(Ui.Hairline());
            box.Children.Add(ModelsBlock(row, currency));
        }

        // 4. Where the money went (up to 4 + Others)
        if (row.ProjectShares.Count > 0)
        {
            box.Children.Add(Ui.Hairline());
            box.Children.Add(WhereMoneyWentBlock(
                report, row, currency, accent, share ? null : openProject, share));
        }

        return box;
    }

    /// <summary>详情里的小节标题（Mac 的 <c>SectionTitle</c>）。</summary>
    private static TextBlock SectionTitle(string key) => Ui.SectionTitle(L10n.Tr(key));

    private Action<string> OpenProjectAction(UsageReport report) => projectId =>
    {
        var sorted = report.Projects.OrderByDescending(p => p.Cost).ToList();
        var idx = sorted.FindIndex(p => p.Id == projectId);
        if (idx < 0) idx = 0;
        // 先收起钉住的卡，再跳过去（和 Mac 一样）。
        _expandedAgent = null;
        HoverLayer.Current?.Hide();
        _services.RequestNavigate(AppRoute.Project(projectId, idx));
    };

    /// <summary>详情卡右上角的「复制用量图片」。复制成功后换成勾，约 1.6 秒后换回来。</summary>
    private Control CopyButton(UsageReport report, string agent)
    {
        var glyphs = new Panel { Width = 22, Height = 22 };
        var inner = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(Palette.ForegroundColor, 0.06),
            Child = glyphs,
        };
        DispatcherTimer? timer = null;
        Clickable? button = null;
        void Show(bool copied)
        {
            glyphs.Children.Clear();
            var glyph = copied
                ? Icons.Check(11, Palette.Agent(agent))
                : Icons.Photo(11, Palette.Secondary);
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.VerticalAlignment = VerticalAlignment.Center;
            glyphs.Children.Add(glyph);
            ToolTip.SetTip(button!, L10n.Tr(copied ? "menu.copied" : "menu.copy_usage_image"));
        }
        button = new Clickable(inner, () =>
        {
            if (!CopyAgentImage(report, agent)) return;
            Show(true);
            timer?.Stop();
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
            timer.Tick += (_, _) =>
            {
                timer?.Stop();
                Show(false);
            };
            timer.Start();
        }, radius: 11, hoverFill: false);
        Show(false);
        button.VerticalAlignment = VerticalAlignment.Center;
        return button;
    }

    private bool CopyAgentImage(UsageReport report, string agent)
    {
        try
        {
            var hidden = ProjectPrefs.Parse(_services.Settings.Str(SettingsKeys.HiddenProjects, ""));
            // 临时目录和总览一样不当项目列出；总额不变。
            var pinned = ProjectPrefs.Parse(_services.Settings.Str(SettingsKeys.PinnedProjects, ""));
            hidden.UnionWith(TemporaryProjects.Ids(report.Projects, pinned));
            var image = ShareImageRunner.RenderAgent(
                report, _services.Settings.GetString(SettingsKeys.TimeRange), agent, _services.Now, hidden);
            if (image is null) return false;
            var owner = TopLevel.GetTopLevel(this)?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            return ShareClipboard.TrySetPng(image.Png, image.Width, image.Height, image.Bgra, owner);
        }
        catch (Exception e)
        {
            System.Diagnostics.Trace.WriteLine($"kanjo: agent share image failed: {e.Message}");
            return false;
        }
    }

    private static Control PerfBlock(AgentSummaryRow row)
    {
        var perf = row.Perf;
        var tps = perf?.Tps;
        var ttft = perf?.TtftMedian;
        var caption = perf is { SampleCount: > 0 }
            ? L10n.TrL(null, perf.SampleCount == 1 ? "agents.detail.samples.singular" : "agents.detail.samples.plural", perf.SampleCount)
            : L10n.Tr("agents.detail.no_samples");

        var box = Ui.V(5);
        box.Children.Add(Ui.Row(
            SectionTitle("agents.detail.performance"),
            Ui.Text(caption, 9.5, null, Palette.Tertiary, maxLines: 1)));

        Control Stat(string key, string value, bool hasValue)
        {
            var cell = Ui.V(1);
            cell.Children.Add(Ui.Text(L10n.Tr(key), 9.5, null, Palette.Secondary, maxLines: 1));
            cell.Children.Add(Ui.Text(value, 11.5, FontWeight.Medium,
                hasValue ? Palette.Foreground : Palette.Tertiary, maxLines: 1, family: Type.Rounded));
            return cell;
        }

        var stats = Ui.H(16);
        stats.Children.Add(Stat("agents.detail.output_speed",
            tps is { } speed ? L10n.TrL(null, "agents.detail.tok_per_sec", PerfStats.FormatSpeedNumber(speed)) : "—",
            tps is not null));
        stats.Children.Add(Stat("agents.detail.ttft_median", PerfStats.FormatTtft(ttft), ttft is not null));
        box.Children.Add(stats);
        return box;
    }

    private static Control TokensBlock(AgentSummaryRow row)
    {
        var t = row.TokenBreakdown;
        var box = Ui.V(6);

        var header = Ui.Row(
            SectionTitle("agents.detail.tokens"),
            Ui.Text(
                $"{L10n.Tr("agents.detail.cache_hit")} {(row.CacheHitRate is { } hit ? Fmt.Percent(hit) : "—")}",
                10, FontWeight.Medium, Palette.Secondary, maxLines: 1));
        box.Children.Add(header);

        var parts = new List<(double Weight, IBrush Brush, string? Tip, Action? OnClick)>();
        if (t.Input > 0) parts.Add((t.Input, Palette.TokenInput, null, null));
        if (t.Output > 0) parts.Add((t.Output, Palette.TokenOutput, null, null));
        if (t.CacheRead > 0) parts.Add((t.CacheRead, Palette.TokenCacheRead, null, null));
        if (t.CacheWrite > 0) parts.Add((t.CacheWrite, Palette.TokenCacheWrite, null, null));
        if (parts.Count > 0)
        {
            box.Children.Add(new Border
            {
                Height = 3.5,
                CornerRadius = new CornerRadius(1.75),
                ClipToBounds = true,
                Child = new ProportionBarControl(parts, height: 3.5, gap: 1, minWidth: 2),
            });
        }

        var stats = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions = new ColumnDefinitions("*,*,*,*"),
        };
        AddTokenStat(stats, 0, L10n.Tr("project.token.input"), t.Input, Palette.TokenInput);
        AddTokenStat(stats, 1, L10n.Tr("project.token.output"), t.Output, Palette.TokenOutput);
        AddTokenStat(stats, 2, L10n.Tr("project.token.cache_read"), t.CacheRead, Palette.TokenCacheRead);
        AddTokenStat(stats, 3, L10n.Tr("project.token.cache_write"), t.CacheWrite, Palette.TokenCacheWrite);
        box.Children.Add(stats);

        return box;
    }

    private static void AddTokenStat(Grid grid, int col, string label, long count, IBrush color)
    {
        var cell = Ui.V(1);
        var dot = new Ellipse
        {
            Width = 5,
            Height = 5,
            Fill = color,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // 文字只能占这一列剩下的宽度，放不下时省略（横向 StackPanel 给的是无限宽，永远不会省略）。
        var titleRow = HoverCards.Labelled(dot, Ui.Text(label, 9.5, null, Palette.Secondary, maxLines: 1));
        dot.Margin = new Thickness(0, 0, 3.5, 0);
        cell.Children.Add(titleRow);
        cell.Children.Add(Ui.Text(Fmt.Tokens(count), 11, FontWeight.Medium, Palette.Foreground,
            maxLines: 1, family: Type.Rounded));
        Grid.SetColumn(cell, col);
        grid.Children.Add(cell);
    }

    /// <param name="agy">账号信息（用来认当前账号和挂切换按钮）；分享图里为 null。</param>
    /// <param name="switcher">切换开着时才有；为 null 时和概览的额度卡一样，只说一句「关着」。</param>
    private static Control ByAccountBlock(
        IReadOnlyList<AntigravityAccountShare> shares,
        AntigravityAccounts? agy,
        string currency,
        IBrush accent,
        AgyAccountSwitcher? switcher,
        Action? beforeSwitch)
    {
        var box = Ui.V(6);
        box.Children.Add(SectionTitle("agents.detail.by_account"));

        var list = Ui.V(6);
        foreach (var acc in shares)
        {
            var isDimmed = acc.Tokens == 0 && acc.CostUsd == 0;
            var item = Ui.V(2.5);

            var matched = MatchedAccount(agy, acc.Email);
            var isCurrent = matched is not null && AntigravityAccountLogic.IsCurrent(matched, agy!.Current);
            var action = matched is not null && switcher is not null && !isCurrent
                ? HoverCards.AccountAction(matched, agy!.Current, switcher, beforeSwitch)
                : null;

            var name = new MiddleTruncatedText(
                acc.DisplayName, 10.5,
                isDimmed ? Palette.Secondary : Palette.Foreground,
                Type.Font,
                isDimmed ? FontWeight.Normal : FontWeight.Medium);
            if (!string.IsNullOrEmpty(acc.Email)) ToolTip.SetTip(name, acc.Email);

            var right = Ui.H(4);
            right.Margin = new Thickness(6, 0, 0, 0);
            right.Children.Add(Ui.Text(Fmt.Tokens(acc.Tokens), 10.5, FontWeight.Medium,
                isDimmed ? Palette.Tertiary : Palette.Foreground, maxLines: 1, family: Type.Rounded));
            right.Children.Add(Ui.Text("·", 9.5, null, Palette.Tertiary, maxLines: 1));
            right.Children.Add(Ui.Text(Fmt.Percent(acc.Share), 10.5, FontWeight.SemiBold,
                isDimmed ? Palette.Tertiary : accent, maxLines: 1, family: Type.Rounded));
            right.Children.Add(Ui.Text("·", 9.5, null, Palette.Tertiary, maxLines: 1));
            right.Children.Add(Ui.Text(Fmt.Money(acc.CostUsd, currency), 10.5, FontWeight.Medium,
                isDimmed ? Palette.Tertiary : Palette.Secondary, maxLines: 1, family: Type.Rounded));
            // 有切换按钮时分两行（名字 · 按钮，数字靠右下），和 Mac 一样；按钮不跟着变淡。
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            line.Children.Add(name);
            var bar = new QuotaBar(acc.Share, accent, 3);
            if (isDimmed) name.Opacity = right.Opacity = bar.Opacity = 0.5;

            if (action is not null)
            {
                action.Margin = new Thickness(6, 0, 0, 0);
                action.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(action, 2);
                line.Children.Add(action);
                right.HorizontalAlignment = HorizontalAlignment.Right;
                item.Children.Add(line);
                item.Children.Add(right);
            }
            else
            {
                if (isCurrent)
                {
                    var badge = Ui.Text(L10n.Tr("overview.agy.current_badge"), 9.5, FontWeight.SemiBold, accent,
                        maxLines: 1);
                    badge.VerticalAlignment = VerticalAlignment.Center;
                    badge.Margin = new Thickness(4, 0, 0, 0);
                    Grid.SetColumn(badge, 1);
                    line.Children.Add(badge);
                }
                Grid.SetColumn(right, 2);
                line.Children.Add(right);
                item.Children.Add(line);
            }
            item.Children.Add(bar);
            list.Children.Add(item);
        }
        box.Children.Add(list);

        if (agy is not null && switcher is not null)
        {
            if (switcher.Confirmation is { } pending) box.Children.Add(HoverCards.SwitchConfirmation(switcher, pending));
            if (switcher.Status is { } status) box.Children.Add(HoverCards.SwitchStatusLine(status));
        }
        else if (agy is not null && agy.Accounts.Any(a => !AntigravityAccountLogic.IsCurrent(a, agy.Current)))
        {
            box.Children.Add(Ui.Text(WindowsL10n.Tr("overview.agy.switch_mac_only"), 10, null,
                Palette.Secondary, wrap: true));
        }
        return box;
    }

    /// <summary>用量行对应的账号（邮箱大小写不敏感）；未归属的用量或没有账号信息时为 null。</summary>
    private static AntigravityAccount? MatchedAccount(AntigravityAccounts? agy, string? email) =>
        agy is null || string.IsNullOrEmpty(email)
            ? null
            : agy.Accounts.FirstOrDefault(a => a.Email.Equals(email, StringComparison.OrdinalIgnoreCase));

    private static Control ModelsBlock(AgentSummaryRow row, string currency)
    {
        var hasCredits = row.Models.Any(m => m.Credits > 0);
        var box = Ui.V(5);
        box.Children.Add(SectionTitle("agents.detail.models"));

        var grid = new Grid
        {
            ColumnSpacing = 5,
            RowSpacing = 4,
            ColumnDefinitions = hasCredits
                ? new ColumnDefinitions("*,Auto,Auto,Auto,Auto,Auto")
                : new ColumnDefinitions("*,Auto,Auto,Auto,Auto"),
        };

        void Place(Control child, int r, int c, bool right = false)
        {
            if (right)
            {
                child.HorizontalAlignment = HorizontalAlignment.Right;
                if (child is TextBlock tb) tb.TextAlignment = TextAlignment.Right;
            }
            child.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(child, r);
            Grid.SetColumn(child, c);
            grid.Children.Add(child);
        }

        // Header row
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Place(Ui.Text(L10n.Tr("project.model"), 9.5, null, Palette.Tertiary, maxLines: 1), 0, 0);
        Place(Ui.Text(L10n.Tr("project.section.tokens"), 9.5, null, Palette.Tertiary, maxLines: 1), 0, 1, right: true);
        Place(Ui.Text(L10n.Tr("agents.detail.models.hit"), 9.5, null, Palette.Tertiary, maxLines: 1), 0, 2, right: true);
        Place(Ui.Text(L10n.Tr("agents.detail.models.speed"), 9.5, null, Palette.Tertiary, maxLines: 1), 0, 3, right: true);
        Place(Ui.Text(L10n.Tr("project.cost"), 9.5, null, Palette.Tertiary, maxLines: 1), 0, 4, right: true);
        if (hasCredits)
        {
            Place(Ui.Text(L10n.Tr("project.credits"), 9.5, null, Palette.Tertiary, maxLines: 1), 0, 5, right: true);
        }

        var rowIndex = 1;
        foreach (var m in row.Models)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Control nameCell;
            var modelName = new MiddleTruncatedText(m.Model, 9.5, Palette.Foreground, Type.Mono);
            if (m.Estimated)
            {
                var nameGrid = new Grid
                {
                    ColumnSpacing = 3,
                    ColumnDefinitions =
                    {
                        new ColumnDefinition(new GridLength(1, GridUnitType.Star)) { MinWidth = 0 },
                        new ColumnDefinition(GridLength.Auto),
                    },
                };
                Grid.SetColumn(modelName, 0);
                var badge = Widgets.Badge(L10n.Tr("project.estimated"), BadgeStyle.Warn,
                    L10n.Tr("project.estimated_help"));
                Grid.SetColumn(badge, 1);
                nameGrid.Children.Add(modelName);
                nameGrid.Children.Add(badge);
                nameCell = nameGrid;
            }
            else
            {
                nameCell = modelName;
            }

            Place(nameCell, rowIndex, 0);
            Place(Ui.Text(Fmt.Tokens(m.Tokens.Total), 10, null, Palette.Secondary, maxLines: 1), rowIndex, 1, right: true);
            Place(Ui.Text(
                m.CacheHitRate is { } hit ? Fmt.Percent(hit) : "—",
                9.5, null, m.CacheHitRate is null ? Palette.Tertiary : Palette.Secondary, maxLines: 1),
                rowIndex, 2, right: true);
            var modelTps = m.Perf?.Tps;
            Place(Ui.Text(
                modelTps is { } speed ? PerfStats.FormatSpeedNumber(speed) + "/s" : "—",
                9.5, null, modelTps is null ? Palette.Tertiary : Palette.Secondary, maxLines: 1),
                rowIndex, 3, right: true);
            Place(Ui.Text(Fmt.Money(m.Cost, currency), 10, FontWeight.Medium, Palette.Foreground, maxLines: 1),
                rowIndex, 4, right: true);
            if (hasCredits)
            {
                Place(Ui.Text(Fmt.Credits(m.Credits), 10, null, Palette.Secondary, maxLines: 1),
                    rowIndex, 5, right: true);
            }
            rowIndex++;
        }

        if (row.OthersModel is { } others)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Place(Ui.Text(L10n.TrL(null, "agents.detail.models.others", others.Count),
                9.5, null, Palette.Secondary, maxLines: 1), rowIndex, 0);
            Place(Ui.Text(Fmt.Tokens(others.Tokens), 10, null, Palette.Secondary, maxLines: 1), rowIndex, 1, right: true);
            Place(Ui.Text("—", 9.5, null, Palette.Tertiary, maxLines: 1), rowIndex, 2, right: true);
            Place(Ui.Text("—", 9.5, null, Palette.Tertiary, maxLines: 1), rowIndex, 3, right: true);
            // 和 Mac 一样：这一行没有 credits 格，有 Credits 列时也空着。
            Place(Ui.Text(Fmt.Money(others.Cost, currency), 10, FontWeight.Medium, Palette.Secondary, maxLines: 1),
                rowIndex, 4, right: true);
        }

        box.Children.Add(grid);
        return box;
    }

    private static Control WhereMoneyWentBlock(
        UsageReport report, AgentSummaryRow row, string currency, IBrush accent, Action<string>? openProject, bool share)
    {
        var box = Ui.V(6);
        box.Children.Add(SectionTitle("agents.detail.where_money_went"));

        var segments = new List<(double Weight, IBrush Brush, string? Tip, Action? OnClick)>();
        for (var i = 0; i < row.ProjectShares.Count; i++)
        {
            var seg = row.ProjectShares[i];
            var segId = seg.ProjectId;
            segments.Add((
                seg.Share,
                ProjectSegmentBrush(row.Agent, i, accent),
                $"{seg.ProjectName} · {Fmt.Money(seg.Cost, currency)} ({Fmt.Percent(seg.Share)})",
                openProject is null ? null : () => openProject(segId)));
        }
        if (row.OthersProjectShare is { } othersSeg)
        {
            segments.Add((
                othersSeg.Share,
                Palette.Neutral,
                $"{L10n.Tr("agents.detail.others")} ({othersSeg.Count}) · {Fmt.Money(othersSeg.Cost, currency)} ({Fmt.Percent(othersSeg.Share)})",
                null));
        }

        box.Children.Add(new Border
        {
            Height = 7,
            CornerRadius = new CornerRadius(3),
            ClipToBounds = true,
            Child = new ProportionBarControl(segments, height: 7, gap: 1.5, minWidth: 3),
        });

        var chips = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        for (var i = 0; i < row.ProjectShares.Count; i++)
        {
            var seg = row.ProjectShares[i];
            var segId = seg.ProjectId;
            var chipContent = Ui.H(4);
            chipContent.Children.Add(new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(1.5),
                Background = ProjectSegmentBrush(row.Agent, i, accent),
                VerticalAlignment = VerticalAlignment.Center,
            });
            chipContent.Children.Add(Ui.Text($"{seg.ProjectName} {Fmt.Percent(seg.Share)}",
                10, null, Palette.Foreground, maxLines: 1));

            // 淡淡一层前景色底、没有描边（分享图固定是深色）。
            var chipBorder = new Border
            {
                Padding = new Thickness(4, 1.5),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(share ? Colors.White : Palette.ForegroundColor, 0.05),
                Child = chipContent,
            };

            Control chipControl;
            if (openProject is null)
            {
                chipControl = chipBorder;
            }
            else
            {
                var tip = $"{seg.ProjectName} · {Fmt.Money(seg.Cost, currency)} ({Fmt.Percent(seg.Share)}) · {L10n.TrL(null, "agents.detail.open_project_help", seg.ProjectName)}";
                chipControl = new Clickable(chipBorder, () => openProject(segId), tip: tip, radius: 4, hand: true);
            }
            chipControl.Margin = new Thickness(0, 0, 8, 4);
            chips.Children.Add(chipControl);
        }

        if (row.OthersProjectShare is { } others)
        {
            var othersContent = Ui.H(4);
            othersContent.Children.Add(new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(1.5),
                Background = Palette.Neutral,
                VerticalAlignment = VerticalAlignment.Center,
            });
            othersContent.Children.Add(Ui.Text(
                $"{L10n.Tr("agents.detail.others")} ({others.Count}) {Fmt.Percent(others.Share)}",
                10, null, Palette.Secondary, maxLines: 1));
            var othersBorder = new Border
            {
                Padding = new Thickness(4, 1.5),
                Background = Brushes.Transparent,
                Child = othersContent,
                Margin = new Thickness(0, 0, 8, 4),
            };
            ToolTip.SetTip(othersBorder,
                $"{L10n.Tr("agents.detail.others")} ({others.Count}) · {Fmt.Money(others.Cost, currency)} ({Fmt.Percent(others.Share)})");
            chips.Children.Add(othersBorder);
        }

        box.Children.Add(chips);
        return box;
    }

    private static IBrush ProjectSegmentBrush(string agent, int index, IBrush accent)
    {
        if (index == 0) return accent;
        string[] paletteKeys = ["codex", "grok", "antigravity", "opencode", "copilot"];
        var filtered = paletteKeys.Where(k => k != agent).ToArray();
        var key = filtered[(index - 1) % filtered.Length];
        return Palette.Agent(key);
    }

    // MARK: - 分段刻度额度条（终端风）

    private static double SharedQuotaLabelWidth(IReadOnlyList<AgentSummaryRow> rows)
    {
        double maxWidth = 0;
        foreach (var r in rows)
        {
            foreach (var q in r.QuotaRows)
            {
                var w = Type.MeasureWidth(q.Title, 9.5);
                if (w > maxWidth) maxWidth = w;
            }
        }
        if (maxWidth <= 0) return 46;
        return Math.Clamp(Math.Ceiling(maxWidth) + 2, 44, 102);
    }

    private static Control QuotaTickRow(string agent, QuotaRow row, double labelWidth)
    {
        var barBrush = SubscriptionValue.Level(row.Percent) switch
        {
            QuotaLevel.Warning => Palette.QuotaWarn,
            QuotaLevel.Critical => Palette.Bad,
            _ => Palette.Agent(agent),
        };

        var grid = new Grid
        {
            ColumnSpacing = 4,
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(labelWidth)),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(new GridLength(34)),
                new ColumnDefinition(new GridLength(1, GridUnitType.Star)) { MinWidth = 0 },
            },
        };

        var title = Ui.Text(row.Title, 9.5, null, Palette.Secondary, maxLines: 1);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(title, 0);
        grid.Children.Add(title);

        var ticks = new QuotaTickBar(row.Percent, barBrush);
        ticks.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(ticks, 1);
        grid.Children.Add(ticks);

        var pctText = row.Percent is { } p
            ? $"{(int)Math.Round(p, MidpointRounding.AwayFromZero)}%"
            : "—";
        var pct = Ui.Text(pctText, 9.5, FontWeight.SemiBold,
            row.Percent is null ? Palette.Tertiary : barBrush, maxLines: 1, family: Type.Rounded);
        pct.TextAlignment = TextAlignment.Right;
        pct.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(pct, 2);
        grid.Children.Add(pct);

        // 单行放不下时按比例缩小字号（最小 0.85×，和 Swift 版 minimumScaleFactor(0.85) 一致），避免截断。
        const double detailFontSize = 9.5;
        const double minDetailScale = 0.85;
        const double tickBarWidth = 49; // 20 segments × (1.5 + 1) − 1 gap
        var detailText = row.CompactDetailText;
        var detailSize = detailFontSize;
        // 行内容宽（已经扣掉左右内边距）− 缩进 12 − 三列定宽 − 三个列间距。
        var available = Metrics.FlatContentWidth - 12 - labelWidth - tickBarWidth - 34 - 12;
        var measured = Type.MeasureWidth(detailText, detailFontSize);
        if (available > 0 && measured > available)
        {
            detailSize = Math.Max(detailFontSize * minDetailScale, detailFontSize * available / measured);
        }
        var detail = Ui.Text(detailText, detailSize, null, Palette.Secondary, maxLines: 1);
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        detail.TextAlignment = TextAlignment.Right;
        detail.VerticalAlignment = VerticalAlignment.Center;
        ToolTip.SetTip(detail, row.Detail);
        Grid.SetColumn(detail, 3);
        grid.Children.Add(detail);

        return grid;
    }

    private sealed class QuotaTickBar : Control
    {
        private const int Segments = 20;
        private const double TickWidth = 1.5;
        private const double TickHeight = 9;
        private const double TickGap = 1;
        private const double TickRadius = 0.75;

        private readonly int _filled;
        private readonly IBrush _activeBrush;

        public QuotaTickBar(double? percent, IBrush activeBrush)
        {
            _activeBrush = activeBrush;
            if (percent is { } p)
            {
                var clamped = Math.Clamp(p, 0, 100);
                _filled = (int)Math.Round(clamped / 100.0 * Segments, MidpointRounding.AwayFromZero);
            }
            Width = Segments * TickWidth + (Segments - 1) * TickGap;
            Height = TickHeight;
        }

        public override void Render(DrawingContext context)
        {
            var inactive = new SolidColorBrush(Palette.ForegroundColor, 0.14);
            for (var i = 0; i < Segments; i++)
            {
                var x = i * (TickWidth + TickGap);
                var brush = i < _filled ? _activeBrush : inactive;
                context.DrawRectangle(brush, null, new RoundedRect(new Rect(x, 0, TickWidth, TickHeight), TickRadius));
            }
        }
    }

    /// <summary>横向分段比例条（按 <see cref="AgentSummary.FittedSegmentWidths"/> 布局）。</summary>
    private sealed class ProportionBarControl : Panel
    {
        private readonly double[] _weights;
        private readonly double _height;
        private readonly double _gap;
        private readonly double _minWidth;

        public ProportionBarControl(
            IReadOnlyList<(double Weight, IBrush Brush, string? Tip, Action? OnClick)> segments,
            double height,
            double gap,
            double minWidth)
        {
            _height = height;
            _gap = gap;
            _minWidth = minWidth;
            Height = height;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            ClipToBounds = true;

            _weights = new double[segments.Count];
            for (var i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                _weights[i] = seg.Weight;
                var rect = new Border
                {
                    Background = seg.Brush,
                    Height = height,
                };
                if (!string.IsNullOrEmpty(seg.Tip)) ToolTip.SetTip(rect, seg.Tip);
                if (seg.OnClick is { } onClick)
                {
                    rect.Cursor = new Cursor(StandardCursorType.Hand);
                    rect.PointerReleased += (_, e) =>
                    {
                        if (PointerClick.Released(rect, e))
                        {
                            e.Handled = true;
                            onClick();
                        }
                    };
                }
                Children.Add(rect);
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = double.IsFinite(availableSize.Width) && availableSize.Width > 0
                ? availableSize.Width
                : Metrics.FlatContentWidth;
            foreach (var child in Children) child.Measure(new Size(width, _height));
            return new Size(width, _height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Children.Count == 0) return finalSize;
            var widths = AgentSummary.FittedSegmentWidths(finalSize.Width, _weights, _gap, _minWidth);
            SegmentRow.Arrange(this, finalSize, widths, _gap);
            return finalSize;
        }
    }
}
