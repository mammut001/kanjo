using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// 总览页：HERO（总额 + 范围分段控件 + 摘要 + 范围说明）→ 马赛克 → 项目列表 → 订阅价值卡 →
/// 按模型 → 不在项目里 → 对账 + 页脚。几何与 Mac 参考截图对齐。
/// 所有「左内容 + 右对齐数值」的行都用 Grid 的 `*,Auto` 列，和 SwiftUI 的 Spacer 等价。
/// </summary>
public sealed class OverviewPage : ScrollPage, IRefreshablePage
{
    /// <summary>构造次数。面板不该因为磁盘 / 上报状态把总览页拆掉重建。</summary>
    public static int ConstructionCount;

    private readonly AppServices _services;
    private readonly string? _anchor;
    private readonly bool _snapshot;
    private bool _showHidden;
    /// <summary>「Temporary」折叠行的展开状态：和 <see cref="_showHidden"/> 一样，原地刷新保留。</summary>
    private bool _showTemporary;
    private bool _showAllModels;
    private bool _parseFailedExpanded;
    /// <summary>订阅卡的「Show N more」：和 Mac 的 @State 一样，原地刷新保留，离开总览再回来是收起的。</summary>
    private bool _subscriptionsExpanded;
    /// <summary>点开钉住账号额度卡的那一行（Mac 的 <c>userPinnedAgent</c>，只有 Antigravity 行能钉）。</summary>
    private string? _pinnedQuotaAgent;

    /// <summary>下一次重建是用户点出来的（改范围、隐藏、展开、拖动订阅行）：做过渡动画。数据刷新不做。</summary>
    private bool _animateNext;

    /// <summary>页面上参与过渡的控件：键 → (控件, 定位参照)。参照为 null 时以页面内容为准。</summary>
    private readonly Dictionary<string, (Control Control, Visual? Origin)> _tracked = new(StringComparer.Ordinal);
    private TextBlock? _total;
    private double _totalValue;

