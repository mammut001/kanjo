using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// 会话列表的排序 / 展开状态。由页面持有，页面重建内容时传给新的 <see cref="SessionList"/>，
/// 否则一次刷新就回到默认排序（Mac 是 SessionList 上的 <c>@State</c>）。
/// </summary>
public sealed class SessionListState
{
    public SessionList.SortKey Sort { get; set; } = SessionList.SortKey.Started;
    public bool Descending { get; set; } = true;
    public bool ShowAll { get; set; }
    public bool PopoverOpen { get; set; }
}

/// <summary>
/// 会话列表（SessionRow.swift 的 SessionList）：可按 Started / Cost 排序、可切换升降序，
/// 默认只展示前 25 条；右上角是 attribution 的「?」说明。
/// </summary>
public sealed class SessionList : StackPanel
{
    public enum SortKey
    {
        Started,
        Cost,
    }

    private const int InitialLimit = 25;

    private readonly AppServices _services;
    private readonly IReadOnlyList<Session> _sessions;
    private readonly double _threshold;
    private readonly string _currency;
    private readonly string? _idPrefix;
    private readonly StackPanel _list = new() { Orientation = Orientation.Vertical };
    private readonly SessionListState _state;
    /// <summary>表头单独放一格：换排序时整条重建，高亮和箭头才会跟着动。</summary>
    private readonly Border _header = new();
    private Clickable? _direction;
    private Popup? _popover;
    private bool _revealMore;

