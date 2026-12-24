using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Media;
using Avalonia.VisualTree;
using Kanjo.Core;

namespace Kanjo.App;

/// <summary>
/// 面板旁边的详情卡（对应 Mac 的 <c>SideCardHost</c>）：一个不抢焦点的弹出窗口，宽 340，
/// 摆放规则见 <see cref="SideCardPlacement"/>；比屏幕高就在卡片里滚动。
/// </summary>
public sealed partial class HoverLayer
{
    /// <summary>卡片四周给阴影留的透明边。</summary>
    private const double ShadowMargin = 12;

    private Popup? _popup;
    private ScrollViewer? _sideScroll;
    private Control? _sideCard;
    private Control? _sideContent;
    private double _sideHeight;
    private SideCardFrame? _sideFrame;

    /// <summary>截图模式：没有第二个窗口，卡片画在面板里。</summary>
    public bool InPanelOnly { get; set; }

    /// <summary>旁边那张卡片本身（指针移进移出都算在它上面）；没开时为 null。测试用。</summary>
    public Control? SideCard => _sideCard;

    /// <summary>旁边那张卡片里的内容（<c>Attach</c> 的 build 返回值）；没开时为 null。</summary>
    public Control? SideCardContent => _sideContent;

    /// <summary>旁边那张卡片的摆放结果（面板坐标，y 向下）；没开时为 null。</summary>
    public SideCardFrame? SideCardFrame => _sideFrame;

    private bool PresentBeside(Control anchor, Control content, bool refresh)
    {
        // 锚点不在面板的树里就摆不了位置：这时什么都别动。
        if (Parent is not Control panel || anchor.TranslatePoint(default, panel) is null) return false;
        var scrolled = refresh ? _sideScroll?.Offset.Y ?? 0 : 0;

        if (_popup is null) CreatePopup(panel);
        var scroll = _sideScroll!;
        var padded = new Border { Padding = new Thickness(12, 10), Child = content };
        // 先放进滚动区（挂上逻辑树）再量：没挂进树的按钮拿不到主题模板，量出来几乎没有高度。
        scroll.Content = padded;
        scroll.Offset = default;
        padded.Measure(new Size(SideCardPlacement.CardWidth - 2, double.PositiveInfinity));

        _sideContent = content;
        FitSideCard(panel, anchor, padded);
        _popup!.IsOpen = true;
        // 进了弹出窗口才按屏幕缩放取整，缩放不是 100% 时高度会和上面差几个点：按排完版的高度再摆一次。
        scroll.UpdateLayout();
        FitSideCard(panel, anchor, padded);
        if (scrolled > 0)
        {
            // 换内容时滚动位置归零：排完版再摆回去。滚动区是几张卡共用的，不能排到下一轮再摆。
            scroll.UpdateLayout();
            scroll.Offset = new Vector(0, scrolled);
        }
        return true;
    }

    /// <summary>按 <paramref name="padded"/> 现在量出的高度（加上下描边）摆卡片、限滚动区的高。</summary>
    private void FitSideCard(Control panel, Control anchor, Control padded)
    {
        var natural = padded.DesiredSize.Height + 2;
        if (PlaceBeside(panel, anchor, natural) is not { } frame) return;
        _sideScroll!.MaxHeight = Math.Max(frame.Height - 2, 0);
        _sideHeight = natural;
        MoveSideCard(frame);
    }

    /// <summary>
    /// 弹出窗口和里面的外壳（阴影、描边、滚动区、提示层）一起建、一起丢（<see cref="CloseSideCard"/>）。
    /// Avalonia 的 <see cref="Popup"/> 只在打开时把 Child 交给弹出层，开着的时候换 Child，屏幕上画的
    /// 还是旧的那棵树；所以开着换内容（同组换一天、原地重画）只能换滚动区里的内容。
    /// </summary>
    private void CreatePopup(Control panel)
    {
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var surface = new Border
        {
            Width = SideCardPlacement.CardWidth,
            Background = Palette.CardBackground,
            BorderBrush = Palette.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Child = scroll,
        };
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            BoxShadow = Palette.CardShadow,
            Margin = new Thickness(ShadowMargin),
            Child = surface,
        };
        card.PointerEntered += (_, _) =>
        {
            if (!ReferenceEquals(_sideCard, card)) return;
            _cardHovered = true;
            StopGrace();
            StopPending();
        };
        card.PointerExited += (_, _) =>
        {
            if (!ReferenceEquals(_sideCard, card)) return;
            _cardHovered = false;
            StartGrace(CardExitGraceMilliseconds);
        };

