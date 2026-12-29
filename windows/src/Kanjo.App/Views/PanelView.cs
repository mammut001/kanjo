using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// 面板外壳：360×620，圆角、无标题栏。内容区按路由切换，顶部可能有一条警告 / 错误横幅，
/// 底部一条玻璃条：刷新按钮 + 「Updated HH:MM」+ 右侧分享图 / 磁盘 / 设置 / 退出。
/// </summary>
public sealed class PanelView : Grid
{
    public const double PanelWidth = Metrics.PanelWidth;
    public const double PanelHeight = Metrics.PanelHeight;

    private readonly AppServices _services;
    private readonly Border _contentHost;
    // 底栏里的两个控件随外观重建（图标的取色是构造时的），所以不是 readonly。
    private Clickable _refreshButton = null!;
    private TextBlock _statusText = null!;
    private Clickable? _shareButton;
    private Clickable? _recapButton;
    private Panel? _shareGlyphs;
    private DispatcherTimer? _shareTimer;
    private int _shareEpoch;
    private readonly StackPanel _banners;
    private readonly Border _modeHeaderHost;
    private readonly HoverLayer _hover = new();
    private Border? _footer;
    // 底栏磁盘 / 设置按钮的圆：当前页的高亮随路由改。
    private Border? _diskCircle;
    private Border? _gearCircle;
    /// <summary>面板开着时每分钟走一次（Mac 的 <c>TimelineView(.periodic(by: 60))</c>）；收起时停。</summary>
    private DispatcherTimer? _clock;
    /// <summary>宿主窗口收起过：再弹出时要换新页面。</summary>
    private bool _wasHidden;
    private bool _pointerDown;

    /// <summary>分钟时钟走了一下（托盘据此更新 tooltip）。</summary>
    public event Action? ClockTicked;

    /// <summary>分钟时钟是不是在走（测试用）。</summary>
    public bool IsClockRunning => _clock is not null;

    public AppRoute Route { get; private set; }

    /// <summary>当前内容页实例（测试用来确认数据刷新没有把整页换掉）。</summary>
    public object? CurrentPage => _page;

    /// <summary>截图模式：内容不滚动、按整页高度展开。</summary>
    public bool SnapshotMode { get; }