    public SessionList(AppServices services, IReadOnlyList<Session> sessions, double threshold,
        string currency, string? idPrefix = null, SessionListState? state = null)
    {
        _services = services;
        _sessions = sessions;
        _threshold = threshold;
        _currency = currency;
        _idPrefix = idPrefix;
        _state = state ?? new SessionListState();
        Orientation = Orientation.Vertical;
        Spacing = 4;
        Children.Add(_header);
        Children.Add(_list);
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !PopoverOpen) return;
            ClosePopover();
            e.Handled = true;
        };
        Rebuild();
        // 页面因数据刷新重建时，说明卡还开着就接着开（Mac 的 @State 不因刷新重置）。
        if (_state.PopoverOpen)
        {
            AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(
                () =>
                {
                    if (_state.PopoverOpen && this.GetVisualRoot() is not null) ShowPopover();
                }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>归属说明卡现在开着没有。</summary>
    public bool PopoverOpen => _popover is { IsOpen: true };

    private Control Header()
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };
        var segmented = new SegmentedControl(
            [L10n.Tr("session.sort.started"), L10n.Tr("session.sort.cost")],
            _state.Sort == SortKey.Started ? 0 : 1,
            index =>
            {
                // 换排序不收起「显示全部」（Mac 的 showAll 只由它自己的按钮改）。
                _state.Sort = index == 0 ? SortKey.Started : SortKey.Cost;
                Rebuild();
            }, stretch: false)
        {
            Width = 130,
        };
        Grid.SetColumn(segmented, 0);
        row.Children.Add(segmented);
        row.Margin = new Thickness(0, 0, 0, 4);

        _direction = new Clickable(
            Icons.SortArrow(_state.Descending, 9, Palette.Secondary),
            () =>
            {
                _state.Descending = !_state.Descending;
                Rebuild();
            },
            DirectionTip(), radius: 4)
        {
            Margin = new Thickness(6, 0, 0, 0),
        };
        Grid.SetColumn(_direction, 1);
        row.Children.Add(_direction);

        var attribution = new Clickable(
            AddLabel(Ui.H(3)),
            TogglePopover,
            L10n.Tr("session.attribution_button_help"), radius: 4)
        {
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        Grid.SetColumn(attribution, 3);
        row.Children.Add(attribution);

        // 弹出层（Mac 的 .popover）：点外面或按 Esc 收起，不把列表往下挤。
        var popover = new Popup
        {
            PlacementTarget = attribution,
            Placement = PlacementMode.BottomEdgeAlignedRight,
            IsLightDismissEnabled = true,
            WindowManagerAddShadowHint = false,
        };
        popover.Closed += (_, _) =>
        {
            // 整页重建把按钮摘掉时弹出层也会关，那不是用户关的。
            if (attribution.GetVisualRoot() is not null) _state.PopoverOpen = false;
        };
        _popover = popover;
        Grid.SetColumn(popover, 2);
        row.Children.Add(popover);
        return row;
    }

    private Control AddLabel(StackPanel row)
    {
        row.Children.Add(Icons.QuestionCircle(10.5, Palette.Secondary));
        row.Children.Add(Ui.Text(L10n.Tr("session.attribution_button"), 10.5, null, Palette.Secondary));
        return row;
    }

    private string DirectionTip() =>
        _state.Descending ? L10n.Tr("session.sort.descending") : L10n.Tr("session.sort.ascending");

    private void TogglePopover()
    {
        if (PopoverOpen)
        {
            ClosePopover();
            return;
        }
        ShowPopover();
    }

    private void ClosePopover()
    {
        _state.PopoverOpen = false;
        if (_popover is not null) _popover.IsOpen = false;
    }

    private void ShowPopover()
    {
        if (_popover is null) return;
        var body = Ui.V(8);
        body.Children.Add(Ui.Text(L10n.Tr("session.attribution_popover_title"), 12, FontWeight.SemiBold));
        foreach (var value in SessionAttributionInfo.AllKnown)
        {
            var item = Ui.V(1);
            item.Children.Add(Ui.Text(value, 11, FontWeight.SemiBold, family: Type.Mono));
            var explanation = Ui.Text(SessionAttributionInfo.Explanation(value, _threshold), 11, null,
                Palette.Secondary, wrap: true);
            explanation.MaxWidth = 270;
            item.Children.Add(explanation);
            body.Children.Add(item);
        }
        var card = Chrome.HoverCardChrome(body);
        card.Width = 300;
        card.Margin = new Thickness(0, 4, 0, 4);
        card.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            ClosePopover();
            e.Handled = true;
        };
        _popover.Child = card;
        _state.PopoverOpen = true;
        _popover.IsOpen = true;
    }

    private List<Session> Sorted()
    {
        var list = _state.Sort switch
        {
            SortKey.Started => _sessions.OrderBy(s => s.StartedDate ?? DateTimeOffset.MinValue).ToList(),
            _ => _sessions.OrderBy(s => s.Cost).ToList(),
        };
        if (_state.Descending) list.Reverse();
        return list;
    }

    private void Rebuild()
    {
        // 表头跟着状态重建（排序高亮、箭头方向）；键盘焦点在箭头上时接回新的那个。
        var refocus = _direction is { IsFocused: true };
        _header.Child = Header();
        if (refocus) _direction?.Focus();
        _list.Children.Clear();
        if (_sessions.Count == 0)
        {
            _list.Children.Add(Ui.Text(L10n.Tr("session.empty"), 11, null, Palette.Secondary));
            return;
        }
        var sorted = Sorted();
        var shown = _state.ShowAll ? sorted : sorted.Take(InitialLimit).ToList();
        SessionRowView Row(int i) => new(_services, shown[i], _threshold, _currency,
            _idPrefix is null ? null : $"{_idPrefix}:session:{i}");
        if (shown.Count > LongList.Threshold)
        {
            // 一个项目可能有几千个会话，全部创建会让界面长时间没有响应。
            _list.Children.Add(LongList.Make(shown.Count, i =>
            {
                if (i == 0) return Row(i);
                var cell = Ui.V(0);
                cell.Children.Add(Widgets.RowDivider(0, 0));
                cell.Children.Add(Row(i));
                return cell;
            }));
        }
        else
        {
            for (var i = 0; i < shown.Count; i++)
            {
                if (i > 0) _list.Children.Add(Widgets.RowDivider(0, 0));
                var row = Row(i);
                // 「显示全部」刚点开的那些行淡入一次。
                if (_revealMore && i >= InitialLimit) Motion.FadeIn(row);
                _list.Children.Add(row);
            }
        }
        _revealMore = false;
        if (sorted.Count > InitialLimit)
        {
            var button = Widgets.ShowAllButton(_state.ShowAll, sorted.Count, L10n.Tr("project.noun.sessions"), () =>
            {
                _state.ShowAll = !_state.ShowAll;
                _revealMore = _state.ShowAll;
                Rebuild();
            });
            button.Margin = new Thickness(0, 4, 0, 0);
            _list.Children.Add(button);
        }
    }
}

