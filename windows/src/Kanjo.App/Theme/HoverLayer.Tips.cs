using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.Core;

namespace Kanjo.App;

/// <summary>
/// 纯文字提示（对应 Mac 的 <c>.hoverTip</c>）：任何用 <see cref="ToolTip.SetTip"/> 设了文字的控件，
/// 只要在某个提示层下面（面板、旁边的详情卡），就用卡片样式画，而不是系统 tooltip。
/// 页面代码照常 <c>ToolTip.SetTip</c> 就行。自己挂了富文本卡片的控件不再出提示。
/// </summary>
public sealed partial class HoverLayer
{
    /// <summary>挂在提示层管辖范围根上（面板、详情卡），子控件顺着可视树往上找到它。</summary>
    public static readonly AttachedProperty<HoverLayer?> HostProperty =
        AvaloniaProperty.RegisterAttached<HoverLayer, Control, HoverLayer?>("Host");

    private static readonly AttachedProperty<string?> CardIdProperty =
        AvaloniaProperty.RegisterAttached<HoverLayer, Control, string?>("CardId");

    public static void SetHost(Control control, HoverLayer? host) => control.SetValue(HostProperty, host);

    /// <summary>
    /// 面板底栏连外边距的高度（Mac 的 <c>footerHeight</c>）。只有面板那一层设它：提示要让开底栏和页头；
    /// 详情卡里的提示层没有底栏，保持为 null。
    /// </summary>
    public Func<double>? FooterHeight { get; set; }

    private static void SetCardId(Control anchor, string id) => anchor.SetValue(CardIdProperty, id);

    static HoverLayer()
    {
        InputElement.PointerEnteredEvent.AddClassHandler<Control>((control, _) =>
        {
            if (TipText(control) is not null) HostOf(control)?.TipEntered(control);
        });
        InputElement.PointerExitedEvent.AddClassHandler<Control>((control, _) => HostOf(control)?.TipExited(control));
        // 提示开着时文字换了（复制按钮变成「已复制」）：跟着换。
        ToolTip.TipProperty.Changed.AddClassHandler<Control>((control, _) => HostOf(control)?.TipChanged(control));
        // 提示层管辖范围内不开系统 tooltip。（不能用 ToolTip.ServiceEnabled：它是继承属性，
        // 控件从树上摘下时值一变，Avalonia 11 的 TopLevel 在还没见过指针时会抛异常。）
        ToolTip.ToolTipOpeningEvent.AddClassHandler<Control>((control, e) =>
        {
            if (HostOf(control) is not null) e.Cancel = true;
        });
    }

    private readonly List<Control> _tipHovered = [];
    private Control? _tip;
    private Point _tipOrigin;
    private Control? _tipAnchor;
    private Control? _pendingTip;
    private DispatcherTimer? _tipTimer;

    /// <summary>现在显示的提示文字；没有时为 null。</summary>
    public string? ShownTip => _tip is null || _tipAnchor is null ? null : TipText(_tipAnchor);

