using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Kanjo.App.Views;

namespace Kanjo.App;

/// <summary>
/// 自己排版的可点控件的底座。普通 <see cref="Border"/> 加指针事件只有鼠标能用；从这里派生就和 Mac 的
/// Button 一样，能用 Tab 走到、回车或空格触发，讲述人也读得出名称和「按钮」。
/// 鼠标怎么算一次点击由调用点决定（<see cref="Clickable"/>、<see cref="PointerClick"/>）。
/// </summary>
public class Pressable : Border
{
    private Action? _press;
    private bool _focusedByPointer;

    public Pressable() => AddHandler(RequestBringIntoViewEvent, (_, e) =>
    {
        // 鼠标点一下也会拿到焦点，滚动容器随即把整行滚进视口：露出一半的行会在按下和松开之间挪走，
        // 这一下就点空了。只有键盘走到时才滚。
        if (_focusedByPointer && ReferenceEquals(e.TargetObject, this)) e.Handled = true;
    });

    /// <summary>键盘和屏幕阅读器触发的动作。不设就不能聚焦，也不算按钮。</summary>
    public Action? Press
    {
        get => _press;
        set
        {
            _press = value;
            Focusable = value is not null;
        }
    }

    /// <summary>几个里选一个时（范围胶囊、分段、分页）是不是选中的那个；null 是普通按钮。</summary>
    public bool? Selected { get; init; }

    protected override void OnGotFocus(GotFocusEventArgs e)
    {
        if (e.Source == this) _focusedByPointer = e.NavigationMethod == NavigationMethod.Pointer;
        base.OnGotFocus(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // 只认焦点就在自己身上的按键：行里套着的按钮按回车，不能连整行一起触发。
        if (e.Handled || e.Source != this || e.Key is not (Key.Enter or Key.Space)) return;
        if (!IsEffectivelyEnabled || Press is not { } press) return;
        e.Handled = true;
        press();
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        Selected is null ? new PressablePeer(this) : new SelectablePeer(this);
}

/// <summary>读屏用的名称：自己写明的名称，否则控件里看得见的文字，再否则（只有图标时）是它的提示。</summary>
public static class AccessibleName
{
    public static string Of(Control control)
    {
        if (AutomationProperties.GetName(control) is { Length: > 0 } name) return name;
        // 按钮刚建好、模板还没套上时，里面还没有文字控件。
        if (control is ContentControl { Content: string content }) return content;
        var parts = new List<string>();
        Collect(control, parts);
        return parts.Count > 0 ? string.Join(", ", parts) : ToolTip.GetTip(control) as string ?? "";
    }

    /// <summary>
    /// 给下拉框、开关、输入框写上名称：旁边那行标题和它没有关联，不写的话讲述人只念「组合框」
    /// （Mac 是 Picker / Toggle / TextField 自带的标题）。
    /// </summary>
    public static T Named<T>(this T control, string name, string? help = null) where T : Control
    {
        AutomationProperties.SetName(control, name);
        if (!string.IsNullOrEmpty(help)) AutomationProperties.SetHelpText(control, help);
        return control;
    }

    private static void Collect(Visual parent, List<string> parts)
    {
        foreach (var child in parent.GetVisualChildren())
        {
            // 里面套着的按钮有自己的名称，不算进外面这一行。
            if (child is not Control { IsVisible: true } control || control is Button or Pressable { Press: not null })
                continue;
            var text = AutomationProperties.GetName(control) is { Length: > 0 } name ? name : control switch
            {
                // 分段着色的文字放在 Inlines 里，Text 是空的。
                TextBlock { Inlines: { Count: > 0 } inlines } => inlines.Text,
                TextBlock block => block.Text ?? "",
                MiddleTruncatedText truncated => truncated.Text,
                _ => null,
            };
            if (text is null) Collect(control, parts);
            // 「·」这样单独的分隔符不念，开头带着的也去掉。
            else if (text.Any(char.IsLetterOrDigit)) parts.Add(text.Trim(' ', '·'));
        }
    }

    /// <summary>按钮的名称已经包含里面的文字：从讲述人的浏览顺序里去掉这些文字，免得每样念两遍。</summary>
    internal static void HideText(Visual parent)
    {
        foreach (var child in parent.GetVisualChildren())
        {
            if (child is Button or Pressable { Press: not null }) continue;
            if (child is TextBlock or MiddleTruncatedText)
                AutomationProperties.SetAccessibilityView((Control)child, AccessibilityView.Raw);
            else HideText(child);
        }
    }
}

/// <summary><see cref="Pressable"/> 的自动化对象：可触发的按钮。</summary>
public class PressablePeer(Pressable owner) : ControlAutomationPeer(owner), IInvokeProvider
{
    protected new Pressable Owner => (Pressable)base.Owner;

    public void Invoke()
    {
        EnsureEnabled();
        Owner.Press?.Invoke();
    }

    protected override AutomationControlType GetAutomationControlTypeCore() =>
        IsPressable ? AutomationControlType.Button : AutomationControlType.None;

    /// <summary>没有动作的只是一块普通的底，和 Border 一样不出现在树里。</summary>
    protected virtual bool IsPressable => Owner.Press is not null;

    protected override bool IsControlElementCore() => IsPressable && base.IsControlElementCore();
    protected override bool IsContentElementCore() => IsPressable && base.IsContentElementCore();

    protected override string? GetNameCore() => AccessibleName.Of(Owner);

    protected override string? GetHelpTextCore()
    {
        if (AutomationProperties.GetHelpText(Owner) is { Length: > 0 } help) return help;
        return ToolTip.GetTip(Owner) is string tip && tip != AccessibleName.Of(Owner) ? tip : null;
    }

    protected override IReadOnlyList<AutomationPeer>? GetChildrenCore()
    {
        if (IsPressable) AccessibleName.HideText(Owner);
        return base.GetChildrenCore();
    }
}

/// <summary>几个里选一个的那种（范围胶囊、分段控件、分页）：读得出选没选中，不可用的也读得到。</summary>
public sealed class SelectablePeer(Pressable owner) : PressablePeer(owner), ISelectionItemProvider
{
    public bool IsSelected => Owner.Selected == true;

    public ISelectionProvider? SelectionContainer => null;

    public void AddToSelection() => Select();

    public void RemoveFromSelection()
    {
    }

    public void Select()
    {
        if (!IsSelected) Invoke();
    }

    protected override bool IsPressable => true;

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.RadioButton;

    protected override bool IsEnabledCore() => Owner.Press is not null && base.IsEnabledCore();
}

/// <summary>自己画字的控件没有自动化对象，讲述人读不到：给它一个「文字」。</summary>
public sealed class DrawnTextPeer(Control owner, Func<string> text) : ControlAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;

    protected override string? GetNameCore() => base.GetNameCore() is { Length: > 0 } name ? name : text();
}

/// <summary>
/// 整页重建后把键盘焦点放回原来的控件。换范围、后台刷新都会重建页面，不放回去的话焦点就没了，
/// 用键盘的人每次都要从头按 Tab。只管键盘焦点（<c>:focus-visible</c>）：鼠标点过的控件不动，
/// 免得把它滚进视口。
/// </summary>
public sealed record KeyboardFocus(System.Type ControlType, string Id, int Ordinal)
{
    /// <summary>名称里的数字在刷新后变了时的后备：不带数字的名称，和它在同样的控件里排第几、一共几个。</summary>
    private (string Words, int Ordinal, int Count) _alike;

