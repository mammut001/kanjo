using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>固定页头、四个分页（Mac 的 <c>SettingsTabBar</c>）和「General」分页里的行。</summary>
public sealed partial class SettingsPage
{
    /// <summary>当前分页。</summary>
    public SettingsTab Tab { get; private set; }

    /// <summary>分页内容所在的滚动容器（页头不跟着滚）。</summary>
    public ScrollPage Scroller => _scroll;

    public void SelectTab(SettingsTab tab)
    {
        if (tab == Tab) return;
        CloseTokenPrompt();
        Tab = tab;
        Rebuild();
    }

    /// <summary>返回在左、标题居中，下面是分页条（Mac 的 <c>pinnedHeader</c> + 分隔线）。</summary>
    private Control Header()
    {
        var top = new Panel();
        var title = Ui.Text(L10n.Tr("settings.title"), Type.BodyStrongSize, FontWeight.SemiBold);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.IsHitTestVisible = false;
        top.Children.Add(title);
        var back = Widgets.BackButton(L10n.Tr("common.done"), _onBack);
        back.VerticalAlignment = VerticalAlignment.Center;
        back.Margin = new Thickness(-4, 0, 0, 0); // Mac：.padding(.leading, -4)
        top.Children.Add(back);
        top.Margin = new Thickness(Metrics.RowInset, 0, Metrics.RowInset, 0);

        var box = Ui.V(10);
        box.Margin = new Thickness(Metrics.PagePadding, 12, Metrics.PagePadding, 10);
        box.Children.Add(top);
        box.Children.Add(TabBar());

        var header = Ui.V(0);
        header.Children.Add(box);
        header.Children.Add(new Border { Height = 1, Background = Palette.Separator, Opacity = 0.6 });
        return header;
    }

    private Control TabBar()
    {
        // 透明度写进颜色本身：和别处的卡片底一样，读画笔颜色就是看到的颜色。
        var ink = Palette.ForegroundColor;
        Color Tint(double opacity) => Color.FromArgb((byte)Math.Round(opacity * 255), ink.R, ink.G, ink.B);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*") };
        for (var i = 0; i < SettingsTabs.All.Count; i++)
        {
            var tab = SettingsTabs.All[i];
            var active = tab == Tab;
            var name = L10n.Tr(tab.TitleKey());
            var label = Ui.Text(name, Type.CaptionSize, active ? FontWeight.SemiBold : FontWeight.Normal,
                active ? Palette.Foreground : Palette.Secondary, maxLines: 1);
            var chip = new Border
            {
                // 长语言放不下时缩小字号（Mac 的 minimumScaleFactor）。
                Child = new Viewbox
                {
                    Child = label,
                    StretchDirection = StretchDirection.DownOnly,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(4, 5),
                Background = active ? new SolidColorBrush(Tint(0.14)) : Brushes.Transparent,
            };
            var item = new Clickable(chip, () => SelectTab(tab), radius: 6, hoverFill: !active)
            {
                Tag = new Ui.FieldTag($"tab:{tab.Anchor()}", ""),
                Selected = active,
                Margin = new Thickness(1, 0),
            };
            Avalonia.Automation.AutomationProperties.SetName(item, name);
            Grid.SetColumn(item, i);
            grid.Children.Add(item);
        }

        return new Border
        {
            Child = grid,
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Tint(0.06)),
        };
    }

    /// <summary>折叠组的标题行（Mac 的 <c>DisclosureGroup</c>）：箭头 + 标题，点一下展开 / 收起。</summary>
    private Control DisclosureRow(string key, string title, bool expanded, Action toggle)
    {
        var row = Ui.H(8);
        var chevron = Icons.Chevron(expanded, 10, Palette.Secondary);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(chevron);
        row.Children.Add(Ui.Text(title, Type.CaptionSize));
        var header = new Clickable(
            new Border { Child = row, Padding = new Thickness(Metrics.RowInset, 8) }, toggle, radius: 0)
        {
            Tag = new Ui.FieldTag(key, ""),
        };
        Avalonia.Automation.AutomationProperties.SetName(header, title);
        return header;
    }

