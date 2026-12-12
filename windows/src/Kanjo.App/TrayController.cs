using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Threading;
using Kanjo.App.Views;
using Kanjo.Core;

namespace Kanjo.App;

/// <summary>
/// 托盘（Windows 右下角通知区域）：tooltip 显示金额（`Kanjo · $3,057 · 30d`），图标随状态变化；
/// 左键点击弹出面板（再点一次收起），右键菜单：打开、刷新、设置、退出。
/// 每次刷新完成都重建 tooltip 与图标（出错是红色，成功后恢复）。
/// </summary>
public sealed class TrayController : IDisposable
{
    private readonly AppServices _services;
    private readonly UpdateService? _updates;
    private readonly TrayIcon _tray;
    private readonly NativeMenu _menu;
    private readonly NativeMenuItem _openOverview;
    private readonly NativeMenuItem _refreshNow;
    private readonly NativeMenuItem _openSettings;
    private readonly NativeMenuItem _restartToUpdate;
    private readonly NativeMenuItem _quit;
    private TrayStatus _trayStatus;
    private string _language;
    private PanelWindow? _panel;
    private bool _disposed;

    public TrayController(AppServices services, UpdateService? updates = null)
    {
        _services = services;
        _updates = updates;
        _trayStatus = _services.TrayStatus;
        _language = _services.Language;

        _menu = new NativeMenu();
        _openOverview = MenuItem(L10n.Tr("menu.back_to_overview"), () => ShowPanel());
        _refreshNow = MenuItem(L10n.Tr("menu.refresh_now"), RefreshNow);
        _openSettings = MenuItem(L10n.Tr("menu.settings"), () => ShowPanel(AppRoute.Settings));
        _menu.Items.Add(_openOverview);
        _menu.Items.Add(_refreshNow);
        _menu.Items.Add(_openSettings);

        // 「Restart to update」只在已下载好更新时出现（Mac 版没有更新界面，别的提示一律不做）。
        _restartToUpdate = new NativeMenuItem(WindowsL10n.Tr("update.restart_to_install"));
        _restartToUpdate.Click += (_, _) => RestartToUpdate();
        _restartToUpdate.IsVisible = updates?.HasReadyUpdate == true;
        _menu.Items.Add(_restartToUpdate);

        _menu.Items.Add(new NativeMenuItemSeparator());
        _quit = MenuItem(L10n.Tr("menu.quit"), Quit);
        _menu.Items.Add(_quit);

        _tray = new TrayIcon
        {
            ToolTipText = _services.TrayTooltipText(),
            Icon = TrayIconFactory.Create(_trayStatus),
            Menu = _menu,
            IsVisible = true,
        };
        _tray.Clicked += (_, _) => TogglePanel();
        TrayIcon.SetIcons(Application.Current!, new TrayIcons { _tray });

        _services.Changed += UpdateTray;
        if (_updates is not null) _updates.Changed += UpdateRestartItem;
        UpdateTray();
    }

    /// <summary>更新状态变了（比如下载完成）：菜单项该出现 / 消失了。</summary>
    private void UpdateRestartItem()
    {
        void Apply()
        {
            if (_disposed) return;
            _restartToUpdate.IsVisible = _updates?.HasReadyUpdate == true;
        }
        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }

    /// <summary>装了已下载的更新并重启（Velopack 会在这里结束进程）。和面板横幅 / 设置页同一条路径。</summary>
    private void RestartToUpdate()
    {
        try
        {
            _updates?.RestartToUpdate();
        }
        catch (Exception)
        {
            // 更新器起不来就算了，下次启动照样会应用。
        }
    }

    private static NativeMenuItem MenuItem(string header, Action action)
    {
        var item = new NativeMenuItem(header);
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>每次报告 / 设置变化都更新 tooltip，状态变了才换图标，语言变了更新右键菜单标题。</summary>
    private void UpdateTray()
    {
        void Apply()
        {
            if (_disposed) return;
            var language = _services.Language;
            if (!string.Equals(language, _language, StringComparison.Ordinal))
            {
                _language = language;
                UpdateMenuHeaders();
            }
            _tray.ToolTipText = _services.TrayTooltipText();
            var status = _services.TrayStatus;
            if (status != _trayStatus)
            {
                _trayStatus = status;
                _tray.Icon = TrayIconFactory.Create(status);
            }
        }
        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }

    private void UpdateMenuHeaders()
    {
        _openOverview.Header = L10n.Tr("menu.back_to_overview");
        _refreshNow.Header = L10n.Tr("menu.refresh_now");
        _openSettings.Header = L10n.Tr("menu.settings");
        _restartToUpdate.Header = WindowsL10n.Tr("update.restart_to_install");
        _quit.Header = L10n.Tr("menu.quit");
    }

    private void TogglePanel()
    {
        if (_panel is { IsVisible: true })
        {
            _panel.Hide();
            return;
        }
        if (_panel is not null && _panel.WasRecentlyDismissed()) return;
        ShowPanel();
    }

    /// <summary>第二个实例启动时调用：把面板弹到最前面。</summary>
    public void ActivateFromSecondLaunch()
    {
        if (Dispatcher.UIThread.CheckAccess()) ShowPanelCore();
        else Dispatcher.UIThread.Post(() => ShowPanelCore());
    }

    private void ShowPanel(AppRoute? route = null) => ShowPanelCore(route);

    private void ShowPanelCore(AppRoute? route = null)
    {
        if (_panel is null)
        {
            var created = new PanelWindow(_services, route: route);
            created.Closed += (_, _) =>
            {
                if (ReferenceEquals(_panel, created)) _panel = null;
            };
            _panel = created;
            _panel.Show();
        }
        else
        {
            if (route is not null && _panel.Panel.Route != route) _panel.Panel.Navigate(route);
            _panel.PlaceAboveTray();
            _panel.Show();
            _panel.Activate();
        }
        // Mac 的 MenuPanelView.onAppear → ReportStore.onPanelOpened()（超过 120 秒才刷）。
        // 可能跑 CLI：放后台，别让面板弹出来的第一帧卡住。
        Task.Run(_services.OnPanelOpened);
    }

    /// <summary>右键「Refresh」：用户主动刷新（取消待触发的防抖任务，立刻跑）。</summary>
    private void RefreshNow()
    {
        Task.Run(() =>
        {
            _services.RequestUserRefresh();
            Dispatcher.UIThread.Post(() => _panel?.Panel.RefreshContent());
        });
    }

    private static void Quit()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _services.Changed -= UpdateTray;
        if (_updates is not null) _updates.Changed -= UpdateRestartItem;
        _tray.IsVisible = false;
        _tray.Dispose();
    }
}
