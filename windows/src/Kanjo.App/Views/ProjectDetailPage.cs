using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// 详情页骨架（ProjectDetailView.swift 的 DetailPage）：返回按钮 + 各节，等间距排列。
/// </summary>
public static class DetailPage
{
    public const double Spacing = Metrics.SectionSpacing;

    public static Control Build(string backTitle, Action onBack, IEnumerable<Control> sections)
    {
        var root = Ui.V(Spacing);
        var back = Widgets.BackButton(backTitle, onBack);
        // Mac：返回按钮缩进 rowInset-4，和下面的内容之间少空 6。
        back.Margin = new Thickness(Metrics.BackInset, 0, 0, -6);
        root.Children.Add(back);
        foreach (var section in sections) root.Children.Add(section);
        root.Margin = new Thickness(Metrics.PagePadding, 12, Metrics.PagePadding, 10);
        return root;
    }
}

/// <summary>
/// 项目详情（ProjectDetailView.swift）：头部、Tokens、By agent、By model、By day、By branch、
/// Sessions、Locations。非 All 范围下 tokens 只显示总额，By model / By branch 标「All time」。
/// </summary>
public sealed class ProjectDetailPage : ScrollPage, IRefreshablePage
{
    private readonly AppServices _services;
    private Project _project;
    private readonly SessionListState _sessionListState = new();
    private readonly int _projectIndex;
    private readonly string? _anchor;
    private readonly Action _onBack;
    private readonly bool _snapshot;

