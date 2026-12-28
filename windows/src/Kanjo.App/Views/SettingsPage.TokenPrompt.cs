using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// 家庭上报令牌的弹出框（Mac 的 <c>.popover</c>）：浮在「Set… / Change」按钮下面，点外面或按 Esc 关掉。
///
/// 画在页面自己的覆盖层里而不是另开弹窗：托盘面板不会因此失去激活，后台刷新重建页面内容时
/// 敲了一半的令牌和焦点也都还在。
/// </summary>
public sealed partial class SettingsPage
{
    private readonly Panel _popover = new() { IsVisible = false, Background = Brushes.Transparent };

    private void CloseTokenPrompt()
    {
        _popover.IsVisible = false;
        _popover.Children.Clear();
    }

    private void OpenTokenPrompt(Control anchor)
    {
        CloseTokenPrompt();

        var prompt = Ui.V(8);
        prompt.Children.Add(Ui.Text(L10n.Tr("settings.family.token.prompt_title"), Type.BodyStrongSize,
            FontWeight.SemiBold));
        prompt.Children.Add(Ui.Text(WindowsL10n.Tr("settings.family.token.prompt_message"), Type.CaptionSize,
            null, Palette.Secondary, wrap: true));
        var input = new TextBox
        {
            Text = "",
            Watermark = L10n.Tr("settings.family.token.placeholder"),
            PasswordChar = '•',
            FontSize = Type.CaptionSize,
            MinHeight = 32,
            Padding = new Thickness(10, 5, 10, 5),
            CornerRadius = new CornerRadius(4),
            Background = Palette.ControlFill,
            BorderBrush = new SolidColorBrush(Palette.CardStrokeColor),
            BorderThickness = new Thickness(1),
        }.Named(L10n.Tr("settings.family.token.prompt_title"));

        // 令牌在**点保存那一刻**才从输入框读。
        void Save()
        {
            var token = (input.Text ?? "").Trim();
            if (token.Length == 0) return;
            _services.Family.SetToken(token);
            CloseTokenPrompt();
            Rebuild();
        }

        var save = new StateButton(L10n.Tr("settings.family.token.save"), Save, enabled: false);
        // 保存按钮跟着输入亮起来。
        input.TextChanged += (_, _) => save.SetEnabled((input.Text ?? "").Trim().Length > 0);
        // Enter 保存、Escape 取消（macOS 版是 .keyboardShortcut(.defaultAction) + 关闭弹层）。
        input.KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Avalonia.Input.Key.Enter or Avalonia.Input.Key.Return:
                    e.Handled = true;
                    Save();
                    break;
                case Avalonia.Input.Key.Escape:
                    e.Handled = true;
                    CloseTokenPrompt();
                    break;
            }
        };
        prompt.Children.Add(input);

        var actions = Ui.H(8);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.Children.Add(Ui.StandardButton(L10n.Tr("settings.family.token.cancel"), CloseTokenPrompt));
        actions.Children.Add(save);
        prompt.Children.Add(actions);

        var card = Chrome.HoverCardChrome(prompt);
        card.Width = 280;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Top;
        // 锚在按钮下面；按钮靠近底部时改放到能完整显示的位置。
        var below = anchor.TranslatePoint(new Point(0, anchor.Bounds.Height), this)?.Y ?? 0;
        var room = Math.Max(0, Bounds.Height - 190);
        card.Margin = new Thickness(0, Math.Clamp(below + 4, 0, room > 0 ? room : below + 4), 0, 0);
        card.PointerPressed += (_, e) => e.Handled = true;

        _popover.Children.Add(card);
        _popover.IsVisible = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => input.Focus(),
            Avalonia.Threading.DispatcherPriority.Loaded);
    }
}
