using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.Core;

namespace Kanjo.App;

/// <summary>
/// 一张悬停卡的可选行为（对应 Mac <c>.hoverCard(isPinned:onDismiss:)</c>）。
/// </summary>
/// <param name="Pinned">
/// 页面自己的状态说「这张卡钉住了」（比如点开的那一行）。钉住的卡不用悬停就显示，别的行抢不走，
/// 指针移开也不收；页面重建后只要还这么声明就一直在。
/// </param>
/// <param name="OnDismiss">
/// 钉住的卡被页面以外的原因关掉时调用（Esc、面板收起、那一行没了）：页面在这里清掉自己的钉住状态。
/// </param>
/// <param name="Group">
/// 同一组的锚点（趋势图的各天，Mac <c>DayChart</c> 的 <c>carded</c>）：从一个挪到另一个时，旧卡留到新卡
/// 出来、原地换内容；指针离开整组就马上收，不能走进卡片里。
/// </param>
public sealed record HoverCardOptions(bool Pinned = false, Action? OnDismiss = null, string? Group = null)
{
    public static readonly HoverCardOptions None = new();
}

/// <summary>
/// 悬停卡宿主（对应 Mac 的 <c>HoverCardModifier</c> + <c>SideCardController</c>）。
///
/// 富文本卡片（<see cref="Attach(Control, string, Func{Control})"/>）：悬停 0.35 秒后出现在面板**旁边**的
/// 独立弹出窗口里（不抢焦点，面板不会因此收起），指针可以移进去滚动、点击；离开那一行 200ms、
/// 离开卡片 150ms 后收起；Esc 和面板收起时关闭。截图模式（<see cref="InPanelOnly"/>）画在面板里。
///
/// 纯文字提示（任何设了 <see cref="ToolTip.TipProperty"/> 的控件）：同一套卡片样式画在面板里，
/// 指针一离开就收；面板内关掉系统 tooltip，两种浮层不会叠在一起。见 HoverLayer.Tips.cs。
/// </summary>
public sealed partial class HoverLayer : Panel
{
    public const double DelayMilliseconds = 350;
    /// <summary>指针离开那一行后卡片再留多久（够它走到卡片上）。</summary>
    public const double RowExitGraceMilliseconds = 200;
    /// <summary>指针离开卡片后再留多久。</summary>
    public const double CardExitGraceMilliseconds = 150;
    public const double MaxCardWidth = 300;
    /// <summary>纯文字提示的最大宽度（Mac 320）。</summary>
    public const double TipMaxWidth = 320;

    private sealed record Entry(WeakReference<Control> Anchor, Func<Control> Build, HoverCardOptions Options);

    private readonly Dictionary<string, Entry> _registered = new(StringComparer.Ordinal);

    /// <summary>指针现在压着的锚点（外层在前，里层在后）。</summary>
    private readonly List<(string Id, Control Anchor)> _hovered = [];

    private Control? _card;
    private Point _origin;
    private string? _shownId;
    private WeakReference<Control>? _shownAnchor;
    private string? _shownGroup;
    private DispatcherTimer? _timer;
    private string? _pendingId;
    private DispatcherTimer? _graceTimer;
    private bool _pinned;
    private bool _cardHovered;
    private Action? _onDismiss;
    /// <summary>正在构建卡片内容：卡片里面不再挂第二层卡片。</summary>
    private bool _building;

    /// <summary>当前面板的悬停层（快照 / 常规运行各有一个）。</summary>
    public static HoverLayer? Current { get; set; }

    /// <summary>`--route` 指定的固定悬停卡 id（截图用，不用真的悬停）。</summary>
    public static string? PinnedId { get; set; }

    /// <summary>卡片高度上限：面板高度减去上下安全边距。</summary>
    public double MaxCardHeight { get; set; } = 560;

    public HoverLayer()
    {
        ClipToBounds = false;
        IsHitTestVisible = false;
    }

    /// <summary>给一个锚点控件挂上悬停卡。</summary>
    public static void Attach(Control anchor, string id, Func<Control> build)
    {
        var layer = Current;
        layer?.Register(anchor, id, build);
    }

    /// <summary>给锚点挂上可钉住的悬停卡。</summary>
    public static void Attach(Control anchor, string id, Func<Control> build, HoverCardOptions options)
    {
        var layer = Current;
        layer?.Register(anchor, id, build, options);
    }

