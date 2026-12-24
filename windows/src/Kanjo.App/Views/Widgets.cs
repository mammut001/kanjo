using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>跨页面共用的小组件（对应 Primitives.swift / ProjectActions.swift 里的视图部分）。</summary>
public static class Widgets
{
    /// <summary>
    /// 徽章（Mac 的 <c>Badge</c>）：9 号字、内边距 5×1、胶囊、没有描边。
    /// style：neutral / good / warn / bad。文字用实色。
    /// </summary>
    public static Control Badge(string text, BadgeStyle style = BadgeStyle.Neutral, string? help = null)
    {
        var (fg, bg) = style switch
        {
            BadgeStyle.Good => (Palette.Good, Palette.GoodFill),
            BadgeStyle.Warn => (Palette.WarnInk, Palette.WarnFill),
            BadgeStyle.Bad => (Palette.Bad, Palette.BadFill),
            _ => (Palette.Secondary, (IBrush)Palette.Tint(0.07)),
        };
        var badge = new Border
        {
            Child = Ui.Text(text, 9, FontWeight.Medium, fg),
            Background = bg,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(5, 1),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        if (!string.IsNullOrEmpty(help)) ToolTip.SetTip(badge, help);
        return badge;
    }

    /// <summary>返回按钮（Mac <c>BackButton</c>）：`‹ 标题`，12pt、链接色、间距 2。</summary>
    public static Control BackButton(string title, Action action)
    {
        var row = Ui.H(2);
        var chevron = Icons.ChevronLeft(11, Palette.Link);
        // 自绘的 chevron 左边空着约 3.7px（SF Symbol 几乎贴边），扣掉它，调用方才能照抄 Mac 的缩进。
        chevron.Margin = new Thickness(-3, 0, 0, 0);
        row.Children.Add(chevron);
        row.Children.Add(Ui.Text(title, 12, null, Palette.Link));
        return new Clickable(row, action, radius: 4, hand: true)
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(0, 3, 6, 3),
        };
    }

    /// <summary>大号金额（Title 档，Display 字体 + 半粗）。</summary>
    public static TextBlock HeroAmount(string text, double size = 34, IBrush? color = null) =>
        Ui.Text(text, size, FontWeight.SemiBold, color ?? Palette.Foreground, family: Type.Rounded,
            selectable: true);

    /// <summary>说明文字（Caption 12、次要色、可折行）。</summary>
    public static TextBlock Note(string text) => Ui.Text(text, 10.5, null, Palette.Secondary, wrap: true);

