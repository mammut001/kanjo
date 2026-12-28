using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// 欢迎窗口的内容（Mac 的 <c>WelcomeView</c>）：托盘图标在哪、已有的用量、iPhone 版、登录时打开。
/// 报告或设置一变就整个重画，内容很少，没有要保留的状态。
/// </summary>
public sealed class WelcomeView : Border
{
    public const double ViewWidth = 460;

    private const double Inset = 18;

    private readonly AppServices _services;
    private readonly Action _onDone;

    public WelcomeView(AppServices services, Action onDone)
    {
        _services = services;
        _onDone = onDone;
        Width = ViewWidth;
        Padding = new Thickness(Inset);
        Rebuild();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _services.Changed += OnChanged;
        _services.CloudSync.Changed += OnChanged;
        Appearance.Changed += OnChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _services.Changed -= OnChanged;
        _services.CloudSync.Changed -= OnChanged;
        Appearance.Changed -= OnChanged;
    }

    private void OnChanged() => Dispatcher.UIThread.Post(Rebuild);

    /// <summary>
    /// 重画会换掉所有控件。键盘焦点要放回同一个：没有焦点时按 Enter 就是「完成」，会把窗口关掉。
    /// </summary>
    private void Rebuild()
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        var byKeyboard = focused is not null && ((IPseudoClasses)focused.Classes).Contains(":focus-visible");
        var index = byKeyboard ? SameKind(focused!).IndexOf(focused!) : -1;
        BuildContent();
        if (index >= 0) SameKind(focused!).ElementAtOrDefault(index)?.Focus(NavigationMethod.Tab);
    }

    private List<Control> SameKind(Control control) =>
        this.GetVisualDescendants().OfType<Control>().Where(c => c.GetType() == control.GetType()).ToList();

    private void BuildContent()
    {
        if (TopLevel.GetTopLevel(this) is Window window) window.Title = L10n.Tr("welcome.window_title");
        Background = Palette.PanelBackground;
        var column = Ui.V(14);
        column.Children.Add(Header());
        column.Children.Add(Chrome.Section(L10n.Tr("welcome.section.usage"), Usage()));
        // 没配 iCloud 的版本不能从这台电脑同步到 iPhone，整节不显示。
        if (_services.CloudSync.IsConfigured)
        {
            column.Children.Add(Chrome.Section(L10n.Tr("welcome.section.iphone"), IPhone()));
        }
        if (_services.LaunchAtLogin.IsAvailable)
        {
            column.Children.Add(SettingsPage.LaunchAtLoginRow(_services, Rebuild));
        }
        var done = Ui.ProminentButton(L10n.Tr("common.done"), _onDone);
        done.HorizontalAlignment = HorizontalAlignment.Right;
        column.Children.Add(done);
        Child = column;
    }

    private static Control Header()
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        if (ShareImageView.AppIcon() is { } icon)
        {
            var image = new Border
            {
                Child = new Image { Source = icon, Width = 48, Height = 48 },
                CornerRadius = new CornerRadius(11),
                ClipToBounds = true,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(image, L10n.Tr("welcome.icon_accessibility"));
            row.Children.Add(image);
        }
        var text = Ui.V(3);
        text.VerticalAlignment = VerticalAlignment.Center;
        text.Children.Add(Ui.Text(WindowsL10n.Tr("welcome.title"), 16, FontWeight.SemiBold, wrap: true));
        text.Children.Add(Ui.Text(WindowsL10n.Tr("welcome.subtitle"), 12, null, Palette.Secondary, wrap: true));
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }

    private Control Usage()
    {
        if (_services.Report is not { } report)
        {
            if (_services.Error is { } error)
            {
                return Widgets.StatusBlock(true,
                    [Ui.Text(error, 10.5, FontWeight.Medium, Palette.Bad, wrap: true, selectable: true)],
                    Icons.ErrorOctagon(10.5, Palette.Bad));
            }
            var loading = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                Margin = new Thickness(0, 8),
            };
            loading.Children.Add(new Spinner(16, Palette.Secondary)
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
            });
            var hint = Ui.Text(FirstScanHint.Explanation(), 11.5, null, Palette.Secondary, wrap: true);
            Grid.SetColumn(hint, 1);
            loading.Children.Add(hint);
            return loading;
        }

        var hidden = ProjectPrefs.Parse(_services.Settings.Str(SettingsKeys.HiddenProjects, ""));
        var visible = ProjectPrefs.Arrange(report.Projects.OrderByDescending(p => p.Cost).ToList(),
            p => p.Id, new HashSet<string>(), hidden).Visible;
        // 和 Mac 的 WelcomeView 一样，临时目录不画进拼图。
        var temporary = TemporaryProjects.Ids(report.Projects, new HashSet<string>());
        visible = visible.Where(p => !temporary.Contains(p.Id)).ToList();
        var hasTiles = visible.Any(p => p.Cost > 0);
        if (report.Totals.Cost <= 0 && !hasTiles)
        {
            var empty = Ui.Text(L10n.Tr("welcome.usage.empty"), 12, null, Palette.Secondary);
            empty.Margin = new Thickness(0, 4);
            return empty;
        }

        var box = Ui.V(8);
        var total = Ui.V(2);
        total.Children.Add(Ui.Text(L10n.Tr("overview.total_cost"), 11, null, Palette.Secondary));
        total.Children.Add(Widgets.HeroAmount(Fmt.Money(report.Totals.Cost, report.Currency), 28));
        box.Children.Add(total);
        if (hasTiles)
        {
            // 只看不点（Mac 的 allowsHitTesting(false)）。
            var mosaic = new MosaicView(visible, ViewWidth - 2 * (Inset + Metrics.RowInset), report.Currency)
            {
                IsHitTestVisible = false,
            };
            AutomationProperties.SetName(mosaic, L10n.Tr("welcome.usage.treemap_accessibility"));
            box.Children.Add(mosaic);
        }
        return box;
    }

    private Control IPhone()
    {
        var sync = _services.CloudSync;
        var left = Ui.V(6);
        left.VerticalAlignment = VerticalAlignment.Center;

        var enable = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var label = Ui.Text(L10n.Tr("settings.sync.enable"), 12, FontWeight.Medium, wrap: true);
        label.VerticalAlignment = VerticalAlignment.Center;
        enable.Children.Add(label);
        var toggle = Toggle.Make(sync.IsEnabled, _services.SetCloudSyncEnabled);
        AutomationProperties.SetName(toggle, L10n.Tr("settings.sync.enable"));
        Grid.SetColumn(toggle, 1);
        enable.Children.Add(toggle);
        left.Children.Add(enable);

        left.Children.Add(Ui.Text(L10n.Tr("welcome.iphone.privacy"), 11, null, Palette.Secondary, wrap: true));
        left.Children.Add(Ui.Text(SettingsPage.CloudStatusText(_services), 10.5, null,
            sync.Status.State == CloudSyncState.Failed ? Palette.Bad : Palette.Secondary, wrap: true));
        if (sync.IsEnabled && sync.CanSignIn)
        {
            // Mac 用系统的 iCloud 登录；这里要登录并核对账户，两步都在设置的同步页。
            left.Children.Add(Ui.StandardButton(WindowsL10n.Tr("settings.sync.sign_in"),
                () => _services.ShowSyncSettings(), compact: true));
        }

        var right = Ui.V(4);
        right.VerticalAlignment = VerticalAlignment.Center;
        var code = new AppStoreQrCode { HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(code, L10n.Tr("welcome.iphone.qr_accessibility"));
        right.Children.Add(code);
        var caption = Ui.Text(L10n.Tr("welcome.iphone.qr_caption"), 10, null, Palette.Secondary, wrap: true);
        caption.TextAlignment = TextAlignment.Center;
        caption.MaxWidth = AppStoreQrCode.Side;
        right.Children.Add(caption);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,14,Auto") };
        row.Children.Add(left);
        Grid.SetColumn(right, 2);
        row.Children.Add(right);
        return row;
    }
}

