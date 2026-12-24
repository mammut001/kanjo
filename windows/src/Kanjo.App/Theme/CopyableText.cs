using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App;

/// <summary>
/// 可以拖选、可以复制的文字（SwiftUI 的 <c>.textSelection(.enabled)</c>）：
/// Ctrl+C 或右键「复制」。没有选区时右键复制整段。
/// </summary>
public class CopyableText : SelectableTextBlock
{
    public CopyableText()
    {
        Cursor = new Cursor(StandardCursorType.Ibeam);
        // 整个文字框都能按下开始拖选，不只是字形本身。
        Background = Brushes.Transparent;
        // Mac 的可选文字不进 Tab 顺序。
        KeyboardNavigation.SetIsTabStop(this, false);

        var copy = new MenuItem { Header = WindowsL10n.Tr("common.copy") };
        copy.Click += (_, _) =>
        {
            if (SelectionStart == SelectionEnd) SetClipboard(FullText);
            else Copy();
        };
        var flyout = new MenuFlyout();
        flyout.Items.Add(copy);
        ContextFlyout = flyout;
    }

    // Kanjo.App 里另有一个 Type（字号档位），这里要写全名。
    protected override System.Type StyleKeyOverride => typeof(SelectableTextBlock);

    /// <summary>整段原文（中部省略时不是屏幕上那串）。</summary>
    protected virtual string FullText => Text ?? "";

    protected void SetClipboard(string text) => _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text);
}

/// <summary>单行、中部省略、可复制：复制跨过「…」的选区时拿到的是完整内容。</summary>
public sealed class MiddleCopyText : CopyableText
{
    private readonly string _full;
    private MiddleTruncation.Fitted _fitted;

    public MiddleCopyText(string text, double size, IBrush? foreground = null, FontFamily? family = null)
    {
        _full = text;
        _fitted = new MiddleTruncation.Fitted(text, text.Length, 0, false);
        Text = text;
        FontSize = size;
        FontFamily = family ?? Type.Mono;
        Foreground = foreground ?? Palette.Foreground;
        LineHeight = Math.Round(size * 1.35, 1);
        TextWrapping = TextWrapping.NoWrap;
        CopyingToClipboard += (_, e) =>
        {
            if (!_fitted.Truncated) return;
            e.Handled = true;
            SetClipboard(MiddleTruncation.SourceText(_full, _fitted, SelectionStart, SelectionEnd));
        };
    }

    protected override string FullText => _full;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : double.PositiveInfinity;
        var fitted = MiddleTruncation.Fit(_full, width,
            s => Type.MeasureWidth(s, FontSize, FontWeight, FontFamily));
        if (fitted != _fitted)
        {
            _fitted = fitted;
            Text = fitted.Display;
        }
        return base.MeasureOverride(availableSize);
    }
}