    /// <summary>行间细分割线（两端缩进）。</summary>
    public static Control RowDivider(double leading = Metrics.ListInset, double trailing = Metrics.ListInset,
        double opacity = 0.6) => new Border
    {
        Height = 1,
        Background = Palette.Separator,
        Opacity = opacity,
        Margin = new Thickness(leading, 0, trailing, 0),
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    /// <summary>「Show all N …」/「Show fewer」文字按钮（Mac <c>ShowAllButton</c> 是 11pt）。</summary>
    public static Control ShowAllButton(bool expanded, int total, string noun, Action toggle) =>
        Ui.LinkButton(
            expanded
                ? L10n.Tr("common.show_fewer")
                : L10n.TrL(null, "common.show_all", total, noun),
            toggle, 11);

    /// <summary>一行 agent 色点（最多 3 个），悬停显示每个 agent 的金额和 token。</summary>
    public static Control AgentDots(IReadOnlyList<AgentCost> agents, string currency, double size = 8,
        string? hoverId = null)
    {
        var used = agents
            .Where(a => a.Sessions > 0 || a.Cost > 0 || a.Tokens.Total > 0)
            .OrderByDescending(a => a.Cost)
            .ToList();
        if (used.Count == 0) return new Panel();

        var row = Ui.H(3);
        foreach (var agent in used.Take(3)) row.Children.Add(Ui.Dot(agent.Agent, size));

        var totalCost = used.Sum(a => a.Cost);
        var totalTokens = used.Sum(a => a.Tokens.Total);
        var rows = HoverCardRowBuilder.AgentRows(used.Select(a => (a.Agent, a.Label, a.Cost, a.Tokens.Total)));
        var help = string.Join("\n", TooltipBuilder.AgentLines(used, currency));
        string id = hoverId ?? "dots:" + string.Join(",", used.Select(a => a.Agent));
        HoverLayer.Attach(row, id, () => HoverCards.AgentRows(L10n.Tr("project.section.by_agent"), null,
            totalCost, totalTokens, currency, rows));
        // 只出悬停卡（和 Mac 一样）；逐个 agent 的文字留给屏幕阅读器。
        AutomationProperties.SetHelpText(row, help);
        return row;
    }

    /// <summary>状态块（schema 警告 / 刷新失败）：一律画成 InfoBar（圆角 + 状态图标）。</summary>
    public static Control StatusBlock(bool bad, IEnumerable<Control> content, Control? icon = null)
    {
        var box = Ui.V(3);
        foreach (var c in content) box.Children.Add(c);
        Control body = box;
        if (icon is not null)
        {
            // Mac 的 StatusBlock：图标和第一行对齐，文字竖排在右边。
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(0, 3, 6, 0);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            row.Children.Add(icon);
            Grid.SetColumn(box, 1);
            row.Children.Add(box);
            body = row;
        }
        // Mac 的 StatusBlock：淡色填充、圆角 8、10×8 内边距，没有描边。
        var border = new Border
        {
            Child = body,
            Background = bad ? Palette.BadFill : Palette.WarnFill,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        return border;
    }

    /// <summary>agent 图例：色点 + 名称，按花费降序。每一项按内容宽度排，整项换行，不截断。</summary>
    public static Control Legend(IReadOnlyList<(string Agent, string Label, double Cost, long Tokens)> items,
        string currency) =>
        new AgentLegend(items, currency);
}

/// <summary>
/// 项目卡顶部的 agent 图例。WrapPanel 里每一项按自己的内容宽度排：
/// 色点距文字 4pt，项与项约 10pt，放不下就整项换到下一行。不测量字宽、不截断。
/// 悬停 id 与原来一致（第一项 <c>overview:hover:legend</c>）。
/// </summary>
public sealed class AgentLegend : WrapPanel
{
    public AgentLegend(IReadOnlyList<(string Agent, string Label, double Cost, long Tokens)> items, string currency)
    {
        Orientation = Orientation.Horizontal;
        HorizontalAlignment = HorizontalAlignment.Stretch;

        for (var i = 0; i < items.Count; i++)
        {
            var (agent, label, cost, tokens) = items[i];
            // 不设 MaxLines / Width：宽度完全跟文字走，换行只发生在项与项之间。
            var text = Ui.Text(label, 10, null, Palette.Secondary);
            text.TextWrapping = TextWrapping.NoWrap;
            text.TextTrimming = TextTrimming.None;
            text.HorizontalAlignment = HorizontalAlignment.Left;
            text.VerticalAlignment = VerticalAlignment.Center;
            var chip = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Margin = new Thickness(0, 0, 10, 4),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            chip.Children.Add(Ui.Dot(agent, 6));
            chip.Children.Add(text);
            var rows = new List<HoverCardRowItem> { new(agent, label, cost, tokens, 1.0) };
            HoverLayer.Attach(chip, i == 0 ? "overview:hover:legend" : $"overview:hover:legend:{agent}",
                () => HoverCards.AgentRows(label, agent, cost, tokens, currency, rows));
            AutomationProperties.SetHelpText(chip, TooltipBuilder.AgentLine(label, cost, tokens, currency));
            Children.Add(chip);
        }
    }
}

public enum BadgeStyle
{
    Neutral,
    Good,
    Warn,
    Bad,
}
