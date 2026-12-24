using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Kanjo.App.Views;

/// <summary>
/// 拖拽排序（对应 SwiftUI 的 `.draggable` + `.dropDestination`）：按住行拖动超过几个像素后开始拖，
/// 带一张跟着指针走的行预览，经过别的行时高亮，松手时按落点 id 回调。
///
/// 不能靠落点自己的 PointerReleased / PointerEntered：指针在按下的控件上是「捕获」的，
/// 松手事件只会发给拖的那一行。所以由源头一行按指针位置自己找落点。
/// </summary>
public sealed class DropTarget
{
    /// <summary>移动超过这么多才算拖拽（Windows 的默认拖拽门槛）。</summary>
    public const double Threshold = 4;

    private static readonly List<DropTarget> Targets = [];
    private static DropTarget? _source;
    private static DropTarget? _over;
    private static Point _pressPoint;
    private static bool _dragging;
    private static Control? _ghost;

    private readonly Border _border;
    private readonly string _id;
    private readonly IBrush _normal;

    public DropTarget(Border border, string id)
    {
        _border = border;
        _id = id;
        _normal = border.Background ?? Brushes.Transparent;
        border.CornerRadius = new CornerRadius(4);
        if (border.GetVisualRoot() is not null) Targets.Add(this);
        border.AttachedToVisualTree += (_, _) =>
        {
            if (!Targets.Contains(this)) Targets.Add(this);
        };
        border.DetachedFromVisualTree += (_, _) =>
        {
            Targets.Remove(this);
            if (ReferenceEquals(_source, this)) End();
        };
        border.PointerPressed += OnPressed;
        border.PointerMoved += OnMoved;
        border.PointerReleased += OnReleased;
        border.PointerCaptureLost += (_, _) =>
        {
            if (ReferenceEquals(_source, this) && _dragging) End();
        };
    }

    public event Action<string>? Dropped;

    /// <summary>测试 / 调试：当前正在拖的 id。</summary>
    public static string? DraggingId => _dragging ? _source?._id : null;

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_border).Properties.IsLeftButtonPressed) return;
        End();
        _source = this;
        _pressPoint = e.GetPosition(_border);
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (!ReferenceEquals(_source, this)) return;
        if (!e.GetCurrentPoint(_border).Properties.IsLeftButtonPressed)
        {
            End();
            return;
        }
        var position = e.GetPosition(_border);
        if (!_dragging)
        {
            var dx = position.X - _pressPoint.X;
            var dy = position.Y - _pressPoint.Y;
            if (dx * dx + dy * dy < Threshold * Threshold) return;
            _dragging = true;
            e.Pointer.Capture(_border);
            _border.Cursor = new Cursor(StandardCursorType.DragMove);
            ShowGhost();
        }
        HoverLayer.Current?.Hide();
        Highlight(TargetAt(e));
        MoveGhost(e);
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(_source, this)) return;
        var target = _dragging ? TargetAt(e) : null;
        if (_dragging) e.Handled = true;
        End();
        if (target is not null) target.Dropped?.Invoke(_id);
    }

    /// <summary>指针下面的另一行（自己那一行不算落点）。只找同一个窗口里的行：跨窗口换算不出坐标。</summary>
    private DropTarget? TargetAt(PointerEventArgs e) => Targets.FirstOrDefault(t =>
        !ReferenceEquals(t, this) && ReferenceEquals(t._border.GetVisualRoot(), _border.GetVisualRoot()) &&
        new Rect(t._border.Bounds.Size).Contains(e.GetPosition(t._border)));

    private static void Highlight(DropTarget? target)
    {
        if (ReferenceEquals(_over, target)) return;
        if (_over is { } old) old._border.Background = old._normal;
        _over = target;
        // Mac：accentColor 12%，圆角 4。
        if (target is not null) target._border.Background = new SolidColorBrush(Palette.AccentFillColor, 0.12);
    }

    private void ShowGhost()
    {
        if (OverlayLayer.GetOverlayLayer(_border) is not { } layer) return;
        _ghost = new Border
        {
            Width = _border.Bounds.Width,
            Height = _border.Bounds.Height,
            CornerRadius = new CornerRadius(4),
            Background = Palette.CardBackground,
            BoxShadow = Palette.CardShadow,
            Opacity = 0.85,
            IsHitTestVisible = false,
            Child = new Border { Background = new VisualBrush(_border) { Stretch = Stretch.None } },
        };
        layer.Children.Add(_ghost);
    }

    private void MoveGhost(PointerEventArgs e)
    {
        if (_ghost?.Parent is not Canvas layer) return;
        var p = e.GetPosition(layer);
        Canvas.SetLeft(_ghost, p.X - _pressPoint.X);
        Canvas.SetTop(_ghost, p.Y - _pressPoint.Y);
    }

    private static void End()
    {
        Highlight(null);
        if (_ghost?.Parent is Panel layer) layer.Children.Remove(_ghost);
        _ghost = null;
        if (_source is { } source) source._border.Cursor = null;
        _source = null;
        _dragging = false;
    }
}