    // MARK: - General

    private IEnumerable<Control> GeneralSections()
    {
        var general = new List<Control> { LanguageRow(), PanelViewRow(), AppearanceRow() };
        general.AddRange(MenuBarRows());
        // Mac：LoginItem 不可用（非安装版）时整行不显示。
        if (_services.LaunchAtLogin.IsAvailable) general.Add(LaunchAtLoginRow(_services, Rebuild));
        general.Add(new Border
        {
            Child = Ui.StandardButton(L10n.Tr("welcome.show_button"), () => WelcomeWindow.Show(_services)),
            Padding = new Thickness(Metrics.RowInset, 6),
        });
        yield return GroupedSection(L10n.Tr("settings.section.general"), general);
        yield return ProjectsSection();
        // Mac 只在更新器可用（打包版）时显示这一节；Windows 对应「安装版」。
        if (_services.Updates.Status.State != UpdateState.NotInstalled) yield return UpdatesSection();
    }

    /// <summary>
    /// 「登录时打开」开关（Mac 的 <c>LoginItemToggleRow</c>）。状态每次从注册表读；失败时在开关下面用红字说明原因。
    /// </summary>
    internal static Control LaunchAtLoginRow(AppServices services, Action rebuild)
    {
        var login = services.LaunchAtLogin;
        login.Refresh();
        var toggle = ToggleRow(L10n.Tr("settings.login.toggle"), null, login.IsOn, value =>
        {
            login.SetEnabled(value);
            rebuild();
        });
        if (login.ErrorMessage is not { } error) return toggle;

        var body = Ui.V(6);
        body.Children.Add(toggle);
        body.Children.Add(Ui.Text(L10n.Tr("settings.login.error", error), 10.5, null, Palette.Bad, wrap: true));
        return body;
    }

    private Control PanelViewRow()
    {
        var modes = PanelViewModes.All.ToList();
        var picker = Picker.Make(modes.Select(m => m.Label()).ToList(), modes.IndexOf(_services.PanelViewMode),
            index =>
            {
                _services.SetPanelViewMode(modes[index]);
                Rebuild();
            });
        return SimpleRow(L10n.Tr("settings.panel_view"), null, picker);
    }

    /// <summary>
    /// 托盘上显示什么。Windows 的托盘图标旁边不能放文字（系统限制），数字写在悬停提示里，
    /// 图标在 tokens 模式下带「T」角标；所以这几项的文案说的是悬停提示。
    /// </summary>
    private IEnumerable<Control> MenuBarRows()
    {
        var mode = MenuBarModes.Parse(S.Str(SettingsKeys.MenuBarMode, SettingsDefaults.MenuBarMode))
                   ?? MenuBarMode.Cost;
        var modeOptions = MenuBarModes.All.Select(m => m.Label()).ToList();
        yield return RowControl(WindowsL10n.Tr("settings.menu_bar_shows"), null,
            Picker.Make(modeOptions, (int)mode, i =>
            {
                Set(SettingsKeys.MenuBarMode, MenuBarModes.All[i].RawValue());
                Rebuild();
            }));

        var showAmount = S.Bool(SettingsKeys.ShowAmountInMenuBar, SettingsDefaults.ShowAmountInMenuBar);
        yield return ToggleRow(
            WindowsL10n.Tr(mode == MenuBarMode.Tokens
                ? "settings.show_menu_bar_tokens"
                : "settings.show_menu_bar_cost"),
            null, showAmount, value =>
            {
                Set(SettingsKeys.ShowAmountInMenuBar, value);
                Rebuild();
            });

        if (showAmount)
        {
            yield return ToggleRow(WindowsL10n.Tr("settings.show_menu_bar_range"), null,
                S.Bool(SettingsKeys.ShowRangeInMenuBar, false),
                value => Set(SettingsKeys.ShowRangeInMenuBar, value));
        }
    }
}
