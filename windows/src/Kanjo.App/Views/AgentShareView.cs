using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// 单个 agent 的用量分享图（Mac <c>ShareImage</c> 带 agentId 的那一支）：
/// 420 宽深色卡，品牌与范围、详情卡、更新时间与仓库地址。详情卡就是 Agents 页那一张，去掉按钮和点击。
/// </summary>
public sealed class AgentShareView : Border
{
    public const double CardWidth = 420;

    /// <summary>
    /// 算好数据并返回造视图的函数（视图要在色板切到深色之后再造）。范围内没有这个 agent 时返回 null。
    /// </summary>
    public static Func<Border>? Prepare(
        UsageReport report,
        string? rangeRaw,
        string agent,
        DateTimeOffset now,
        IReadOnlySet<string>? hiddenProjects = null)
    {
        var ctx = new RangeContext(report, rangeRaw, now);
        var filtered = ctx.Filtered();
        var row = AgentSummary.Build(report, filtered, now: now).Rows.FirstOrDefault(r => r.Agent == agent);
        if (row is null) return null;
        if (hiddenProjects is { Count: > 0 })
        {
            var (shares, others) = AgentSummary.BuildProjectShares(
                agent, filtered.Projects, new HashSet<string>(hiddenProjects, StringComparer.OrdinalIgnoreCase));
            row = row with { ProjectShares = shares, OthersProjectShare = others };
        }

        // 自选日期要显示起止日期（和 ShareSummary 一样）；只用 Caption / LongLabel 会变成「Custom」。
        var rangeLabel = ctx.Custom?.Label() ?? ctx.Caption ?? ctx.Range.LongLabel();
        var updated = ReportDates.ParseTimestamp(report.GeneratedAt) ?? now;
        return () => new AgentShareView(report, row, rangeLabel, updated);
    }

    private AgentShareView(UsageReport report, AgentSummaryRow row, string rangeLabel, DateTimeOffset updated)
    {
        Width = CardWidth;
        Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1C));
        Padding = new Thickness(18);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        if (ShareImageView.AppIcon() is { } icon)
        {
            header.Children.Add(new Image { Source = icon, Width = 28, Height = 28, Stretch = Stretch.Uniform });
        }
        var titles = Ui.V(1);
        titles.Children.Add(Ui.Text("Kanjo", 15, FontWeight.SemiBold, Palette.Foreground));
        titles.Children.Add(Ui.Text(rangeLabel, 11, null, Palette.Secondary, wrap: true));
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);

        var card = new Border
        {
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Colors.White, 0.04),
            Child = AgentsPage.BuildDetailContent(report, row, report.Currency,
                AgentsPage.DetailMode.Share),
        };

        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        footer.Children.Add(Ui.Text(
            L10n.Tr("share.updated_format", Fmt.Clock(updated)), 10, null, Palette.Secondary, maxLines: 1));
        var link = Ui.Text("github.com/mammut001/kanjo", 10, null, Palette.Secondary, mono: true, maxLines: 1);
        link.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(link, 1);
        footer.Children.Add(link);

        var body = Ui.V(18);
        body.Children.Add(header);
        body.Children.Add(card);
        body.Children.Add(footer);
        Child = body;
    }
}