    private static string? TipText(Control control) =>
        ToolTip.GetTip(control) is string text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static HoverLayer? HostOf(Control control)
    {
        for (Visual? visual = control; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is Control c && c.GetValue(HostProperty) is { } host) return host;
        }
        return null;
    }

    private void TipEntered(Control anchor)
    {
        if (anchor.GetValue(CardIdProperty) is not null) return;
        _tipHovered.RemoveAll(c => ReferenceEquals(c, anchor) || c.GetVisualRoot() is null);
        _tipHovered.Add(anchor);
        ScheduleTip(anchor);
    }

    private void TipExited(Control anchor)
    {
        if (!_tipHovered.Remove(anchor)) return;
        if (ReferenceEquals(_pendingTip, anchor)) StopPendingTip();
        if (ReferenceEquals(_tipAnchor, anchor)) RemoveTip();
        // 从里层控件退回外层：外层的提示照常出。
        if (_tipHovered.Count == 0) return;
        var outer = _tipHovered[^1];
        if (!ReferenceEquals(outer, _tipAnchor) && !ReferenceEquals(outer, _pendingTip)) ScheduleTip(outer);
    }

    private void TipChanged(Control anchor)
    {
        if (ReferenceEquals(_tipAnchor, anchor)) ShowTip(anchor);
    }

    private void ScheduleTip(Control anchor)
    {
        if (ReferenceEquals(_tipAnchor, anchor)) return;
        StopPendingTip();
        _pendingTip = anchor;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(DelayMilliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!ReferenceEquals(_pendingTip, anchor)) return;
            _pendingTip = null;
            ShowTip(anchor);
        };
        _tipTimer = timer;
        timer.Start();
    }

    private void StopPendingTip()
    {
        _tipTimer?.Stop();
        _pendingTip = null;
    }

    private bool ShowTip(Control anchor)
    {
        RemoveTip();
        if (TipText(anchor) is not { } text || anchor.GetVisualRoot() is null) return false;
        if (anchor.TranslatePoint(default, this) is null) return false;

        // 和 Mac 的卡片外观一致：内边距 12 / 10、圆角 10。
        var card = new Border
        {
            Background = Palette.CardBackground,
            BorderBrush = Palette.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10),
            BoxShadow = Palette.CardShadow,
            Child = HoverCards.Plain(text),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            MaxWidth = TipMaxWidth,
            IsHitTestVisible = false,
        };

        _tip = card;
        _tipAnchor = anchor;
        anchor.DetachedFromVisualTree += TipAnchorDetached;
        Children.Add(card);
        PlaceTip();
        return true;
    }

    private void TipAnchorDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control anchor) _tipHovered.Remove(anchor);
        if (ReferenceEquals(sender, _tipAnchor)) RemoveTip();
    }

    private void PlaceTip()
    {
        if (_tip is null || _tipAnchor?.TranslatePoint(default, this) is not { } p) return;
        _tip.Measure(new Size(TipMaxWidth, MaxCardHeight));
        var size = _tip.DesiredSize;
        var rect = new HoverRect(p.X, p.Y, Math.Max(_tipAnchor.Bounds.Width, 1),
            Math.Max(_tipAnchor.Bounds.Height, 1));
        var card = new HoverSize(size.Width, size.Height);
        var container = new HoverSize(
            Bounds.Width > 0 ? Bounds.Width : Metrics.PanelWidth,
            Bounds.Height > 0 ? Bounds.Height : Metrics.PanelHeight);
        HoverPoint point;
        if (FooterHeight?.Invoke() is double footer && footer > 0)
        {
            var (top, bottom) = PanelTipInsets(_tipAnchor, rect, container.Height, footer);
            point = HoverCardLayout.Place(rect, card, container, HoverCardLayout.DefaultInset, top, bottom);
        }
        else
        {
            point = HoverCardLayout.Origin(rect, card, container, inset: 8);
        }
        _tipOrigin = new Point(point.X, point.Y);
        _tip.Arrange(new Rect(_tipOrigin, size));
        InvalidateArrange();
    }

    /// <summary>
    /// 面板里提示的上下边距（Mac <c>HoverCardOverlayHost.resolveAnchor</c>）：底栏以上的锚点让开底栏，
    /// 放不下就翻到上面；滚动区里的锚点不盖住滚动区上面的页头。
    /// </summary>
    private (double Top, double Bottom) PanelTipInsets(Control anchor, HoverRect rect, double height, double footer)
    {
        var footerTop = Math.Max(0, height - footer);
        var top = HoverCardLayout.DefaultInset;
        var aboveFooter = rect.MaxY <= footerTop;
        if (anchor.FindAncestorOfType<ScrollViewer>() is { } scroll &&
            scroll.TranslatePoint(default, this) is { } origin)
        {
            top = Math.Max(12, origin.Y + 4);
            aboveFooter |= origin.Y + scroll.Bounds.Height <= footerTop + 1;
        }
        return (top, aboveFooter ? Math.Max(HoverCardLayout.DefaultInset, footer + 8) : HoverCardLayout.DefaultInset);
    }

    private void ArrangeTip(Size finalSize)
    {
        _tip?.Arrange(new Rect(_tipOrigin, new Size(
            Math.Min(_tip.DesiredSize.Width, finalSize.Width),
            Math.Min(_tip.DesiredSize.Height, finalSize.Height))));
    }

    private void RepositionTip()
    {
        if (_tipAnchor is null) return;
        if (!InView(_tipAnchor)) RemoveTip();
        else PlaceTip();
    }

    private void RemoveTip()
    {
        if (_tipAnchor is not null) _tipAnchor.DetachedFromVisualTree -= TipAnchorDetached;
        if (_tip is not null) Children.Remove(_tip);
        _tip = null;
        _tipAnchor = null;
    }

    private void HideTips()
    {
        StopPendingTip();
        RemoveTip();
    }
}