/// <summary>iPhone 版的 App Store 二维码：深浅色下都是白底黑块，扫码才认得出。</summary>
public sealed class AppStoreQrCode : Control
{
    /// <summary>一个点 3 DIP（整数，边缘才清楚），四周留 3 个点的白边。</summary>
    private const double Module = 3;

    private const double Quiet = 3 * Module;

    public static readonly double Side = WelcomeGate.IPhoneQrRows.Count * Module + 2 * Quiet;

    public AppStoreQrCode()
    {
        Width = Height = Side;
        // 缩放不是整数倍时，抗锯齿会在相邻的黑块之间留下亮缝。
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
    }

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Brushes.White, null, new Rect(0, 0, Side, Side), 6, 6);
        for (var y = 0; y < WelcomeGate.IPhoneQrRows.Count; y++)
        {
            var row = WelcomeGate.IPhoneQrRows[y];
            for (var x = 0; x < row.Length; x++)
            {
                if (row[x] != '#') continue;
                context.FillRectangle(Brushes.Black,
                    new Rect(Quiet + x * Module, Quiet + y * Module, Module, Module));
            }
        }
    }
}

/// <summary>欢迎窗口（Mac 的 <c>WelcomeWindowController</c>）：同时只开一个。</summary>
public sealed class WelcomeWindow : Window
{
    private static WelcomeWindow? _shared;

    private readonly ScrollViewer _scroll;

    public WelcomeWindow(AppServices services)
    {
        Title = L10n.Tr("welcome.window_title");
        Width = WelcomeView.ViewWidth;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = _scroll = new ScrollViewer { Content = new WelcomeView(services, Close) };
        Opened += (_, _) => KeepOnScreen();
        SizeChanged += (_, _) => KeepOnScreen();
    }

    /// <summary>
    /// 窗口按「正在读取」的高度居中，用量到了会往下长：底边越过工作区时重新居中，
    /// 屏幕实在放不下就滚动，「完成」按钮不会落到任务栏后面。
    /// </summary>
    private void KeepOnScreen()
    {
        if (!IsVisible || (Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen) return;
        var work = screen.WorkingArea;
        var titleBar = Math.Max(0, (FrameSize?.Height ?? ClientSize.Height) - ClientSize.Height);
        _scroll.MaxHeight = Math.Max(1, Math.Floor(work.Height / screen.Scaling - titleBar));
        var height = (int)Math.Ceiling((ClientSize.Height + titleBar) * screen.Scaling);
        if (Position.Y + height <= work.Bottom) return;
        Position = Position.WithY(work.Y + Math.Max(0, (work.Height - height) / 2));
    }

    /// <summary>打开（或把已经开着的提到前面）。</summary>
    public static void Show(AppServices services)
    {
        if (_shared is null)
        {
            _shared = new WelcomeWindow(services);
            _shared.Closed += (_, _) => _shared = null;
            _shared.Show();
        }
        if (_shared.WindowState == WindowState.Minimized) _shared.WindowState = WindowState.Normal;
        _shared.Activate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        Close();
    }
}