/// <summary>
/// 一行会话（SessionRow）：标题 + 金额；agent · 时间 · 分支；attribution 徽章 + share + subagents，
/// 右侧模型列表。
/// </summary>
public sealed class SessionRowView : StackPanel
{
    public SessionRowView(AppServices services, Session session, double threshold, string currency,
        string? hoverId)
    {
        Orientation = Orientation.Vertical;
        Spacing = 3;
        // Mac：VStack(spacing: 3) + .padding(.vertical, 6)。
        Margin = new Thickness(0, 6, 0, 6);

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Control title;
        if (!string.IsNullOrEmpty(session.Title))
        {
            // Mac：lineLimit(2)，第二行放不下时尾部省略。
            var titleText = Ui.Text(session.Title!, 12, wrap: true, maxLines: 2);
            titleText.TextTrimming = TextTrimming.CharacterEllipsis;
            title = titleText;
        }
        else
        {
            var untitled = Ui.Text(L10n.Tr("session.untitled"), 12, null, Palette.Secondary);
            untitled.FontStyle = FontStyle.Italic;
            title = untitled;
        }
        // Mac 的 hoverTip(session.title)：没有标题就没有提示。
        if (session.Title?.Trim() is { Length: > 0 } tip) ToolTip.SetTip(title, tip);
        Grid.SetColumn(title, 0);
        top.Children.Add(title);
        var cost = Ui.Text(Fmt.Money(session.Cost, currency), 12, FontWeight.Medium, family: Type.Rounded);
        cost.TextAlignment = TextAlignment.Right;
        cost.VerticalAlignment = VerticalAlignment.Top;
        cost.Margin = new Thickness(6, 0, 0, 0);
        if (session.Credits > 0)
        {
            var trailing = Ui.H(6);
            trailing.VerticalAlignment = VerticalAlignment.Top;
            trailing.Margin = new Thickness(6, 0, 0, 0);
            cost.VerticalAlignment = VerticalAlignment.Center;
            cost.Margin = default;
            var credits = Ui.Text(L10n.Tr("overview.credits_count", Fmt.Credits(session.Credits)),
                10.5, null, Palette.Secondary, maxLines: 1);
            credits.TextAlignment = TextAlignment.Right;
            credits.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(credits, L10n.Tr("common.credits_help"));
            trailing.Children.Add(cost);
            trailing.Children.Add(credits);
            Grid.SetColumn(trailing, 1);
            top.Children.Add(trailing);
        }
        else
        {
            Grid.SetColumn(cost, 1);
            top.Children.Add(cost);
        }
        Children.Add(top);

        {
            // 分支名占剩下的宽度并在中间省略（Mac: truncationMode(.middle)）。
            var parts = new List<Control>
            {
                Ui.Dot(session.Agent, 6),
                Ui.Text(session.Label, 10.5, null, Palette.Secondary),
                Ui.Text("·", 10.5, null, Palette.Secondary),
                Ui.Text(Fmt.Timestamp(session.Started), 10.5, null, Palette.Secondary),
            };
            if (!string.IsNullOrEmpty(session.Branch))
            {
                parts.Add(Ui.Text("·", 10.5, null, Palette.Secondary));
                parts.Add(Icons.Branch(8, Palette.Secondary));
                var branch = new MiddleTruncatedText(session.Branch!, 10.5, Palette.Secondary, Type.Font)
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    UiBaseline = true,
                };
                parts.Add(branch);
            }
            var agentLine = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
            for (var i = 0; i < parts.Count; i++)
            {
                var last = i == parts.Count - 1 && !string.IsNullOrEmpty(session.Branch);
                agentLine.ColumnDefinitions.Add(new ColumnDefinition(
                    last ? new GridLength(1, GridUnitType.Star) : GridLength.Auto));
                if (i > 0) parts[i].Margin = new Thickness(5, 0, 0, 0);
                // Mac 的 HStack 默认居中；不设的话文字顶对齐、分支名居中，基线差出 1pt。
                parts[i].VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(parts[i], i);
                agentLine.Children.Add(parts[i]);
            }
            Children.Add(agentLine);
            var rows = new List<HoverCardRowItem>
            {
                new(session.Agent, session.Label, session.Cost, session.Tokens.Total, 1.0),
            };
            var copy = session;
            if (hoverId is not null)
            {
                HoverLayer.Attach(agentLine, hoverId, () => HoverCards.AgentRows(copy.Label, copy.Agent, copy.Cost,
                    copy.Tokens.Total, currency, rows, Fmt.Timestamp(copy.Started)));
            }
            else
            {
                HoverLayer.Attach(agentLine, $"session:{session.Id}:agent", () => HoverCards.AgentRows(copy.Label,
                    copy.Agent, copy.Cost, copy.Tokens.Total, currency, rows, Fmt.Timestamp(copy.Started)));
            }
            AutomationProperties.SetHelpText(agentLine, TooltipBuilder.AgentLine(session.Label, session.Cost,
                session.Tokens.Total, currency));
        }