    /// <summary>输入框的光标和选区。用 Tab 的方式给焦点会全选，下一个键就把已经打的字盖掉了。</summary>
    private (int Caret, int Start, int End)? _text;

    public static KeyboardFocus? Capture(Visual root)
    {
        if (TopLevel.GetTopLevel(root)?.FocusManager?.GetFocusedElement() is not Control focused ||
            !((IPseudoClasses)focused.Classes).Contains(":focus-visible") || !root.IsVisualAncestorOf(focused))
        {
            return null;
        }
        var id = IdOf(focused);
        var ordinal = Same(root, focused.GetType(), c => IdOf(c) == id).IndexOf(focused);
        if (ordinal < 0) return null;
        var words = WordsOf(focused);
        var alike = Same(root, focused.GetType(), c => WordsOf(c) == words);
        return new KeyboardFocus(focused.GetType(), id, ordinal)
        {
            _alike = (words, alike.IndexOf(focused), alike.Count),
            _text = focused is TextBox box ? (box.CaretIndex, box.SelectionStart, box.SelectionEnd) : null,
        };
    }

    /// <summary>名称会跟着数值变的控件（步进按钮、项目行）用 <see cref="Ui.FieldTag"/> 认，其它按名称认。</summary>
    private static string IdOf(Control control) =>
        control.Tag is Ui.FieldTag tag ? "#" + tag.Key : AccessibleName.Of(control);

    private static string WordsOf(Control control) => control.Tag is Ui.FieldTag
        ? IdOf(control)
        : string.Join(' ', IdOf(control).Split(' ').Where(word => !word.Any(char.IsDigit)));

    /// <summary>找不到同名的控件（比如那一行没了），或者焦点已经到了别处，就不动。</summary>
    public void Restore(Visual root)
    {
        if (TopLevel.GetTopLevel(root)?.FocusManager?.GetFocusedElement() is not (null or TopLevel)) return;
        var target = Same(root, ControlType, c => IdOf(c) == Id).ElementAtOrDefault(Ordinal);
        if (target is null)
        {
            var alike = Same(root, ControlType, c => WordsOf(c) == _alike.Words);
            // 个数也变了就说不准是哪一个，宁可不放。
            if (alike.Count == _alike.Count) target = alike[_alike.Ordinal];
        }
        if (target?.Focus(NavigationMethod.Tab) != true || target is not TextBox box || _text is not { } text) return;
        box.CaretIndex = text.Caret;
        box.SelectionStart = text.Start;
        box.SelectionEnd = text.End;
    }

    private static List<Control> Same(Visual root, System.Type type, Func<Control, bool> matches) =>
        root.GetVisualDescendants().OfType<Control>()
            .Where(c => c.GetType() == type && c.Focusable && matches(c)).ToList();
}