    public ProjectDetailPage(AppServices services, Project project, int index, string? anchor, Action onBack,
        bool snapshot = false, bool openLocations = false) : base(snapshot)
    {
        _services = services;
        _project = project;
        _projectIndex = index;
        _anchor = anchor;
        _onBack = onBack;
        _snapshot = snapshot;
        _showLocations = openLocations;
        ResetTemporary();

        Content = Build();

        if (snapshot && anchor is RouteAnchors.ProjectBottom or RouteAnchors.ProjectLocationsOpen)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                UpdateLayout();
                ScrollTo(Math.Max(0, Extent.Height - Viewport.Height));
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
        else if (snapshot && anchor is not null && anchor.Contains(":hover:", StringComparison.Ordinal))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => PinHover(anchor), Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    private UsageReport Report => _services.Report!;

    private string Currency => Report.Currency;

    /// <summary>原地重建内容，保留当前页面实例、展开状态与滚动位置。</summary>
    private void Rebuild()
    {
        var keepOffset = !_snapshot ? TargetOffset : 0;
        // 不在这里收悬停卡：同一个 id 的行重建后会重新接上（钉住的卡片不因刷新消失）。
        KeepKeyboardFocus();
        Content = Build();
        if (keepOffset > 0) RestoreOffsetLater(keepOffset);
    }

    bool IRefreshablePage.TryRefresh()
    {
        if (_services.Report?.Projects.FirstOrDefault(p => p.Id == _project.Id) is not { } fresh) return false;
        _project = fresh;
        Rebuild();
        return true;
    }

    private Control Build()
    {
        var ctx = new RangeContext(Report, _services.Settings.GetString(SettingsKeys.TimeRange), _services.Now);
        var filtered = ctx.Filter(_project);
        var shown = filtered.Projected;

        var sections = new List<Control>
        {
            Header(ctx, filtered),
            TokensSection(filtered, ctx.IsAll),
            AgentsSection(filtered),
            ModelsSection(ModelAggregation.Aggregate(filtered, ctx.Spec)),
            ByDaySection(filtered),
            BranchesSection(ctx.IsAll),
            SessionsSection(filtered),
            LocationsSection(),
        };
        return DetailPage.Build(L10n.Tr("project.navigation.projects"), _onBack, sections);
    }

    // MARK: - 头部

    private Control Header(RangeContext ctx, FilteredProject filtered)
    {
        var shown = filtered.Projected;
        var box = Ui.V(3);

        // 长项目名最多折两行、末尾省略（Mac: lineLimit(2)），标签跟在名字右边。
        var name = Ui.Text(_project.Name, 15, FontWeight.SemiBold, wrap: true, maxLines: 2,
            family: Type.Display, selectable: true);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var titleParts = new List<Control> { name };
        if (_project.PathMissing)
        {
            titleParts.Add(Widgets.Badge(L10n.Tr("overview.badge.path_missing"), BadgeStyle.Warn,
                L10n.Tr("overview.badge.path_missing_help")));
        }
        if (_project.Remote is null)
        {
            titleParts.Add(Widgets.Badge(L10n.Tr("overview.badge.local"), BadgeStyle.Neutral,
                L10n.Tr("overview.badge.local_help")));
        }
        foreach (var badge in titleParts.Skip(1))
        {
            badge.VerticalAlignment = VerticalAlignment.Top;
            badge.Margin = new Thickness(0, 4, 0, 0);
        }
        box.Children.Add(new ShrinkRow(6, name, titleParts)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
        });

        var picker = new RangePicker(
            _services.Settings.Str(SettingsKeys.TimeRange, SettingsDefaults.TimeRange),
            ctx.Range, ctx.ResetAvailable, ctx.CycleAvailable,
            raw =>
            {
                _services.Settings.Set(SettingsKeys.TimeRange, raw);
                _services.NotifyChanged();
            });
        // Mac 的详情页里胶囊条靠左。
        picker.HorizontalAlignment = HorizontalAlignment.Left;
        // 胶囊条和日历按钮同一行（Mac 同样）；自选时 From / To 另起一行。
        var pickerRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 2),
            Children =
            {
                picker,
                CustomRangeControls.CalendarButton(_services.Settings, Report, ctx.Range,
                    () => _services.NotifyChanged()),
            },
        };
        box.Children.Add(pickerRow);
        if (ctx.Custom is { } custom)
        {
            box.Children.Add(CustomRangeControls.Fields(_services.Settings, custom, () => _services.NotifyChanged()));
        }

        // 金额 + ⓘ（右侧 8 周热力条）
        var amountRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var amount = Ui.H(4);
        amount.Children.Add(Widgets.HeroAmount(Fmt.Money(shown.Cost, Currency), 30));
        if (Report.CostNoteDisplayText is { } note)
        {
            var info = Icons.InfoCircle(10, Palette.Secondary);
            info.Margin = new Thickness(0, 4, 0, 0);
            amount.Children.Add(info);
            // cost_note 挂在金额 + ⓘ 整行上（Mac 同样）。
            amount.Background = Brushes.Transparent;
            amount.HorizontalAlignment = HorizontalAlignment.Left;
            ToolTip.SetTip(amount, note);
        }
        Grid.SetColumn(amount, 0);
        amountRow.Children.Add(amount);

        var heat = Ui.V(3);
        heat.HorizontalAlignment = HorizontalAlignment.Right;
        var heatTitle = Ui.Text(L10n.Tr("project.last_8_weeks"), 9.5, null, Palette.Secondary);
        heatTitle.TextAlignment = TextAlignment.Right;
        heat.Children.Add(heatTitle);
        var weeks = HeatStrip.Weekly(shown.ByDay, HeatEndDate(Report), RangeContext.FallbackAgent(_project),
            HeatStrip.DefaultWeeks, RangeEngine.TimezoneOf(Report));
        heat.Children.Add(new HeatStripView(weeks, Currency, Report.AgentLabels(),
            cellWidth: 12, cellHeight: 20, radius: 3, idPrefix: $"project:{_projectIndex}:hover:heat"));
        heat.Margin = new Thickness(0, 0, 0, 5);
        Grid.SetColumn(heat, 2);
        amountRow.Children.Add(heat);
        amountRow.Margin = new Thickness(0, 0, 0, 0);
        box.Children.Add(amountRow);

        var usageText = shown.FirstActive is null
            ? L10n.Tr("project.no_usage")
            : ShortDate.Range(shown.FirstActive, shown.LastActive);
        box.Children.Add(Ui.Text(
            ProjectSubtitleText.Make(ctx.Range, shown.Sessions, usageText), 11, null, Palette.Secondary,
            wrap: true));

        if (shown.Credits > 0)
        {
            var credits = Ui.Text(L10n.Tr("overview.credits_count", Fmt.Credits(shown.Credits)),
                11, null, Palette.Secondary, maxLines: 1);
            ToolTip.SetTip(credits, L10n.Tr("common.credits_help"));
            box.Children.Add(credits);
        }

        if (ctx.CaptionResult is { } caption)
        {
            var line = new RangeCaptionLine(caption);
            line.Margin = new Thickness(0, 1, 0, 0);
            box.Children.Add(line);
        }

        // remote 一行：可选中复制，放不下中部省略（仓库名在尾部）。
        var icon = _project.Remote is null
            ? Icons.Disk(9, Palette.Secondary)
            : Icons.Link(9, Palette.Secondary);
        icon.Margin = new Thickness(0, 0, 4, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        Control remoteText = _project.Remote is { } r
            ? new MiddleCopyText(r, 10.5, Palette.Secondary, Type.Font)
            : Ui.Text(L10n.Tr("project.local_repo"), 10.5, null, Palette.Secondary, selectable: true);
        Grid.SetColumn(remoteText, 1);
        var remote = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Children = { icon, remoteText },
            Margin = new Thickness(0, 8, 0, 0),
        };
        box.Children.Add(remote);

        // Mac：头部不套卡片，只缩进 rowInset。
        box.Margin = new Thickness(Metrics.RowInset, 0, Metrics.RowInset, 0);
        return box;
    }

    private static DateTimeOffset HeatEndDate(UsageReport report)
    {
        var tz = RangeEngine.TimezoneOf(report);
        if (ReportDates.ParseTimestamp(report.GeneratedAt) is { } generated) return generated;
        if (ReportDates.ParseDay(report.Totals.LastActive) is { } day) return Time.AtDay(tz, day);
        return DateTimeOffset.UtcNow;
    }

    // MARK: - Tokens

    private Control TokensSection(FilteredProject filtered, bool isAll)
    {
        var tokens = filtered.Projected.Tokens;
        var headerRight = Ui.Text(L10n.TrL(null, "project.tokens_total", Fmt.Tokens(tokens.Total)), 10.5, null,
            Palette.Secondary);

        if (!isAll)
        {
            var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
            var total = Ui.Text(Fmt.Tokens(tokens.Total), 13, FontWeight.Medium, family: Type.Rounded);
            total.VerticalAlignment = VerticalAlignment.Top;
            body.Children.Add(total);
            // 说明要能折行，不能放进横向 StackPanel（宽度无限）。
            var note = Ui.Text(L10n.Tr("project.breakdown_all_only"), 10.5, null, Palette.Secondary, wrap: true);
            note.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(note, 1);
            body.Children.Add(note);
            return Section(L10n.Tr("project.section.tokens"), body, headerRight);
        }

        var content = Ui.V(8);
        content.Children.Add(TokenBar(tokens));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        grid.RowDefinitions = new RowDefinitions("Auto,Auto");
        var cells = new (string Label, long Value, IBrush? Color, string Help, int Row, int Column)[]
        {
            (L10n.Tr("project.token.input"), tokens.Input, Palette.TokenInput, L10n.Tr("project.token.input_help"), 0, 0),
            (L10n.Tr("project.token.output"), tokens.Output, Palette.TokenOutput, L10n.Tr("project.token.output_help"), 0, 1),
            (L10n.Tr("project.token.thinking"), tokens.Thinking, null, L10n.Tr("project.token.thinking_help"), 0, 2),
            (L10n.Tr("project.token.cache_read"), tokens.CacheRead, Palette.TokenCacheRead, L10n.Tr("project.token.cache_read_help"), 1, 0),
            (L10n.Tr("project.token.cache_write"), tokens.CacheWrite, Palette.TokenCacheWrite, L10n.Tr("project.token.cache_write_help"), 1, 1),
        };
        foreach (var cell in cells)
        {
            var control = TokenCell(cell.Label, cell.Value, cell.Color, cell.Help, tokens);
            control.Margin = new Thickness(0, 0, 10, 8);
            Grid.SetRow(control, cell.Row);
            Grid.SetColumn(control, cell.Column);
            grid.Children.Add(control);
        }
        content.Children.Add(grid);
        return Section(L10n.Tr("project.section.tokens"), content, headerRight);
    }

    private static Control Section(string title, Control content, Control? trailing = null) =>
        Chrome.Section(title, content, trailing);

    private Control TokenCell(string label, long value, IBrush? color, string help, Tokens tokens)
    {
        var box = Ui.V(1);
        var top = Ui.H(4);
        if (color is not null)
        {
            top.Children.Add(new Avalonia.Controls.Shapes.Ellipse
            {
                Width = 6, Height = 6, Fill = color, VerticalAlignment = VerticalAlignment.Center,
            });
        }
        else
        {
            top.Children.Add(new Avalonia.Controls.Shapes.Ellipse
            {
                Width = 6, Height = 6,
                Stroke = Palette.Secondary, StrokeThickness = 1,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        top.Children.Add(Ui.Text(label, 10.5, null, Palette.Secondary));
        box.Children.Add(top);
        box.Children.Add(Ui.Text(Fmt.Tokens(value), 13, FontWeight.Medium, family: Type.Rounded));
        AutomationProperties.SetHelpText(box, help + " · " + L10n.TrL(null, "overview.tokens_count", Fmt.Tokens(value)));

        var cardLabel = label;
        HoverLayer.Attach(box, $"project:{_projectIndex}:hover:token:{cardLabel}",
            () => TokenCellCard(cardLabel, value, color, help));
        return box;
    }

    private static Control TokenCellCard(string label, long value, IBrush? color, string help)
    {
        var box = Ui.V(6);
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var left = Ui.H(5);
        if (color is not null)
        {
            left.Children.Add(new Avalonia.Controls.Shapes.Ellipse
            {
                Width = 7, Height = 7, Fill = color, VerticalAlignment = VerticalAlignment.Center,
            });
        }
        else
        {
            left.Children.Add(new Avalonia.Controls.Shapes.Ellipse
            {
                Width = 7, Height = 7, Stroke = Palette.Secondary, StrokeThickness = 1,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        left.Children.Add(Ui.Text(label, 12, FontWeight.SemiBold));
        Grid.SetColumn(left, 0);
        top.Children.Add(left);
        var count = Ui.Text(Fmt.Tokens(value), 12, FontWeight.SemiBold, family: Type.Rounded);
        count.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(count, 2);
        top.Children.Add(count);
        box.Children.Add(top);
        box.Children.Add(Ui.Text(help, 10.5, null, Palette.Secondary, wrap: true));
        return box;
    }

    /// <summary>四类计费 token 的构成条（thinking 是 output 子集，不单列）。</summary>
    private Control TokenBar(Tokens tokens)
    {
        var parts = new (long Value, IBrush Color, string Label, string Id)[]
        {
            (tokens.Input, Palette.TokenInput, L10n.Tr("project.token.input"), "input"),
            (tokens.Output, Palette.TokenOutput, L10n.Tr("project.token.output"), "output"),
            (tokens.CacheRead, Palette.TokenCacheRead, L10n.Tr("project.token.cache_read"), "cache_read"),
            (tokens.CacheWrite, Palette.TokenCacheWrite, L10n.Tr("project.token.cache_write"), "cache_write"),
        };
        var total = Math.Max(parts.Sum(p => p.Value), 1);
        var bar = new TokenBarControl(parts.Where(p => p.Value > 0)
            .Select(p => (p.Value / (double)total, p.Color, p.Label, p.Id)).ToList());
        AutomationProperties.SetHelpText(bar, string.Join("\n", parts.Where(p => p.Value > 0).Select(p =>
            $"● {p.Label}  {Fmt.Tokens(p.Value)} ({Fmt.Percent(p.Value / (double)total)})")));
        HoverLayer.Attach(bar, $"project:{_projectIndex}:hover:tokens", () => HoverCards.TokensBreakdown(tokens));
        return bar;
    }

    // MARK: - By agent

    private Control AgentsSection(FilteredProject filtered)
    {
        var shown = filtered.Projected;
        var maxCost = shown.ByAgent.Count == 0 ? 0 : shown.ByAgent.Max(a => a.Cost);
        var shares = SubscriptionValue.Shares(_project.Id, Report, _services.Now);

        var content = Ui.V(10);
        if (shown.ByAgent.Count == 0)
        {
            content.Children.Add(Ui.Text(L10n.Tr("project.no_usage_range"), 11, null, Palette.Secondary));
        }
        foreach (var agent in shown.ByAgent)
        {
            // credits 不放进这一行：行宽有限，会把 agent 名挤成省略号。放进悬停提示和卡片。
            var detail = L10n.TrL(null, "project.agent_detail", agent.Sessions, Fmt.Tokens(agent.Tokens.Total),
                Fmt.Percent(shown.Cost > 0 ? agent.Cost / shown.Cost : 0));
            var creditsNote = agent.Credits > 0
                ? " · " + L10n.Tr("overview.credits_count", Fmt.Credits(agent.Credits))
                : "";
            var rows = new List<HoverCardRowItem>
            {
                new(agent.Agent, agent.Label, agent.Cost, agent.Tokens.Total, 1.0),
            };
            var hoverId = $"project:{_projectIndex}:hover:agent:{agent.Agent}";
            var subtitle = (agent.Sessions == 1
                ? L10n.TrL(null, "overview.count.session.singular", agent.Sessions)
                : L10n.TrL(null, "overview.count.session.plural", agent.Sessions)) + creditsNote;
            var bar = HBarRow(agent.Label, Palette.Agent(agent.Agent),
                maxCost > 0 ? agent.Cost / maxCost : 0, Fmt.Money(agent.Cost, Currency), detail, hoverId,
                () => HoverCards.AgentRows(agent.Label, agent.Agent, agent.Cost, agent.Tokens.Total, Currency,
                    rows, subtitle));
            if (agent.Credits > 0)
            {
                AutomationProperties.SetHelpText(bar,
                    TooltipBuilder.AgentLine(agent.Label, agent.Cost, agent.Tokens.Total, Currency) + creditsNote);
            }
            content.Children.Add(bar);
        }

        if (shares.Count > 0)
        {
            var shareBox = Ui.V(3);
            shareBox.Margin = new Thickness(0, 1, 0, 0);
            foreach (var share in shares)
            {
                var cycleText = Report.Subscriptions?[share.Agent] is { } sub
                    ? Fmt.CycleCaption(sub, RangeEngine.TimezoneOf(Report), _services.Now)
                    : L10n.Tr("fmt.cycle_dates_unavailable");
                var text = Ui.Text(
                    L10n.TrL(null, "project.cycle_share", ShareText(share.Share), share.PlanLabel),
                    10.5, null, Palette.Secondary, wrap: true);
                AutomationProperties.SetHelpText(text, cycleText);
                var copyShare = share;
                HoverLayer.Attach(text, $"project:{_projectIndex}:hover:share:{share.Agent}",
                    () => ShareCard(copyShare, cycleText));
                shareBox.Children.Add(text);
            }
            content.Children.Add(shareBox);
        }
        return Section(L10n.Tr("project.section.by_agent"), content);
    }

    private Control ShareCard(CycleShare share, string cycleText)
    {
        var box = Ui.V(4);
        // 长套餐名用省略号收住，百分比不被挤出卡片。
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        top.Children.Add(HoverCards.Labelled(Ui.Dot(share.Agent, 7),
            Ui.Text(share.PlanLabel, 12, FontWeight.SemiBold)));
        var value = Ui.Text(ShareText(share.Share), 11.5, FontWeight.SemiBold, family: Type.Rounded);
        value.TextAlignment = TextAlignment.Right;
        value.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(value, 1);
        top.Children.Add(value);
        box.Children.Add(top);
        box.Children.Add(Ui.Text(cycleText, 10.5, null, Palette.Secondary));
        return box;
    }

    private static string ShareText(double share) => share == 0 ? "0%" : Fmt.Percent(share);

    /// <summary>一行：色点 + 标签 + 明细 + 数值，下方按比例的细条。</summary>
    private Control HBarRow(string label, IBrush color, double fraction, string value, string? detail,
        string hoverId, Func<Control> card)
    {
        var box = Ui.V(5);
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        var left = Ui.H(6);
        left.Children.Add(new Avalonia.Controls.Shapes.Ellipse
        {
            Width = 6, Height = 6, Fill = color, VerticalAlignment = VerticalAlignment.Center,
        });
        left.Children.Add(Ui.Text(label, 12));
        Grid.SetColumn(left, 0);
        top.Children.Add(left);
        if (!string.IsNullOrEmpty(detail))
        {
            var detailText = Ui.Text(detail!, 10.5, null, Palette.Secondary);
            detailText.TextAlignment = TextAlignment.Right;
            detailText.VerticalAlignment = VerticalAlignment.Center;
            detailText.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(detailText, 2);
            top.Children.Add(detailText);
        }
        var amount = Ui.Text(value, 12, FontWeight.Medium, family: Type.Rounded);
        amount.TextAlignment = TextAlignment.Right;
        amount.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(amount, 3);
        top.Children.Add(amount);
        box.Children.Add(top);
        box.Children.Add(new FractionBar(color, fraction));
        HoverLayer.Attach(box, hoverId, card);
        return box;
    }

    // MARK: - By model

    private Control ModelsSection(IReadOnlyList<ModelCost> models)
    {
        // 和 Mac 一样：All 用 by_model 的原顺序，其余范围按范围内会话分摊（ModelAggregation）。
        var all = models.ToList();
        var hasCredits = all.Any(m => m.Credits > 0);
        var content = Ui.V(6);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(hasCredits ? "*,Auto,Auto,Auto" : "*,Auto,Auto") };
        var row = 0;
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var headerModel = Ui.Text(L10n.Tr("project.model"), 10, null, Palette.Tertiary);
        var headerTokens = Ui.Text(L10n.Tr("project.section.tokens"), 10, null, Palette.Tertiary);
        headerTokens.TextAlignment = TextAlignment.Right;
        headerTokens.Margin = new Thickness(8, 0, 0, 0);
        var headerCost = Ui.Text(L10n.Tr("project.cost"), 10, null, Palette.Tertiary);
        headerCost.TextAlignment = TextAlignment.Right;
        headerCost.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetRow(headerModel, 0); Grid.SetColumn(headerModel, 0); grid.Children.Add(headerModel);
        Grid.SetRow(headerTokens, 0); Grid.SetColumn(headerTokens, 1); grid.Children.Add(headerTokens);
        Grid.SetRow(headerCost, 0); Grid.SetColumn(headerCost, 2); grid.Children.Add(headerCost);
        if (hasCredits)
        {
            var headerCredits = Ui.Text(L10n.Tr("project.credits"), 10, null, Palette.Tertiary);
            headerCredits.TextAlignment = TextAlignment.Right;
            headerCredits.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetRow(headerCredits, 0); Grid.SetColumn(headerCredits, 3); grid.Children.Add(headerCredits);
        }

        var shown = _modelsExpanded ? all : all.Take(CollapsedLimit).ToList();
        for (var j = 0; j < shown.Count; j++)
        {
            var model = shown[j];
            row++;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var name = new MiddleTruncatedText(model.Model, 11)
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
            var left = new ShrinkRow(5, name, parts) { Background = Brushes.Transparent };
            left.Margin = new Thickness(0, 3, 0, 3);
            left.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(left, row); Grid.SetColumn(left, 0);
            grid.Children.Add(left);
            var copy = model;
            HoverLayer.Attach(left, $"project:{_projectIndex}:hover:model:{j}",
                () => HoverCards.Model(copy.Model, copy.Agent, copy.Cost, copy.Tokens, Currency));

            var tokens = Ui.Text(Fmt.Tokens(model.Tokens.Total), 11, null, Palette.Secondary);
            tokens.TextAlignment = TextAlignment.Right;
            tokens.Margin = new Thickness(8, 0, 0, 0);
            tokens.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(tokens, row); Grid.SetColumn(tokens, 1);
            grid.Children.Add(tokens);

            var cost = Ui.Text(Fmt.Money(model.Cost, Currency), 11, FontWeight.Medium, family: Type.Rounded);
            cost.TextAlignment = TextAlignment.Right;
            cost.Margin = new Thickness(8, 0, 0, 0);
            cost.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(cost, row); Grid.SetColumn(cost, 2);
            grid.Children.Add(cost);

            if (hasCredits)
            {
                // 不按 credits 计费的模型显示「—」，不写 0。
                var credits = Ui.Text(model.Credits > 0 ? Fmt.Credits(model.Credits) : "—", 11, null,
                    model.Credits > 0 ? Palette.Secondary : Palette.Tertiary);
                credits.TextAlignment = TextAlignment.Right;
                credits.Margin = new Thickness(8, 0, 0, 0);
                credits.VerticalAlignment = VerticalAlignment.Center;
                ToolTip.SetTip(credits, L10n.Tr("common.credits_help"));
                Grid.SetRow(credits, row); Grid.SetColumn(credits, 3);
                grid.Children.Add(credits);
            }
        }
        if (_revealModels) FadeInRows(grid, CollapsedLimit + 1);
        _revealModels = false;
        content.Children.Add(grid);

        if (all.Count > CollapsedLimit)
        {
            content.Children.Add(Widgets.ShowAllButton(_modelsExpanded, all.Count, L10n.Tr("project.noun.models"), () =>
            {
                _modelsExpanded = !_modelsExpanded;
                _revealModels = _modelsExpanded;
                Rebuild();
            }));
        }

        return Section(L10n.Tr("project.section.by_model"), content, null);
    }

    private const int CollapsedLimit = 8;
    private bool _modelsExpanded;
    private bool _branchesExpanded;
    private bool _showLocations;
    private bool _showTemporary;
    private DayChartView? _dayChart;

    // 刚点开的那部分内容淡入一次（Mac: withAnimation）；下一次重建（数据刷新）不再重放。
    private bool _revealModels;
    private bool _revealBranches;
    private bool _revealLocations;
    private bool _revealTemporary;

    private static Control AllTimeBadge(string what) => Widgets.Badge(L10n.Tr("project.badge.all_time"),
        BadgeStyle.Neutral, L10n.TrL(null, "project.badge.all_time_help", what));

    // MARK: - By day

    private Control ByDaySection(FilteredProject filtered)
    {
        _dayChart = new DayChartView(
            filtered.Projected.ByDay,
            Currency,
            // 和 Mac 一样：颜色取当前范围里的主力 agent，没有花费时用中性灰。
            DominantAgent.Of(filtered.Projected.ByAgent) is { } d ? Palette.Agent(d.Agent) : Palette.Neutral,
            Report.AgentLabels(),
            $"project:{_projectIndex}:hover:day");
        return Section(L10n.Tr("project.section.by_day"), _dayChart);
    }

    // MARK: - By branch

    private Control BranchesSection(bool isAll)
    {
        var all = _project.ByBranch.ToList();
        var content = Ui.V(6);
        if (all.Count == 0)
        {
            content.Children.Add(Ui.Text(L10n.Tr("project.no_branch_info"), 11, null, Palette.Secondary));
            return Section(L10n.Tr("project.section.by_branch"), content,
                isAll ? null : AllTimeBadge(L10n.Tr("project.noun.branches")));
        }
        var shown = _branchesExpanded ? all : all.Take(CollapsedLimit).ToList();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var hBranch = Ui.Text(L10n.Tr("project.branch"), 10, null, Palette.Tertiary);
        var hSessions = Ui.Text(Capitalize(L10n.Tr("project.noun.sessions")), 10, null, Palette.Tertiary);
        hSessions.TextAlignment = TextAlignment.Right;
        hSessions.Margin = new Thickness(8, 0, 0, 0);
        var hCost = Ui.Text(L10n.Tr("project.cost"), 10, null, Palette.Tertiary);
        hCost.TextAlignment = TextAlignment.Right;
        hCost.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetRow(hBranch, 0); Grid.SetColumn(hBranch, 0); grid.Children.Add(hBranch);
        Grid.SetRow(hSessions, 0); Grid.SetColumn(hSessions, 1); grid.Children.Add(hSessions);
        Grid.SetRow(hCost, 0); Grid.SetColumn(hCost, 2); grid.Children.Add(hCost);

        var row = 0;
        var agentLabels = Report.AgentLabels();
        for (var j = 0; j < shown.Count; j++)
        {
            var branch = shown[j];
            row++;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var unknown = branch.Branch == "(unknown)";
            // 长分支名中部省略（尾部的序号 / 描述要看得见）。外面套一层底色让整格都能悬停。
            var name = new Border
            {
                Background = Brushes.Transparent,
                Margin = new Thickness(0, 3, 0, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new MiddleTruncatedText(unknown ? L10n.Tr("common.unknown") : branch.Branch, 11,
                    unknown ? Palette.Secondary : Palette.Foreground),
            };
            Grid.SetRow(name, row); Grid.SetColumn(name, 0);
            grid.Children.Add(name);

            var sessions = _project.SessionsDetail
                .Where(s => unknown
                    ? string.IsNullOrEmpty(s.Branch) || s.Branch == "(unknown)"
                    : s.Branch == branch.Branch)
                .ToList();
            var branchTokens = sessions.Sum(s => s.Tokens.Total);
            var rows = BranchAgentRows(sessions, agentLabels);
            var copy = branch;
            var copySessions = sessions;
            var subtitle = branch.Sessions == 1
                ? L10n.TrL(null, "overview.count.session.singular", branch.Sessions)
                : L10n.TrL(null, "overview.count.session.plural", branch.Sessions);
            HoverLayer.Attach(name, $"project:{_projectIndex}:hover:branch:{j}",
                () => HoverCards.AgentRows(unknown ? L10n.Tr("common.unknown") : copy.Branch, null, copy.Cost,
                    branchTokens, Currency, rows, subtitle));
            AutomationProperties.SetHelpText(name,
                $"{branch.Branch} · {Fmt.CostAndTokens(branch.Cost, branchTokens, Currency)}");

            var sessionText = Ui.Text(branch.Sessions.ToString(System.Globalization.CultureInfo.InvariantCulture), 11, null, Palette.Secondary);
            sessionText.TextAlignment = TextAlignment.Right;
            sessionText.Margin = new Thickness(8, 0, 0, 0);
            sessionText.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(sessionText, row); Grid.SetColumn(sessionText, 1);
            grid.Children.Add(sessionText);

            var cost = Ui.Text(Fmt.Money(branch.Cost, Currency), 11, FontWeight.Medium, family: Type.Rounded);
            cost.TextAlignment = TextAlignment.Right;
            cost.Margin = new Thickness(8, 0, 0, 0);
            cost.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(cost, row); Grid.SetColumn(cost, 2);
            grid.Children.Add(cost);
            HoverLayer.Attach(cost, $"project:{_projectIndex}:hover:branchcost:{j}",
                () => HoverCards.AgentRows(unknown ? L10n.Tr("common.unknown") : copy.Branch, null, copy.Cost,
                    copySessions.Sum(s => s.Tokens.Total), Currency, rows, subtitle));
        }

        if (_revealBranches) FadeInRows(grid, CollapsedLimit + 1);
        _revealBranches = false;
        var body = Ui.V(6);
        body.Children.Add(grid);
        if (all.Count > CollapsedLimit)
        {
            body.Children.Add(Widgets.ShowAllButton(_branchesExpanded, all.Count,
                L10n.Tr("project.noun.branches"), () =>
                {
                    _branchesExpanded = !_branchesExpanded;
                    _revealBranches = _branchesExpanded;
                    Rebuild();
                }));
        }
        content.Children.Add(body);
        return Section(L10n.Tr("project.section.by_branch"), content,
            isAll ? null : AllTimeBadge(L10n.Tr("project.noun.branches")));
    }

    private static IReadOnlyList<HoverCardRowItem> BranchAgentRows(IReadOnlyList<Session> sessions,
        IReadOnlyDictionary<string, string> labels)
    {
        var cost = new Dictionary<string, double>(StringComparer.Ordinal);
        var tokens = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var s in sessions)
        {
            cost[s.Agent] = cost.GetValueOrDefault(s.Agent) + s.Cost;
            tokens[s.Agent] = tokens.GetValueOrDefault(s.Agent) + s.Tokens.Total;
        }
        return HoverCardRowBuilder.AgentRows(cost.Keys.Union(tokens.Keys, StringComparer.Ordinal)
            .Select(a => (a, labels.GetValueOrDefault(a) ?? AgentColors.Label(a),
                cost.GetValueOrDefault(a), tokens.GetValueOrDefault(a))));
    }

    /// <summary>表格里从第 <paramref name="firstRow"/> 行（含表头从 0 数）起的格子淡入。</summary>
    private static void FadeInRows(Grid grid, int firstRow)
    {
        foreach (var child in grid.Children)
        {
            if (Grid.GetRow(child) >= firstRow) Motion.FadeIn(child);
        }
    }

    private static string Capitalize(string s) =>s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    // MARK: - Sessions

    private Control SessionsSection(FilteredProject filtered)
    {
        var content = new SessionList(_services, filtered.SessionsDetail, Report.Config.DominantThreshold,
            Currency, $"project:{_projectIndex}:hover", _sessionListState);
        return Section(L10n.TrL(null, "project.section.sessions", filtered.SessionsDetail.Count), content);
    }

    // MARK: - Locations

    private Control LocationsSection()
    {
        var split = PathKinds.SplitPaths(_project.Paths.ToList());
        var primary = split.Primary;
        var temporary = split.Temporary;

        var box = Ui.V(6);
        box.Children.Add(Ui.SectionTitle(L10n.Tr("project.section.locations")));
        var captionRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };
        var caption = Ui.Text(LocationsCaption(primary.Count, temporary.Count), 10.5, null, Palette.Secondary);
        caption.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(caption, 0);
        captionRow.Children.Add(caption);
        if (_project.PathMissing)
        {
            var badge = Widgets.Badge(L10n.Tr("overview.badge.path_missing"), BadgeStyle.Warn,
                L10n.Tr("overview.badge.path_missing_help"));
            badge.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(badge, 1);
            captionRow.Children.Add(badge);
        }
        if (_project.Paths.Count > 0)
        {
            var showRow = Ui.H(3);
            showRow.Children.Add(Ui.Text(_showLocations ? L10n.Tr("common.hide") : L10n.Tr("common.show"),
                11, null, Palette.Link));
            showRow.Children.Add(Icons.Chevron(_showLocations, 8, Palette.Link));
            var toggle = new Clickable(showRow, () =>
            {
                _showLocations = !_showLocations;
                _revealLocations = _showLocations;
                ResetTemporary();
                Rebuild();
            }, radius: 4, hand: true);
            Grid.SetColumn(toggle, 3);
            captionRow.Children.Add(toggle);
        }
        box.Children.Add(captionRow);

        if (_showLocations && _project.Paths.Count > 0)
        {
            var paths = PathsView(primary, temporary);
            if (_revealLocations) Motion.FadeIn(paths);
            box.Children.Add(paths);
        }
        _revealLocations = false;
        // Mac：这一节不套卡片，只缩进 rowInset。
        box.Margin = new Thickness(Metrics.RowInset, 0, Metrics.RowInset, 0);
        return box;
    }

    private Control PathsView(IReadOnlyList<string> primary, IReadOnlyList<string> temporary)
    {
        var box = Ui.V(2);
        box.Margin = new Thickness(0, 2, 0, 0);
        foreach (var path in primary) box.Children.Add(PathRow(path, 10));
        if (temporary.Count == 0) return box;

        var toggleRow = Ui.H(3);
        toggleRow.Children.Add(Icons.Chevron(_showTemporary, 7.5, Palette.Secondary));
        var noun = temporary.Count == 1
            ? L10n.TrL(null, "project.locations.temporary.singular", temporary.Count)
            : L10n.TrL(null, "project.locations.temporary.plural", temporary.Count);
        var title = _showTemporary
            ? (temporary.Count == 1
                ? L10n.TrL(null, "project.locations.hide_temp.singular", temporary.Count)
                : L10n.TrL(null, "project.locations.hide_temp.plural", temporary.Count))
            : noun;
        toggleRow.Children.Add(Ui.Text(title, 10.5, null, Palette.Secondary));
        var toggle = new Clickable(toggleRow, () =>
        {
            _showTemporary = !_showTemporary;
            _revealTemporary = _showTemporary;
            Rebuild();
        }, L10n.Tr("project.locations.temporary_help"), radius: 4)
        {
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        toggle.Margin = new Thickness(0, 1, 0, 0);
        box.Children.Add(toggle);

        if (_showTemporary)
        {
            var temp = Ui.V(2);
            temp.Margin = new Thickness(10, 0, 0, 0);
            foreach (var path in temporary) temp.Children.Add(PathRow(path, 9.5));
            if (_revealTemporary) Motion.FadeIn(temp);
            box.Children.Add(temp);
        }
        _revealTemporary = false;
        return box;
    }

    private Control PathRow(string path, double size)
    {
        // 可选中复制（Mac: textSelection）；中部省略时复制到的仍是完整路径。
        var text = new MiddleCopyText(path, size, Palette.Secondary);
        text.TextDecorations = _project.PathMissing ? TextDecorations.Strikethrough : null;
        ToolTip.SetTip(text, path);
        return text;
    }

    /// <summary>每次展开 / 收起 Locations，临时路径回到默认：只有临时路径时展开，否则折叠。</summary>
    private void ResetTemporary() =>
        _showTemporary = PathKinds.SplitPaths(_project.Paths.ToList()).Primary.Count == 0;

    private static string LocationsCaption(int primary, int temporary)
    {
        if (primary + temporary == 0) return L10n.Tr("project.locations.no_local_paths");
        if (primary == 0)
        {
            return temporary == 1
                ? L10n.TrL(null, "project.locations.temporary.singular", temporary)
                : L10n.TrL(null, "project.locations.temporary.plural", temporary);
        }
        var main = primary == 1
            ? L10n.TrL(null, "project.locations.path.singular", primary)
            : L10n.TrL(null, "project.locations.path.plural", primary);
        return temporary == 0 ? main : L10n.TrL(null, "project.locations.combined", main, temporary);
    }

    /// <summary>`--route project:N:locations`：展开 Locations。</summary>
    public void OpenLocations()
    {
        if (_showLocations) return;
        _showLocations = true;
        ResetTemporary();
        Rebuild();
    }

    /// <summary>固定某个悬停卡（`project:N:hover:tokens|model:j|branch:j|day|session:j`）。</summary>
    public void PinHover(string anchor)
    {
        var id = anchor.StartsWith("project:", StringComparison.Ordinal) ? anchor : $"project:{_projectIndex}:{anchor}";
        if (id.Contains(":hover:day", StringComparison.Ordinal))
        {
            _dayChart?.PinHover();
            return;
        }
        HoverLayer.PinnedId = id;
        HoverLayer.Current?.ShowRegistered(id);
    }

    public bool LocationsOpen => _showLocations;

    public string? Anchor => _anchor;
}