        var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto") };
        var split = session.Attribution == "split";
        var badge = Widgets.Badge(session.Attribution, split ? BadgeStyle.Warn : BadgeStyle.Neutral,
            SessionAttributionInfo.Explanation(session.Attribution, threshold));
        var badgeCell = new StackPanel { Orientation = Orientation.Horizontal };
        badgeCell.Children.Add(badge);
        Grid.SetColumn(badgeCell, 0);
        bottom.Children.Add(badgeCell);

        var share = Ui.Text(L10n.TrL(null, "session.share", Fmt.Percent(session.Share)), 10, null,
            Palette.Secondary);
        share.Margin = new Thickness(5, 0, 0, 0);
        ToolTip.SetTip(share, L10n.Tr("session.share_help"));
        Grid.SetColumn(share, 1);
        bottom.Children.Add(share);

        if (session.Subagents > 0)
        {
            var subs = Ui.Text(session.Subagents == 1
                ? L10n.TrL(null, "session.subagent.singular", session.Subagents)
                : L10n.TrL(null, "session.subagent.plural", session.Subagents), 10, null, Palette.Secondary);
            subs.Margin = new Thickness(5, 0, 0, 0);
            ToolTip.SetTip(subs, L10n.Tr("session.subagents_help"));
            Grid.SetColumn(subs, 2);
            bottom.Children.Add(subs);
        }

        // 模型列表占满剩下的宽度，超出时尾部省略（Mac: lineLimit(1) + truncationMode(.tail)）。
        var models = Ui.Text(string.Join(", ", session.Models), 9.5, null, Palette.Secondary,
            maxLines: 1, mono: true);
        models.VerticalAlignment = VerticalAlignment.Center;
        models.TextAlignment = TextAlignment.Right;
        models.TextTrimming = TextTrimming.CharacterEllipsis;
        models.Margin = new Thickness(5, 0, 0, 0);
        AutomationProperties.SetHelpText(models, string.Join(", ", session.Models));
        var modelList = session.Models.ToList();
        HoverLayer.Attach(models, hoverId is null ? $"models:{session.Id}" : $"{hoverId}:models",
            () => ModelsCard(session.Agent, modelList));
        Grid.SetColumn(models, 3);
        bottom.Children.Add(models);
        Children.Add(bottom);
    }

    private static Control ModelsCard(string agent, IReadOnlyList<string> models)
    {
        var box = Ui.V(6);
        var head = Ui.H(5);
        head.Children.Add(Ui.Dot(agent, 7));
        head.Children.Add(Ui.Text(L10n.Tr("project.noun.models"), 12, FontWeight.SemiBold));
        box.Children.Add(head);
        var list = Ui.V(3);
        foreach (var model in models) list.Children.Add(Ui.Text(model, 11, null, family: Type.Mono));
        box.Children.Add(list);
        return box;
    }
}
