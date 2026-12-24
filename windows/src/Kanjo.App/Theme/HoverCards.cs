using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App;

/// <summary>
/// 悬停卡内容（对应 HoverCard.swift 里的几种卡片）。全部是纯静态构建，
/// 卡片外观（内边距 / 描边 / 阴影）由 <see cref="Chrome.HoverCardChrome"/> 负责。
/// </summary>
public static class HoverCards
{
    /// <summary>纯文本卡片（PlainHoverCard）：11 号次要色。</summary>
    public static Control Plain(string text)
    {
        var block = Ui.Text(text, 11, null, Palette.Secondary, wrap: true, maxLines: 0);
        // 卡片最宽 320，扣掉左右内边距和描边。
        block.MaxWidth = HoverLayer.TipMaxWidth - 26;
        return block;
    }

    /// <summary>标题行：可选色点 + 标题 + 右侧金额。长标题用省略号收住，金额始终完整。</summary>
    private static Control Header(string title, string? dotAgent, IBrush? dotColor, string? money,
        bool mono = false)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Control? dot = null;
        if (dotColor is not null)
        {
            dot = new Avalonia.Controls.Shapes.Ellipse
            {
                Width = 7, Height = 7, Fill = dotColor, VerticalAlignment = VerticalAlignment.Center,
            };
        }
        else if (dotAgent is not null)
        {
            dot = Ui.Dot(dotAgent, 7);
        }
        row.Children.Add(Labelled(dot,
            Ui.Text(title, 12, FontWeight.SemiBold, family: mono ? Type.Mono : null)));
        if (!string.IsNullOrEmpty(money))
        {
            var value = Ui.Text(money!, 12, FontWeight.SemiBold, family: Type.Rounded);
            value.TextAlignment = TextAlignment.Right;
            value.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(value, 1);
            row.Children.Add(value);
        }
        return row;
    }

    /// <summary>色点 + 一行文字：文字占剩下的宽度，放不下时尾部省略。</summary>
    internal static Grid Labelled(Control? dot, TextBlock text)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        if (dot is not null)
        {
            dot.Margin = new Thickness(0, 0, 6, 0);
            grid.Children.Add(dot);
        }
        text.TextWrapping = TextWrapping.NoWrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }

    private static Control SubtitleLine(string? tokensText, string? subtitle, bool indented)
    {
        var line = Ui.H(6);
        if (!string.IsNullOrEmpty(tokensText)) line.Children.Add(Ui.Text(tokensText!, 10, null, Palette.Secondary));
        if (!string.IsNullOrEmpty(subtitle)) line.Children.Add(Ui.Text(subtitle!, 10, null, Palette.Secondary));
        if (indented) line.Margin = new Thickness(13, 0, 0, 0);
        return line;
    }

    /// <summary>一行：色点、名字、金额、token、下方细条。</summary>
    private static Control BarRow(string label, IBrush color, double cost, long tokens, double fraction,
        string currency, bool showZero = false)
    {
        var box = Ui.V(3);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        row.Children.Add(Labelled(new Avalonia.Controls.Shapes.Ellipse
        {
            Width = 6, Height = 6, Fill = color, VerticalAlignment = VerticalAlignment.Center,
        }, Ui.Text(label, 11, maxLines: 1)));
        if (cost > 0 || showZero)
        {
            var money = Ui.Text(Fmt.Money(cost, currency), 11, FontWeight.Medium, family: Type.Rounded);
            money.TextAlignment = TextAlignment.Right;
            money.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(money, 1);
            row.Children.Add(money);
        }
        if (tokens > 0 || showZero)
        {
            var count = Ui.Text(L10n.TrL(null, "overview.tokens_count", Fmt.Tokens(tokens)), 10, null,
                Palette.Secondary);
            count.TextAlignment = TextAlignment.Right;
            count.MinWidth = 62;
            count.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(count, 2);
            row.Children.Add(count);
        }
        box.Children.Add(row);
        var bar = new QuotaBar(fraction, color, 3) { Margin = new Thickness(12, 0, 0, 0) };
        box.Children.Add(bar);
        return box;
    }

    /// <summary>agent 列表卡：AgentDots / 图例 / 热力条 / 日图 / 会话行共用。</summary>
    public static Control AgentRows(
        string title,
        string? dotAgent,
        double cost,
        long tokens,
        string currency,
        IReadOnlyList<HoverCardRowItem> rows,
        string? subtitle = null)
    {
        var content = Ui.V(8).WithMargin(0, 0, 0, 0);
        var head = Ui.V(1);
        head.Children.Add(Header(title, dotAgent, null, cost > 0 ? Fmt.Money(cost, currency) : null));
        head.Children.Add(SubtitleLine(
            tokens > 0 ? L10n.TrL(null, "overview.tokens_count", Fmt.Tokens(tokens)) : null,
            subtitle, dotAgent is not null));
        content.Children.Add(head);

        if (rows.Count > 0)
        {
            var list = Ui.V(3);
            foreach (var row in rows.Take(6))
            {
                list.Children.Add(BarRow(row.Label, Palette.Agent(row.Id), row.Cost, row.Tokens, row.Fraction, currency));
            }
            if (rows.Count > 6)
            {
                list.Children.Add(Ui.Text($"+{rows.Count - 6}", 10, null, Palette.Tertiary));
            }
            content.Children.Add(list);
        }
        return content;
    }

    /// <summary>
    /// 马赛克方块卡（MosaicHoverCard）：色点用方块的颜色；项目块按 agent 分行，「+N more」块按项目分行。
    /// 细条按最大一行的花费定比例。
    /// </summary>
    public static Control Mosaic(MosaicLayout.Tile tile, Color tileColor, string currency)
    {
        var title = tile.Project?.Name ?? L10n.TrL(null, "mosaic.more.format", tile.Merged.Count);
        var tokens = tile.Project is { } single ? single.Tokens.Total : tile.Merged.Sum(p => p.Tokens.Total);
        IEnumerable<(string Label, IBrush Color, double Cost, long Tokens)> raw = tile.Project is { } project
            ? project.ByAgent.Where(a => a.Cost > 0 || a.Tokens.Total > 0)
                .Select(a => (a.Label, Palette.Agent(a.Agent), a.Cost, a.Tokens.Total))
            : tile.Merged.Select(p => (p.Name,
                DominantAgent.Of(p.ByAgent) is { } top ? Palette.Agent(top.Agent) : Palette.Neutral,
                p.Cost, p.Tokens.Total));
        var lines = raw.OrderByDescending(l => l.Cost).ThenBy(l => l.Label, StringComparer.Ordinal).ToList();
        var peak = lines.Count == 0 ? 0 : Math.Max(lines.Max(l => l.Cost), 0);

        var content = Ui.V(8);
        var head = Ui.V(1);
        head.Children.Add(Header(title, null, new SolidColorBrush(tileColor), Fmt.Money(tile.Cost, currency)));
        head.Children.Add(SubtitleLine(L10n.TrL(null, "overview.tokens_count", Fmt.Tokens(tokens)), null, true));
        content.Children.Add(head);
        var list = Ui.V(8); // Mac 的这些行直接排在间距 8 的那一列里（AgentRows 的行距才是 3）。
        foreach (var line in lines.Take(6))
        {
            list.Children.Add(BarRow(line.Label, line.Color, line.Cost, line.Tokens,
                peak > 0 ? line.Cost / peak : 0, currency, showZero: true));
        }
        if (lines.Count > 6) list.Children.Add(Ui.Text($"+{lines.Count - 6}", 10, null, Palette.Tertiary));
        content.Children.Add(list);
        return content;
    }

    /// <summary>总览摘要行的说明卡：日期范围做标题，下面几句说明；解析失败那句是红色带警告图标。</summary>
    public static Control Summary(string title, IReadOnlyList<string> lines, string? warning)
    {
        var content = Ui.V(6);
        content.Children.Add(Ui.Text(title, 12, FontWeight.SemiBold, wrap: true));
        var body = Ui.V(4);
        foreach (var line in lines) body.Children.Add(Ui.Text(line, 11, null, Palette.Secondary, wrap: true));
        if (warning is not null)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            var icon = Icons.WarnTriangle(11, Palette.Bad);
            icon.Margin = new Thickness(0, 2, 4, 0);
            icon.VerticalAlignment = VerticalAlignment.Top;
            row.Children.Add(icon);
            var text = Ui.Text(warning, 11, null, Palette.Bad, wrap: true);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            body.Children.Add(row);
        }
        content.Children.Add(body);
        return content;
    }

    /// <summary>
    /// 对账卡（ReconciliationHoverCard）：总评一行，费用 / token / 会话三行各带红绿点，
    /// 底下是数据契约里的那条恒等式。
    /// </summary>
    public static Control Reconciliation(bool ok, string title, IReadOnlyList<(string Text, bool Ok)> lines)
    {
        var content = Ui.V(6);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var mark = ok ? Icons.CheckCircle(12, Palette.Good) : Icons.WarnTriangle(12, Palette.Bad);
        mark.Margin = new Thickness(0, 2, 6, 0);
        mark.VerticalAlignment = VerticalAlignment.Top;
        head.Children.Add(mark);
        var heading = Ui.Text(title, 12, FontWeight.SemiBold, wrap: true);
        Grid.SetColumn(heading, 1);
        head.Children.Add(heading);
        content.Children.Add(head);
        var list = Ui.V(3);
        foreach (var (text, lineOk) in lines)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            var dot = new Avalonia.Controls.Shapes.Ellipse
            {
                Width = 5, Height = 5, Fill = lineOk ? Palette.Good : Palette.Bad,
                Margin = new Thickness(0, 4.5, 5, 0), VerticalAlignment = VerticalAlignment.Top,
            };
            row.Children.Add(dot);
            var label = Ui.Text(text, 10.5, null, lineOk ? Palette.Secondary : Palette.Bad, wrap: true);
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            list.Children.Add(row);
        }
        content.Children.Add(list);
        var rule = Ui.Hairline();
        rule.Opacity = 0.3;
        content.Children.Add(rule);
        content.Children.Add(Ui.Text(L10n.Tr("reconcile.contract_invariant"), 10, null, Palette.Secondary,
            wrap: true));
        return content;
    }

    /// <summary>模型卡：模型名 + 金额，下面是各类 token 的构成。</summary>
    public static Control Model(string model, string agent, double cost, Tokens tokens, string currency)
    {
        var content = Ui.V(8);
        var head = Ui.V(1);
        head.Children.Add(Header(model, null, Palette.Agent(agent), Fmt.Money(cost, currency), mono: true));
        head.Children.Add(SubtitleLine(
            L10n.TrL(null, "overview.tokens_count", Fmt.Tokens(tokens.Total)), null, true));
        content.Children.Add(head);

        var rows = HoverCardRowBuilder.TokenRows(tokens);
        if (rows.Count > 0)
        {
            var list = Ui.V(3);
            foreach (var row in rows)
            {
                list.Children.Add(TokenRow(row.Id, row.LabelKey, row.Count, row.Fraction, 1));
            }
            content.Children.Add(list);
        }
        return content;
    }

    private static IBrush TokenColor(string id) => id switch
    {
        "input" => Palette.TokenInput,
        "output" => Palette.TokenOutput,
        "cache_read" => Palette.TokenCacheRead,
        "cache_write" => Palette.TokenCacheWrite,
        _ => Palette.Secondary,
    };

    private static Control TokenRow(string id, string labelKey, long count, double fraction, double opacity)
    {
        var box = Ui.V(3);
        box.Opacity = opacity;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        row.Children.Add(Labelled(new Avalonia.Controls.Shapes.Ellipse
        {
            Width = 6, Height = 6, Fill = TokenColor(id), VerticalAlignment = VerticalAlignment.Center,
        }, Ui.Text(L10n.Tr(labelKey), 11, maxLines: 1)));
        var value = Ui.Text(Fmt.Tokens(count), 10.5, FontWeight.Medium, family: Type.Rounded);
        value.TextAlignment = TextAlignment.Right;
        value.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(value, 1);
        row.Children.Add(value);
        var percent = Ui.Text(Fmt.Percent(fraction), 10, null, Palette.Secondary);
        percent.TextAlignment = TextAlignment.Right;
        percent.MinWidth = 42;
        percent.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(percent, 2);
        row.Children.Add(percent);
        box.Children.Add(row);
        box.Children.Add(new QuotaBar(fraction, TokenColor(id), 3) { Margin = new Thickness(12, 0, 0, 0) });
        return box;
    }

    /// <summary>token 构成卡：四类计费 token（thinking 是 output 子集，只作参考）。</summary>
    public static Control TokensBreakdown(Tokens tokens, string? highlightedType = null)
    {
        var content = Ui.V(8);
        var head = Ui.V(1);
        head.Children.Add(Header(L10n.Tr("project.section.tokens"), null, null, Fmt.Tokens(tokens.Total)));
        if (tokens.Thinking > 0)
        {
            head.Children.Add(Ui.Text(L10n.Tr("project.token.thinking") + ": " + Fmt.Tokens(tokens.Thinking), 10,
                null, Palette.Secondary));
        }
        content.Children.Add(head);
        foreach (var row in HoverCardRowBuilder.TokenRows(tokens))
        {
            var dim = highlightedType is not null && highlightedType != row.Id ? 0.45 : 1.0;
            content.Children.Add(TokenRow(row.Id, row.LabelKey, row.Count, row.Fraction, dim));
        }
        return content;
    }

    /// <summary>
    /// 额度卡：agent 色点 + 档位名，每个窗口一行（细条、百分比、重置时间）。
    /// Antigravity 下面追加本额度周各账号的用量明细（Mac <c>QuotaCard</c>）。
    /// </summary>
    public static Control Quota(string agent, string planLabel, IReadOnlyList<QuotaRow> rows,
        AntigravityAccounts? accounts = null, string currency = "USD", TimeZoneInfo? timezone = null,
        AgyAccountSwitcher? switcher = null, Action? beforeSwitch = null)
    {
        var content = Ui.V(9);
        content.Children.Add(Labelled(Ui.Dot(agent, 7), Ui.Text(planLabel, 12, FontWeight.SemiBold)));
        foreach (var row in rows)
        {
            var box = Ui.V(4);
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            line.Children.Add(Ui.Text(row.Title, 11, FontWeight.Medium));
            var pct = Ui.Text(row.Percent is { } p ? ((int)Math.Round(p, MidpointRounding.AwayFromZero)) + "%" : "—", 11.5, FontWeight.SemiBold, row.Percent is null ? Palette.Tertiary : Palette.Foreground,
                family: Type.Rounded);
            pct.TextAlignment = TextAlignment.Right;
            pct.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(pct, 1);
            line.Children.Add(pct);
            box.Children.Add(line);

            var color = row.Percent is null
                ? Palette.Secondary
                : SubscriptionValue.Level(row.Percent) switch
                {
                    QuotaLevel.Critical => Palette.Bad,
                    QuotaLevel.Warning => Palette.QuotaWarn,
                    _ => Palette.Agent(agent),
                };
            box.Children.Add(new QuotaBar((row.Percent ?? 0) / 100, color, 4));
            var detail = Ui.Text(row.Detail, 10, null, Palette.Secondary);
            detail.TextWrapping = TextWrapping.NoWrap;
            detail.TextTrimming = TextTrimming.CharacterEllipsis;
            box.Children.Add(detail);
            content.Children.Add(box);
        }
        if (agent == "antigravity" && accounts is not null)
        {
            if (rows.Count > 0)
            {
                var divider = Ui.Hairline();
                divider.Opacity = 0.3;
                divider.Margin = new Thickness(0, 2, 0, 2);
                content.Children.Add(divider);
            }
            content.Children.Add(AccountsSection(accounts, currency, timezone ?? TimeZoneInfo.Local, switcher,
                beforeSwitch));
        }
        return content;
    }

    /// <summary>
    /// 账号分区：标题（按窗口类型说明起点）、每个账号一行、未归属用量。
    /// 切换开着时（<paramref name="switcher"/> 非 null）和 Mac 一样：非当前账号右侧放按钮，下面是确认框和结果；
    /// 关着时只在末尾放一句说明。
    /// </summary>
    private static Control AccountsSection(AntigravityAccounts agy, string currency, TimeZoneInfo timezone,
        AgyAccountSwitcher? switcher, Action? beforeSwitch)
    {
        var section = Ui.V(7);
        section.Children.Add(Ui.Text(
            AntigravityAccountLogic.SectionTitle(agy.WindowKind, Fmt.ShortDateTime(agy.WindowStart)),
            11, FontWeight.Medium, Palette.Secondary, wrap: true));

        var list = Ui.V(6);
        foreach (var account in agy.Accounts)
        {
            var action = switcher is null ? null : AccountAction(account, agy.Current, switcher, beforeSwitch);
            list.Children.Add(AccountRow(account, agy, currency, timezone, action));
        }
        if (agy.Unknown.Tokens > 0) list.Children.Add(UnattributedRow(agy.Unknown, currency));
        section.Children.Add(list);

        if (switcher is not null)
        {
            if (switcher.Confirmation is { } pending) section.Children.Add(SwitchConfirmation(switcher, pending));
            if (switcher.Status is { } status) section.Children.Add(SwitchStatusLine(status));
        }
        else if (agy.Accounts.Any(a => !AntigravityAccountLogic.IsCurrent(a, agy.Current)))
        {
            section.Children.Add(Ui.Text(WindowsL10n.Tr("overview.agy.switch_mac_only"), 10, null,
                Palette.Secondary, wrap: true));
        }
        return section;
    }

    /// <summary>账号行右侧的按钮（Mac <c>actionButton(for:state:)</c>）；当前账号没有。</summary>
    internal static Control? AccountAction(AntigravityAccount account, string? currentEmail,
        AgyAccountSwitcher switcher, Action? beforeSwitch)
    {
        switch (AntigravityAccountLogic.ButtonState(account, currentEmail))
        {
            case AntigravityAccountButtonState.CanSwitch:
                if (switcher.SwitchingEmail == account.Email)
                {
                    var spinner = new Spinner(11)
                    {
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    return new Border { Width = 38, Height = 16, Child = spinner };
                }
                return MiniButton(L10n.Tr("overview.agy.switch"), () =>
                {
                    // 别的账号还在切换时点了没反应（Mac 的 guard），也不用钉卡片。
                    if (switcher.SwitchingEmail is not null) return;
                    beforeSwitch?.Invoke();
                    switcher.Request(account.Email);
                });
            case AntigravityAccountButtonState.NeedSignInOnce:
                // 禁用控件收不到指针：提示挂在外面这层上。
                var holder = new Border
                {
                    Background = Brushes.Transparent,
                    Child = Ui.DisabledButton(L10n.Tr("overview.agy.sign_in_once"), 9.5, compact: true),
                };
                Shrink((Border)holder.Child);
                ToolTip.SetTip(holder, L10n.Tr("overview.agy.sign_in_once_tip"));
                return holder;
            default:
                return null;
        }
    }

    /// <summary>行内的小号按钮（Mac 的 <c>.controlSize(.mini)</c>）。</summary>
    private static Control MiniButton(string text, Action onClick)
    {
        var button = (Button)Ui.StandardButton(text, onClick, size: 9.5, compact: true);
        button.MinHeight = 0;
        button.Padding = new Thickness(6, 1);
        return button;
    }

    private static void Shrink(Border disabled)
    {
        disabled.MinHeight = 0;
        disabled.Padding = new Thickness(6, 1);
    }

    /// <summary>
    /// 「先把正在运行的 agy 结束吗」。Mac 是模态 NSAlert；这里画在卡片里，不另开窗口
    /// （面板失焦就收起）。三个选项和顺序一样；进程列表读不到时不给「全部结束」。
    /// </summary>
    internal static Control SwitchConfirmation(AgyAccountSwitcher switcher, AgySwitchConfirmation pending)
    {
        var box = Ui.V(6);
        box.Children.Add(Ui.Hairline());
        box.Children.Add(Ui.Text(pending.Running is { } count
            ? WindowsL10n.Tr("overview.agy.quit_confirm_title", count)
            : WindowsL10n.Tr("overview.agy.count_unknown_title"), 11, FontWeight.SemiBold, wrap: true));
        box.Children.Add(Ui.Text(WindowsL10n.Tr(pending.Running is null
                ? "overview.agy.count_unknown_body"
                : "overview.agy.quit_confirm_body"), 10, null, Palette.Secondary, wrap: true));

        var actions = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        if (pending.Running is not null)
        {
            actions.Children.Add(MiniButton(WindowsL10n.Tr("overview.agy.quit_confirm_quit"),
                () => switcher.Confirm(quitRunning: true)));
        }
        actions.Children.Add(MiniButton(L10n.Tr("overview.agy.quit_confirm_keep"),
            () => switcher.Confirm(quitRunning: false)));
        actions.Children.Add(MiniButton(L10n.Tr("overview.agy.quit_confirm_cancel"), switcher.Cancel));
        box.Children.Add(actions);
        return box;
    }

    /// <summary>上一次切换的结果：图标 + 一句话，失败时是红色。</summary>
    internal static Control SwitchStatusLine(AgySwitchStatus status)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var icon = status.Success ? Icons.CheckCircle(10, Palette.Good) : Icons.WarnTriangle(10, Palette.Bad);
        icon.Margin = new Thickness(0, 2, 4, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        row.Children.Add(icon);
        var text = Ui.Text(status.Message, 10, null, status.Success ? Palette.Secondary : Palette.Bad, wrap: true);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }

    private static Control AccountRow(AntigravityAccount account, AntigravityAccounts agy, string currency,
        TimeZoneInfo timezone, Control? action)
    {
        var current = AntigravityAccountLogic.IsCurrent(account, agy.Current);
        var name = Ui.Text(AntigravityAccountLogic.DisplayName(account, agy.Accounts), 11, FontWeight.Medium,
            maxLines: 1);
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(name, account.Email);

        // 「当前」紧跟名字；名字太长时它先占位，名字尾部省略。
        var left = new DockPanel { LastChildFill = true, HorizontalAlignment = HorizontalAlignment.Left };
        if (current)
        {
            var badge = Ui.Text(L10n.Tr("overview.agy.current_badge"), 9.5, FontWeight.SemiBold,
                Palette.Agent("antigravity"), maxLines: 1);
            badge.VerticalAlignment = VerticalAlignment.Center;
            badge.Margin = new Thickness(4, 0, 0, 0);
            DockPanel.SetDock(badge, Dock.Right);
            left.Children.Add(badge);
        }
        left.Children.Add(name);

        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        line.Children.Add(left);
        var figures = UsageFigures(
            Fmt.Tokens(account.Tokens), account.Tokens == 0 ? Palette.Tertiary : Palette.Foreground,
            Fmt.Money(account.CostUsd, currency), account.CostUsd == 0 ? Palette.Tertiary : Palette.Secondary);
        Grid.SetColumn(figures, 1);
        line.Children.Add(figures);
        if (action is not null)
        {
            action.Margin = new Thickness(6, 0, 0, 0);
            action.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(action, 2);
            line.Children.Add(action);
        }

        var box = Ui.V(2.5);
        box.Children.Add(line);
        if (!current && account.Quota is { } quota &&
            AntigravityAccountLogic.CompactQuotaText(quota, timezone) is { } quotaText)
        {
            box.Children.Add(Ui.Text(quotaText, 9.5, null, Palette.Secondary, wrap: true));
        }
        return box;
    }

    private static Control UnattributedRow(AntigravityUnknown unknown, string currency)
    {
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var label = Ui.Text(L10n.Tr("overview.agy.unattributed"), 10.5, null, Palette.Secondary, maxLines: 1);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        line.Children.Add(label);
        var figures = UsageFigures(
            Fmt.Tokens((long)unknown.Tokens), Palette.Secondary,
            Fmt.Money(unknown.CostUsd, currency), Palette.Secondary);
        Grid.SetColumn(figures, 1);
        line.Children.Add(figures);
        return line;
    }

    /// <summary>账号行右侧的「token · 金额」。</summary>
    private static Control UsageFigures(string tokens, IBrush tokensBrush, string money, IBrush moneyBrush)
    {
        var box = Ui.H(3);
        box.Margin = new Thickness(6, 0, 0, 0);
        box.Children.Add(Ui.Text(tokens, 10.5, FontWeight.Medium, tokensBrush, maxLines: 1, family: Type.Rounded));
        box.Children.Add(Ui.Text("·", 10, null, Palette.Tertiary, maxLines: 1));
        box.Children.Add(Ui.Text(money, 10.5, FontWeight.Medium, moneyBrush, maxLines: 1, family: Type.Rounded));
        return box;
    }

    /// <summary>订阅价值说明卡：档位、账号、月费、账期用量、倍数说明。</summary>
    public static Control Subscription(SubscriptionRow row, string currency)
    {
        var content = Ui.V(6);
        var head = Header(row.PlanLabel, row.Agent, null, row.Multiplier is { } m ? Fmt.Multiple(m) : null);
        content.Children.Add(head);

        var lines = Ui.V(3);
        if (row.Account is { } account)
        {
            lines.Children.Add(KeyValue(L10n.Tr("overview.account"),
                string.IsNullOrEmpty(account.Name) ? account.Email : $"{account.Email} ({account.Name})",
                Type.Font));
        }
        var price = Fmt.PerMonth(row.MonthlyPriceUsd, currency);
        var usage = Fmt.Money(row.Usage, currency);
        lines.Children.Add(KeyValue(L10n.Tr("settings.subscriptions.price"), price));
        lines.Children.Add(KeyValue(L10n.Tr("overview.cycle_usage"), usage));
        content.Children.Add(lines);

        var help = row.Multiplier is { } multiple
            ? L10n.TrL(null, "overview.sub_help_multiplier", row.PlanLabel, price, usage, Fmt.Multiple(multiple))
            : L10n.TrL(null, "overview.sub_help_unknown", row.PlanLabel, usage);
        content.Children.Add(Ui.Text(help, 10.5, null, Palette.Secondary, wrap: true));
        return content;
    }

    /// <summary>「标签 …… 值」一行：数字值用圆体，账号那行用正文字体（Mac 同样）。</summary>
    private static Control KeyValue(string label, string value, FontFamily? family = null)
    {
        // 值放在 * 列里：很长的账号按省略号收尾（Mac 的 lineLimit(1)），不会把标签挤没。
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        row.Children.Add(Ui.Text(label, 10.5, null, Palette.Secondary));
        var v = Ui.Text(value, 10.5, family: family ?? Type.Rounded, maxLines: 1);
        v.TextAlignment = TextAlignment.Right;
        v.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(v, 1);
        row.Children.Add(v);
        return row;
    }
}