    public PanelView(AppServices services, AppRoute route, bool snapshotMode = false)
    {
        _services = services;
        Route = route;
        SnapshotMode = snapshotMode;
        Width = PanelWidth;
        if (!snapshotMode) Height = PanelHeight;
        RowDefinitions = snapshotMode ? new RowDefinitions("Auto,Auto,Auto,Auto") : new RowDefinitions("Auto,Auto,*,Auto");
        ClipToBounds = !snapshotMode;
        Background = Palette.PanelBackground;

        _banners = Ui.V(6);
        _banners.Margin = new Thickness(10, 10, 10, 2);
        _banners.IsVisible = false;
        Grid.SetRow(_banners, 0);
        Children.Add(_banners);

        _modeHeaderHost = new Border
        {
            Background = Brushes.Transparent,
            IsVisible = false,
        };
        Grid.SetRow(_modeHeaderHost, 1);
        Children.Add(_modeHeaderHost);

        _contentHost = new Border
        {
            Background = Brushes.Transparent,
            ClipToBounds = true,
        };
        Grid.SetRow(_contentHost, 2);
        Children.Add(_contentHost);

        _footer = BuildFooter();
        Grid.SetRow(_footer, 3);
        Children.Add(_footer);

        Grid.SetRow(_hover, 0);
        Grid.SetRowSpan(_hover, 4);
        Children.Add(_hover);
        HoverLayer.Current = _hover;
        // 悬停卡：常规运行时开在面板旁边的弹出窗口里，截图只有一张图，画在面板里。
        _hover.InPanelOnly = snapshotMode;
        // 纯文字提示也走悬停层（卡片样式），系统 tooltip 在面板内不再弹出，两种浮层不会叠在一起。
        HoverLayer.SetHost(this, _hover);
        _hover.FooterHeight = () =>
            _footer is { } footer ? footer.Bounds.Height + footer.Margin.Top + footer.Margin.Bottom : 0;
        AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => _hover.Reposition());
        // 鼠标键按着的时候分钟时钟不重画（见 OnClockTick）。
        AddHandler(PointerPressedEvent, (_, _) => _pointerDown = true, RoutingStrategies.Tunnel,
            handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, _) => _pointerDown = false, RoutingStrategies.Tunnel,
            handledEventsToo: true);
        AttachedToVisualTree += (_, _) => WatchHost();

        _services.NavigateRequested += Navigate;
        // 换外观：代码里所有画笔都是构造时取值的（卡片底 / 文字 / 描边 / 禁用态），
        // 所以这里把整块面板重建一次，而不是指望它们自己跟着变。
        // 弱引用订阅：面板会被丢弃重建，静态事件不能让旧面板活着。
        Appearance.Watch(this, p => p.OnAppearanceChanged());
        // 磁盘扫描只改底栏，不走 Changed，否则总览 / 设置会被整页拆掉。
        _services.Disk.Changed += OnDiskChanged;
        DetachedFromVisualTree += (_, _) => Detach();
        Rebuild();
        _services.Changed += OnChanged;
        // 更新状态（检查中 / 下载进度 / 已下载）只重建顶部横幅，不重建整页：
        // 否则下载进度每跳一次，设置页的滚动位置就被清零。
        _services.UpdatesChanged += RebuildBannersThreadSafe;
        // Antigravity 账号切换（默认关闭）：进行状态变了只重画开着的那张额度卡。
        if (_services.AgySwitch is { } agySwitch)
        {
            agySwitch.Changed += OnAgySwitchChanged;
            _hover.CardClosed += OnHoverCardClosed;
        }
    }

    /// <summary>会显示账号切换的两张卡：概览的 Antigravity 额度卡、Agents 页的 Antigravity 详情卡。</summary>
    private static readonly string[] AgyCardIds =
    [
        RouteAnchors.QuotaPrefix + "antigravity",
        RouteAnchors.AgentsExpandedPrefix + "antigravity",
    ];

    // 排到下一轮再重画：状态多半是在卡片里某个按钮的点击处理中改的。
    private void OnAgySwitchChanged() =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            foreach (var id in AgyCardIds) _hover.RefreshCard(id);
        });

    private void OnHoverCardClosed(string id)
    {
        if (AgyCardIds.Contains(id)) _services.AgySwitch?.CardClosed();
    }

    /// <summary>更新状态变了：只重建横幅（切到 UI 线程，和 <see cref="OnChanged"/> 一样的规则）。</summary>
    private void RebuildBannersThreadSafe()
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            RebuildBanners();
            return;
        }
        Avalonia.Threading.Dispatcher.UIThread.Post(RebuildBanners);
    }

    /// <summary>外观切换后重建外壳 + 页面（色板已由 <see cref="Appearance"/> 切好）。</summary>
    internal void OnAppearanceChanged()
    {
        void Apply()
        {
            Background = Palette.PanelBackground;

            // 底栏自己的背景 / 描边 / 图标颜色也是构造时取的，跟着换一份。
            // 重建后要保证悬停层仍在最上面（它跨四行画悬停卡）。
            if (_footer is not null) Children.Remove(_footer);
            Children.Remove(_hover);
            _footer = BuildFooter();
            Grid.SetRow(_footer, 3);
            Children.Add(_footer);
            Children.Add(_hover);

            // 内容区里的页面同样是构造时取色，整页重画一次（能原地重画的保住展开 / 排序 / 表单）。
            _hover.Hide();
            if (_page is DiskPage disk && Route.Kind == AppRouteKind.Disk && !SnapshotMode)
            {
                disk.Rebuild();
                RebuildBanners();
                UpdateChrome();
                return;
            }
            if (!TryRefreshInPlace()) Rebuild();
        }

        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Apply();
        else Avalonia.Threading.Dispatcher.UIThread.Post(Apply);
    }

    private void OnChanged() => RefreshContent();

    /// <summary>
    /// 数据变了（报告 / 设置）但路由没变：页面原地更新，不换实例
    /// （展开的分区、排序、选中项、正在填的表单和滚动位置都在实例上）。
    /// 磁盘页不看用量报告，只更新横幅和底栏（选中项、清理预览、清理结果都在页面实例上）。
    /// </summary>
    public void RefreshContent()
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(RefreshContent);
            return;
        }
        // 收起着：看不见，弹出时反正按那时的数据整页重建（Reopen）。
        if (_wasHidden) return;
        if (!SnapshotMode && _page is DiskPage && Route.Kind == AppRouteKind.Disk)
        {
            RebuildBanners();
            UpdateChrome();
            return;
        }
        if (!TryRefreshInPlace()) Rebuild();
    }

    /// <summary>当前页面实例还代表得了这个路由时原地重画；否则返回 false（由调用方整页重建）。</summary>
    private bool TryRefreshInPlace()
    {
        if (SnapshotMode || _page is not IRefreshablePage page || _page.GetType() != PageTypeForRoute()) return false;
        RebuildBanners();
        RebuildModeHeader();
        if (!page.TryRefresh()) return false;
        UpdateChrome();
        UpdateShareButtons();
        return true;
    }

    /// <summary><see cref="BuildPage"/> 现在会建出哪种页面。</summary>
    private System.Type? PageTypeForRoute() => Route.Kind switch
    {
        AppRouteKind.Settings => typeof(SettingsPage),
        AppRouteKind.Project => _services.Report is null ? typeof(OverviewPage) : typeof(ProjectDetailPage),
        AppRouteKind.Bucket =>_services.Report is null ? typeof(OverviewPage) : typeof(BucketDetailPage),
        AppRouteKind.Agents => _services.Report is null ? typeof(OverviewPage) : typeof(AgentsPage),
        AppRouteKind.Disk or AppRouteKind.Loading => null,
        _ => ShouldShowAgents() ? typeof(AgentsPage) : typeof(OverviewPage),
    };

    public void Navigate(AppRoute route)
    {
        // 收起着的时候换页（托盘菜单的「设置」）：这里就当重新弹出处理，弹出时不用再建一次。
        if (_wasHidden)
        {
            _wasHidden = false;
            _services.ResetPageState();
        }
        // 换页总是从顶部开始，返回总览也一样（Mac 同样）。
        Route = route;
        _hover.Hide();
        // 换页不做动画（和 Mac 一样）。
        Rebuild();
    }

    /// <summary>下一次重建要不要淡入：只有点顶部 Projects | Agents 切换时（Mac 的 0.15s easeOut）。</summary>
    private bool _fadeNextRebuild;

    public void Rebuild()
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild);
            return;
        }

        RebuildBanners();
        RebuildModeHeader();
        HoverLayer.PinnedId = Route.Anchor;

        var fade = _fadeNextRebuild;
        _fadeNextRebuild = false;
        var content = BuildContent();
        _contentHost.Child = null;
        _contentHost.Child = content;
        if (fade) Motion.FadeIn(content);

        UpdateChrome();

        // 底栏不随路由重建，分享按钮的显隐在这里切（总览 / Agent，且已经有报告）。
        UpdateShareButtons();

        // 固定悬停卡（截图用）：内容建好后按 id 显示。
        if (HoverLayer.PinnedId is { } pinned && pinned.Contains(":hover:", StringComparison.Ordinal))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                UpdateLayout();
                _hover.ShowRegistered(pinned);
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    private Control BuildContent()
    {
        var content = BuildPage();
        _page = content;
        // 截图模式：滚动页交出内部内容，按整页高度渲染（和 Mac 的 TALL 截图一致）。
        if (SnapshotMode && content is ISnapshotPage snapshotPage) return snapshotPage.SnapshotBody;
        return content;
    }

    private Control BuildPage()
    {
        switch (Route.Kind)
        {
            case AppRouteKind.Loading:
                return new LoadingPage(Route.LoadingSeconds);
            case AppRouteKind.Disk:
                return new DiskPage(_services, expandAll: Route.Anchor == RouteAnchors.DiskExpanded,
                    snapshot: SnapshotMode,
                    onBack: () => Navigate(AppRoute.Overview),
                    onSettings: () => Navigate(AppRoute.Settings));
            case AppRouteKind.Settings:
                return new SettingsPage(_services, Route.Anchor, Route.EditingAgent, snapshot: SnapshotMode,
                    onBack: () =>
                    {
                        _services.ApplySettings();
                        Navigate(AppRoute.Overview);
                    });
            case AppRouteKind.Project:
                // 还没有报告时和 Mac 一样显示加载 / 错误页，而不是「项目不存在」。
                if (_services.Report is null) return new OverviewPage(_services, Route.Anchor, SnapshotMode);
                if (_services.Report.Projects.FirstOrDefault(p => p.Id == Route.ProjectId) is { } project)
                {
                    return new ProjectDetailPage(_services, project, Route.ProjectIndex, Route.Anchor,
                        () => Navigate(AppRoute.Overview), snapshot: SnapshotMode,
                        openLocations: Route.Anchor == RouteAnchors.ProjectLocationsOpen);
                }
                return MissingPage(L10n.Tr("menu.project_missing"));
            case AppRouteKind.Bucket:
                if (_services.Report is { } report)
                {
                    return new BucketDetailPage(_services, Route.Bucket ?? "unattributed", report,
                        () => Navigate(AppRoute.Overview), snapshot: SnapshotMode);
                }
                return new OverviewPage(_services, Route.Anchor, SnapshotMode);
            case AppRouteKind.Agents:
                return _services.Report is null
                    ? new OverviewPage(_services, Route.Anchor, SnapshotMode)
                    : new AgentsPage(_services, Route.Anchor, SnapshotMode);
            default:
                return ShouldShowAgents()
                    ? new AgentsPage(_services, Route.Anchor, SnapshotMode)
                    : new OverviewPage(_services, Route.Anchor, SnapshotMode);
        }
    }

    private bool IsRootUsageView =>
        _services.Report is not null &&
        Route.Kind is AppRouteKind.Overview or AppRouteKind.Agents;

    private bool ShouldShowAgents()
    {
        if (_services.Report is null) return false;
        if (Route.Kind == AppRouteKind.Agents) return true;
        return Route.Kind == AppRouteKind.Overview &&
               !RouteAnchors.IsExplicitOverviewAnchor(Route.Anchor) &&
               _services.PanelViewMode == PanelViewMode.Agents;
    }

    private void RebuildModeHeader()
    {
        if (!IsRootUsageView)
        {
            _modeHeaderHost.Child = null;
            _modeHeaderHost.IsVisible = false;
            return;
        }
        var selected = ShouldShowAgents() ? PanelViewMode.Agents : PanelViewMode.Projects;
        var focus = KeyboardFocus.Capture(_modeHeaderHost);
        _modeHeaderHost.Child = BuildPanelModeHeader(selected);
        _modeHeaderHost.IsVisible = true;
        focus?.Restore(_modeHeaderHost);
    }

    /// <summary>顶部 Projects | Agents 分段切换器（对应 Mac <c>MenuPanelView.panelModeHeader</c>）。</summary>
    private Control BuildPanelModeHeader(PanelViewMode selected)
    {
        // 和 Mac 一样的小胶囊：10pt，选中项只是一层 13% 的前景色，外圈 6%，没有描边和强调色。
        var row = Ui.H(0);
        foreach (var mode in PanelViewModes.All)
        {
            var captured = mode;
            var active = mode == selected;
            var label = Ui.Text(
                mode.Label(),
                10,
                active ? FontWeight.SemiBold : FontWeight.Normal,
                active ? Palette.Foreground : Palette.Secondary,
                maxLines: 1);
            label.TextAlignment = TextAlignment.Center;
            label.VerticalAlignment = VerticalAlignment.Center;

            var chip = new Border
            {
                Child = label,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 3, 8, 3),
                Background = active ? Palette.Tint(0.13) : Brushes.Transparent,
            };
            var button = new Clickable(chip, () => SelectPanelViewMode(captured), radius: 10, hoverFill: false)
            {
                Selected = active,
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.Children.Add(button);
        }

        var pill = new Border
        {
            Child = row,
            Padding = new Thickness(2),
            CornerRadius = new CornerRadius(12),
            Background = Palette.Tint(0.06),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(pill, L10n.Tr("view_mode.toggle_help"));

        return new Border
        {
            Child = pill,
            Padding = new Thickness(Metrics.ListInset, 10, Metrics.ListInset, 2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
    }

    private void SelectPanelViewMode(PanelViewMode mode)
    {
        _fadeNextRebuild = mode != (ShouldShowAgents() ? PanelViewMode.Agents : PanelViewMode.Projects);
        if (mode == PanelViewMode.Projects && Route.Kind == AppRouteKind.Agents)
        {
            _services.Settings.PanelViewMode = mode;
            Navigate(AppRoute.Overview);
            return;
        }
        if (mode == PanelViewMode.Agents && Route.Kind == AppRouteKind.Overview &&
            RouteAnchors.IsExplicitOverviewAnchor(Route.Anchor))
        {
            _services.Settings.PanelViewMode = mode;
            Navigate(AppRoute.Agents);
            return;
        }
        _services.SetPanelViewMode(mode);
    }

    /// <summary>Mac 的 <c>missing</c>：一列居中，贴着内容区顶部，没有额外留白。</summary>
    private Control MissingPage(string text)
    {
        var box = Ui.V(8);
        var message = Ui.Text(text, 12, null, Palette.Secondary, wrap: true);
        message.HorizontalAlignment = HorizontalAlignment.Center;
        message.TextAlignment = TextAlignment.Center;
        box.Children.Add(message);
        var back = Widgets.BackButton(L10n.Tr("menu.back_to_overview"), () => Navigate(AppRoute.Overview));
        back.HorizontalAlignment = HorizontalAlignment.Center;
        // 默认内边距左 0 右 6，居中时会偏左：两边给一样的。
        if (back is Clickable button) button.Padding = new Thickness(3);
        box.Children.Add(back);
        return box;
    }

    private void RebuildBanners()
    {
        _banners.Children.Clear();
        _banners.IsVisible = false;
        if (Route.Kind is AppRouteKind.Loading) return;

        var list = new List<Control>();
        // 更新横幅在最上面：用户一打开面板就能看到「重启即可更新」。
        var updates = _services.Updates;
        if (UpdateBanner.ShouldShow(updates.Status, updates.DismissedVersion))
        {
            list.Add(UpdateBannerView.Make(updates, RestartToUpdate, updates.DismissBanner));
        }
        if (_services.Report is { } report && report.IsNewerSchema)
        {
            list.Add(Widgets.StatusBlock(false,
            [
                Ui.Text(L10n.TrL(null, "menu.schema_warning", report.SchemaVersion,
                    Contract.SupportedSchemaVersion), 10.5, FontWeight.Medium, Palette.WarnInk, wrap: true),
            ], Icons.WarnTriangle(10.5, Palette.WarnInk)));
        }
        if (_services.Report is not null && _services.Error is { } error)
        {
            list.Add(Widgets.StatusBlock(true,
            [
                Ui.Text(L10n.Tr("menu.refresh_failed_banner"), 10.5, FontWeight.SemiBold, Palette.Bad),
                Ui.Text(error, 10.5, FontWeight.Medium, Palette.Bad, wrap: true, selectable: true),
            ], Icons.ErrorOctagon(10.5, Palette.Bad)));
        }
        if (list.Count == 0) return;
        foreach (var control in list) _banners.Children.Add(control);
        _banners.IsVisible = true;
    }

    /// <summary>横幅里的「Restart to update」：走和托盘菜单同一条 <see cref="UpdateService.RestartToUpdate"/>。</summary>
    private void RestartToUpdate() => _services.Updates.RestartToUpdate();

    /// <summary>
    /// 底栏（Mac <c>MenuPanelView.footer</c>）：内缩的圆角条，左边刷新 / 分享图（只在总览和 Agent 页）/ 状态文字，
    /// 右边磁盘 / 设置 / 退出。Mac 26 的玻璃材质在 Windows 上做不了，用它的回退底色。
    /// </summary>
    private Border BuildFooter()
    {
        // 外观重建会换掉按钮宿主。停掉上一轮的勾，避免把勾画进新的底栏。
        _shareEpoch++;
        _shareTimer?.Stop();
        _shareTimer = null;

        var bar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto,Auto,Auto"),
            ColumnSpacing = 2,
        };

        // 底栏的图标 / 文字都按当前外观取色，所以每次构建都重新造（外观切换时会重建底栏）。
        _refreshButton = FooterButton(Icons.Refresh(13, Palette.Secondary), () =>
        {
            // 刷新可能跑 CLI（几秒），放后台线程；用户主动刷新（取消待触发的防抖任务）。
            // 刷新自己会发 Changed / Disk.Changed，这里不再额外通知，否则整页多重建一次。
            Task.Run(() =>
            {
                if (Route.Kind == AppRouteKind.Disk) _services.Disk.Refresh(rescan: true);
                else _services.RequestUserRefresh();
            });
        }, L10n.Tr("menu.refresh_now"), active: false, column: 0);
        bar.Children.Add(_refreshButton);

        _shareGlyphs = new Panel { Width = 26, Height = 26 };
        SetShareGlyph(false);
        _shareButton = FooterButton(_shareGlyphs, CopyUsageImage, L10n.Tr("menu.copy_usage_image"), active: false,
            column: 1);
        _shareButton.IsVisible = ShareButtonVisible();
        bar.Children.Add(_shareButton);

        // 年度账单（Mac 底栏的「chart.bar.doc.horizontal」）：和复制图片同一组，没有报告时不可点。
        _recapButton = FooterButton(Icons.Recap(13, Palette.Secondary), () => RecapWindow.Show(_services),
            L10n.Tr("menu.recap"), active: false, column: 2);
        UpdateShareButtons();
        bar.Children.Add(_recapButton);

        _statusText = Ui.Text("", 11, null, Palette.Secondary, maxLines: 1);
        _statusText.VerticalAlignment = VerticalAlignment.Center;
        _statusText.TextTrimming = TextTrimming.CharacterEllipsis;
        _statusText.Margin = new Thickness(2, 0, 4, 0);
        _statusText.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(_statusText, 3);
        bar.Children.Add(_statusText);

        var disk = Route.Kind == AppRouteKind.Disk;
        var settings = Route.Kind == AppRouteKind.Settings;
        var diskButton = FooterButton(Icons.Disk(13, disk ? Palette.Link : Palette.Secondary),
            ToggleDisk, L10n.Tr("menu.disk"), disk, 4);
        var gearButton = FooterButton(Icons.Gear(13, settings ? Palette.Link : Palette.Secondary),
            ToggleSettings, L10n.Tr("menu.settings"), settings, 5);
        _diskCircle = (Border)diskButton.Child!;
        _diskCircle.Tag = disk;
        _gearCircle = (Border)gearButton.Child!;
        _gearCircle.Tag = settings;
        bar.Children.Add(diskButton);
        bar.Children.Add(gearButton);
        bar.Children.Add(FooterButton(Icons.Power(13, Palette.Secondary), Quit, L10n.Tr("menu.quit"), false, 6));

        return new Border
        {
            Child = bar,
            Background = Palette.GroupFill,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(5, 3, 5, 3),
            Margin = new Thickness(8, 4, 8, 8),
        };
    }

    /// <summary>Mac 的 <c>IconButtonStyle</c>：26×26 的圆，选中时带一层淡底。</summary>
    private static Clickable FooterButton(Control glyph, Action onClick, string tip, bool active, int column)
    {
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var tint = Palette.Tint(0.07);
        var circle = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = active ? tint : Brushes.Transparent,
            Child = glyph,
        };
        var button = new Clickable(circle, onClick, tip, radius: 13)
        {
            VerticalAlignment = VerticalAlignment.Center,
            HoverBrush = tint,
            PressedBrush = Palette.Tint(0.12),
        };
        Grid.SetColumn(button, column);
        return button;
    }

    /// <summary>磁盘 / 设置按钮跟着当前页高亮（Mac 的 <c>IconButtonStyle(active:)</c>）。</summary>
    private static void SetFooterActive(Border? circle, bool active, Func<IBrush, Control> icon)
    {
        // 状态没变就不动：按下到松开之间把图标换掉会丢掉这次点击。
        if (circle is null || (circle.Tag is bool current && current == active)) return;
        circle.Tag = active;
        circle.Background = active ? Palette.Tint(0.07) : Brushes.Transparent;
        var glyph = icon(active ? Palette.Link : Palette.Secondary);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        circle.Child = glyph;
    }

    /// <summary>只在总览和 Agent 页出现（和 Mac 底栏一样）。</summary>
    private bool ShareButtonVisible() => Route.Kind is AppRouteKind.Overview or AppRouteKind.Agents;

    /// <summary>复制图片 / 年度账单两个按钮的显隐（总览和 Agent 页）；年度账单还要求已经有报告。</summary>
    private void UpdateShareButtons()
    {
        if (_shareButton is not null) _shareButton.IsVisible = ShareButtonVisible();
        if (_recapButton is not null)
        {
            _recapButton.IsVisible = ShareButtonVisible();
            _recapButton.IsEnabled = _services.Report is not null;
        }
    }

    /// <summary>用当前时间范围和隐藏项目出一张分享图，放上剪贴板。成功后勾停留约 1.6 秒。</summary>
    private void CopyUsageImage()
    {
        if (_services.Report is not { } report) return;
        ShareRender? image;
        try
        {
            // 临时目录和总览一样不当项目列出；总额不变。
            var pinned = ProjectPrefs.Parse(_services.Settings.Str(SettingsKeys.PinnedProjects, ""));
            var unlisted = ProjectPrefs.Parse(_services.Settings.Str(SettingsKeys.HiddenProjects, ""));
            unlisted.UnionWith(TemporaryProjects.Ids(report.Projects, pinned));
            var summary = ShareSummary.Build(
                report,
                _services.Settings.GetString(SettingsKeys.TimeRange),
                _services.Now,
                unlisted);
            image = ShareImageRunner.Render(summary);
        }
        catch (Exception e)
        {
            Trace.WriteLine($"kanjo: share image failed: {e.Message}");
            return;
        }

        var owner = TopLevel.GetTopLevel(this)?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (image is null || !ShareClipboard.TrySetPng(image.Png, image.Width, image.Height, image.Bgra, owner)) return;

        var epoch = _shareEpoch;
        SetShareGlyph(true);
        _shareTimer?.Stop();
        _shareTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _shareTimer.Tick += (_, _) =>
        {
            _shareTimer?.Stop();
            if (epoch != _shareEpoch) return;
            SetShareGlyph(false);
        };
        _shareTimer.Start();
    }

    private void SetShareGlyph(bool copied)
    {
        if (_shareGlyphs is null) return;
        _shareGlyphs.Children.Clear();
        var glyph = copied ? Icons.Check(13, Palette.Secondary) : Icons.Photo(13, Palette.Secondary);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        _shareGlyphs.Children.Add(glyph);
    }

    /// <summary>磁盘图标：从磁盘页回到总览，其它情况进磁盘页（设置页切走时先应用设置）。</summary>
    private void ToggleDisk()
    {
        var wasSettings = Route.Kind == AppRouteKind.Settings;
        Navigate(Route.Kind == AppRouteKind.Disk ? AppRoute.Overview : AppRoute.Disk);
        if (wasSettings) _services.ApplySettings();
    }

    /// <summary>设置图标：在设置页时回到总览并应用设置，其它情况进设置页。</summary>
    private void ToggleSettings()
    {
        var goingBack = Route.Kind == AppRouteKind.Settings;
        Navigate(goingBack ? AppRoute.Overview : AppRoute.Settings);
        if (goingBack) _services.ApplySettings();
    }

    private static void Quit()
    {
        if (Application.Current?.ApplicationLifetime
            is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
        else
        {
            Environment.Exit(0);
        }
    }

    /// <summary>面板离开视觉树：退订全部事件，关掉的窗口不能再被刷新拽起来重建。</summary>
    private TopLevel? _watchedHost;

    /// <summary>
    /// 盯着宿主窗口：Esc 先关悬停卡；窗口收起 / 失焦时卡片（独立的弹出窗口）跟着关掉；
    /// 收起后重新弹出时换新页面，开着时走分钟时钟。
    /// </summary>
    private void WatchHost()
    {
        UnwatchHost();
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        _watchedHost = top;
        // 隧道阶段：抢在页面自己的 Esc（收起展开行、关说明卡）之前。
        top.AddHandler(KeyDownEvent, OnHostKeyDown, RoutingStrategies.Tunnel);
        if (top is Window window)
        {
            window.PropertyChanged += OnHostPropertyChanged;
            window.Deactivated += OnHostDeactivated;
            if (window.IsVisible) StartClock();
        }
    }

    private void UnwatchHost()
    {
        StopClock();
        if (_watchedHost is not { } top) return;
        _watchedHost = null;
        top.RemoveHandler(KeyDownEvent, OnHostKeyDown);
        if (top is Window window)
        {
            window.PropertyChanged -= OnHostPropertyChanged;
            window.Deactivated -= OnHostDeactivated;
        }
    }

    private void OnHostKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _hover.ShownId is null) return;
        _hover.Dismiss();
        e.Handled = true;
    }

    private void OnHostPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty) return;
        if (e.NewValue is false)
        {
            _hover.Dismiss();
            StopClock();
            _pointerDown = false;
            _wasHidden = true;
            return;
        }
        if (_wasHidden) Reopen();
        StartClock();
    }

    private void OnHostDeactivated(object? sender, EventArgs e) => _hover.Dismiss();

    /// <summary>
    /// 面板收起后重新弹出。Mac 的内容只在面板开着时存在（MenuPanelView 的 <c>panelVisible</c>），
    /// 子视图的 <c>@State</c> 一收起就丢，只留下路由、锚点和正在编辑的 agent：这里按路由换一个新页面 ——
    /// 回到顶部、展开的段收起、排序和勾选复位、设置页回到路由对应的分页，倒计时 / 今天 / 本周也按现在重算。
    /// 磁盘清理（含 dry-run）还在跑时磁盘页留着：结果不能丢，也不能让人再开第二个。
    /// </summary>
    private void Reopen()
    {
        _wasHidden = false;
        _hover.Hide();
        _services.ResetPageState();
        if (_page is DiskPage && Route.Kind == AppRouteKind.Disk && _services.IsDiskCleanRunning)
        {
            // 页面不换，只做 Mac onAppear 里那次「过期就重扫」。
            RefreshContent();
            var disk = _services.Disk;
            if (!disk.IsLoading && ((!disk.HasReport && disk.Error is null) || disk.IsStale())) disk.Refresh();
            return;
        }
        // 先摘旧页：焦点还在输入框里的话这时提交，新页面才读得到。
        _contentHost.Child = null;
        Rebuild();
    }

    /// <summary>还没弹出过、但已经提前建好的面板：和收起过的一样，弹出时换一个新页面，在那之前不重画。</summary>
    public void TreatAsHidden() => _wasHidden = true;

    private void StartClock()
    {
        if (SnapshotMode || _clock is not null) return;
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _clock.Tick += (_, _) => OnClockTick();
        _clock.Start();
    }

    private void StopClock()
    {
        _clock?.Stop();
        _clock = null;
    }

    /// <summary>
    /// 一分钟到了：总览和 Agent 页按现在重画（额度倒计时、续费说明、今天 / 本周的范围），
    /// 页面实例、展开状态和滚动位置不动。和 Mac 一样，别的页不走时钟。
    /// </summary>
    public void OnClockTick()
    {
        ClockTicked?.Invoke();
        if (Route.Kind is not (AppRouteKind.Overview or AppRouteKind.Agents) || _services.Report is null) return;
        if (IsInteracting()) return;
        RefreshContent();
    }

    /// <summary>
    /// 用户手上正有动作：重画会把按着的行、拖着的行、开着的菜单拆掉，这一次跳过；指针在详情卡里时
    /// 也跳过（卡里的滚动和按钮）。别的开着的悬停卡会接到重画后的新行上。
    /// </summary>
    private bool IsInteracting() =>
        _pointerDown || DropTarget.DraggingId is not null || _hover.IsPointerInCard ||
        _contentHost.GetVisualDescendants().OfType<Control>().Any(c =>
            c.ContextMenu is { IsOpen: true } || c.ContextFlyout is { IsOpen: true } ||
            c is Popup { IsOpen: true } || c is ComboBox { IsDropDownOpen: true });

    private void Detach()
    {
        UnwatchHost();
        Appearance.Unwatch(this);
        _services.Changed -= OnChanged;
        _services.UpdatesChanged -= RebuildBannersThreadSafe;
        _services.NavigateRequested -= Navigate;
        _services.Disk.Changed -= OnDiskChanged;
        _shareEpoch++;
        _shareTimer?.Stop();
        _shareTimer = null;
        _hover.Hide();
        if (_services.AgySwitch is { } agySwitch) agySwitch.Changed -= OnAgySwitchChanged;
        if (ReferenceEquals(HoverLayer.Current, _hover)) HoverLayer.Current = null;
    }

    /// <summary>磁盘扫描只改底栏（按钮透明度、状态文字），不重建内容页。</summary>
    private void OnDiskChanged()
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(UpdateChrome);
            return;
        }
        UpdateChrome();
    }

    /// <summary>
    /// 状态文字：上次刷新的时刻（不是现在的时钟）；--snapshot 时固定在报告时间（截图可复现，见 README）。
    /// 刷新按钮只看当前页面自己的加载状态（Mac 的 <c>.disabled(route == .disk ? disk.isLoading : store.isLoading)</c>）。
    /// </summary>
    private void UpdateChrome()
    {
        var disk = Route.Kind == AppRouteKind.Disk;
        var loading = disk ? _services.Disk.IsLoading : _services.IsLoading;
        _refreshButton.IsEnabled = !loading;
        _refreshButton.Opacity = loading ? 0.45 : 1;
        SetFooterActive(_diskCircle, disk, brush => Icons.Disk(13, brush));
        SetFooterActive(_gearCircle, Route.Kind == AppRouteKind.Settings, brush => Icons.Gear(13, brush));

        if (disk)
        {
            _statusText.Text = RefreshStatus(_services.Disk.IsLoading, _services.Disk.LastRefresh);
            ToolTip.SetTip(_statusText, _services.Disk.SourceDescription);
            return;
        }
        _statusText.Text = _services.IsStaleReport && _services.Report is { } report
            ? StaleReportText.FooterStatus(_services.StaleReportGeneratedAt, RangeEngine.TimezoneOf(report),
                _services.IsLoading, _services.Now, L10n.CurrentLanguage)
            : RefreshStatus(_services.IsLoading, _services.LastRefresh);
        ToolTip.SetTip(_statusText, _services.DescribeSource());
    }

    private string RefreshStatus(bool loading, DateTimeOffset? lastRefresh) =>
        loading ? L10n.Tr("menu.refreshing")
        : ShortDate.UpdatedAt(lastRefresh, _services.Now, SnapshotMode) is { } at
            ? L10n.TrL(null, "menu.updated_at", ShortDate.Clock(at))
            : L10n.Tr("menu.not_refreshed_yet");

    /// <summary>截图用：内容建好后不依赖事件，直接重排并定位固定悬停卡。</summary>
    public void PrepareSnapshot(string? anchor)
    {
        HoverLayer.PinnedId = anchor;
        UpdateLayout();
        _contentHost.UpdateLayout();
        if (anchor is null) return;
        PinHover(anchor);
        UpdateLayout();
        _hover.UpdateLayout();
    }

    /// <summary>当前面板的悬停层（截图 / 测试用）。</summary>
    public HoverLayer Hover => _hover;

    /// <summary>当前的磁盘页（键盘 Esc / Enter 转发用）。</summary>
    public DiskPage? FindDiskPage() => _contentHost.Child as DiskPage;

    /// <summary>把 `--route` 里的固定悬停卡显示出来（截图用）。</summary>
    public void PinHover(string anchor)
    {
        HoverLayer.PinnedId = anchor;
        _contentHost.UpdateLayout();
        UpdateLayout();
        if (_page is ProjectDetailPage project)
        {
            project.PinHover(anchor);
            return;
        }
        _hover.ShowRegistered(anchor);
    }

    private object? _page;
}