    public OverviewPage(AppServices services, string? anchor, bool snapshot) : base(snapshot)
    {
        ConstructionCount++;
        _services = services;
        _anchor = anchor;
        _snapshot = snapshot;
        _subscriptionsExpanded = services.SubscriptionCardExpanded;
        Content = _services.Report is null ? ErrorOrLoading() : LoadedContent();
        if (_services.Report is not null && _anchor == RouteAnchors.OverviewBottom)
        {
            // 路由要求滚到底部：等布局完成后滚。
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                UpdateLayout();
                var extent = Extent.Height;
                var viewport = Viewport.Height;
                Offset = new Vector(0, Math.Max(0, extent - viewport));
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>原地重建内容，保留当前页面实例、展开状态与滚动位置。</summary>
    private void Rebuild()
    {
        var keepOffset = !_snapshot ? TargetOffset : 0;
        var animate = _animateNext && !_snapshot && Motion.AnimationsEnabled && TopLevel.GetTopLevel(this) is not null;
        _animateNext = false;
        var before = animate ? TrackedPositions() : null;
        var previousTotal = _totalValue;
        // 不在这里收悬停卡：同一个 id 的行重建后会重新接上（点开钉住的卡片不因刷新消失）。
        KeepKeyboardFocus();
        Content = _services.Report is null ? ErrorOrLoading() : LoadedContent();
        if (keepOffset > 0) RestoreOffsetLater(keepOffset);
        if (before is not null) Transition(before, previousTotal);
    }

    /// <summary>记下一个参与过渡的控件，原样返回它。</summary>
    private Control Track(Control control, string key, Visual? origin = null)
    {
        _tracked[key] = (control, origin);
        return control;
    }

    private Dictionary<string, double> TrackedPositions()
    {
        var positions = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (key, (control, origin)) in _tracked)
        {
            if ((origin ?? Content as Visual) is { } reference &&
                control.TranslatePoint(new Point(0, 0), reference) is { } point)
            {
                positions[key] = point.Y;
            }
        }
        return positions;
    }

    /// <summary>重建之后：挪了位置的滑过去，新出现的淡入，总额变了就从下 / 上滑进来。</summary>
    private void Transition(Dictionary<string, double> before, double previousTotal)
    {
        UpdateLayout();
        var after = TrackedPositions();
        foreach (var (key, y) in after)
        {
            var control = _tracked[key].Control;
            if (before.TryGetValue(key, out var old)) Motion.SlideFrom(control, old - y);
            else Motion.FadeIn(control);
        }
        if (_total is { } total && Math.Abs(_totalValue - previousTotal) > 0.005)
            Motion.SlideFrom(total, _totalValue > previousTotal ? 8 : -8, fade: true);
    }

    bool IRefreshablePage.TryRefresh()
    {
        Rebuild();
        return true;
    }

    /// <summary>页面内容本身（不含滚动容器）：截图 / 面板快照模式直接用。</summary>
    public static Control BuildContent(AppServices services, string? anchor = null)
    {
        var page = new OverviewPage(services, anchor, snapshot: true);
        var content = page.Content as Control ?? new Panel();
        page.Content = null;
        return content;
    }

    private UsageReport Report => _services.Report!;

    /// <summary>扁平列表的行缩进（Mac <c>Metrics.listInset</c>）。</summary>
    private const double Inset = Metrics.ListInset;

    private Control LoadedContent()
    {
        var ctx = new RangeContext(Report, _services.Settings.GetString(SettingsKeys.TimeRange), _services.Now);
        var filtered = ctx.Filtered();
        var pinned = ProjectPrefs.Parse(_services.Settings.Str(SettingsKeys.PinnedProjects, ""));
        var hidden = ProjectPrefs.Parse(_services.Settings.Str(SettingsKeys.HiddenProjects, ""));
        var arranged = ArrangeProjects(Report, filtered, ctx.IsAll, pinned, hidden);

        return BuildStatic(ctx, filtered, arranged);
    }

    private Control BuildStatic(RangeContext ctx, FilteredReport filtered, Lists arranged)
    {
        var report = Report;
        _tracked.Clear();
        // Mac：三段节奏（文字 hero → 图形马赛克 → 列表），列表行直接放在面板上，没有卡片。
        var root = Ui.V(Metrics.SectionSpacing);

        var head = Ui.V(14);
        head.Children.Add(Hero(report, ctx, filtered, arranged.Visible, arranged.Hidden.Count));
        if (arranged.Visible.Any(p => p.Cost > 0))
        {
            head.Children.Add(Mosaic(report, arranged.Visible));
        }
        root.Children.Add(head);

        void Add(Control section, string key) => root.Children.Add(Track(section, key, root));
        Add(ProjectsSection(report, filtered, arranged, ctx), "section:projects");
        if (report.Subscriptions is { Count: > 0 })
        {
            Add(SubscriptionValueCard(report), "section:subscriptions");
        }
        Add(ModelsSection(report, filtered), "section:models");
        Add(BucketsSection(report, filtered), "section:buckets");

        var footer = Ui.V(8);
        if (ctx.IsAll) footer.Children.Add(ReconciliationLine(report));
        footer.Children.Add(Ui.Text(
            L10n.TrL(null, "overview.generated_footer", Fmt.Timestamp(report.GeneratedAt), report.SchemaVersion),
            10, null, Palette.Tertiary, wrap: true));
        footer.Margin = new Thickness(Inset, 0, Inset, 0);
        Add(footer, "section:footer");

        root.Margin = new Thickness(Metrics.FlatPagePadding, 16, Metrics.FlatPagePadding, 10);
        return root;
    }

    private Control ErrorOrLoading()
    {
        var box = Ui.V(12);
        box.Margin = new Thickness(Metrics.ContentInset, 28, Metrics.ContentInset, 0);
        if (_services.Error is { } error)
        {
            var title = Ui.H(6);
            title.Children.Add(Icons.ErrorOctagon(14, Palette.Bad));
            title.Children.Add(Ui.Text(L10n.Tr("menu.error_title"), 14, FontWeight.SemiBold, Palette.Bad));
            box.Children.Add(title);
            box.Children.Add(new Border
            {
                Child = Ui.Text(error, 11, null, Palette.Foreground, wrap: true, mono: true, selectable: true),
                Padding = new Thickness(10),
                CornerRadius = new CornerRadius(8),
                Background = Palette.BadFill,
            });
            box.Children.Add(Ui.Text(
                L10n.TrL(null, "settings.current_source", _services.DescribeSource()),
                10.5, null, Palette.Secondary, wrap: true, selectable: true));
            var actions = Ui.H(8);
            actions.Children.Add(Ui.ProminentButton(L10n.Tr("common.retry"), () =>
            {
                Task.Run(() =>
                {
                    _services.Refresh();
                    _services.NotifyChanged();
                });
            }));
            actions.Children.Add(Ui.BorderedButton(L10n.Tr("menu.open_settings"), () => _services.RequestNavigate(AppRoute.Settings)));
            box.Children.Add(actions);
            box.Children.Add(Ui.Text(L10n.Tr("menu.expected_export_json"), 10.5, null, Palette.Secondary, wrap: true));
            return box;
        }
        // 第一次加载：和 Mac 一样是居中的转圈页，3 秒后出现首次扫描说明和秒数。
        return new LoadingPage(startedAt: _snapshot ? null : () => _services.LoadingStartedAt);
    }

    private sealed record Lists(IReadOnlyList<Project> Visible, IReadOnlyList<Project> Hidden,
        IReadOnlyList<Project> Temporary, int Idle);

    /// <summary>
    /// 按 Mac 的 <c>arrange</c>：先分出隐藏，再分出临时目录（置顶的临时目录留在列表里）；
    /// 范围内没有用量的临时目录不显示、也不计入闲置数。
    /// </summary>
    private static Lists ArrangeProjects(UsageReport report, FilteredReport filtered, bool isAll,
        ISet<string> pinned, ISet<string> hidden)
    {
        var sorted = filtered.Projects.OrderByDescending(p => p.Cost).ToList();
        var arranged = ProjectPrefs.Arrange(sorted, p => p.Id, pinned, hidden);
        // 临时目录的判断要看整份报告，成批的目录才凑得齐。
        var temporaryIds = TemporaryProjects.Ids(report.Projects, pinned);
        var listed = arranged.Visible.Where(p => !temporaryIds.Contains(p.Id)).ToList();
        var temporary = arranged.Visible.Where(p => temporaryIds.Contains(p.Id) && (isAll || p.HasUsage)).ToList();
        var shown = isAll ? listed : listed.Where(p => p.HasUsage).ToList();
        return new Lists(shown.Select(p => p.Projected).ToList(),
            arranged.Hidden.Select(p => p.Projected).ToList(),
            temporary.Select(p => p.Projected).ToList(),
            listed.Count - shown.Count);
    }

    // MARK: - HERO

    private Control Hero(UsageReport report, RangeContext ctx, FilteredReport filtered,
        IReadOnlyList<Project> visible, int hiddenCount)
    {
        var box = Ui.V(3);
        box.Margin = new Thickness(Inset, 0, Inset, 0);

        var title = Ui.H(4);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Children.Add(Ui.Text(L10n.Tr("overview.total_cost"), 11, null, Palette.Secondary, maxLines: 1));
        if (report.CostNoteDisplayText is { } note)
        {
            title.Children.Add(Icons.InfoCircle(10, Palette.Secondary));
            title.Background = Brushes.Transparent;
            ToolTip.SetTip(title, note);
        }
        var picker = new RangePicker(
            _services.Settings.Str(SettingsKeys.TimeRange, SettingsDefaults.TimeRange),
            ctx.Range, ctx.ResetAvailable, ctx.CycleAvailable,
            raw =>
            {
                _animateNext = true;
                _services.Settings.Set(SettingsKeys.TimeRange, raw);
                _services.NotifyChanged();
            });

        // Mac：标题和范围胶囊同一行，胶囊靠右。德语等放不下时胶囊换到下一行，
        // 鼠标用户不用横向滚动也能点到每一个。
        box.Children.Add(new TrailingFitRow(title, picker, 8, 3));
        if (ctx.Custom is { } custom)
        {
            box.Children.Add(CustomRangeControls.Fields(_services.Settings, custom, () =>
            {
                _animateNext = true;
                _services.NotifyChanged();
            }));
        }

        _total = Widgets.HeroAmount(Fmt.Money(filtered.Cost, report.Currency));
        _total.HorizontalAlignment = HorizontalAlignment.Left;
        _totalValue = filtered.Cost;
        // 日历按钮和金额同一行、靠右（Mac 的 hero 行）。
        var amountRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        amountRow.Children.Add(_total);
        var calendar = CustomRangeControls.CalendarButton(_services.Settings, report, ctx.Range, () =>
        {
            _animateNext = true;
            _services.NotifyChanged();
        });
        calendar.VerticalAlignment = VerticalAlignment.Top;
        calendar.Margin = new Thickness(0, 4, 0, 0);
        Grid.SetColumn(calendar, 1);
        amountRow.Children.Add(calendar);
        box.Children.Add(amountRow);
        if (filtered.Credits > 0)
        {
            var credits = Ui.Text(L10n.Tr("overview.credits_count", Fmt.Credits(filtered.Credits)),
                11, null, Palette.Secondary, maxLines: 1);
            ToolTip.SetTip(credits, L10n.Tr("common.credits_help"));
            box.Children.Add(credits);
        }
        box.Children.Add(ThisWeekLine(report));

        var rangeText = filtered.FirstActive is null && !ctx.IsAll
            ? L10n.Tr("overview.no_usage")
            : ShortDate.Range(filtered.FirstActive, filtered.LastActive, compact: true);
        var meta = HeroMeta(ctx.Range, rangeText, visible.Count, filtered.Sessions,
            filtered.Tokens, hiddenCount);
        AttachSummaryHelp(meta, report, ctx, filtered, hiddenCount);
        box.Children.Add(meta);

        if (ctx.CaptionResult is { } caption)
        {
            var line = new RangeCaptionLine(caption);
            line.Margin = new Thickness(0, 1, 0, 0);
            box.Children.Add(line);
        }
        return box;
    }

    /// <summary>
    /// 金额正下方的「本周 token」。生成时间比现在旧就用生成时间（样本 / 过期导出），否则用现在。
    /// 周一 00:00 按报告时区：by_day 里的日期就是按它分的（Mac 同样）。
    /// </summary>
    private Control ThisWeekLine(UsageReport report)
    {
        var reference = WeeklyTokens.Reference(_services.Now, ReportDates.ParseTimestamp(report.GeneratedAt));
        var tokens = WeeklyTokens.Since(reference, report.Projects,
            [report.Buckets.Unattributed, report.Buckets.Excluded], RangeEngine.TimezoneOf(report));
        return Ui.Text(L10n.TrL(null, "overview.this_week_tokens", Fmt.Tokens(tokens)),
            11, null, Palette.Secondary, maxLines: 1);
    }

    /// <summary>
    /// 摘要行的说明卡（Mac 同样）：日期范围，全部范围时给缓存读取量、否则说明数字怎么来的，
    /// 再加隐藏项目和解析失败文件的提醒。
    /// </summary>
    private static void AttachSummaryHelp(Control meta, UsageReport report, RangeContext ctx,
        FilteredReport filtered, int hiddenCount)
    {
        var title = filtered.FirstActive is null
            ? L10n.Tr("overview.help.no_usage_range")
            : ShortDate.Range(filtered.FirstActive, filtered.LastActive);
        var lines = new List<string>
        {
            ctx.IsAll
                ? L10n.TrL(null, "overview.help.cache_reads", Fmt.Tokens(report.Totals.Tokens.CacheRead))
                : L10n.Tr("overview.help.daily_summed"),
        };
        if (hiddenCount > 0)
            lines.Add(L10n.TrL(null, "overview.help.hidden_projects", report.Projects.Count, hiddenCount));
        var failed = report.Buckets.ParseFailed.Sessions;
        var warning = failed <= 0
            ? null
            : L10n.TrL(null,
                failed == 1 ? "overview.help.failed_log.singular" : "overview.help.failed_log.plural", failed);

        HoverLayer.Attach(meta, "overview:hover:summary", () => HoverCards.Summary(title, lines, warning));
        var spoken = new List<string> { filtered.FirstActive is null ? title : title + "." };
        spoken.AddRange(lines);
        if (warning is not null) spoken.Add(warning);
        AutomationProperties.SetHelpText(meta, string.Join("\n", spoken));
    }

    /// <summary>
    /// 大数字下面的摘要（Mac 的 <c>ViewThatFits</c>）：一行放得下就一行（先 11，再 10.5）；
    /// 放不下时日期独占第一行，计数按「 · 」整段换行，避免「tokens」单独掉到下一行。
    /// </summary>
    private static Control HeroMeta(TimeRange range, string rangeText, int projects, long sessions, long tokens,
        int hiddenCount)
    {
        var counts = OverviewSummaryText.Counts(projects, sessions, tokens, hiddenCount);
        var full = range == TimeRange.Today ? counts : $"{rangeText} · {counts}";
        // 比内容宽度少 2px，避免刚好卡在折行边界上把最后一个词挤下去。
        var width = Metrics.FlatContentWidth - 2;
        var meta = Ui.V(1);
        foreach (var size in (ReadOnlySpan<double>)[11, 10.5])
        {
            if (Type.MeasureWidth(full, size) > width) continue;
            meta.Children.Add(MetaLine(full, size));
            return meta;
        }
        if (range != TimeRange.Today && rangeText.Length > 0)
            meta.Children.Add(MetaLine(rangeText));
        AddPackedMeta(meta, counts, width);
        return meta;
    }

    private static void AddPackedMeta(StackPanel box, string text, double width, double size = 11)
    {
        if (text.Length == 0) return;
        if (Type.MeasureWidth(text, size) <= width)
        {
            box.Children.Add(MetaLine(text, size));
            return;
        }
        var line = "";
        foreach (var part in text.Split(" · ", StringSplitOptions.RemoveEmptyEntries))
        {
            var next = line.Length == 0 ? part : $"{line} · {part}";
            if (line.Length > 0 && Type.MeasureWidth(next, size) > width)
            {
                box.Children.Add(MetaLine(line, size));
                line = part;
            }
            else
            {
                line = next;
            }
        }
        if (line.Length > 0) box.Children.Add(MetaLine(line, size));
    }

    private static TextBlock MetaLine(string text, double size = 11)
    {
        var block = Ui.Text(text, size, null, Palette.Secondary, maxLines: 1);
        block.TextTrimming = TextTrimming.CharacterEllipsis;
        return block;
    }

    /// <summary>马赛克：直接放在面板上，左右和列表内容对齐（离面板边缘 16，和 Mac 一样）。</summary>
    private Control Mosaic(UsageReport report, IReadOnlyList<Project> visible)
    {
        var width = Metrics.PanelWidth - Metrics.ListInset * 2;
        var mosaic = new MosaicView(visible, width, report.Currency, report.AgentLabels(),
            project => _services.RequestNavigate(AppRoute.Project(project.Id,
                Math.Max(visible.TakeWhile(p => p.Id != project.Id).Count(), 0))));
        mosaic.Margin = new Thickness(Metrics.ListInset - Metrics.FlatPagePadding, 0,
            Metrics.ListInset - Metrics.FlatPagePadding, 0);
        return mosaic;
    }

    // MARK: - 订阅价值

    private Control SubscriptionValueCard(UsageReport report)
    {
        var rows = SubscriptionValue.Rows(report, _services.Now);
        var order = SubscriptionOrder.Parse(_services.Settings.Str(SettingsKeys.SubscriptionOrder, ""));
        var ordered = SubscriptionOrder.Apply(order, rows);

        var pinnedAgent = RouteAnchors.QuotaAgent(_anchor);
        // 点开钉住的行和路由钉住的行一样会把列表撑开。
        var effectivePinned = _pinnedQuotaAgent ?? RoutedQuotaAgent();
        var autoExpand = effectivePinned is not null && ordered.Any(r => r.Agent == effectivePinned);
        var expanded = SubscriptionOrder.ShowsAllRows(_subscriptionsExpanded, autoExpand);
        var visible = SubscriptionOrder.Visible(ordered, expanded, limit: 3);

        var amountWidth = 1d;
        var multipleWidth = 42d;
        foreach (var row in visible)
        {
            amountWidth = Math.Max(amountWidth, Type.MeasureWidth(
                Fmt.Money(row.Usage, report.Currency), 12, FontWeight.Medium, Type.Rounded));
            multipleWidth = Math.Max(multipleWidth, Type.MeasureWidth(
                Fmt.Multiple(row.Multiplier), 11.5, FontWeight.Medium));
        }
        amountWidth = Math.Ceiling(amountWidth) + 1;
        multipleWidth = Math.Max(42, Math.Ceiling(multipleWidth) + 1);

        var body = Ui.V(0);

        for (var i = 0; i < visible.Count; i++)
        {
            if (i > 0) body.Children.Add(Widgets.RowDivider());
            var line = SubscriptionLine(report, visible[i], amountWidth, multipleWidth);
            // 内边距而不是外边距：拖拽目标的高亮铺满整行（和 Mac 一样）。
            if (line is Border lineBorder)
                lineBorder.Padding = new Thickness(Inset, 4, Inset, 4);
            MakeReorderable(line, visible[i].Agent, ordered.Select(r => r.Agent).ToList());
            body.Children.Add(Track(line, "subscription:" + visible[i].Agent, body));
        }

        if (ordered.Count > 3)
        {
            body.Children.Add(Widgets.RowDivider());
            var label = expanded
                ? L10n.Tr("overview.subscription_value.show_less")
                : L10n.TrL(null, "overview.subscription_value.show_more", ordered.Count - 3);
            var toggle = Ui.LinkButton(label, () =>
            {
                if (autoExpand && !_subscriptionsExpanded)
                {
                    // 钉选自动展开时点「收起」：记住当前钉选 agent，否则 Rebuild 后又会撑开。
                    _services.DismissedQuotaRouteAgent = pinnedAgent;
                    _subscriptionsExpanded = false;
                }
                else
                {
                    _subscriptionsExpanded = !_subscriptionsExpanded;
                    if (_subscriptionsExpanded) _services.DismissedQuotaRouteAgent = null;
                }
                _animateNext = true;
                Rebuild();
            }, 10.5);
            body.Children.Add(toggle.WithMargin(Inset, 6, Inset, 6));
        }

        var explanation = Ui.Text(L10n.Tr("overview.subscription_value.explanation"), 10.5, null,
            Palette.Tertiary, wrap: true);
        body.Children.Add(explanation.WithMargin(Inset, 3, Inset, 6));

        if (RenewalNudgeLine(report) is { } nudge) body.Children.Add(nudge);

        return Chrome.FlatSection(L10n.Tr("overview.section.subscription_value"), body);
    }

    private Control? RenewalNudgeLine(UsageReport report)
    {
        var subs = report.Subscriptions;
        if (subs is null || subs.Count == 0) return null;
        var dismissed = RenewalNudge.ParseDismissed(
            _services.Settings.Str(SettingsKeys.RenewalNudgeDismissed, SettingsDefaults.RenewalNudgeDismissed));
        var pending = RenewalNudge.PendingAgents(subs, dismissed);
        if (pending.Count == 0) return null;

        var names = string.Join(", ", pending.Select(a => subs[a].PlanLabel));
        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 10.5,
            FontFamily = Type.Font,
            LineHeight = Math.Round(10.5 * 1.34, 1),
        };
        text.Inlines!.Add(new Avalonia.Controls.Documents.Run(L10n.TrL(null, "overview.renewal_not_set", names))
        {
            Foreground = Palette.Secondary,
        });
        text.Inlines.Add(new Avalonia.Controls.Documents.Run(L10n.Tr("overview.set_now"))
        {
            Foreground = Palette.Accent,
        });

        var setNow = new Clickable(text, () => _services.RequestNavigate(AppRoute.Settings with
            {
                Anchor = SubscriptionSettingsRoute.Anchor(pending[0]),
            }), radius: 4)
        {
            HorizontalAlignment = HorizontalAlignment.Left,
        };

        var dismiss = Ui.LinkButton("×", () =>
        {
            _services.Settings.Set(SettingsKeys.RenewalNudgeDismissed,
                RenewalNudge.SerializeDismissed(dismissed.Union(pending)));
            _services.NotifyChanged();
        }, 10.5, Palette.Secondary);
        ToolTip.SetTip(dismiss, L10n.Tr("overview.dismiss_renewal_reminder"));

        var row = Ui.Columns(
            (setNow, new GridLength(1, GridUnitType.Star)),
            (dismiss, GridLength.Auto));
        row.Margin = new Thickness(Inset, 0, Inset, 6);
        return row;
    }

