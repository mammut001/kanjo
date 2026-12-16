using Avalonia;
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
/// 顶部范围选择 + 总计与横向分段占比条 + 图例 + 每个活跃 agent 一行（含占比条与分段刻度额度条）。
/// 悬停预览详情卡，点击展开/收起内联详情（Token 构成、缓存命中率、Antigravity 账号分布、Top 8 模型、花费去向）。
/// </summary>
public sealed class AgentsPage : ScrollPage, ISnapshotPage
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
        var keepOffset = !_snapshot ? VerticalOffset : 0;
        HoverLayer.Current?.Hide();
        Content = _services.Report is null ? EmptyHost() : BuildLoadedContent();
        if (keepOffset > 0) RestoreOffsetLater(keepOffset);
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

        var root = Ui.V(14);
        root.Children.Add(HeroCard(report, ctx, summary, currency));

        if (summary.Rows.Count == 0)
        {
            var emptyText = Ui.Text(L10n.Tr("agents.empty"), Type.CaptionSize, null, Palette.Secondary, wrap: true);
            root.Children.Add(Chrome.Card(emptyText, Metrics.RowInset, 14));
        }
        else
        {
            var quotaLabelWidth = SharedQuotaLabelWidth(summary.Rows);
            var list = Ui.V(0);
            for (var i = 0; i < summary.Rows.Count; i++)
            {
                if (i > 0) list.Children.Add(Widgets.RowDivider(Metrics.RowInset, Metrics.RowInset));
                list.Children.Add(AgentRow(report, summary.Rows[i], currency, quotaLabelWidth));
            }
            root.Children.Add(Chrome.CardBare(list));
        }

        var footer = Ui.Text(
            L10n.TrL(null, "overview.generated_footer", Fmt.Timestamp(report.GeneratedAt), report.SchemaVersion),
            Type.CaptionSize, null, Palette.Tertiary);
        footer.Margin = new Thickness(4, 0, 4, 0);
        root.Children.Add(footer);

        root.Margin = new Thickness(Metrics.PagePadding, 8, Metrics.PagePadding, 16);
        return root;
    }

    // MARK: - 顶部汇总卡片 + 占比条 + 图例

    private Control HeroCard(UsageReport report, RangeContext ctx, AgentSummaryReport summary, string currency)
    {
        var box = Ui.V(8);

        var picker = new RangePicker(
            _services.Settings.Str(SettingsKeys.TimeRange, SettingsDefaults.TimeRange),
            ctx.Range, ctx.ResetAvailable, ctx.CycleAvailable,
            raw =>
            {
                _services.Settings.Set(SettingsKeys.TimeRange, raw);
                _services.NotifyChanged();
            });
        box.Children.Add(picker);

        var metrics = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var costText = Ui.Text(Fmt.Money(summary.TotalCost, currency), 22, FontWeight.SemiBold,
            Palette.Foreground, maxLines: 1, family: Type.Rounded);
        costText.VerticalAlignment = VerticalAlignment.Bottom;
        costText.Margin = new Thickness(0, 0, 6, 0);
        metrics.Children.Add(costText);

        var dot1 = Ui.Text("·", 14, FontWeight.Medium, Palette.Tertiary, maxLines: 1);
        dot1.VerticalAlignment = VerticalAlignment.Center;
        dot1.Margin = new Thickness(0, 0, 6, 0);
        metrics.Children.Add(dot1);

        var tokensText = Ui.Text(
            L10n.TrL(null, "overview.tokens_count", Fmt.Tokens(summary.TotalTokens)),
            13.5, FontWeight.Medium, Palette.Secondary, maxLines: 1, family: Type.Rounded);
        tokensText.VerticalAlignment = VerticalAlignment.Center;
        tokensText.Margin = new Thickness(0, 0, 6, 0);
        metrics.Children.Add(tokensText);

        if (summary.TotalCredits > 0)
        {
            var dot2 = Ui.Text("·", 14, FontWeight.Medium, Palette.Tertiary, maxLines: 1);
            dot2.VerticalAlignment = VerticalAlignment.Center;
            dot2.Margin = new Thickness(0, 0, 6, 0);
            metrics.Children.Add(dot2);

            var creditsText = Ui.Text(
                L10n.TrL(null, "overview.credits_count", Fmt.Credits(summary.TotalCredits)),
                13.5, FontWeight.Medium, Palette.Secondary, maxLines: 1, family: Type.Rounded);
            creditsText.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(creditsText, L10n.Tr("common.credits_help"));
            metrics.Children.Add(creditsText);
        }

        if (report.CostNoteDisplayText is { } note)
        {
            var info = Icons.InfoCircle(12, Palette.Secondary);
            info.Margin = new Thickness(6, 0, 0, 0);
            info.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(info, note);
            ToolTip.SetTip(metrics, note);
            metrics.Children.Add(info);
        }
        box.Children.Add(metrics);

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

        return Chrome.Card(box, Metrics.RowInset, 12);
    }

    private static Control AgentProportionBar(IReadOnlyList<AgentSummaryRow> rows)
    {
        var segments = rows.Select(r => (
            Weight: r.Share > 0 ? r.Share : (r.Credits > 0 ? 1e-6 : 0.0),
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
        ToolTip.SetTip(host, L10n.Tr("agents.tokens_share_help"));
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
            item.Children.Add(Ui.Text($"{row.Label} {Fmt.Percent(row.Share)}", 10.5, null,
                Palette.Secondary, maxLines: 1));
            wrap.Children.Add(item);
        }

        var overflow = rows.Count - shownCount;
        if (overflow > 0)
        {
            var more = Ui.Text($"+{overflow}", 10.5, null, Palette.Tertiary, maxLines: 1);
            more.VerticalAlignment = VerticalAlignment.Center;
            more.Margin = new Thickness(0, 0, 0, 3);
            wrap.Children.Add(more);
        }
        return wrap;
    }

    // MARK: - 单个 Agent 行 + 展开/悬停详情

    private Control AgentRow(UsageReport report, AgentSummaryRow row, string currency, double quotaLabelWidth)
    {
        var isExpanded = _expandedAgent == row.Agent;
        var accent = Palette.Agent(row.Agent);

        var headerBox = Ui.V(5);

        // 第一行：色点 + agent 名 …… token + 花费 + (credits) + (倍数)
        var identity = new Grid
        {
            MinWidth = 0,
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(new GridLength(1, GridUnitType.Star)) { MinWidth = 0 },
            },
        };
        var dot = Ui.Dot(row.Agent, 7);
        var label = Ui.Text(row.Label, 13, FontWeight.SemiBold, Palette.Foreground, maxLines: 1);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.Margin = new Thickness(6, 0, 0, 0);
        label.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(dot, 0);
        Grid.SetColumn(label, 1);
        identity.Children.Add(dot);
        identity.Children.Add(label);

        var metrics = Ui.H(5);
        metrics.HorizontalAlignment = HorizontalAlignment.Right;
        metrics.VerticalAlignment = VerticalAlignment.Center;
        metrics.Margin = new Thickness(6, 0, 0, 0);
        metrics.Children.Add(Ui.Text(Fmt.Tokens(row.Tokens), 12.5, FontWeight.SemiBold,
            Palette.Foreground, maxLines: 1, family: Type.Rounded));
        metrics.Children.Add(Ui.Text(Fmt.Money(row.Cost, currency), 11.5, FontWeight.Medium,
            Palette.Secondary, maxLines: 1, family: Type.Rounded));
        if (row.Credits > 0)
        {
            var cr = Ui.Text(L10n.TrL(null, "overview.credits_count", Fmt.Credits(row.Credits)),
                11.5, FontWeight.Medium, Palette.Secondary, maxLines: 1, family: Type.Rounded);
            ToolTip.SetTip(cr, L10n.Tr("common.credits_help"));
            metrics.Children.Add(cr);
        }
        if (row.Multiplier is { } mult)
        {
            metrics.Children.Add(Ui.Text(Fmt.Multiple(mult), 11.5, FontWeight.SemiBold,
                accent, maxLines: 1, family: Type.Rounded));
        }

        var topLine = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(1, GridUnitType.Star)) { MinWidth = 0 },
                new ColumnDefinition(GridLength.Auto),
            },
        };
        Grid.SetColumn(identity, 0);
        Grid.SetColumn(metrics, 1);
        topLine.Children.Add(identity);
        topLine.Children.Add(metrics);
        headerBox.Children.Add(topLine);

        if (row.Subscription is { } sub)
        {
            var price = Fmt.PerMonth(sub.MonthlyPriceUsd, currency);
            var planText = sub.MonthlyPriceUsd is not null ? $"{sub.PlanLabel} · {price}" : sub.PlanLabel;
            var plan = Ui.Text(planText, 10.5, null, Palette.Secondary, maxLines: 1);
            plan.TextTrimming = TextTrimming.CharacterEllipsis;
            plan.Margin = new Thickness(13, 0, 0, 0);
            headerBox.Children.Add(plan);
        }

        // Token 占比细条
        var shareBar = new QuotaBar(row.Share, accent, 3)
        {
            Margin = new Thickness(13, 0, 0, 0),
        };
        ToolTip.SetTip(shareBar, $"{row.Label} · {Fmt.Percent(row.Share)}");
        headerBox.Children.Add(shareBar);

        // 分段刻度额度条
        if (row.QuotaRows.Count > 0)
        {
            var quotaList = Ui.V(3.5);
            quotaList.Margin = new Thickness(13, 1, 0, 0);
            foreach (var q in row.QuotaRows)
            {
                quotaList.Children.Add(QuotaTickRow(row.Agent, q, quotaLabelWidth));
            }
            headerBox.Children.Add(quotaList);
        }

        var headerInner = new Border
        {
            Padding = new Thickness(Metrics.RowInset, 9, Metrics.RowInset, 9),
            Background = isExpanded ? Palette.RowHover : Brushes.Transparent,
            Child = headerBox,
        };

        var capturedAgent = row.Agent;
        var rowClickable = new Clickable(
            headerInner,
            () =>
            {
                _expandedAgent = _expandedAgent == capturedAgent ? null : capturedAgent;
                Rebuild();
            },
            tip: L10n.Tr(isExpanded ? "agents.row.collapse_help" : "agents.row.expand_help"),
            radius: Metrics.RowRadius,
            hoverFill: !isExpanded);

        if (!isExpanded)
        {
            HoverLayer.Attach(rowClickable, RouteAnchors.AgentsExpandedPrefix + row.Agent,
                () => BuildDetailContent(report, row, currency, DetailMode.Hover, OpenProjectAction(report)));
        }

        if (!isExpanded) return rowClickable;

        var container = Ui.V(0);
        container.Children.Add(rowClickable);

        var detailWrap = new Border
        {
            Background = Palette.GroupFill,
            BorderBrush = Palette.CardBorder,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(Metrics.RowInset, 10, Metrics.RowInset, 10),
            Child = BuildDetailContent(report, row, currency, DetailMode.Inline, OpenProjectAction(report),
                CopyButton(report, row.Agent)),
        };
        container.Children.Add(detailWrap);
        return container;
    }

    // MARK: - 详情面板（内联展开 & 悬停预览共用）

    /// <summary>详情卡出现的三个地方：悬停预览、点开后的内联详情、复制出去的分享图。</summary>
    internal enum DetailMode { Hover, Inline, Share }

    internal static Control BuildDetailContent(
        UsageReport report,
        AgentSummaryRow row,
        string currency,
        DetailMode mode,
        Action<string>? openProject = null,
        Control? trailing = null)
    {
        var accent = Palette.Agent(row.Agent);
        var share = mode == DetailMode.Share;
        var box = Ui.V(9);

        var head = Ui.H(6);
        head.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(Ui.Dot(row.Agent, 7));
        head.Children.Add(Ui.Text(row.Label, 12.5, FontWeight.SemiBold, Palette.Foreground, maxLines: 1));
        if (row.Subscription is { } sub)
        {
            var plan = Ui.Text(sub.PlanLabel, 11, null, Palette.Secondary, maxLines: 1);
            plan.TextTrimming = TextTrimming.CharacterEllipsis;
            plan.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(plan);
        }
        box.Children.Add(trailing is null ? head : Ui.Row(head, trailing));

        // 1. Tokens & Cache hit rate
        box.Children.Add(TokensBlock(row, share));

        box.Children.Add(Ui.Hairline());
        box.Children.Add(PerfBlock(row, share));

        // 2. Antigravity account shares
        if (row.AntigravityAccountShares.Count > 0)
        {
            box.Children.Add(Ui.Hairline());
            box.Children.Add(ByAccountBlock(row, currency, accent, share));
        }

        // 3. Top models (up to 8 + Others)
        if (row.Models.Count > 0)
        {
            box.Children.Add(Ui.Hairline());
            box.Children.Add(ModelsBlock(row, currency, share));
        }

        // 4. Where the money went (up to 4 + Others)
        if (row.ProjectShares.Count > 0)
        {
            box.Children.Add(Ui.Hairline());
            box.Children.Add(WhereMoneyWentBlock(
                report, row, currency, accent, mode == DetailMode.Inline ? openProject : null, share));
        }

        return box;
    }

    /// <summary>详情里的小节标题。分享图按 Mac 的样子：更小、大写。</summary>
    private static TextBlock SectionTitle(string key, bool share) => share
        ? Ui.Text(L10n.Tr(key).ToUpperInvariant(), 10, FontWeight.SemiBold, Palette.Secondary)
        : Ui.Text(L10n.Tr(key), 11, FontWeight.SemiBold, Palette.Secondary);

    private Action<string> OpenProjectAction(UsageReport report) => projectId =>
    {
        var sorted = report.Projects.OrderByDescending(p => p.Cost).ToList();
        var idx = sorted.FindIndex(p => p.Id == projectId);
        if (idx < 0) idx = 0;
        HoverLayer.Current?.Hide();
        _services.RequestNavigate(AppRoute.Project(projectId, idx));
    };

    /// <summary>详情卡右上角的「复制用量图片」。复制成功后换成勾，约 1.6 秒后换回来。</summary>
    private Control CopyButton(UsageReport report, string agent)
    {
        var glyphs = new Panel { Width = 26, Height = 26 };
        void Show(bool copied)
        {
            glyphs.Children.Clear();
            var glyph = copied
                ? Icons.Check(13, Palette.Agent(agent))
                : Icons.Photo(13, Palette.Secondary);
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.VerticalAlignment = VerticalAlignment.Center;
            glyphs.Children.Add(glyph);
        }
        Show(false);

        var inner = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = Palette.RowHover,
            Child = glyphs,
        };
        DispatcherTimer? timer = null;
        var button = new Clickable(inner, () =>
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
        }, L10n.Tr("menu.copy_usage_image"), radius: 13);
        button.VerticalAlignment = VerticalAlignment.Center;
        return button;
    }

    private bool CopyAgentImage(UsageReport report, string agent)
    {
        try
        {
            var hidden = ProjectPrefs.Parse(_services.Settings.Str(SettingsKeys.HiddenProjects, ""));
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

    private static Control PerfBlock(AgentSummaryRow row, bool share)
    {
        var perf = row.Perf;
        var tps = perf?.Tps;
        var ttft = perf?.TtftMedian;
        var caption = perf is { SampleCount: > 0 }
            ? L10n.TrL(null, perf.SampleCount == 1 ? "agents.detail.samples.singular" : "agents.detail.samples.plural", perf.SampleCount)
            : L10n.Tr("agents.detail.no_samples");

        var box = Ui.V(5);
        box.Children.Add(Ui.Row(
            SectionTitle("agents.detail.performance", share),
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

    private static Control TokensBlock(AgentSummaryRow row, bool share)
    {
        var t = row.TokenBreakdown;
        var box = Ui.V(6);

        var header = Ui.Row(
            SectionTitle("agents.detail.tokens", share),
            Ui.Text(
                $"{L10n.Tr("agents.detail.cache_hit")} {(row.CacheHitRate is { } hit ? Fmt.Percent(hit) : "—")}",
                10.5, FontWeight.Medium, Palette.Secondary, maxLines: 1));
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
                Height = 4,
                CornerRadius = new CornerRadius(2),
                ClipToBounds = true,
                Child = new ProportionBarControl(parts, height: 4, gap: 1, minWidth: 2),
            });
        }

        var stats = new Grid
        {
            ColumnSpacing = 6,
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
        var titleRow = Ui.H(3.5);
        titleRow.Children.Add(new Ellipse
        {
            Width = 5,
            Height = 5,
            Fill = color,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var name = Ui.Text(label, 9.5, null, Palette.Secondary, maxLines: 1);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        titleRow.Children.Add(name);
        cell.Children.Add(titleRow);
        cell.Children.Add(Ui.Text(Fmt.Tokens(count), 11, FontWeight.Medium, Palette.Foreground,
            maxLines: 1, family: Type.Rounded));
        Grid.SetColumn(cell, col);
        grid.Children.Add(cell);
    }

    private static Control ByAccountBlock(AgentSummaryRow row, string currency, IBrush accent, bool share)
    {
        var box = Ui.V(6);
        box.Children.Add(SectionTitle("agents.detail.by_account", share));

        var list = Ui.V(6);
        foreach (var acc in row.AntigravityAccountShares)
        {
            var isDimmed = acc.Tokens == 0 && acc.CostUsd == 0;
            var item = Ui.V(2.5);
            if (isDimmed) item.Opacity = 0.5;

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

            var line = Ui.Row(name, right);
            item.Children.Add(line);
            item.Children.Add(new QuotaBar(acc.Share, accent, 3));
            list.Children.Add(item);
        }
        box.Children.Add(list);
        return box;
    }

    private static Control ModelsBlock(AgentSummaryRow row, string currency, bool share)
    {
        var hasCredits = row.Models.Any(m => m.Credits > 0);
        var box = Ui.V(5);
        box.Children.Add(SectionTitle("agents.detail.models", share));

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
            var modelName = new MiddleTruncatedText(m.Model, 10, Palette.Foreground, Type.Mono);
            ToolTip.SetTip(modelName, m.Model);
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
            Place(Ui.Text(Fmt.Money(others.Cost, currency), 10, FontWeight.Medium, Palette.Secondary, maxLines: 1),
                rowIndex, 4, right: true);
            if (hasCredits)
            {
                Place(Ui.Text("—", 9.5, null, Palette.Tertiary, maxLines: 1), rowIndex, 5, right: true);
            }
        }

        box.Children.Add(grid);
        return box;
    }

    private static Control WhereMoneyWentBlock(
        UsageReport report, AgentSummaryRow row, string currency, IBrush accent, Action<string>? openProject, bool share)
    {
        var box = Ui.V(6);
        box.Children.Add(SectionTitle("agents.detail.where_money_went", share));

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

            var chipBorder = new Border
            {
                Padding = new Thickness(5, 2, 5, 2),
                CornerRadius = new CornerRadius(4),
                Background = share ? new SolidColorBrush(Colors.White, 0.05) : Palette.CardBackground,
                BorderBrush = share ? Brushes.Transparent : Palette.CardBorder,
                BorderThickness = new Thickness(1),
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
            chipControl.Margin = new Thickness(0, 0, 6, 4);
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
                Padding = new Thickness(4, 2, 4, 2),
                Child = othersContent,
                Margin = new Thickness(0, 0, 6, 4),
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
        var available = Metrics.RowContentWidth - Metrics.RowInset * 2 - 13 - labelWidth - tickBarWidth - 34 - 12;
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
            var inactive = Palette.CardBorder;
            for (var i = 0; i < Segments; i++)
            {
                var x = i * (TickWidth + TickGap);
                var brush = i < _filled ? _activeBrush : inactive;
                context.DrawRectangle(brush, null, new RoundedRect(new Rect(x, 0, TickWidth, TickHeight), TickRadius));
            }
        }
    }

    /// <summary>横向分段比例条（按 <see cref="AgentSummary.SegmentWidths"/> 布局）。</summary>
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
                        if (e.InitialPressMouseButton == MouseButton.Left)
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
                : Metrics.RowContentWidth;
            foreach (var child in Children) child.Measure(new Size(width, _height));
            return new Size(width, _height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Children.Count == 0) return finalSize;
            var widths = AgentSummary.SegmentWidths(finalSize.Width, _weights, _gap, _minWidth);
            var x = 0.0;
            for (var i = 0; i < Children.Count; i++)
            {
                var w = widths[i];
                if (w <= 0)
                {
                    Children[i].Arrange(new Rect(0, 0, 0, 0));
                    continue;
                }
                var clamped = Math.Max(0, Math.Min(w, finalSize.Width - x));
                Children[i].Arrange(new Rect(x, 0, clamped, _height));
                x += clamped + _gap;
            }
            return finalSize;
        }
    }
}