        // 卡片里的控件也可能有纯文字提示：给它一层自己的提示层（画在这个弹出窗口里）。
        var tips = new HoverLayer { InPanelOnly = true };
        var root = new Panel { Children = { card, tips } };
        SetHost(root, tips);

        _sideCard = card;
        _sideScroll = scroll;
        _popup = new Popup
        {
            PlacementTarget = panel,
            Placement = PlacementMode.AnchorAndGravity,
            PlacementAnchor = PopupAnchor.TopLeft,
            PlacementGravity = PopupGravity.BottomRight,
            PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.None,
            IsLightDismissEnabled = false,
            Topmost = true,
            WindowManagerAddShadowHint = false,
            Child = root,
        };
        Children.Add(_popup);
    }

    private void MoveSideCard(SideCardFrame frame)
    {
        _sideFrame = frame;
        if (_popup is null) return;
        _popup.HorizontalOffset = frame.X - ShadowMargin;
        _popup.VerticalOffset = frame.Y - ShadowMargin;
    }

    private void CloseSideCard()
    {
        _sideCard = null;
        _sideContent = null;
        _sideScroll = null;
        _sideFrame = null;
        if (_popup is not { } popup) return;
        _popup = null;
        popup.IsOpen = false;
        popup.Child = null;
        Children.Remove(popup);
    }

    /// <summary>
    /// 页面滚动后让卡片和提示跟着锚点走；锚点滚出可视区时先藏起来，滚回来再出现。
    /// </summary>
    public void Reposition()
    {
        RepositionTip();
        if (_popup is null || Parent is not Control panel) return;
        if (_shownAnchor is null || !_shownAnchor.TryGetTarget(out var anchor)) return;
        if (!InView(anchor))
        {
            _cardHovered = false;
            _popup.IsOpen = false;
            return;
        }
        if (PlaceBeside(panel, anchor, _sideHeight) is not { } frame) return;
        MoveSideCard(frame);
        _popup.IsOpen = true;
    }

    private static bool InView(Control anchor)
    {
        if (anchor.FindAncestorOfType<ScrollViewer>() is not { } scroll) return true;
        if (anchor.TranslatePoint(default, scroll) is not { } p) return false;
        return new Rect(p, anchor.Bounds.Size).Intersects(new Rect(scroll.Bounds.Size));
    }

    private static SideCardFrame? PlaceBeside(Control panel, Control anchor, double height)
    {
        if (anchor.TranslatePoint(default, panel) is not { } p) return null;
        var width = panel.Bounds.Width > 0 ? panel.Bounds.Width : Metrics.PanelWidth;
        var panelHeight = panel.Bounds.Height > 0 ? panel.Bounds.Height : Metrics.PanelHeight;
        return SideCardPlacement.Place(
            new HoverRect(p.X, p.Y, anchor.Bounds.Width, anchor.Bounds.Height),
            new HoverRect(0, 0, width, panelHeight),
            new HoverSize(SideCardPlacement.CardWidth, height),
            WorkArea(panel, width, panelHeight));
    }

    /// <summary>面板所在屏幕的工作区，换算到面板坐标（拿不到屏幕时假设左侧放得下）。</summary>
    private static HoverRect WorkArea(Control panel, double width, double height)
    {
        if (TopLevel.GetTopLevel(panel) is WindowBase window &&
            window.Screens.ScreenFromVisual(panel) is { } screen)
        {
            var scale = window.RenderScaling > 0 ? window.RenderScaling : 1;
            var origin = panel.PointToScreen(default);
            var work = screen.WorkingArea;
            return new HoverRect((work.X - origin.X) / scale, (work.Y - origin.Y) / scale,
                work.Width / scale, work.Height / scale);
        }
        var side = SideCardPlacement.CardWidth + SideCardPlacement.Gap;
        return new HoverRect(-side, 0, width + side, Math.Max(height, Metrics.PanelHeight));
    }
}