    /// <summary>
    /// 订阅行拖拽排序（Mac 的 .draggable / .dropDestination）：按住行拖到另一行上，交换顺序并存进设置。
    /// 拖拽目标高亮；放下后写 `subscriptionOrder`。
    /// </summary>
    private void MakeReorderable(Control row, string agent, IReadOnlyList<string> order)
    {
        if (row is not Border border) return;
        var target = new DropTarget(border, agent);
        target.Dropped += source =>
        {
            if (source == agent) return;
            var moved = SubscriptionOrder.Move(source, agent, order);
            _animateNext = true;
            _services.Settings.Set(SettingsKeys.SubscriptionOrder, SubscriptionOrder.Serialize(moved));
            _services.NotifyChanged();
        };
    }

    /// <summary>
    /// 订阅行的额度卡 / 说明卡（悬停 0.35 秒后浮出）。有额度窗口（或 Antigravity 有账号明细）时
    /// 整行挂额度卡，否则只在第一行挂订阅价值说明卡。Antigravity 行点一下把卡钉住（Mac 同样）。
    /// </summary>
    private void AttachSubscriptionHover(Pressable line, Control top, UsageReport report, SubscriptionRow row)
    {
        var timezone = RangeEngine.TimezoneOf(report);
        var quota = report.QuotaWindows?.TryGetValue(row.Agent, out var window) == true
            ? SubscriptionValue.QuotaRows(window, timezone, _services.Now)
            : [];
        var accounts = row.Agent == "antigravity" ? report.AntigravityAccounts : null;
        if (quota.Count == 0 && accounts is null)
        {
            HoverLayer.Attach(top, $"overview:sub:{row.Agent}",
                () => HoverCards.Subscription(row, report.Currency));
            return;
        }

        var pinned = _pinnedQuotaAgent == row.Agent || RoutedQuotaAgent() == row.Agent;
        var switcher = accounts is null ? null : _services.AgySwitch;
        HoverLayer.Attach(line, RouteAnchors.QuotaPrefix + row.Agent,
            () => HoverCards.Quota(row.Agent, row.PlanLabel, quota, accounts, report.Currency, timezone,
                switcher, () => PinQuota(row.Agent)),
            new HoverCardOptions(Pinned: pinned, OnDismiss: () => UnpinQuota(row.Agent)));
        if (row.Agent == "antigravity") PinQuotaOnClick(line, row.Agent);
    }