    /// <summary>
    /// 同一个 <paramref name="id"/> 再挂一次（页面重建）时，正开着的卡片接到新锚点上、内容换成新的。
    /// </summary>
    public void Register(Control anchor, string id, Func<Control> build, HoverCardOptions? options = null)
    {
        if (_building) return;
        var entry = new Entry(new WeakReference<Control>(anchor), build, options ?? HoverCardOptions.None);
        _registered[id] = entry;
        SetCardId(anchor, id);
        anchor.PointerEntered += (_, _) => AnchorEntered(id, anchor);
        anchor.PointerExited += (_, _) => AnchorExited(id, anchor);
        anchor.DetachedFromVisualTree += (_, _) => AnchorDetached(id, anchor);
        if (_shownId == id)
        {
            Rebind(id, anchor, entry.Options);
        }
        else if (entry.Options.Pinned)
        {
            Dispatcher.UIThread.Post(() => ShowPinned(id, anchor), DispatcherPriority.Loaded);
        }
    }

    private void AnchorEntered(string id, Control anchor)
    {
        _hovered.RemoveAll(h => ReferenceEquals(h.Anchor, anchor));
        _hovered.Add((id, anchor));
        if (_shownId == id)
        {
            StopGrace();
            StopPending();
            return;
        }
        // 同组的另一个锚点：开着的旧卡留着，新的到点了原地换。
        if (InShownGroup(id)) StopGrace();
        Schedule(id);
    }

    private void AnchorExited(string id, Control anchor)
    {
        _hovered.RemoveAll(h => ReferenceEquals(h.Anchor, anchor));
        if (_pendingId == id) StopPending();
        if (InShownGroup(id) && !_pinned)
        {
            // 排到下一轮再看：在组里挪动是先 Exited 再 Entered。
            Dispatcher.UIThread.Post(CloseIfGroupLeft);
        }
        else if (_shownId == id) StartGrace(RowExitGraceMilliseconds);
        // 从里层锚点退回外层（分段条里的一段 → 整条）：外层的卡片照常出。
        if (_hovered.Count == 0) return;
        var outer = _hovered[^1].Id;
        if (outer != _shownId && outer != _pendingId) Schedule(outer);
    }

    private string? GroupOf(string id) => _registered.TryGetValue(id, out var entry) ? entry.Options.Group : null;

    /// <summary><paramref name="id"/> 和开着的卡是不是同一组。</summary>
    private bool InShownGroup(string id) => _shownGroup is not null && GroupOf(id) == _shownGroup;

    /// <summary>指针还压着开着那张卡的锚点（同组的任何一个都算）。</summary>
    private bool PointerOnShown() => _hovered.Any(h => h.Id == _shownId || InShownGroup(h.Id));

    /// <summary>指针离开了整组（离开图表，或落在够不着任何一天的空白上）：马上收，没有宽限期。</summary>
    private void CloseIfGroupLeft()
    {
        if (_shownGroup is null || _pinned || PointerOnShown()) return;
        Close(notify: true);
    }

    private void AnchorDetached(string id, Control anchor)
    {
        _hovered.RemoveAll(h => ReferenceEquals(h.Anchor, anchor));
        if (_registered.TryGetValue(id, out var entry) &&
            (!entry.Anchor.TryGetTarget(out var current) || ReferenceEquals(current, anchor)))
        {
            _registered.Remove(id);
            if (_pendingId == id) StopPending();
        }
        // 页面重建可能先摘旧行再挂新行：等这一轮做完再看这张卡还有没有主。
        if (_shownId == id) Dispatcher.UIThread.Post(() => CloseIfAnchorGone(id), DispatcherPriority.Loaded);
    }

    private void CloseIfAnchorGone(string id)
    {
        if (_shownId != id) return;
        if (_registered.TryGetValue(id, out var entry) && entry.Anchor.TryGetTarget(out var anchor) &&
            anchor.GetVisualRoot() is not null)
        {
            return;
        }
        Close(notify: true);
    }

    /// <summary>开着的卡片换了锚点（页面重建）：接上去，内容和位置在布局完成后刷新。</summary>
    private void Rebind(string id, Control anchor, HoverCardOptions options)
    {
        var pinned = options.Pinned || PinnedByRoute(id);
        if (_pinned && !pinned)
        {
            Close(notify: false);
            return;
        }
        _pinned = pinned;
        _shownAnchor = new WeakReference<Control>(anchor);
        _shownGroup = options.Group;
        _onDismiss = options.OnDismiss;
        StopGrace();
        Dispatcher.UIThread.Post(() => RefreshShown(id, anchor), DispatcherPriority.Loaded);
    }

