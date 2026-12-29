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
    private bool _tokensIcon;
    private string _language;
    private PanelWindow? _panel;
    private bool _disposed;
    private readonly DispatcherTimer _dayTimer;
    private DateTime _day = DateTime.Today;

    public TrayController(AppServices services, UpdateService? updates = null)
    {
        _services = services;
        _updates = updates;
        _trayStatus = _services.TrayStatus;
        _tokensIcon = _services.Mode == MenuBarMode.Tokens;
        _language = _services.Language;

        _menu = new NativeMenu();
        _openOverview = MenuItem(WindowsL10n.Tr("tray.open_overview"), () => ShowPanel(AppRoute.Overview));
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
            Icon = TrayIconFactory.Create(_trayStatus, _tokensIcon),
            Menu = _menu,
            IsVisible = true,
        };
        _tray.Clicked += (_, _) => TogglePanel();
        TrayIcon.SetIcons(Application.Current!, new TrayIcons { _tray });

        _services.Changed += UpdateTray;
        if (_updates is not null) _updates.Changed += UpdateRestartItem;
        UpdateTray();

        // 过了午夜「今天」从 0 开始：没有新数据也要重算 tooltip（睡眠唤醒后同样靠它补上）。
        _dayTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _dayTimer.Tick += (_, _) =>
        {
            if (DateTime.Today == _day) return;
            _day = DateTime.Today;
            UpdateTray();
        };
        _dayTimer.Start();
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

    /// <summary>每次报告 / 设置变化都更新 tooltip，状态或模式变了才换图标，语言变了更新右键菜单标题。</summary>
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
            var tokens = _services.Mode == MenuBarMode.Tokens;
            if (status != _trayStatus || tokens != _tokensIcon)
            {
                _trayStatus = status;
                _tokensIcon = tokens;
                _tray.Icon = TrayIconFactory.Create(status, tokens);
            }
        }
        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }

    private void UpdateMenuHeaders()
    {
        _openOverview.Header = WindowsL10n.Tr("tray.open_overview");
        _refreshNow.Header = L10n.Tr("menu.refresh_now");
        _openSettings.Header = L10n.Tr("menu.settings");
        _restartToUpdate.Header = WindowsL10n.Tr("update.restart_to_install");
        _quit.Header = L10n.Tr("menu.quit");
    }

    private void TogglePanel()
    {
        // 面板自己的文件选择框开着：收起的话对话框就没了主人，把对话框拉到前面就行。
        if (_panel is { IsHeldOpen: true })
        {
            _panel.BringForward();
            return;
        }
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

    /// <summary>把面板弹到设置的同步页（iCloud 登录回调到了）。</summary>
    public void ShowSyncSettings()
    {
        var route = AppRoute.Settings with { Anchor = SettingsTab.Sync.Anchor() };
        if (Dispatcher.UIThread.CheckAccess()) ShowPanelCore(route);
        else Dispatcher.UIThread.Post(() => ShowPanelCore(route));
    }

    private void ShowPanelCore(AppRoute? route = null)
    {
        if (_panel is null)
        {
            _panel = CreatePanel(route);
            _panel.Show();
            _panel.BringForward();
        }
        else
        {
            if (route is not null && _panel.Panel.Route != route) _panel.Panel.Navigate(route);
            _panel.PlaceAboveTray();
            // 收起过的面板重新弹出时，PanelView 换一个新的页面实例（Mac 的内容只在面板开着时存在）。
            _panel.Show();
            _panel.BringForward();
        }
        // 金额按现在重算一遍（Mac 打开面板时的 prepare）。
        UpdateTray();
        // Mac 的 MenuPanelView.onAppear → ReportStore.onPanelOpened()（缓存过旧或有待办刷新才刷）。
        // 可能跑 CLI：放后台，别让面板弹出来的第一帧卡住。
        Task.Run(_services.OnPanelOpened);
    }

    private PanelWindow CreatePanel(AppRoute? route = null)
    {
        var created = new PanelWindow(_services, route: route);
        created.Closed += (_, _) =>
        {
            if (ReferenceEquals(_panel, created)) _panel = null;
        };
        // 面板开着时每分钟走一次：金额的范围（今天 / 本周）跨天了，tooltip 也跟着变。
        created.Panel.ClockTicked += UpdateTray;
        return created;
    }

    /// <summary>启动的活儿干完后等这么久，再趁空闲准备面板：刚登录时别的程序也在抢着启动。</summary>
    private static readonly TimeSpan PrepareDelay = TimeSpan.FromSeconds(3);

    /// <summary>趁空闲先把面板建好（<see cref="PanelWindow.Prepare"/>），第一次点图标就不用等。用户已经点过就算了。</summary>
    public void PreparePanelWhenIdle() => DispatcherTimer.RunOnce(PreparePanel, PrepareDelay, DispatcherPriority.ApplicationIdle);

    private void PreparePanel()
    {
        if (_disposed || _panel is not null) return;
        PanelWindow? prepared = null;
        try
        {
            prepared = CreatePanel();
            prepared.Prepare();
            _panel = prepared;
        }
        catch (Exception e)
        {
            prepared?.Close();
            // 只是提前准备：没成就等用户点图标时照常建，真有问题那时再报。
            System.Diagnostics.Trace.WriteLine($"kanjo: preparing the panel failed: {e.Message}");
        }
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
        _dayTimer.Stop();
        _services.Changed -= UpdateTray;
        if (_updates is not null) _updates.Changed -= UpdateRestartItem;
        _tray.IsVisible = false;
        _tray.Dispose();
    }
}