    /// <summary>
    /// 点了卡里的「切换」就把卡钉住：确认框和结果不能因为指针移开就没了（Mac 那边是模态框）。
    /// </summary>
    private void PinQuota(string agent)
    {
        if (_pinnedQuotaAgent == agent) return;
        _services.DismissedQuotaRouteAgent = null;
        _pinnedQuotaAgent = agent;
        Rebuild();
    }

    /// <summary>`--route overview:quota:&lt;agent&gt;` 钉住、还没被关掉的那个 agent。</summary>
    private string? RoutedQuotaAgent()
    {
        var routed = RouteAnchors.QuotaAgent(_anchor);
        return routed is not null && _services.DismissedQuotaRouteAgent != routed ? routed : null;
    }

    private void UnpinQuota(string agent)
    {
        if (_pinnedQuotaAgent == agent) _pinnedQuotaAgent = null;
        if (RouteAnchors.QuotaAgent(_anchor) == agent) _services.DismissedQuotaRouteAgent = agent;
        Rebuild();
    }

    /// <summary>左键原地按下松开才算点击；拖动超过几像素是拖拽排序。</summary>
    private void PinQuotaOnClick(Pressable line, string agent)
    {
        line.Press = () => TogglePinnedQuota(agent);
        Point? pressed = null;
        line.PointerPressed += (_, e) =>
            pressed = e.GetCurrentPoint(line).Properties.IsLeftButtonPressed ? e.GetPosition(line) : null;
        line.PointerReleased += (_, e) =>
        {
            if (pressed is not { } start) return;
            pressed = null;
            var moved = e.GetPosition(line) - start;
            if (DropTarget.DraggingId is not null ||
                moved.X * moved.X + moved.Y * moved.Y >= DropTarget.Threshold * DropTarget.Threshold)
            {
                return;
            }
            TogglePinnedQuota(agent);
        };
    }

    private void TogglePinnedQuota(string agent)
    {
        // 按「卡现在是不是钉着开着」来切换：拖拽等原因把卡收掉之后，再点一下是重新钉住。
        var open = HoverLayer.Current is { IsPinned: true } layer && layer.ShownId == RouteAnchors.QuotaPrefix + agent;
        if (open && (_pinnedQuotaAgent == agent || RoutedQuotaAgent() == agent))
        {
            UnpinQuota(agent);
            return;
        }
        _services.DismissedQuotaRouteAgent = null;
        _pinnedQuotaAgent = agent;
        Rebuild();
    }

    /// <summary>
    /// 一行：色点 + 名称（超出省略）+「· 月费」…… 用量、倍数（右对齐定宽列，各行对齐）。
    /// 下面是账号数（antigravity 多账号）和周期说明。套餐名先缩短，月费一直看得见。
    /// </summary>
    private Control SubscriptionLine(UsageReport report, SubscriptionRow row, double amountWidth, double multipleWidth)
    {
        var box = Ui.V(2);

        var name = Ui.Text(row.PlanLabel, 12, maxLines: 1);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        name.VerticalAlignment = VerticalAlignment.Center;

        var price = Ui.Text("· " + Fmt.PerMonth(row.MonthlyPriceUsd, report.Currency), 11, null,
            Palette.Secondary, maxLines: 1);
        price.VerticalAlignment = VerticalAlignment.Center;

        var parts = new List<Control> { Ui.Dot(row.Agent, 6), name, price };
        if (row.ExtraUsageEnabled)
        {
            var badge = Widgets.Badge(L10n.Tr("overview.extra_usage_on"), BadgeStyle.Warn,
                L10n.Tr("overview.extra_usage_help"));
            badge.VerticalAlignment = VerticalAlignment.Center;
            parts.Add(badge);
        }
        var left = new ShrinkRow(5, name, parts)
        {
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var amount = Ui.Text(Fmt.Money(row.Usage, report.Currency), 12, FontWeight.Medium, family: Type.Rounded);
        amount.TextAlignment = TextAlignment.Right;
        amount.Width = amountWidth;
        amount.VerticalAlignment = VerticalAlignment.Center;
        amount.Margin = new Thickness(8, 0, 0, 0);
        // Mac：金额和倍数之间有一个淡淡的「·」。
        var separator = Ui.Text("·", 11, null, Palette.Tertiary, maxLines: 1);
        separator.VerticalAlignment = VerticalAlignment.Center;
        separator.Margin = new Thickness(5, 0, 5, 0);
        var multiple = Ui.Text(Fmt.Multiple(row.Multiplier), 11.5, FontWeight.Medium, Palette.Secondary);
        multiple.TextAlignment = TextAlignment.Right;
        multiple.Width = multipleWidth;
        multiple.VerticalAlignment = VerticalAlignment.Center;

        var top = new Grid
        {
            // 说明卡挂在这一整行上：没有底色的话，名称和金额之间的空白指不到。
            Background = Brushes.Transparent,
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(1, GridUnitType.Star)) { MinWidth = 0 },
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
            },
        };
        Grid.SetColumn(left, 0);
        Grid.SetColumn(amount, 1);
        Grid.SetColumn(separator, 2);
        Grid.SetColumn(multiple, 3);
        top.Children.Add(left);
        top.Children.Add(amount);
        top.Children.Add(separator);
        top.Children.Add(multiple);
        box.Children.Add(top);