    private void RefreshShown(string id, Control anchor)
    {
        if (_shownId != id || !_registered.TryGetValue(id, out var entry)) return;
        if (!entry.Anchor.TryGetTarget(out var current) || !ReferenceEquals(current, anchor)) return;
        if (anchor.GetVisualRoot() is null) return;
        TopLevel.GetTopLevel(anchor)?.UpdateLayout();
        Present(anchor, entry.Build, refresh: true);
        // 新行不在指针下面、指针也不在卡片里：和离开一行一样走宽限期。
        if (!PointerOnShown()) StartGrace(RowExitGraceMilliseconds);
    }

    private void ShowPinned(string id, Control anchor)
    {
        if (_shownId == id) return;
        if (!_registered.TryGetValue(id, out var entry) || !entry.Options.Pinned) return;
        if (!entry.Anchor.TryGetTarget(out var current) || !ReferenceEquals(current, anchor)) return;
        TopLevel.GetTopLevel(anchor)?.UpdateLayout();
        ShowRegistered(id);
    }

    private void Schedule(string id)
    {
        _timer?.Stop();
        _pendingId = id;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(DelayMilliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_pendingId != id) return;
            _pendingId = null;
            // 钉住的卡片不会被别的行抢走。
            if (_pinned && _shownId != id) return;
            ShowRegistered(id);
        };
        _timer = timer;
        timer.Start();
    }

    private void StopPending()
    {
        _timer?.Stop();
        _pendingId = null;
    }

    private void StartGrace(double milliseconds)
    {
        if (_shownId is null || _pinned) return;
        StopGrace();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            GraceExpired();
        };
        _graceTimer = timer;
        timer.Start();
    }

    private void StopGrace()
    {
        _graceTimer?.Stop();
        _graceTimer = null;
    }

    private void GraceExpired()
    {
        if (_shownId is null || _pinned) return;
        if (PointerOnShown()) return;
        if (_cardHovered)
        {
            StartGrace(RowExitGraceMilliseconds);
            return;
        }
        Close(notify: true);
    }

    /// <summary>按 id 显示已注册的卡片（截图里的固定悬停卡走这里）。</summary>
    public bool ShowRegistered(string id)
    {
        if (!_registered.TryGetValue(id, out var entry)) return false;
        if (!entry.Anchor.TryGetTarget(out var anchor)) return false;
        if (anchor.Bounds.Width <= 0) return false;
        return Show(id, anchor, entry.Build);
    }

    /// <summary>显示一张锚在 <paramref name="anchor"/> 上的卡片。</summary>
    public bool Show(string id, Control anchor, Func<Control> build)
    {
        var options = _registered.TryGetValue(id, out var entry) && entry.Anchor.TryGetTarget(out var owner) &&
                      ReferenceEquals(owner, anchor)
            ? entry.Options
            : HoverCardOptions.None;
        // 同一组换了一个（趋势图换了一天）：弹出窗口不关再开，原地换内容。
        var replaced = _shownId != id && options.Group is not null && options.Group == _shownGroup ? _shownId : null;
        if (_shownId is not null && replaced is null) Close(notify: false);
        StopGrace();
        if (!Present(anchor, build, refresh: false))
        {
            if (replaced is not null) Close(notify: false);
            return false;
        }
        _shownId = id;
        _shownAnchor = new WeakReference<Control>(anchor);
        _shownGroup = options.Group;
        _pinned = options.Pinned || PinnedByRoute(id);
        _cardHovered = false;
        _onDismiss = options.OnDismiss;
        if (replaced is not null) CardClosed?.Invoke(replaced);
        return true;
    }

    /// <summary>
    /// `--route` 固定的卡只在截图里算钉住：常规运行时 <see cref="PinnedId"/> 是当前路由的锚点
    /// （可能和某张卡同名），不能让那张卡一悬停就关不掉。
    /// </summary>
    private bool PinnedByRoute(string id) => InPanelOnly && PinnedId == id;

    private bool Present(Control anchor, Func<Control> build, bool refresh)
    {
        Control content;
        _building = true;
        try
        {
            content = build();
        }
        finally
        {
            _building = false;
        }
        return InPanelOnly ? PresentInPanel(anchor, content) : PresentBeside(anchor, content, refresh);
    }

    /// <summary>画在面板里（截图模式）：锚点下方，放不下则上方。</summary>
    private bool PresentInPanel(Control anchor, Control content)
    {
        if (anchor.TranslatePoint(new Point(0, 0), this) is not { } p) return false;
        var rect = new Rect(p, anchor.Bounds.Size);

        var card = Chrome.HoverCardChrome(content);
        card.HorizontalAlignment = HorizontalAlignment.Left;
        card.VerticalAlignment = VerticalAlignment.Top;
        card.MaxWidth = MaxCardWidth;
        card.Measure(new Size(MaxCardWidth, MaxCardHeight));
        var size = card.DesiredSize;

        var containerWidth = Bounds.Width > 0 ? Bounds.Width : Metrics.PanelWidth;
        var containerHeight = Bounds.Height > 0 ? Bounds.Height : Metrics.PanelHeight;
        var point = HoverCardLayout.Origin(
            new HoverRect(rect.X, rect.Y, Math.Max(rect.Width, 1), Math.Max(rect.Height, 1)),
            new HoverSize(size.Width, size.Height),
            new HoverSize(containerWidth, containerHeight));

        if (_card is not null) Children.Remove(_card);
        _card = card;
        _origin = new Point(point.X, point.Y);
        Children.Add(card);
        card.Measure(new Size(MaxCardWidth, MaxCardHeight));
        // 直接摆好：截图时面板不会再走一遍布局。
        card.Arrange(new Rect(_origin, new Size(
            Math.Min(card.DesiredSize.Width, containerWidth),
            Math.Min(card.DesiredSize.Height, MaxCardHeight))));
        InvalidateMeasure();
        InvalidateArrange();
        UpdateLayout();
        return true;
    }

    /// <summary>收起卡片和提示，不通知页面（换页、换外观时用）。</summary>
    public void Hide()
    {
        StopPending();
        Close(notify: false);
        HideTips();
    }

    /// <summary>
    /// 像 Esc / 面板收起那样关掉卡片和提示：钉住的卡片会调用它的
    /// <see cref="HoverCardOptions.OnDismiss"/>。
    /// </summary>
    public void Dismiss()
    {
        StopPending();
        HideTips();
        Close(notify: true);
    }

    /// <summary>一张卡片关掉了（换成别的卡、指针离开、Esc、换页、面板收起）。参数是卡片 id。</summary>
    public event Action<string>? CardClosed;

    /// <summary>卡片依赖的状态变了：开着的话按新内容原地重画，钉住 / 悬停状态不变。</summary>
    public void RefreshCard(string id)
    {
        if (_shownId != id || !_registered.TryGetValue(id, out var entry)) return;
        if (_shownAnchor is null || !_shownAnchor.TryGetTarget(out var anchor) || anchor.GetVisualRoot() is null)
        {
            return;
        }
        TopLevel.GetTopLevel(anchor)?.UpdateLayout();
        Present(anchor, entry.Build, refresh: true);
        Reposition();
    }

    private void Close(bool notify)
    {
        var closed = _shownId;
        var dismiss = notify && _pinned ? _onDismiss : null;
        StopGrace();
        if (_card is not null) Children.Remove(_card);
        _card = null;
        CloseSideCard();
        _shownId = null;
        _shownAnchor = null;
        _shownGroup = null;
        _pinned = false;
        _cardHovered = false;
        _onDismiss = null;
        InvalidateMeasure();
        InvalidateArrange();
        if (closed is not null) CardClosed?.Invoke(closed);
        dismiss?.Invoke();
    }

    public string? ShownId => _shownId;

    /// <summary>现在开着的卡片是不是钉住的。</summary>
    public bool IsPinned => _pinned;

    /// <summary>指针在开着的详情卡里。</summary>
    public bool IsPointerInCard => _cardHovered;

    protected override Size MeasureOverride(Size availableSize)
    {
        // 悬停层跨满整个面板，但它不能影响父级 Grid 的 Auto 行高：否则内容比 620 矮时，
        // 三行会被平均撑开（顶部多出 9~13pt 的空白）。这里只测量卡片，自身报 0 尺寸；
        // 铺满由 Stretch 对齐在 Arrange 阶段完成（Bounds 仍是整块面板）。
        _card?.Measure(new Size(MaxCardWidth, MaxCardHeight));
        _tip?.Measure(new Size(TipMaxWidth, MaxCardHeight));
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // 不用 base：Panel 会把卡片摆到 (0,0) 铺满整个面板，这里要保持在算好的位置上。
        if (_card is not null)
        {
            _card.Arrange(new Rect(_origin, new Size(
                Math.Min(_card.DesiredSize.Width, finalSize.Width),
                Math.Min(_card.DesiredSize.Height, MaxCardHeight))));
        }
        ArrangeTip(finalSize);
        return finalSize;
    }
}