        // 6px 色点 + 5px 间距，和套餐名左缘对齐。
        const double captionIndent = 11;
        if (row.AccountsPriced is > 1 and var accountCount)
        {
            var count = Ui.Text(L10n.TrL(null, "overview.accounts_count", accountCount), 10, null,
                Palette.Secondary, maxLines: 1);
            count.Margin = new Thickness(captionIndent, 0, 0, 0);
            box.Children.Add(count);
        }
        if (report.Subscriptions is { } subs && subs.TryGetValue(row.Agent, out var sub))
        {
            var timezone = RangeEngine.TimezoneOf(report);
            // 和 hero 摘要一样：只在「 · 」处断行，第二行从整段开始，不会把「cycle」一个词丢到下一行。
            var captionText = Ui.V(0);
            captionText.Margin = new Thickness(captionIndent, 0, 0, 0);
            AddPackedMeta(captionText, Fmt.CycleCaption(sub, timezone, _services.Now),
                Metrics.FlatContentWidth - captionIndent, 10);
            if (SubscriptionValue.NeedsRenewalDay(sub))
            {
                // 续费日是猜的：说明本身可以点，直接去设置里那一行填（Mac 同样）。
                box.Children.Add(new Clickable(captionText,
                    () => _services.RequestNavigate(AppRoute.Settings with
                    {
                        Anchor = SubscriptionSettingsRoute.Anchor(row.Agent),
                    }),
                    SubscriptionValue.AssumedDayHelp, radius: 4, hoverFill: false)
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                });
            }
            else
            {
                ToolTip.SetTip(captionText, Fmt.CycleDates(sub, timezone));
                box.Children.Add(captionText);
            }
        }

        // Border 才能挂上拖拽排序（MakeReorderable 只认 Border）。
        var line = new Pressable { Background = Brushes.Transparent, Child = box };
        // 额度卡 / 说明卡：悬停 0.35 秒后浮出。
        AttachSubscriptionHover(line, top, report, row);
        return line;
    }

    // MARK: - 项目列表

    private Control ProjectsSection(UsageReport report, FilteredReport filtered, Lists lists, RangeContext ctx)
    {
        var body = Ui.V(0);

        var legend = LegendAgents(filtered);
        if (legend.Count > 0)
        {
            // 图例每项自带右 10 / 下 4 的外边距，这里扣掉（Mac：上 2 下 6，左右 16）。
            body.Children.Add(Widgets.Legend(legend, report.Currency)
                .WithMargin(Inset, 2, Inset - 10, 2));
        }

        if (lists.Visible.Count == 0 && lists.Temporary.Count == 0)
        {
            var text = report.Projects.Count == 0
                ? L10n.Tr("overview.projects.empty")
                : lists.Idle > 0
                    ? L10n.Tr("overview.projects.no_usage_range")
                    : L10n.Tr("overview.projects.all_hidden");
            body.Children.Add(Ui.Text(text, 11, null, Palette.Secondary, wrap: true)
                .WithMargin(Inset, 8, Inset, 8));
        }

        var heatEnd = HeatEndDate(report);
        var timezone = RangeEngine.TimezoneOf(report);
        var labels = report.AgentLabels();
        var pinned = ProjectPrefs.Parse(_services.Settings.Str(SettingsKeys.PinnedProjects, ""));

        for (var i = 0; i < lists.Visible.Count; i++)
        {
            if (i > 0) body.Children.Add(Widgets.RowDivider());
            var row = ProjectRow(lists.Visible[i], report.Currency, heatEnd, timezone, labels,
                pinned.Contains(lists.Visible[i].Id), i);
            // 行自己的 RenderTransform 归悬停缩放用，过渡挪的是外面这层。
            body.Children.Add(Track(new Border { Child = row }, "project:" + lists.Visible[i].Id, body));
        }

        // Mac：临时目录的折叠行在隐藏的折叠行之前；分隔线规则和隐藏行一样，前面有东西才画。
        if (lists.Temporary.Count > 0)
        {
            if (lists.Visible.Count > 0) body.Children.Add(Widgets.RowDivider());
            body.Children.Add(Track(TemporaryFooter(report, lists.Temporary, lists.Visible.Count),
                "projects:temporary", body));
        }
        if (lists.Hidden.Count > 0)
        {
            if (lists.Visible.Count > 0 || lists.Temporary.Count > 0) body.Children.Add(Widgets.RowDivider());
            body.Children.Add(Track(HiddenFooter(report, lists.Hidden, lists.Visible.Count), "projects:hidden",
                body));
        }
        if (!ctx.IsAll && lists.Idle > 0)
        {
            body.Children.Add(Ui.Text(
                lists.Idle == 1
                    ? L10n.TrL(null, "overview.projects.idle.singular", lists.Idle)
                    : L10n.TrL(null, "overview.projects.idle.plural", lists.Idle),
                10.5, null, Palette.Tertiary, wrap: true).WithMargin(Inset, 6, Inset, 6));
        }

        return Chrome.FlatSection(L10n.Tr("settings.section.projects"), body);
    }

    private static IReadOnlyList<(string Agent, string Label, double Cost, long Tokens)> LegendAgents(
        FilteredReport filtered)
    {
        var cost = new Dictionary<string, double>(StringComparer.Ordinal);
        var tokens = new Dictionary<string, long>(StringComparer.Ordinal);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in filtered.Projects)
        {
            foreach (var a in p.ByAgent)
            {
                cost[a.Agent] = cost.GetValueOrDefault(a.Agent) + a.Cost;
                tokens[a.Agent] = tokens.GetValueOrDefault(a.Agent) + a.Tokens.Total;
                if (!labels.TryGetValue(a.Agent, out var existing) || existing == a.Agent) labels[a.Agent] = a.Label;
            }
        }
        // 和 Mac 一样：只有 token、没有金额的 agent 也进图例。
        return cost
            .Where(kv => kv.Value > 0 || tokens.GetValueOrDefault(kv.Key) > 0)
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => (kv.Key, labels.GetValueOrDefault(kv.Key) ?? AgentColors.Label(kv.Key),
                kv.Value, tokens.GetValueOrDefault(kv.Key)))
            .ToList();
    }

    /// <summary>热力条的结束日期：generated_at → totals.last_active → now。</summary>
    private static DateTimeOffset HeatEndDate(UsageReport report)
    {
        var timezone = RangeEngine.TimezoneOf(report);
        if (ReportDates.ParseTimestamp(report.GeneratedAt) is { } generated) return generated;
        if (ReportDates.ParseDay(report.Totals.LastActive) is { } day) return Time.AtDay(timezone, day);
        return DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// 项目行，两行：名称 + agent 色点 + local / path missing 标签 …… 金额（右上）；
    /// sessions · token 数 · 最近活跃 …… 8 周热力条（右下）。悬停整行高亮放大并显示置顶 / 隐藏按钮，
    /// 右键菜单有更多动作。
    /// </summary>
    private Control ProjectRow(Project project, string currency, DateTimeOffset heatEnd, TimeZoneInfo timezone,
        IReadOnlyDictionary<string, string> labels, bool pinned, int index)
    {
        // 1px 描边 + 内边距 = Mac 的 padding(h16, v7)；高亮铺满整节宽度。
        var row = new Pressable
        {
            Press = () => _services.RequestNavigate(AppRoute.Project(project.Id, index)),
            Tag = new Ui.FieldTag("project:" + project.Id, ""),
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Transparent,
            Padding = new Thickness(Inset - 1, 6),
            CornerRadius = new CornerRadius(Metrics.RowRadius),
            Background = Brushes.Transparent,
            // 指针默认是箭头：Windows 只在链接上用小手，列表行不是链接。
            Cursor = new Cursor(StandardCursorType.Arrow),
        };
        ToolTip.SetTip(row, project.Id);

        var box = Ui.V(3);

        var topLeft = new List<Control>();
        if (pinned)
        {
            var pin = Icons.Pin(8.5, Palette.Pin);
            ToolTip.SetTip(pin, L10n.Tr("overview.badge.pinned"));
            topLeft.Add(pin);
        }
        // 长名字尾部省略（Mac: lineLimit(1)），不能画到金额下面。
        var name = Ui.Text(project.Name, 12.5, FontWeight.Medium);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.VerticalAlignment = VerticalAlignment.Center;
        topLeft.Add(name);
        topLeft.Add(Widgets.AgentDots(project.ByAgent, currency, 6, $"overview:hover:dots:{index}"));
        if (project.PathMissing)
        {
            topLeft.Add(Widgets.Badge(L10n.Tr("overview.badge.path_missing"), BadgeStyle.Warn,
                L10n.Tr("overview.badge.path_missing_help")));
        }
        if (project.Remote is null)
        {
            topLeft.Add(Widgets.Badge(L10n.Tr("overview.badge.local"), BadgeStyle.Neutral,
                L10n.Tr("overview.badge.local_help")));
        }
        var topRow = new ShrinkRow(6, name, topLeft) { Margin = new Thickness(0, 0, 8, 0) };

        var costText = Ui.Text(Fmt.Money(project.Cost, currency), 12.5, FontWeight.Medium, family: Type.Rounded);
        Control top;
        if (project.Credits > 0)
        {
            // credits 放在金额旁边，不挤进副标题（副标题会被截断）。
            var credits = Ui.Text(L10n.Tr("overview.credits_count", Fmt.Credits(project.Credits)),
                10.5, null, Palette.Secondary, maxLines: 1);
            credits.VerticalAlignment = VerticalAlignment.Center;
            credits.Margin = new Thickness(0, 0, 6, 0);
            ToolTip.SetTip(credits, L10n.Tr("common.credits_help"));
            costText.VerticalAlignment = VerticalAlignment.Center;
            top = Ui.Columns(
                (topRow, new GridLength(1, GridUnitType.Star)),
                (credits, GridLength.Auto),
                (costText, GridLength.Auto));
        }
        else
        {
            top = Ui.Columns(
                (topRow, new GridLength(1, GridUnitType.Star)),
                (costText, GridLength.Auto));
        }
        box.Children.Add(top);

        // 和 Mac 同一句：「N sessions · X tokens · active 日期」。
        var subtitleText = L10n.TrL(null,
            project.Sessions == 1 ? "overview.row.subtitle.singular" : "overview.row.subtitle.plural",
            project.Sessions, Fmt.Tokens(project.Tokens.Total), ShortDate.Relative(project.LastActive));
        var subtitle = Ui.Text(subtitleText, 10.5, null, Palette.Secondary, maxLines: 1);
        // 必须在热力条之前截断：不然「active Oct 23」会画到 8 周热力条下面（TextBlock 默认不裁剪）。
        subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
        subtitle.ClipToBounds = true;
        subtitle.VerticalAlignment = VerticalAlignment.Center;
        ToolTip.SetTip(subtitle, L10n.TrL(null, "overview.row.last_active", Fmt.Day(project.LastActive)));

        var weeks = HeatStrip.Weekly(project.ByDay, heatEnd, RangeContext.FallbackAgent(project),
            HeatStrip.DefaultWeeks, timezone);
        var strip = new HeatStripView(weeks, currency, labels, idPrefix: $"overview:hover:heat:{index}");
        strip.Margin = new Thickness(8, 0, 0, 0);

        // 悬停时出现的置顶 / 隐藏按钮（放在热力条左边）。
        var actions = Ui.H(0);
        actions.Children.Add(RowIconButton(pinned ? Icons.Pin(10, Palette.Pin) : Icons.Pin(10, Palette.Secondary),
            pinned ? L10n.Tr("overview.action.unpin") : L10n.Tr("overview.action.pin"),
            () => TogglePin(project.Id)));
        actions.Children.Add(RowIconButton(Icons.EyeSlash(10, Palette.Secondary),
            L10n.Tr("overview.action.hide"), () => Hide(project.Id)));
        actions.IsVisible = false;
        actions.VerticalAlignment = VerticalAlignment.Center;
        // 按钮比热力条高 2：不抵掉的话，一露出来这一行就变高，下面的行全往下跳（Mac 是叠在上层的）。
        actions.Margin = new Thickness(0, -1);

        var bottom = Ui.Columns(
            (subtitle, new GridLength(1, GridUnitType.Star)),
            (actions, GridLength.Auto),
            (strip, GridLength.Auto));
        box.Children.Add(bottom);

        row.Child = box;
        // Mac RowButtonStyle：悬停高亮 + 浅描边 + 淡阴影 + 放大，按下更深并缩小。
        var pointerOver = false;
        var keyboardInside = false;
        RowScale.Attach(row, includeHandled: false, (hovered, pressed) =>
        {
            pointerOver = hovered;
            row.Background = pressed ? Palette.RowPressed : hovered ? Palette.RowHover : Brushes.Transparent;
            row.BorderBrush = hovered ? new SolidColorBrush(Colors.White, 0.15) : Brushes.Transparent;
            row.BoxShadow = hovered ? BoxShadows.Parse("0 1 3 0 #1A000000") : default;
            actions.IsVisible = hovered || keyboardInside;
        });
        // 用键盘走到这一行时也露出置顶 / 隐藏，再按 Tab 就能到；焦点离开这一行再收起。
        row.GotFocus += (_, e) =>
        {
            if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional) keyboardInside = true;
            actions.IsVisible = pointerOver || keyboardInside;
        };
        row.PropertyChanged += (_, e) =>
        {
            if (e.Property != InputElement.IsKeyboardFocusWithinProperty || row.IsKeyboardFocusWithin) return;
            keyboardInside = false;
            actions.IsVisible = pointerOver;
        };
        // 和 Mac 的按钮一样：按在行上、松开时还在行上才打开。拖出去就是取消；
        // 按在置顶 / 隐藏按钮上再拖到行的别处松开，也不算点了这一行。
        var pressedOnRow = false;
        row.PointerPressed += (_, e) => pressedOnRow = e.GetCurrentPoint(row).Properties.IsLeftButtonPressed;
        row.PointerReleased += (_, e) =>
        {
            var started = pressedOnRow;
            pressedOnRow = false;
            if (started && PointerClick.Released(row, e))
            {
                row.Press();
            }
        };
        row.ContextMenu = ProjectContextMenu(project, pinned, hidden: false,
            () => TogglePin(project.Id), () => Hide(project.Id));
        return row;
    }

    private static Control RowIconButton(Control glyph, string help, Action action)
    {
        var inner = new Border
        {
            Width = 20,
            Height = 18,
            CornerRadius = new CornerRadius(4),
            Child = new Panel { Children = { glyph } },
        };
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var button = new Clickable(inner, action, help, radius: 4);
        button.VerticalAlignment = VerticalAlignment.Center;
        return button;
    }

    /// <summary>右键菜单：Pin/Unpin、Hide/Unhide、Open in Terminal、Show in Finder、Copy path、Copy remote。</summary>
    private static ContextMenu ProjectContextMenu(Project project, bool pinned, bool hidden,
        Action onTogglePin, Action onToggleHidden)
    {
        var menu = new ContextMenu();
        var items = new List<Control>();

        MenuItem Item(string header, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => action();
            return item;
        }

        var existing = ProjectActions.ExistingPath(project);
        var path = ProjectActions.DisplayPath(project);
        if (!hidden) items.Add(Item(pinned ? L10n.Tr("context.unpin") : L10n.Tr("context.pin"), onTogglePin));
        items.Add(Item(hidden ? L10n.Tr("context.unhide") : L10n.Tr("context.hide"), onToggleHidden));
        items.Add(new Separator());
        items.Add(Item(L10n.Tr("context.open_in_terminal"),
            () => { if (existing is not null) ProjectActions.OpenInTerminal(existing); }, existing is not null));
        items.Add(Item(WindowsL10n.Tr("context.show_in_explorer"),
            () => { if (existing is not null) ProjectActions.ShowInExplorer(existing); }, existing is not null));
        items.Add(new Separator());
        items.Add(Item(L10n.Tr("context.copy_path"),
            () => { if (path is not null) ProjectActions.Copy(path); }, path is not null));
        items.Add(Item(L10n.Tr("context.copy_remote"),
            () => { if (project.Remote is { } remote) ProjectActions.Copy(remote); }, project.Remote is not null));
        menu.ItemsSource = items;
        return menu;
    }

    private void TogglePin(string id)
    {
        var raw = _services.Settings.Str(SettingsKeys.PinnedProjects, "");
        _services.Settings.Set(SettingsKeys.PinnedProjects, ProjectPrefs.Toggle(id, raw));
        _services.NotifyChanged();
    }

    // Mac：隐藏 / 取消隐藏带 .easeOut(duration: 0.2)；置顶不带动画。
    private void Hide(string id)
    {
        _animateNext = true;
        var raw = _services.Settings.Str(SettingsKeys.HiddenProjects, "");
        _services.Settings.Set(SettingsKeys.HiddenProjects, ProjectPrefs.Toggle(id, raw));
        _services.NotifyChanged();
    }

    private void Unhide(string id)
    {
        _animateNext = true;
        var set = ProjectPrefs.Parse(_services.Settings.Str(SettingsKeys.HiddenProjects, ""));
        set.Remove(id);
        _services.Settings.Set(SettingsKeys.HiddenProjects, ProjectPrefs.Serialize(set));
        _services.NotifyChanged();
    }

    /// <summary>
    /// 「Temporary: N folders · $X · Show」（Mac <c>temporaryFooter</c>）。收起时一行都不建；
    /// 展开后列出轻量行（没有热力条、没有悬停按钮），点名字打开项目，点图钉置顶后回到项目列表。
    /// 工具可能留下几千个目录：多的时候只创建看得见的行（Mac 的 <c>LazyVStack</c>）。
    /// </summary>
    private Control TemporaryFooter(UsageReport report, IReadOnlyList<Project> temporary, int visibleCount)
    {
        var box = Ui.V(0);
        var cost = temporary.Sum(p => p.Cost);
        var row = Ui.H(4);
        row.Children.Add(Icons.ClockArrow(9, Palette.Secondary));
        var label = Ui.Text(
            L10n.TrL(null, "overview.temporary_footer", temporary.Count, Fmt.Money(cost, report.Currency)),
            10.5, null, Palette.Secondary);
        ToolTip.SetTip(label, L10n.Tr("overview.temporary_help"));
        row.Children.Add(label);
        row.Children.Add(Ui.LinkButton(_showTemporary ? L10n.Tr("common.hide") : L10n.Tr("common.show"), () =>
        {
            _animateNext = true;
            _showTemporary = !_showTemporary;
            Rebuild();
        }, 10.5));
        row.Margin = new Thickness(Inset, 8, Inset, 8);
        box.Children.Add(row);

        if (_showTemporary && temporary.Count > ManyTemporaryRows)
        {
            var currency = report.Currency;
            box.Children.Add(new ItemsControl
            {
                ItemsSource = temporary.Select((project, i) => new TemporaryItem(project, visibleCount + i)).ToList(),
                ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
                // 滚出去的行回收时，模板会收到空的项。
                ItemTemplate = new FuncDataTemplate<TemporaryItem>((item, _) =>
                    item is null ? null : TemporaryRow(item.Project, currency, item.Index)),
            });
        }
        else if (_showTemporary)
        {
            for (var i = 0; i < temporary.Count; i++)
            {
                box.Children.Add(Track(TemporaryRow(temporary[i], report.Currency, visibleCount + i),
                    "temporary:" + temporary[i].Id, box));
            }
        }
        return box;
    }

    private const int ManyTemporaryRows = 200;

    private sealed record TemporaryItem(Project Project, int Index);

    /// <summary>
    /// 临时目录分组里的一行（Mac <c>TemporaryProjectRow</c>）：次要色的名字 …… 金额，右边的图钉置顶后回到项目列表。
    /// 右键菜单和普通项目行一样（置顶 / 隐藏、打开终端、Explorer、复制路径）。
    /// </summary>
    private Control TemporaryRow(Project project, string currency, int index)
    {
        // Mac：中部省略（机器起的名字前缀都一样，尾部省略会让行看起来一模一样）。
        var name = new MiddleTruncatedText(project.Name, 11.5, Palette.Secondary, Type.Font)
        {
            VerticalAlignment = VerticalAlignment.Center,
            UiBaseline = true,
        };
        var money = Ui.Text(Fmt.Money(project.Cost, currency), 11.5, null, Palette.Secondary, family: Type.Rounded);
        money.VerticalAlignment = VerticalAlignment.Center;
        money.Margin = new Thickness(6, 0, 0, 0);
        var open = new Clickable(
            Ui.Columns((name, new GridLength(1, GridUnitType.Star)), (money, GridLength.Auto))
                .WithMargin(0, 5, 0, 5),
            () => _services.RequestNavigate(AppRoute.Project(project.Id, index)),
            project.Id, radius: 4, hoverFill: false);
        var pin = RowIconButton(Icons.Pin(10, Palette.Secondary), L10n.Tr("overview.action.pin"),
            () => TogglePin(project.Id));
        pin.Margin = new Thickness(6, 0, 0, 0);

        var line = Ui.Columns((open, new GridLength(1, GridUnitType.Star)), (pin, GridLength.Auto));
        line.Margin = new Thickness(Inset, 0, Inset - 4, 0);
        line.ContextMenu = ProjectContextMenu(project, pinned: false, hidden: false,
            () => TogglePin(project.Id), () => Hide(project.Id));
        return line;
    }

    /// <summary>「N hidden · $X · Show」；展开后在下面列出隐藏的项目，每行可取消隐藏。</summary>
    private Control HiddenFooter(UsageReport report, IReadOnlyList<Project> hidden, int visibleCount)
    {
        var box = Ui.V(0);
        var cost = hidden.Sum(p => p.Cost);
        var shownRows = _showHidden ? hidden : [];
        var row = Ui.H(4);
        row.Children.Add(Icons.EyeSlash(9, Palette.Secondary));
        row.Children.Add(Ui.Text(
            L10n.TrL(null, "overview.hidden_footer", hidden.Count, Fmt.Money(cost, report.Currency)),
            10.5, null, Palette.Secondary));
        row.Children.Add(Ui.LinkButton(_showHidden ? L10n.Tr("common.hide") : L10n.Tr("common.show"), () =>
        {
            _animateNext = true;
            _showHidden = !_showHidden;
            Rebuild();
        }, 10.5));
        row.Margin = new Thickness(Inset, 8, Inset, 8);
        box.Children.Add(row);

        for (var i = 0; i < shownRows.Count; i++)
        {
            if (i > 0) box.Children.Add(Widgets.RowDivider());
            box.Children.Add(Track(HiddenRow(shownRows[i], report.Currency, visibleCount + i),
                "hidden:" + shownRows[i].Id, box));
        }
        return box;
    }

    /// <summary>
    /// 隐藏列表里的一行（Mac <c>HiddenProjectRow</c>）：名字 …… 金额点开项目详情，右边的眼睛取消隐藏，
    /// 右键菜单和普通项目行一样（少了置顶）。
    /// </summary>
    private Control HiddenRow(Project project, string currency, int index)
    {
        var name = Ui.Text(project.Name, 11.5, null, Palette.Secondary, maxLines: 1);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var money = Ui.Text(Fmt.Money(project.Cost, currency), 11.5, null, Palette.Secondary, family: Type.Rounded);
        money.Margin = new Thickness(6, 0, 0, 0);
        var open = new Clickable(
            Ui.Columns((name, new GridLength(1, GridUnitType.Star)), (money, GridLength.Auto))
                .WithMargin(0, 5, 0, 5),
            () => _services.RequestNavigate(AppRoute.Project(project.Id, index)),
            project.Id, radius: 4, hoverFill: false);
        var unhide = RowIconButton(Icons.Eye(10, Palette.Secondary), L10n.Tr("overview.action.unhide"),
            () => Unhide(project.Id));
        unhide.Margin = new Thickness(6, 0, 0, 0);

        var line = Ui.Columns((open, new GridLength(1, GridUnitType.Star)), (unhide, GridLength.Auto));
        line.Margin = new Thickness(Inset, 0, Inset - 4, 0);
        line.Background = Brushes.Transparent;
        line.ContextMenu = ProjectContextMenu(project, pinned: false, hidden: true,
            () => { }, () => Unhide(project.Id));
        return line;
    }

    // MARK: - 按模型

    private Control ModelsSection(UsageReport report, FilteredReport filtered)
    {
        var models = ModelAggregation.Aggregate(filtered);
        var body = Ui.V(0);
        if (models.Count == 0)
        {
            body.Children.Add(Ui.Text(L10n.Tr("overview.models.no_usage_range"), 11, null,
                Palette.Secondary, wrap: true).WithMargin(Inset, 8, Inset, 8));
        }
        else
        {
            var shown = _showAllModels ? models : models.Take(8).ToList();
            for (var i = 0; i < shown.Count; i++)
            {
                if (i > 0) body.Children.Add(Widgets.RowDivider());
                body.Children.Add(Track(ModelRow(shown[i], report.Currency, i),
                    "model:" + shown[i].Agent + "|" + shown[i].Model, body));
            }
            if (models.Count > 8)
            {
                body.Children.Add(Widgets.RowDivider());
                var label = _showAllModels
                    ? L10n.Tr("common.show_fewer")
                    : L10n.TrL(null, "overview.models.more", models.Count - 8);
                body.Children.Add(Ui.LinkButton(label, () =>
                {
                    _animateNext = true;
                    _showAllModels = !_showAllModels;
                    Rebuild();
                }, 10.5).WithMargin(Inset, 6, Inset, 6));
            }
        }

        return Chrome.FlatSection(L10n.Tr("overview.section.by_model"), body);
    }

    /// <summary>模型行：色点 + 模型名 + [estimated] …… tokens + 金额（右侧相邻，间距 6）。</summary>
    private static Control ModelRow(ModelCost model, string currency, int index)
    {
        // 长模型名中部省略（版本号在尾部），不能把 estimated 标签和金额顶开。
        var name = new MiddleTruncatedText(model.Model, 11.5)
        {
            VerticalAlignment = VerticalAlignment.Center,
            UiBaseline = true,
        };
        var parts = new List<Control> { Ui.Dot(model.Agent, 6), name };
        if (model.Estimated)
        {
            parts.Add(Widgets.Badge(L10n.Tr("project.estimated"), BadgeStyle.Warn,
                L10n.Tr("project.estimated_help")));
        }
        var left = new ShrinkRow(6, name, parts) { Margin = new Thickness(0, 0, 8, 0) };

        var tokens = Ui.Text(Fmt.Tokens(model.Tokens.Total), 11, FontWeight.Medium);
        tokens.TextAlignment = TextAlignment.Right;
        tokens.VerticalAlignment = VerticalAlignment.Center;
        var cost = Ui.Text(Fmt.Money(model.Cost, currency), 10.5, null, Palette.Secondary)
            .WithMargin(6, 0, 0, 0);
        cost.TextAlignment = TextAlignment.Right;
        cost.VerticalAlignment = VerticalAlignment.Center;

        Grid row;
        if (model.Credits > 0)
        {
            var credits = Ui.Text(L10n.Tr("overview.credits_count", Fmt.Credits(model.Credits)),
                10.5, null, Palette.Secondary, maxLines: 1).WithMargin(6, 0, 0, 0);
            credits.TextAlignment = TextAlignment.Right;
            credits.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(credits, L10n.Tr("common.credits_help"));
            row = Ui.Columns(
                (left, new GridLength(1, GridUnitType.Star)),
                (tokens, GridLength.Auto),
                (cost, GridLength.Auto),
                (credits, GridLength.Auto));
        }
        else
        {
            row = Ui.Columns(
                (left, new GridLength(1, GridUnitType.Star)),
                (tokens, GridLength.Auto),
                (cost, GridLength.Auto));
        }
        row.Margin = new Thickness(Inset, 6, Inset, 6);
        row.Background = Brushes.Transparent;
        var copy = model;
        HoverLayer.Attach(row, $"overview:hover:model:{index}",
            () => HoverCards.Model(copy.Model, copy.Agent, copy.Cost, copy.Tokens, currency));
        // 有悬停卡就不再挂 tooltip（两个浮层会叠在一起）；文字留给屏幕阅读器。
        AutomationProperties.SetHelpText(row, TooltipBuilder.ModelTooltip(model.Model, model.Agent, model.Cost,
            model.Tokens.Total, currency));
        return row;
    }

    // MARK: - 不在项目里

    private Control BucketsSection(UsageReport report, FilteredReport filtered)
    {
        var u = filtered.Unattributed;
        var e = filtered.Excluded;
        var body = Ui.V(0);
        body.Children.Add(BucketRow(L10n.Tr("overview.unattributed"), L10n.Tr("overview.unattributed_desc"),
            u.Sessions, Fmt.Money(u.Cost, report.Currency),
            u.Credits > 0 ? L10n.Tr("overview.credits_count", Fmt.Credits(u.Credits)) : null,
            u.SessionsDetail.Count == 0
                ? null
                : () => _services.RequestNavigate(AppRoute.BucketDetail("unattributed"))));
        body.Children.Add(Widgets.RowDivider());
        body.Children.Add(BucketRow(L10n.Tr("overview.excluded"), L10n.Tr("overview.excluded_desc"),
            e.Sessions, Fmt.Money(e.Cost, report.Currency),
            e.Credits > 0 ? L10n.Tr("overview.credits_count", Fmt.Credits(e.Credits)) : null,
            e.SessionsDetail.Count == 0
                ? null
                : () => _services.RequestNavigate(AppRoute.BucketDetail("excluded"))));

        if (report.Buckets.ParseFailed.Sessions > 0)
        {
            body.Children.Add(Widgets.RowDivider());
            body.Children.Add(new ParseFailedRow(report.Buckets.ParseFailed, _parseFailedExpanded,
                expanded => _parseFailedExpanded = expanded));
        }

        return Chrome.FlatSection(L10n.Tr("overview.section.not_in_project"), body);
    }

    /// <summary>桶行：名称 …… sessions + 金额 [+ credits]（右对齐）。</summary>
    private static Control BucketRow(string name, string desc, long sessions, string value,
        string? credits, Action? action)
    {
        var box = Ui.V(2);
        box.Margin = new Thickness(Inset, 7, Inset, 7);

        var count = sessions == 1
            ? L10n.TrL(null, "overview.count.session.singular", sessions)
            : L10n.TrL(null, "overview.count.session.plural", sessions);
        var sessionsText = Ui.Text(count, 10.5, null, Palette.Secondary);
        sessionsText.TextAlignment = TextAlignment.Right;
        sessionsText.VerticalAlignment = VerticalAlignment.Center;

        var valueText = Ui.Text(value, 12, FontWeight.Medium, family: Type.Rounded);
        valueText.TextAlignment = TextAlignment.Right;
        valueText.VerticalAlignment = VerticalAlignment.Center;
        valueText.MinWidth = 52;

        if (!string.IsNullOrEmpty(credits))
        {
            var creditsText = Ui.Text(credits!, 10.5, null, Palette.Secondary, maxLines: 1);
            creditsText.TextAlignment = TextAlignment.Right;
            creditsText.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(creditsText, L10n.Tr("common.credits_help"));
            box.Children.Add(Ui.Columns(
                (Ui.Text(name, 12), new GridLength(1, GridUnitType.Star)),
                (sessionsText, GridLength.Auto),
                (valueText.WithMargin(8, 0, 0, 0), GridLength.Auto),
                (creditsText.WithMargin(6, 0, 0, 0), GridLength.Auto)));
        }
        else
        {
            box.Children.Add(Ui.Columns(
                (Ui.Text(name, 12), new GridLength(1, GridUnitType.Star)),
                (sessionsText, GridLength.Auto),
                (valueText.WithMargin(8, 0, 0, 0), GridLength.Auto)));
        }
        box.Children.Add(Ui.Text(desc, 10, null, Palette.Secondary, wrap: true));

        if (action is null) return box;
        var clickable = new Clickable(box, action, L10n.Tr("overview.show_these_sessions"),
            Metrics.RowRadius);
        clickable.Padding = new Thickness(0);
        RowScale.Attach(clickable, includeHandled: true);
        return clickable;
    }

    // MARK: - 对账

    private static Control ReconciliationLine(UsageReport report)
    {
        var rec = new Reconciliation(report);
        var lines = rec.Describe(report.Currency);
        var contract = L10n.Tr("reconcile.contract_invariant");
        var title = rec.Ok
            ? L10n.TrL(null, "overview.reconciled", Fmt.Money(rec.Cost.Reported, report.Currency))
            : L10n.Tr("overview.reconcile_failed");

        var icon = rec.Ok ? Icons.CheckCircle(10, Palette.Good) : Icons.WarnTriangle(10, Palette.Bad);
        icon.Margin = new Thickness(0, 2, 4, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        line.Children.Add(icon);

        Control result;
        if (rec.Ok)
        {
            var text = Ui.Text(title, 10.5, null, Palette.Good, wrap: true);
            Grid.SetColumn(text, 1);
            line.Children.Add(text);
            line.HorizontalAlignment = HorizontalAlignment.Left;
            line.Background = Brushes.Transparent;
            result = line;
        }
        else
        {
            // 对不上时直接把三行明细摊在页面上（对不上的那行加粗标红），悬停卡里再给一遍恒等式。
            var detail = Ui.V(3);
            detail.Children.Add(Ui.Text(title, 12, FontWeight.SemiBold, Palette.Bad, wrap: true));
            foreach (var (text, ok) in lines)
            {
                detail.Children.Add(Ui.Text(text, 10.5, ok ? FontWeight.Normal : FontWeight.SemiBold,
                    ok ? Palette.Secondary : Palette.Bad, wrap: true));
            }
            Grid.SetColumn(detail, 1);
            line.Children.Add(detail);
            result = Widgets.StatusBlock(true, [line]);
        }

        HoverLayer.Attach(result, "overview:hover:reconcile",
            () => HoverCards.Reconciliation(rec.Ok, title, lines));
        AutomationProperties.SetHelpText(result,
            rec.Ok ? string.Join("\n", lines.Select(l => l.Text)) + "\n\n" + contract : contract);
        return result;
    }

}
