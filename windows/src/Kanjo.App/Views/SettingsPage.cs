using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// 设置页，版式照 Mac：固定页头（返回 + 标题 + 四个分页），内容在下面滚动。
/// 每个分页里是若干分组，每个分组标题下是若干张卡片，每张卡片是一行设置。
///
/// 分页与顺序和 Mac 版逐条对应：General（外观 / 托盘 / Projects / Updates）、
/// Subscriptions（订阅 / 额度重置）、Sync（iCloud 说明 / Family usage / Publish）、Data（刷新 / 数据源）。
/// 所有写配置的动作仍然走 CLI（ConfigDataSource），文件 / 目录选择走 Avalonia StorageProvider。
///
/// 订阅分页只列有订阅 / 额度信息的 agent（每个默认折叠），其余的收在「Add subscription」菜单里。
/// </summary>
public sealed partial class SettingsPage : Grid, IRefreshablePage
{
    /// <summary>构造次数。家庭上报 / 发布进度只该刷新这一页，不该换掉整个面板。</summary>
    public static int ConstructionCount;

    private readonly AppServices _services;
    private readonly string? _editingAgent;
    private readonly bool _snapshot;
    private readonly Action _onBack;

    private readonly StackPanel _root = new()
    {
        Orientation = Orientation.Vertical,
        Spacing = Metrics.SectionSpacing,
    };

    private readonly ScrollPage _scroll;
    private readonly Border _headerHost = new();
    private readonly string? _routedAgent;

    // 页面内的展开状态：刷新和切换分页都不该把它们收起来。
    private bool _showQuotaSettings;
    private bool? _showCliOptions;
    private string? _addingSubscriptionAgent;
    private SettingsTab? _builtTab;
    private string? _familyScopeError;
    private readonly object _wslWriteLock = new();
    private bool? _pendingWsl;
    private string? _wslError;
    private int _wslWrites;
    private PendingSince? _pendingSince;
    /// <summary>还没跑完的 <c>family.since</c> 写入数（只在 UI 线程上改）。</summary>
    private int _familySinceWrites;

    /// <summary>正在写入的 <c>family.since</c>（null 值 = 正在清除）。</summary>
    private sealed record PendingSince(string? Value);

    private bool _gitMissingError;
    private bool _familyAdvanced;
    private bool _editingCustomFamilyAgents;
    private HashSet<string> _selectedCustomFamilyAgents = new(StringComparer.Ordinal);
    private bool _showAllCustomAgents;
    private FamilyScopeChoice? _pendingFamilyScopeChoice;
    private readonly object _familyAgentsWriteLock = new();
    private bool _hasPendingFamilyAgentsWrite;
    private string? _pendingFamilyAgentsArg;
    private bool _writingFamilyAgents;
    private bool _detached;

    public SettingsPage(AppServices services, string? anchor, string? editingAgent, bool snapshot, Action onBack)
    {
        ConstructionCount++;
        _services = services;
        _editingAgent = editingAgent;
        _snapshot = snapshot;
        _onBack = onBack;
        _routedAgent = anchor is null ? null : SubscriptionSettingsRoute.Parse(anchor)?.Agent;
        Tab = SettingsTabs.Initial(anchor, editingAgent);

        RowDefinitions = new RowDefinitions("Auto,*");
        _scroll = new ScrollPage(snapshot) { Content = _root };
        Grid.SetRow(_scroll, 1);
        Children.Add(_headerHost);
        Children.Add(_scroll);
        // 令牌弹出框的覆盖层：盖住整页，点卡片以外的地方就关掉。
        Grid.SetRowSpan(_popover, 2);
        _popover.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            CloseTokenPrompt();
        };
        Children.Add(_popover);
        Rebuild();
        // 已知档位表要起 CLI（几十到几百毫秒），放后台预热，回来后重建订阅行让编辑表单用上真实档位。
        // 截图 / 测试模式不起进程。
        if (!_services.SnapshotMode)
        {
            _services.Config.BeginLoadKnownPlans(() =>
            {
                if (_detached) return;
                foreach (var row in _subscriptionRows.Values) row.PlansLoaded();
            });
        }
        _services.Family.Activity.Changed += OnExternalChange;
        _services.Publish.Activity.Changed += OnExternalChange;
        // 更新状态（检查中 / 下载进度 / 已下载）只重建这一页：按钮标题和说明都随状态变。
        _services.UpdatesChanged += OnExternalChange;
        var cloudSync = _services.CloudSync;
        var cloudSignIn = _services.CloudSignIn;
        cloudSync.Changed += OnCloudChange;
        cloudSignIn.Changed += OnCloudChange;
        DetachedFromVisualTree += (_, _) =>
        {
            _detached = true;
            _services.Family.Activity.Changed -= OnExternalChange;
            _services.Publish.Activity.Changed -= OnExternalChange;
            _services.UpdatesChanged -= OnExternalChange;
            cloudSync.Changed -= OnCloudChange;
            cloudSignIn.Changed -= OnCloudChange;
        };

        if (SettingsTabs.ShouldScroll(Tab, anchor)) ScrollToAnchorOnce(anchor!);
    }

    /// <summary>从订阅价值卡跳进来时滚到那一行（只在页面第一次排版之后滚一次）。</summary>
    private void ScrollToAnchorOnce(string anchor)
    {
        void Attached(object? sender, VisualTreeAttachmentEventArgs e)
        {
            AttachedToVisualTree -= Attached;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => ScrollToAnchor(anchor),
                Avalonia.Threading.DispatcherPriority.Loaded);
        }

        AttachedToVisualTree += Attached;
    }

    private void ScrollToAnchor(string anchor)
    {
        if (_detached) return;
        UpdateLayout();
        var end = Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height);
        if (anchor == RouteAnchors.SettingsBottom)
        {
            // 「额度重置」是这一页最后一节：它的下缘对齐视口下缘就是滚到底。
            _scroll.ScrollTo(end);
        }
        else if (_routedAgent is { } agent && _subscriptionRows.TryGetValue(agent, out var row) &&
                 row.TranslatePoint(new Point(0, 0), _root) is { } p)
        {
            _scroll.ScrollTo(Math.Max(0, p.Y));
        }
    }

    private readonly Dictionary<string, SubscriptionSettingsRow> _subscriptionRows = new(StringComparer.Ordinal);

    // 订阅行 / 额度行按 agent 留着复用：打开着的编辑表单、敲了一半的套餐和月费、
    // 选好还没 Apply 的星期和时刻都在行实例上，一次刷新不能把它们清掉。
    private readonly Dictionary<string, SubscriptionSettingsRow> _subscriptionCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, QuotaResetRow> _quotaCache = new(StringComparer.Ordinal);

    /// <summary>正在拆装控件树：这时冒出来的 LostFocus 不是用户离开输入框，不能提交。</summary>
    private bool _rebuilding;

    private bool _rebuildDeferred;

    /// <summary>把复用的行从上一次的卡片外框里摘下来，才能放进新的外框。</summary>
    private static T Detached<T>(T row) where T : Control
    {
        if (row.Parent is Border border) border.Child = null;
        else if (row.Parent is Panel panel) panel.Children.Remove(row);
        return row;
    }

    /// <summary>
    /// 下拉列表开着时重建会把它连同列表一起拆掉：记下来，列表关上后再重建。
    /// </summary>
    private bool DeferWhileDropDownOpen()
    {
        var open = _root.GetLogicalDescendants().OfType<ComboBox>().FirstOrDefault(c => c.IsDropDownOpen);
        if (open is null) return false;
        if (_rebuildDeferred) return true;
        _rebuildDeferred = true;

        void Closed(object? sender, EventArgs e)
        {
            open.DropDownClosed -= Closed;
            _rebuildDeferred = false;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!_detached) Rebuild();
            });
        }

        open.DropDownClosed += Closed;
        return true;
    }

    /// <summary>重建前的键盘焦点：输入框按 <see cref="Ui.FieldTag"/> 认，其它控件按同类里的序号认。</summary>
    private sealed record FocusSnapshot(
        System.Type ControlType, string? Key, int Ordinal, int Count, string? Text, bool Edited, int Caret,
        int Start, int End);

    private FocusSnapshot? CaptureFocus()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Control focused) return null;
        var same = this.GetLogicalDescendants().OfType<Control>()
            .Where(c => c.GetType() == focused.GetType()).ToList();
        var ordinal = same.IndexOf(focused);
        if (ordinal < 0) return null;
        var box = focused as TextBox;
        var tag = focused.Tag as Ui.FieldTag;
        return new FocusSnapshot(focused.GetType(), tag?.Key, ordinal, same.Count, box?.Text,
            box is not null && tag is not null && box.Text != tag.Initial,
            box?.CaretIndex ?? 0, box?.SelectionStart ?? 0, box?.SelectionEnd ?? 0);
    }

    private bool RestoreFocus(FocusSnapshot? snapshot)
    {
        if (snapshot is null) return false;
        var same = this.GetLogicalDescendants().OfType<Control>()
            .Where(c => c.GetType() == snapshot.ControlType).ToList();
        var target = snapshot.Key is { } key
            ? same.FirstOrDefault(c => (c.Tag as Ui.FieldTag)?.Key == key)
            : same.Count == snapshot.Count ? same[snapshot.Ordinal] : null;
        if (target is null) return false;
        if (target is TextBox box && snapshot.Edited) box.Text = snapshot.Text;
        target.Focus();
        if (target is TextBox caret)
        {
            caret.CaretIndex = snapshot.Caret;
            caret.SelectionStart = snapshot.Start;
            caret.SelectionEnd = snapshot.End;
        }
        return true;
    }

    bool IRefreshablePage.TryRefresh()
    {
        Rebuild();
        return true;
    }

    private void OnExternalChange()
    {
        if (_detached) return;
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!_detached) Rebuild();
            });
            return;
        }
        Rebuild();
    }

    private AppSettings S => _services.Settings;

    private void Set(string key, string value)
    {
        S.Set(key, value);
        _services.NotifyChanged();
    }

    private void Set(string key, bool value)
    {
        S.Set(key, value);
        _services.NotifyChanged();
    }

    private void Set(string key, int value)
    {
        S.Set(key, value);
        _services.NotifyChanged();
    }

    public void Rebuild()
    {
        if (DeferWhileDropDownOpen()) return;
        // 换分页从顶部开始；同一分页里的重建保住滚动位置。
        var tabChanged = _builtTab is { } built && built != Tab;
        var keepOffset = !_snapshot && !tabChanged ? _scroll.TargetOffset : 0;
        var focus = CaptureFocus();
        _rebuilding = true;
        try
        {
            BuildSections();
        }
        finally
        {
            _rebuilding = false;
        }
        var refocused = RestoreFocus(focus);
        if (tabChanged) _scroll.Offset = default;
        // 把焦点放回去会让 ScrollViewer 把它滚进视口，所以这时即使原来在顶部也要放回原位。
        if (keepOffset > 0 || refocused || tabChanged) _scroll.RestoreOffsetLater(keepOffset);
    }

    private void BuildSections()
    {
        _root.Children.Clear();
        _subscriptionRows.Clear();
        _headerHost.Child = Header();

        if (_services.DataOverride is { } overridePath)
        {
            // 截图模式只露文件名：完整路径会随生成目录变化，还会把开发机的目录写进公开截图。
            var shownPath = _snapshot ? Path.GetFileName(overridePath) : overridePath;
            // WinUI 的 InfoBar：只有一条说明，不再重复页面标题当标题。
            _root.Children.Add(new InfoBar(
                L10n.TrL(null, "settings.data_override", shownPath),
                InfoBar.Level.Warning,
                selectable: true));
        }

        IEnumerable<Control> sections = Tab switch
        {
            SettingsTab.Subscriptions => [SubscriptionsSection(), QuotaSection()],
            SettingsTab.Sync => [ICloudSection(), FamilySection(), PublishSection()],
            SettingsTab.Data => [RefreshSection(), DataSourceSection(), CurrentSource()],
            _ => GeneralSections(),
        };
        foreach (var section in sections) _root.Children.Add(section);

        _root.Margin = new Thickness(Metrics.PagePadding, 12, Metrics.PagePadding, 16);
        // 进到同步页时取一次账户识别码（Mac 的 .task { loadAccountCode }）。
        if (Tab == SettingsTab.Sync && _builtTab != Tab) LoadCloudAccountCode();
        _builtTab = Tab;
    }

    /// <summary>
    /// 一行设置：[标题] …… [控件]，说明在下面通栏，和 Mac 一样（SwiftUI 的 Picker / Toggle 是一行，
    /// SettingsNote 是下面单独一行）。下拉放在标题旁边时可以收窄；标题长到连窄下拉也放不下才换行。
    /// </summary>
    private static Control RowControl(string label, string? description, Control control)
    {
        const double gap = 14;
        const double narrowestBeside = 150;

        // Mac 的设置行是 12pt，说明 10.5。
        var title = Ui.Text(label, 12, wrap: true);
        title.VerticalAlignment = VerticalAlignment.Center;
        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Right;

        // 控件自己声明的宽度：开关 / 按钮给 0，下拉给 200。
        var beside = true;
        if (control.MinWidth > 0)
        {
            title.Measure(Size.Infinity);
            var room = Metrics.RowContentWidth - title.DesiredSize.Width - gap;
            if (room >= narrowestBeside) control.MinWidth = Math.Min(control.MinWidth, room);
            else beside = false;
        }

        var body = Ui.V(beside ? 4 : 8);
        if (beside)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            title.Margin = new Thickness(0, 0, gap, 0);
            grid.Children.Add(title);
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
            body.Children.Add(grid);
        }
        else
        {
            body.Children.Add(title);
            body.Children.Add(control);
        }
        if (!string.IsNullOrEmpty(description))
        {
            body.Children.Add(Ui.Text(description!, 10.5, null, Palette.Secondary, wrap: true));
        }

        return new Border
        {
            Child = body,
            MinHeight = Metrics.SettingRowMinHeight,
            Padding = new Thickness(Metrics.RowInset, 6, Metrics.RowInset, 6),
        };
    }

    private static Control SimpleRow(string label, string? description, Control control) =>
        RowControl(label, description, control);

    // MARK: - Language

    private Control LanguageRow()
    {
        var current = AppLanguages.Parse(S.Str(SettingsKeys.AppLanguage, SettingsDefaults.AppLanguage))
                      ?? AppLanguage.System;
        var options = AppLanguages.All.Select(l => l.DisplayName()).ToList();
        var picker = Picker.Make(options, (int)current, index =>
        {
            S.Set(SettingsKeys.AppLanguage, AppLanguages.All[index].RawValue());
            L10n.ResetCache();
            _services.NotifyChanged();
            Rebuild();
        });
        return SimpleRow(L10n.Tr("settings.language"), null, picker);
    }

    /// <summary>
    /// 外观：Dark / Light / System。选择立即生效（<see cref="App.Appearance.Choose"/>），不重启；
    /// System 等于跟随 Windows。
    /// </summary>
    private Control AppearanceRow()
    {
        // 显示的是**设置里的值**（不是截图的显式覆盖）：--snapshot-appearance 只决定这张图用哪套
        // 颜色，不代表用户选了那个外观，所以截图里这一格应始终显示设置本身（缺省 Dark）。
        var current = Appearance.FromSettings(S);
        var options = AppearanceChoices.All.Select(c => c.Label()).ToList();
        var picker = Picker.Make(options, AppearanceChoices.All.ToList().IndexOf(current), index =>
        {
            Appearance.Choose(S, AppearanceChoices.All[index]);
            // 外观一变整页都会重建一次（PanelView 订阅了 Appearance），这里不用再手动 Rebuild。
        });
        var label = L10n.Tr("settings.appearance");
        Avalonia.Automation.AutomationProperties.SetName(picker, label);
        return SimpleRow(label, null, picker);
    }

    // MARK: - Updates

    /// <summary>
    /// 与 Mac 一节一节对应：版本 / 「Automatically check for updates」/ 「Check for Updates…」+ 转圈 /
    /// 上次检查时间 / 说明。Mac 用 Sparkle 自己的窗口装更新；Windows 没有那个窗口，
    /// 所以发现新版本后的「Update」/「Restart to update」、进度和发布说明也放在这里。
    /// </summary>
    private Control UpdatesSection()
    {
        var updates = _services.Updates;
        var status = updates.Status;

        var rows = new List<Control>
        {
            InfoRow(Ui.Text(L10n.TrL(null, "settings.updates.version",
                UpdateStatusText.VersionString(status.CurrentVersion)), Type.BodySize, wrap: true,
                selectable: true)),
            ToggleRow(L10n.Tr("settings.updates.automatic"), null,
                S.Bool(SettingsKeys.AutomaticUpdateChecks, true),
                value =>
                {
                    S.Set(SettingsKeys.AutomaticUpdateChecks, value);
                    updates.OnAutomaticChecksChanged();
                    Rebuild();
                }),
        };

        var box = Ui.V(6);
        var checkRow = Ui.H(8);
        checkRow.Children.Add(Ui.StandardButton(L10n.Tr("settings.updates.check_now"), CheckNow,
            enabled: UpdateStatusText.CheckEnabled(status), size: Type.CaptionSize));
        if (status.State == UpdateState.Checking)
        {
            var spinner = new Spinner(14, Palette.Secondary) { VerticalAlignment = VerticalAlignment.Center };
            checkRow.Children.Add(spinner);
        }
        box.Children.Add(checkRow);

        var failed = status.State == UpdateState.Failed;
        var description = UpdateStatusText.Description(status);
        if (description.Length > 0)
        {
            box.Children.Add(Ui.Text(description, Type.CaptionSize, null,
                failed ? Palette.Bad : Palette.Foreground, wrap: true));
        }
        if (UpdateBanner.ShowsProgress(status))
        {
            box.Children.Add(UpdateBannerView.ProgressLine(status.Progress));
        }
        var detail = UpdateStatusText.Detail(status);
        if (detail.Length > 0)
        {
            box.Children.Add(Ui.Text(detail, Type.CaptionSize, null, failed ? Palette.Bad : Palette.Secondary,
                wrap: true, selectable: failed));
        }
        if (UpdateBannerView.ActionButton(updates, () => updates.RestartToUpdate(), Type.CaptionSize) is { } action)
        {
            action.HorizontalAlignment = HorizontalAlignment.Left;
            box.Children.Add(action);
        }
        if (UpdateBannerView.ReleaseNotesLink(status) is { } notes) box.Children.Add(notes);

        box.Children.Add(Widgets.Note(UpdateStatusText.LastCheck(status, _services.Now)));
        box.Children.Add(Widgets.Note(L10n.Tr("settings.updates.note")));
        rows.Add(new Border
        {
            Child = box,
            Padding = new Thickness(Metrics.RowInset, 10, Metrics.RowInset, 10),
        });

        return GroupedSection(L10n.Tr("settings.section.updates"), rows);
    }

    /// <summary>
    /// 「Check for Updates…」：立刻检查一次（后台线程；状态变化会回来重建这一页）。
    /// 截图模式不联网 —— 假状态由 `--snapshot-update` 注入。
    /// </summary>
    private void CheckNow()
    {
        if (_snapshot) return;
        _ = _services.Updates.CheckNowAsync();
    }

    // MARK: - Data source

    /// <summary>写 <c>wsl.enabled</c>：重读报告要一会儿，先按新值显示；失败时撤回并把原因写在下面。</summary>
    private void SetWsl(bool enabled)
    {
        _wslError = null;
        _pendingWsl = enabled;
        var write = ++_wslWrites;
        Task.Run(() =>
        {
            string? error = null;
            try
            {
                // 连着点几下时按点的顺序写，只有最后一次需要重读报告。
                lock (_wslWriteLock)
                {
                    if (write == Volatile.Read(ref _wslWrites)) _services.Config.SetWsl(enabled);
                }
                if (write == Volatile.Read(ref _wslWrites)) _services.Refresh();
            }
            catch (Exception e)
            {
                error = e.Message;
            }
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (write != _wslWrites) return;
                _pendingWsl = null;
                _wslError = error;
                if (!_detached) Rebuild();
            });
            _services.NotifyChanged();
        });
    }

    private Control DataSourceSection()
    {
        var kind = SourceResolution.Resolve(S.GetString(SettingsKeys.SourceKind));
        var segmented = new SegmentedControl(
            SourceKinds.All.Select(k => k.Label()).ToList(),
            kind == SourceKind.File ? 0 : 1,
            index =>
            {
                Set(SettingsKeys.SourceKind, index == 0 ? "file" : "cli");
                _services.ApplySettings();
                Rebuild();
            });

        var rows = new List<Control>
        {
            new Border { Child = segmented, Padding = new Thickness(Metrics.RowInset, 10) },
        };

        if (kind == SourceKind.Cli)
        {
            rows.Add(InfoRow(SettingsNote(CliDescription())));
            if (_services.Report?.Config.Wsl is { } wsl)
            {
                rows.Add(ToggleRow(WindowsL10n.Tr("settings.wsl"), WindowsL10n.Tr("settings.wsl_note"),
                    _pendingWsl ?? wsl, SetWsl));
                if (_wslError is { } wslError) rows.Add(InfoRow(CloudText(wslError, Palette.Bad)));
            }

            // 改过命令或工作目录的人默认看到这组（Mac 的初始展开规则），其余默认收起。
            var expanded = _showCliOptions ??= HasCustomCliOptions;
            rows.Add(DisclosureRow("cli:advanced", L10n.Tr("settings.cli.advanced"), expanded, () =>
            {
                _showCliOptions = !expanded;
                Rebuild();
            }));
            if (expanded)
            {
                rows.Add(FieldRow(L10n.Tr("settings.command"), null, SettingsKeys.CliCommand,
                    DefaultPaths.DefaultCliCommand, mono: true, prefill: DefaultPaths.DefaultCliCommand));
                rows.Add(FieldWithButtonRow(L10n.Tr("settings.working_directory"), SettingsKeys.CliWorkingDirectory,
                    DefaultPaths.ResolvedCliDirectory() ?? L10n.Tr("settings.inherit"), L10n.Tr("settings.choose"),
                    ChooseDirectory, mono: true));
                rows.Add(InfoRow(SettingsNote(WindowsL10n.Tr("settings.cli_note"))));
                var diskCommand = DiskCommand.Report(EffectiveCliCommand, false, null);
                var diskText = Ui.Text(L10n.TrL(null, "settings.disk_command", diskCommand), 10.5, null,
                    Palette.Secondary, wrap: true, mono: true, selectable: true);
                ToolTip.SetTip(diskText, WindowsL10n.Tr("settings.disk_command_help"));
                rows.Add(InfoRow(diskText));
            }
        }
        else
        {
            rows.Add(FieldWithButtonRow(L10n.Tr("settings.json_file"), SettingsKeys.FilePath,
                DefaultPaths.SampleFixture, L10n.Tr("settings.choose"), ChooseFile));
            rows.Add(InfoRow(SettingsNote(L10n.Tr("settings.file_note"))));
        }

        var apply = Ui.AccentButton(L10n.Tr("settings.apply_refresh"), () =>
        {
            _services.ApplySettings();
            _services.NotifyChanged();
        }, size: Type.CaptionSize);
        apply.HorizontalAlignment = HorizontalAlignment.Right;
        rows.Add(new Border { Child = apply, Padding = new Thickness(Metrics.RowInset, 10) });

        return GroupedSection(L10n.Tr("settings.section.data_source"), rows);
    }

    private bool HasCustomCliOptions
    {
        get
        {
            var command = S.Str(SettingsKeys.CliCommand, "").Trim();
            return (command.Length > 0 && command != DefaultPaths.DefaultCliCommand) ||
                   S.Str(SettingsKeys.CliWorkingDirectory, "").Trim().Length > 0;
        }
    }

    /// <summary>页面最下面那行「Current source」（可复制）。</summary>
    private Control CurrentSource() => new Border
    {
        Child = Ui.Text(L10n.TrL(null, "settings.current_source", _services.DescribeSource()), 10.5,
            null, Palette.Secondary, wrap: true, selectable: true),
        Padding = new Thickness(Metrics.RowInset, 0),
    };

    private string EffectiveCliCommand
    {
        get
        {
            var command = S.Str(SettingsKeys.CliCommand, "").Trim();
            return command.Length == 0 ? DefaultPaths.DefaultCliCommand : command;
        }
    }

    /// <summary>
    /// 和 Mac 的 <c>DefaultPaths.cliDescription(customDirectory:customCommand:)</c> 一一对应。
    /// </summary>
    private string CliDescription()
    {
        var command = S.Str(SettingsKeys.CliCommand, "");
        if (S.Str(SettingsKeys.CliWorkingDirectory, "").Trim().Length > 0 ||
            (command.Length > 0 && command != DefaultPaths.DefaultCliCommand))
        {
            return L10n.Tr("settings.cli_source.custom");
        }

        var resolved = DefaultPaths.ResolvedCliDirectory();
        if (resolved is null) return L10n.Tr("settings.cli_source.unavailable");

        if (DefaultPaths.BundledCliDirectory is { } bundled && AppPaths.SameDirectory(resolved, bundled))
        {
            return L10n.TrL(null, "settings.cli_source.bundled", BundledCliVersion(bundled));
        }
        if (DefaultPaths.RepoCliDirectory is { } repo && AppPaths.SameDirectory(resolved, repo))
        {
            return L10n.Tr("settings.cli_source.repo");
        }
        return resolved;
    }

    /// <summary>内置 CLI 的版本：读 cli\VERSION；读不到就说 unknown。</summary>
    private static string BundledCliVersion(string cliDirectory)
    {
        try
        {
            var file = Path.Combine(cliDirectory, "VERSION");
            if (File.Exists(file))
            {
                var text = File.ReadAllText(file).Trim();
                if (text.Length > 0) return text;
            }
        }
        catch (Exception)
        {
            // 读不到就用 unknown。
        }
        try
        {
            var init = Path.Combine(cliDirectory, "kanjo", "__init__.py");
            if (File.Exists(init))
            {
                var match = System.Text.RegularExpressions.Regex.Match(
                    File.ReadAllText(init), "__version__\\s*=\\s*\"([^\"]+)\"");
                if (match.Success) return match.Groups[1].Value;
            }
        }
        catch (Exception)
        {
            // 同上。
        }
        return "unknown";
    }

    /// <summary>只有说明文字的一行（卡片内的灰色脚注）。</summary>
    private static Control InfoRow(Control content) => new Border
    {
        Child = content,
        Padding = new Thickness(Metrics.RowInset, 10, Metrics.RowInset, 10),
    };

    /// <summary>标签 + 输入框的行（回车应用并刷新）。</summary>
    private Control FieldRow(string label, string? description, string key, string? placeholder, bool mono = true,
        string? prefill = null)
    {
        var box = Ui.V(4);
        box.Children.Add(Ui.Text(label, Type.CaptionSize, FontWeight.SemiBold, Palette.Secondary));
        var text = BoundField(key, placeholder, mono, prefill, out var root);
        box.Children.Add(root);
        return new Border
        {
            Child = box,
            Padding = new Thickness(Metrics.RowInset, 8, Metrics.RowInset, 10),
        };
    }

    /// <summary>
    /// 绑定到某个设置键的输入框（Mac 的 <c>@AppStorage</c>：边输入边存，回车应用并刷新；
    /// 命令框只在回车或失焦时存）。<paramref name="prefill"/> 是默认值：框里先填着它，和它相同或清空时不落盘。
    /// </summary>
    private TextBox BoundField(string key, string? placeholder, bool mono, string? prefill, out Control root)
    {
        var stored = S.Str(key, "");
        var field = Ui.TextField(stored.Length == 0 && prefill is not null ? prefill : stored, placeholder,
            mono: mono);
        var text = field.Box;
        text.Tag = new Ui.FieldTag($"field:{key}", text.Text ?? "");

        void Save()
        {
            if (_rebuilding) return;
            var value = text.Text ?? "";
            if (prefill is not null && (value.Trim().Length == 0 || value == prefill)) S.Remove(key);
            else S.Set(key, value);
        }

        // 命令框例外：这个值会经 cmd 执行，后台刷新随时会读它，打到一半的命令不能落盘。
        if (key != SettingsKeys.CliCommand) text.TextChanged += (_, _) => Save();
        text.LostFocus += (_, _) => Save();
        text.KeyDown += (_, e) =>
        {
            if (e.Key is Avalonia.Input.Key.Enter or Avalonia.Input.Key.Return)
            {
                Save();
                _services.ApplySettings();
            }
        };
        root = field.Root;
        return text;
    }

    /// <summary>标签 + 输入框 + 右侧「Choose…」按钮。</summary>
    private Control FieldWithButtonRow(string label, string key, string? placeholder, string buttonText,
        Action onClick, bool mono = true)
    {
        var box = Ui.V(4);
        box.Children.Add(Ui.Text(label, Type.CaptionSize, FontWeight.SemiBold, Palette.Secondary));
        BoundField(key, placeholder, mono, null, out var root);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(root, 0);
        row.Children.Add(root);
        var choose = Ui.StandardButton(buttonText, onClick);
        choose.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(choose, 1);
        row.Children.Add(choose);
        box.Children.Add(row);
        return new Border
        {
            Child = box,
            Padding = new Thickness(Metrics.RowInset, 8, Metrics.RowInset, 10),
        };
    }

    private async void ChooseFile()
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            IReadOnlyList<Avalonia.Platform.Storage.IStorageFile> files;
            using (KeepPanelOpen())
            {
                files = await top.StorageProvider.OpenFilePickerAsync(
                    new Avalonia.Platform.Storage.FilePickerOpenOptions
                    {
                        Title = L10n.Tr("settings.json_file"),
                        AllowMultiple = false,
                        FileTypeFilter =
                        [
                            new Avalonia.Platform.Storage.FilePickerFileType("JSON")
                            {
                                Patterns = ["*.json", "*.JSON"],
                            },
                        ],
                    });
            }
            if (files.Count > 0) Set(SettingsKeys.FilePath, files[0].Path.LocalPath);
        }
        catch (Exception)
        {
            // 没有 StorageProvider（headless）时忽略。
        }
    }

    private async void ChooseDirectory()
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            IReadOnlyList<Avalonia.Platform.Storage.IStorageFolder> folders;
            using (KeepPanelOpen())
            {
                folders = await top.StorageProvider.OpenFolderPickerAsync(
                    new Avalonia.Platform.Storage.FolderPickerOpenOptions
                    {
                        Title = L10n.Tr("settings.working_directory"),
                        AllowMultiple = false,
                    });
            }
            if (folders.Count > 0) Set(SettingsKeys.CliWorkingDirectory, folders[0].Path.LocalPath);
        }
        catch (Exception)
        {
            // 同上。
        }
    }

    /// <summary>系统的文件 / 目录选择框开着时面板不收起（不在面板窗口里时什么都不做）。</summary>
    private IDisposable? KeepPanelOpen() => (TopLevel.GetTopLevel(this) as PanelWindow)?.HoldOpen();

    // MARK: - Refresh

    private Control RefreshSection()
    {
        var rows = new List<Control>();
        var choices = BackgroundRefreshInterval.Choices.ToList();
        var seconds = BackgroundRefreshInterval.Resolve(
            S.Int(SettingsKeys.BackgroundRefreshSeconds, BackgroundRefreshInterval.DefaultSeconds));
        rows.Add(RowControl(L10n.Tr("settings.background_refresh"), L10n.Tr("settings.background_refresh_note"),
            Picker.Make(choices.Select(BackgroundRefreshInterval.Label).ToList(), choices.IndexOf(seconds), i =>
            {
                Set(SettingsKeys.BackgroundRefreshSeconds, choices[i]);
                _services.ApplyBackgroundInterval();
                Rebuild();
            })));

        var minutes = S.Int(SettingsKeys.RefreshMinutes, SettingsDefaults.RefreshMinutes);
        var intervals = new[] { 0, 15, 30, 60 };
        var labels = intervals
            .Select(m => m == 0 ? L10n.Tr("settings.refresh_off") : L10n.TrL(null, "settings.refresh_minutes", m))
            .ToList();
        var index = Math.Max(0, Array.IndexOf(intervals, minutes));
        rows.Add(RowControl(L10n.Tr("settings.auto_refresh"), L10n.Tr("settings.refresh_note"),
            Picker.Make(labels, index, i =>
            {
                Set(SettingsKeys.RefreshMinutes, intervals[i]);
                _services.RestartFallbackTimer();
                Rebuild();
            })));

        return GroupedSection(L10n.Tr("settings.section.refresh"), rows);
    }

    /// <summary>开关行（[标题 + 说明] …… ToggleSwitch）。</summary>
    private static Control ToggleRow(string label, string? description, bool value, Action<bool> onChange) =>
        RowControl(label, description, Toggle.Make(value, onChange));

    // MARK: - iCloud

    /// <summary>
    /// Mac 的 iCloud 一节（开关、隐藏项目名、状态、账户识别码、说明），加上 Windows 才需要的登录 / 确认 / 退出。
    /// 没配 CloudKit API token 时只留一句说明：什么都不会发，也不给登录。
    /// </summary>
    private Control ICloudSection()
    {
        var sync = _services.CloudSync;
        var signIn = _services.CloudSignIn;
        var title = L10n.Tr("settings.section.icloud");
        if (!sync.IsConfigured)
        {
            return GroupedSection(title,
                [InfoRow(CloudText(WindowsL10n.Tr("settings.sync.status.not_configured")))]);
        }

        var enabled = sync.IsEnabled;
        var rows = new List<Control> { ToggleRow(L10n.Tr("settings.sync.enable"), null, enabled, SetCloudSync) };
        if (enabled)
        {
            rows.Add(ToggleRow(L10n.Tr("settings.sync.hide_names"), null, sync.HideProjectNames, SetCloudHideNames));
        }

        var column = Ui.V(6);
        var status = sync.Status;
        column.Children.Add(CloudText(CloudStatusText(status),
            status.State == CloudSyncState.Failed ? Palette.Bad : null));
        var code = enabled ? sync.AccountCode : null;
        if (code is not null)
        {
            var account = CloudText(L10n.Tr("sync.account_code", code));
            ToolTip.SetTip(account, WindowsL10n.Tr("settings.sync.account_help"));
            column.Children.Add(account);
        }

        var confirming = enabled && sync.NeedsConfirmation;
        if (confirming)
        {
            // 按钮确认的是这次画出来的识别码；之后账户变了，ConfirmAccount 不认。
            column.Children.Add(CloudText(code is null
                ? WindowsL10n.Tr("settings.sync.code_unavailable")
                : WindowsL10n.Tr("settings.sync.confirm_prompt")));
            column.Children.Add(CloudButtons(
                code is null
                    ? Ui.StandardButton(L10n.Tr("common.retry"), LoadCloudAccountCode)
                    : Ui.AccentButton(WindowsL10n.Tr("settings.sync.confirm"), () => ConfirmCloudAccount(code)),
                Ui.StandardButton(WindowsL10n.Tr("settings.sync.sign_out"), SignOutOfCloud)));
        }

        if (enabled && signIn.IsPending)
        {
            column.Children.Add(CloudText(WindowsL10n.Tr("settings.sync.sign_in_pending")));
            column.Children.Add(CloudButtons(Ui.StandardButton(L10n.Tr("common.cancel"), signIn.Cancel)));
        }
        else if (enabled && sync.CanSignIn)
        {
            if (signIn.Problem is { } problem)
            {
                column.Children.Add(CloudText(SignInProblemText(problem), Palette.Bad));
            }
            column.Children.Add(CloudButtons(Ui.AccentButton(WindowsL10n.Tr("settings.sync.sign_in"),
                () => _ = signIn.StartAsync())));
            column.Children.Add(CloudText(WindowsL10n.Tr("settings.sync.sign_in_hint")));
        }

        column.Children.Add(CloudText(L10n.Tr("settings.sync.note")));
        // 同步关着也能退出登录（删掉本机的令牌）。
        if (!confirming && sync.IsSignedIn)
        {
            column.Children.Add(CloudButtons(
                Ui.StandardButton(WindowsL10n.Tr("settings.sync.sign_out"), SignOutOfCloud)));
        }

        rows.Add(InfoRow(column));
        return GroupedSection(title, rows);
    }

    private static TextBlock CloudText(string text, IBrush? foreground = null) =>
        Ui.Text(text, 10.5, null, foreground ?? Palette.Secondary, wrap: true);

    /// <summary>Mac 的 <c>SettingsNote</c>：10.5 号、次要色、可折行。</summary>
    private static TextBlock SettingsNote(string text) => CloudText(text);

    /// <summary>一排按钮；法语、德语的标题放不下时换行。</summary>
    private static Control CloudButtons(params Control[] buttons)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var button in buttons)
        {
            button.Margin = new Thickness(0, 2, 8, 2);
            row.Children.Add(button);
        }
        return row;
    }

    private string CloudStatusText(CloudSyncStatus status) => status.State switch
    {
        CloudSyncState.Off => L10n.Tr("settings.sync.status.off"),
        CloudSyncState.WaitingForICloud => L10n.Tr("settings.sync.status.waiting"),
        CloudSyncState.AwaitingConfirmation => WindowsL10n.Tr("settings.sync.status.confirm"),
        CloudSyncState.Uploaded => L10n.Tr("settings.sync.status.uploaded",
            status.UploadedAt is { } at ? CloudClock(at) : ""),
        // 固定的两句按当前语言重取：状态里存的是上传当时的语言。
        _ => L10n.Tr("settings.sync.status.failed", status.Failure switch
        {
            CloudSyncFailure.NotConfigured => WindowsL10n.Tr("settings.sync.status.not_configured"),
            CloudSyncFailure.QuotaExceeded => L10n.Tr("settings.sync.status.quota_exceeded"),
            _ => status.Message ?? "",
        }),
    };

    /// <summary>当天只写时刻，否则带上月日（Mac 的 <c>SettingsView.clock</c>）。</summary>
    private string CloudClock(DateTimeOffset at) =>
        at.ToLocalTime().Date == _services.Now.ToLocalTime().Date
            ? ShortDate.Clock(at)
            : Fmt.MonthDayTime(at, TimeZoneInfo.Local);

    private static string SignInProblemText(CloudSignInProblem problem) => problem.Failure switch
    {
        CloudSignInFailure.Registration => WindowsL10n.Tr("settings.sync.sign_in_no_link"),
        CloudSignInFailure.Browser => WindowsL10n.Tr("settings.sync.sign_in_no_browser"),
        CloudSignInFailure.Conflict => WindowsL10n.Tr("settings.sync.sign_in_conflict"),
        _ => WindowsL10n.Tr("settings.sync.sign_in_failed", problem.Detail ?? ""),
    };

    // 下面几个动作照 Mac 的 onChange：开关和「隐藏项目名」变了就重置上传状态并刷新一次。

    private void SetCloudSync(bool value)
    {
        S.Set(SettingsKeys.CloudSyncEnabled, value);
        _services.CloudSync.SetEnabled(value);
        if (value) _services.CloudSync.ResetUploadState();
        else _services.CloudSignIn.Cancel();
        LoadCloudAccountCode();
        _services.NotifyChanged();
        Rebuild();
        if (value) RefreshForSync();
    }

    private void SetCloudHideNames(bool value)
    {
        S.Set(SettingsKeys.CloudSyncHideProjectNames, value);
        _services.CloudSync.ResetUploadState();
        _services.NotifyChanged();
        Rebuild();
        if (_services.CloudSync.IsEnabled) RefreshForSync();
    }

    private void ConfirmCloudAccount(string code)
    {
        if (!_services.CloudSync.ConfirmAccount(code)) return;
        Rebuild();
        RefreshForSync();
    }

    private void SignOutOfCloud()
    {
        _services.CloudSignIn.Cancel();
        _services.CloudSync.SignOut();
        Rebuild();
    }

    /// <summary>刷新一次用量，成功后会走到上传（跑 CLI 要几秒，放后台）。</summary>
    private void RefreshForSync() => Task.Run(() => _services.Refresh(RefreshTrigger.UserInitiated));

    private void LoadCloudAccountCode()
    {
        if (_snapshot) return;
        var sync = _services.CloudSync;
        _ = Task.Run(async () =>
        {
            try
            {
                await sync.LoadAccountCodeAsync();
            }
            catch (Exception)
            {
                // 识别码拿不到：这一节给「重试」。
            }
        });
    }

    private void OnCloudChange()
    {
        if (Tab == SettingsTab.Sync) OnExternalChange();
    }

    // MARK: - Publish

    private Control PublishSection()
    {
        var enabled = S.Bool(SettingsKeys.PublishEnabled, SettingsDefaults.PublishEnabled);
        var rows = new List<Control>
        {
            ToggleRow(L10n.Tr("settings.publish.enable"), null, enabled,
                value => Set(SettingsKeys.PublishEnabled, value)),
        };

        if (enabled)
        {
            var frequency = PublishFrequencies.Parse(S.GetString(SettingsKeys.PublishFrequency))
                            ?? PublishFrequency.Weekly;
            var freqOptions = PublishFrequencies.All.Select(f => f.Label()).ToList();
            rows.Add(RowControl(L10n.Tr("settings.publish.frequency"), null,
                Picker.Make(freqOptions, PublishFrequencies.All.ToList().IndexOf(frequency), i =>
                {
                    Set(SettingsKeys.PublishFrequency, PublishFrequencies.All[i].RawValue());
                    Rebuild();
                })));

            var repo = S.Str(SettingsKeys.PublishRepoPath, SettingsDefaults.PublishRepoPath);
            var repoBlock = Ui.V(4);
            repoBlock.Children.Add(Ui.Text(L10n.Tr("settings.publish.repo_path"), Type.CaptionSize,
                FontWeight.SemiBold, Palette.Secondary));
            var repoRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            // 长路径从中间省略（Mac 的 .truncationMode(.middle)），复制时拿到完整路径。
            var repoText = new MiddleCopyText(repo.Length == 0 ? "—" : repo, Type.CaptionSize,
                repo.Length == 0 ? Palette.Secondary : Palette.Foreground, Type.Font);
            repoText.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(repoText, 0);
            repoRow.Children.Add(repoText);
            var choose = Ui.StandardButton(L10n.Tr("settings.publish.choose_repo"), ChooseRepo);
            choose.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(choose, 1);
            repoRow.Children.Add(choose);
            repoBlock.Children.Add(repoRow);
            if (_gitMissingError)
            {
                repoBlock.Children.Add(Ui.Text(L10n.Tr("settings.publish.git_missing"), Type.CaptionSize, null,
                    Palette.Bad, wrap: true));
            }
            rows.Add(new Border
            {
                Child = repoBlock,
                Padding = new Thickness(Metrics.RowInset, 8, Metrics.RowInset, 10),
            });

            rows.Add(FieldRow(L10n.Tr("settings.publish.file_path"), null, SettingsKeys.PublishFilePath,
                SettingsDefaults.PublishFilePath, mono: false, prefill: SettingsDefaults.PublishFilePath));
            rows.Add(FieldRow(L10n.Tr("settings.publish.branch"), null, SettingsKeys.PublishBranch,
                SettingsDefaults.PublishBranch, mono: false, prefill: SettingsDefaults.PublishBranch));

            var (statusText, statusError, statusWarn) = _services.Publish.StatusText();
            var statusRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var status = Ui.Text(statusText, Type.CaptionSize, null,
                statusError ? Palette.Bad : statusWarn ? Palette.WarnInk : Palette.Secondary, wrap: true);
            status.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(status, 0);
            statusRow.Children.Add(status);
            var repoTrim = repo.Trim();
            var publishNow = Ui.StandardButton(L10n.Tr("settings.publish.now"), () =>
            {
                Task.Run(() =>
                {
                    try
                    {
                        _services.Publish.PublishNow();
                    }
                    catch (Exception)
                    {
                        // 状态已经记下来了。
                    }
                    _services.NotifyChanged();
                });
            }, enabled: repoTrim.Length > 0 && !_services.Publish.Activity.IsBusy);
            Grid.SetColumn(publishNow, 1);
            statusRow.Children.Add(publishNow);
            rows.Add(new Border
            {
                Child = statusRow,
                Padding = new Thickness(Metrics.RowInset, 8, Metrics.RowInset, 10),
            });
        }
        // Mac 把说明放在这一节最下面，没开启时也显示。
        rows.Add(InfoRow(SettingsNote(L10n.Tr("settings.publish.note"))));

        return GroupedSection(L10n.Tr("settings.section.publish"), rows);
    }

    private async void ChooseRepo()
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            IReadOnlyList<Avalonia.Platform.Storage.IStorageFolder> folders;
            using (KeepPanelOpen())
            {
                folders = await top.StorageProvider.OpenFolderPickerAsync(
                    new Avalonia.Platform.Storage.FolderPickerOpenOptions
                    {
                        Title = L10n.Tr("settings.publish.repo_path"),
                        AllowMultiple = false,
                    });
            }
            if (folders.Count == 0) return;
            UseRepo(folders[0].Path.LocalPath);
        }
        catch (Exception)
        {
            // 没有 StorageProvider 时忽略。
        }
    }

    /// <summary>
    /// 选中的目录是不是一个仓库：<c>.git</c> 是目录或文件都算（worktree / submodule 里它是个文件，
    /// Mac 用 fileExists 判断）。是则记下来并清掉上一次的错误。
    /// </summary>
    public void UseRepo(string path)
    {
        var git = Path.Combine(path, ".git");
        if (Directory.Exists(git) || File.Exists(git))
        {
            _gitMissingError = false;
            S.Set(SettingsKeys.PublishRepoPath, path);
        }
        else
        {
            _gitMissingError = true;
        }
        Rebuild();
    }

    // MARK: - Family

    private Control FamilySection()
    {
        var enabled = S.Bool(SettingsKeys.FamilyReportEnabled, SettingsDefaults.FamilyReportEnabled);
        var rows = new List<Control>
        {
            ToggleRow(L10n.Tr("settings.family.enable"), null, enabled,
                value =>
                {
                    var shouldDefaultAll = _services.CanEditSubscriptions &&
                        FamilyScopeText.ShouldDefaultAgentsToAllOnEnable(enabled, value, _services.Report);
                    if (shouldDefaultAll)
                    {
                        _editingCustomFamilyAgents = false;
                        _selectedCustomFamilyAgents.Clear();
                        _showAllCustomAgents = false;
                        _pendingFamilyScopeChoice = FamilyScopeChoice.All;
                    }
                    Set(SettingsKeys.FamilyReportEnabled, value);
                    if (shouldDefaultAll)
                    {
                        EnqueueFamilyAgentsWrite("all");
                    }
                }),
        };

        if (enabled)
        {
            var mode = S.Str(SettingsKeys.FamilyReportMode, SettingsDefaults.FamilyReportMode);
            var modes = new List<string>
            {
                L10n.Tr("settings.family.mode.join"), L10n.Tr("settings.family.mode.manager"),
            };
            var segmented = new SegmentedControl(modes, mode == "manager" ? 1 : 0, index =>
            {
                Set(SettingsKeys.FamilyReportMode, index == 1 ? "manager" : "join");
                Rebuild();
            });
            Avalonia.Automation.AutomationProperties.SetName(segmented, L10n.Tr("settings.family.mode"));
            rows.Add(new Border { Child = segmented, Padding = new Thickness(Metrics.RowInset, 10) });

            if (mode == "manager")
            {
                rows.Add(new Border
                {
                    Child = Ui.V(6).Also(box =>
                    {
                        box.Children.Add(Ui.Text(WindowsL10n.Tr("settings.family.manager.desc"), Type.CaptionSize,
                            null, Palette.Secondary, wrap: true));
                        box.Children.Add(Ui.StandardButton(L10n.Tr("settings.family.manager.view_guide"),
                            () => ProjectActions.OpenUrl(
                                "https://github.com/mammut001/kanjo/blob/main/family-server/DEPLOY.md")));
                    }),
                    Padding = new Thickness(Metrics.RowInset, 8, Metrics.RowInset, 10),
                });
            }
            else
            {
                // 「Report now」的启用态有一部分来自服务器 URL（URL 合法 + 有令牌）。
                // **和令牌保存按钮同一种问题**：URL 输入框只在失焦时提交，而按钮的启用态是建页面时算的，
                // 所以用户填完地址后这个按钮一直是灰的。这里先建按钮，再把输入框的每次改动接上去。
                string? pendingUrl = null;
                var reportNow = ReportNowButton(() => pendingUrl, _services.Family.CanReportNow);
                var statusLabel = Ui.Text("", Type.CaptionSize, null, Palette.Secondary, wrap: true);
                statusLabel.VerticalAlignment = VerticalAlignment.Center;
                void UpdateFamilyStatus()
                {
                    var (text, kind) = _services.Family.StatusText();
                    statusLabel.Text = text;
                    statusLabel.Foreground = kind switch
                    {
                        FamilyReportStatusStateKind.NoNetwork => Palette.WarnInk,
                        FamilyReportStatusStateKind.Failed => Palette.Bad,
                        _ => Palette.Secondary,
                    };
                }
                UpdateFamilyStatus();
                rows.Add(FamilyUrlRow(reportNow, url => pendingUrl = url, UpdateFamilyStatus));
                rows.Add(TokenRow());
                rows.Add(FieldRow(L10n.Tr("settings.family.member_label"), null,
                    SettingsKeys.FamilyReportMemberLabel, WindowsL10n.Tr("settings.family.member_label_placeholder"),
                    mono: false));
                rows.AddRange(ScopeRows());
                rows.Add(FamilyStatusRow(statusLabel, reportNow));
            }
        }
        // Mac 开着的时候两种模式下面都是同一条隐私说明，关着时说明它是什么。
        rows.Add(InfoRow(SettingsNote(L10n.Tr(enabled ? "settings.family.note" : "settings.family.off_note"))));

        return GroupedSection(L10n.Tr("settings.section.family"), rows);
    }

    private Control FamilyUrlRow(StateButton reportNow, Action<string> onUrlChanged, Action onUrlCommitted)
    {
        var box = Ui.V(4);
        box.Children.Add(Ui.Text(L10n.Tr("settings.family.url"), Type.CaptionSize, FontWeight.SemiBold,
            Palette.Secondary));
        var initialUrl = S.Str(SettingsKeys.FamilyReportUrl, "");
        var field = Ui.TextField(initialUrl, L10n.Tr("settings.family.url_placeholder"), mono: false);
        var text = field.Box;
        var hint = Ui.Text("", Type.CaptionSize, null, Palette.WarnInk, wrap: true);

        void UpdateHint(string raw)
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0)
            {
                hint.Text = "";
                hint.IsVisible = false;
            }
            else if (!FamilyReportSchedule.IsAllowedFamilyServerUrl(trimmed))
            {
                hint.Text = L10n.Tr("settings.family.url_invalid_hint");
                hint.Foreground = Palette.Bad;
                hint.IsVisible = true;
            }
            else if (FamilyReportSchedule.IsPlaintextLanHttpUrl(trimmed))
            {
                hint.Text = L10n.Tr("settings.family.url_lan_http_hint");
                hint.Foreground = Palette.WarnInk;
                hint.IsVisible = true;
            }
            else
            {
                hint.Text = "";
                hint.IsVisible = false;
            }
        }

        UpdateHint(initialUrl);
        text.Tag = new Ui.FieldTag("family.url", initialUrl);
        text.LostFocus += (_, _) =>
        {
            if (_rebuilding) return;
            S.Set(SettingsKeys.FamilyReportUrl, text.Text ?? "");
            onUrlCommitted();
        };
        text.KeyDown += (_, e) =>
        {
            if (e.Key is Avalonia.Input.Key.Enter or Avalonia.Input.Key.Return)
            {
                S.Set(SettingsKeys.FamilyReportUrl, text.Text ?? "");
                _services.ApplySettings();
            }
        };
        text.TextChanged += (_, _) =>
        {
            var current = text.Text ?? "";
            onUrlChanged(current);
            reportNow.SetEnabled(_services.Family.CanReportFrom(current));
            UpdateHint(current);
        };
        box.Children.Add(field.Root);
        box.Children.Add(hint);
        return new Border
        {
            Child = box,
            Padding = new Thickness(Metrics.RowInset, 8, Metrics.RowInset, 10),
        };
    }

    private Control TokenRow()
    {
        var block = Ui.V(6);
        block.Children.Add(Ui.Text(L10n.Tr("settings.family.token"), Type.CaptionSize, FontWeight.SemiBold,
            Palette.Secondary));
        var hasToken = _services.Family.HasToken;
        var row = Ui.H(8);
        row.Children.Add(Ui.Text(hasToken
            ? L10n.Tr("settings.family.token.configured")
            : L10n.Tr("settings.family.token.not_configured"), Type.CaptionSize, null,
            hasToken ? Palette.Foreground : Palette.Secondary));
        // 弹出框要贴着点下去的那个按钮。
        void Anchored(string key)
        {
            Control? button = null;
            button = Ui.StandardButton(L10n.Tr(key), () => OpenTokenPrompt(button!));
            row.Children.Add(button);
        }

        if (hasToken)
        {
            Anchored("settings.family.token.change");
            row.Children.Add(Ui.StandardButton(L10n.Tr("settings.family.token.clear"), () =>
            {
                _services.Family.ClearToken();
                Rebuild();
            }));
        }
        else
        {
            Anchored("settings.family.token.set");
        }
        block.Children.Add(row);
        return new Border
        {
            Child = block,
            Padding = new Thickness(Metrics.RowInset, 8, Metrics.RowInset, 10),
        };
    }

    /// <summary>
    /// 「Report now」：主按钮，启用态由 <see cref="FamilyReportStore.CanReportNow"/> 决定。
    /// <paramref name="pendingUrl"/> 读输入框里**还没失焦提交**的服务器地址：按钮既然是按它亮起来的，
    /// 点下去就得报给这个地址（否则会用到设置里那个旧的 / 空的值）。
    /// </summary>
    private StateButton ReportNowButton(Func<string?> pendingUrl, bool enabled) =>
        new(L10n.Tr("settings.family.now"), () =>
        {
            var url = pendingUrl()?.Trim() ?? "";
            if (url.Length > 0) S.Set(SettingsKeys.FamilyReportUrl, url);
            Task.Run(() =>
            {
                try
                {
                    _services.Family.ReportNow();
                }
                catch (Exception)
                {
                    // 状态已经记下来了。
                }
                _services.NotifyChanged();
            });
        }, enabled: enabled);

    private IEnumerable<Control> ScopeRows()
    {
        var report = _services.Report;
        var config = report?.Config.Family;
        var detectedAgents = FamilyScopeText.DetectedAgents(report);
        List<string>? explicitForChecklist = null;
        if (config?.Agents is not null || (_editingCustomFamilyAgents && _selectedCustomFamilyAgents.Count > 0))
        {
            explicitForChecklist = new List<string>();
            if (config?.Agents is not null) explicitForChecklist.AddRange(config.Agents);
            if (_editingCustomFamilyAgents)
            {
                explicitForChecklist.AddRange(_selectedCustomFamilyAgents.OrderBy(a => a, StringComparer.Ordinal));
            }
        }
        var compactSelectableAgents = ConfigDataSource.CustomAgentOptions(report, explicitForChecklist, includeAll: false);
        var allSelectableAgents = ConfigDataSource.CustomAgentOptions(report, explicitForChecklist, includeAll: true);
        var displayedSelectableAgents = _showAllCustomAgents ? allSelectableAgents : compactSelectableAgents;
        var configChoice = FamilyScopeText.Choice(config?.Agents);
        if (_pendingFamilyScopeChoice == configChoice)
        {
            _pendingFamilyScopeChoice = null;
        }
        var effectiveChoice = _editingCustomFamilyAgents
            ? FamilyScopeChoice.Custom
            : (_pendingFamilyScopeChoice ?? configChoice);
        var activeCustomSelection = _editingCustomFamilyAgents && _selectedCustomFamilyAgents.Count > 0
            ? _selectedCustomFamilyAgents
            : FamilyScopeText.InitialCustomSelection(config?.Agents, compactSelectableAgents, detectedAgents);

        IReadOnlyList<string>? displayAgents = config?.Agents;
        if (_editingCustomFamilyAgents && _selectedCustomFamilyAgents.Count > 0)
        {
            displayAgents = FamilyScopeText.OrderedCustomAgents(_selectedCustomFamilyAgents, allSelectableAgents);
        }
        else if (_pendingFamilyScopeChoice is { } pendingChoice)
        {
            displayAgents = pendingChoice switch
            {
                FamilyScopeChoice.All => new[] { "all" },
                FamilyScopeChoice.AllExceptAntigravity => new[] { "all", "-antigravity" },
                FamilyScopeChoice.Antigravity => new[] { "antigravity" },
                _ => config?.Agents,
            };
        }
        var scopeDisplay = FamilyScopeText.AgentsText(displayAgents);
        // Mac 的 reconcilePendingFamilyScope：写完并且重读到的值对上了才放掉本地值，
        // 被别的刷新顶掉时不会闪回旧日期。
        if (_familySinceWrites == 0 && _pendingSince is { } written &&
            string.Equals(written.Value ?? "", config?.Since ?? "", StringComparison.Ordinal))
        {
            _pendingSince = null;
        }
        // 范围说明和日期选择器用同一个值（Mac 的 effectiveFamilySince）：选了 / 清掉马上跟着变。
        var since = _pendingSince is { } pending ? pending.Value : config?.Since;
        if (since is { Length: > 0 })
        {
            scopeDisplay = $"{scopeDisplay} · {L10n.TrL(null, "settings.family.scope.since_date", since)}";
        }

        var rows = new List<Control>
        {
            InfoRow(Ui.Text(L10n.TrL(null, "settings.family.scope.label", scopeDisplay),
                Type.CaptionSize, null, Palette.Secondary, wrap: true)),
        };

        var options = new List<string>
        {
            L10n.Tr("settings.family.scope.agents_all"),
            L10n.Tr("settings.family.scope.agents_all_except_antigravity"),
            L10n.Tr("settings.family.scope.agents_antigravity"),
            L10n.Tr("settings.family.scope.agents_custom_picker"),
        };
        var selectedIndex = (int)effectiveChoice;
        var picker = Picker.Make(options, selectedIndex, index =>
        {
            if (index == selectedIndex) return;
            var picked = (FamilyScopeChoice)index;
            if (picked == FamilyScopeChoice.Custom)
            {
                _pendingFamilyScopeChoice = null;
                _selectedCustomFamilyAgents = FamilyScopeText.InitialCustomSelection(
                    displayAgents, compactSelectableAgents, detectedAgents);
                _editingCustomFamilyAgents = true;
                Rebuild();
                return;
            }
            _editingCustomFamilyAgents = false;
            _selectedCustomFamilyAgents.Clear();
            _showAllCustomAgents = false;
            _pendingFamilyScopeChoice = picked;
            Rebuild();
            EnqueueFamilyAgentsWrite(FamilyScopeText.ConfigArgumentForChoice(picked));
        }, enabled: _services.CanEditSubscriptions);
        rows.Add(RowControl(L10n.Tr("settings.family.scope.agents_choice"), null, picker));

        if (effectiveChoice == FamilyScopeChoice.Custom)
        {
            var customBox = Ui.V(6);
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
            var rowCount = (displayedSelectableAgents.Count + 1) / 2;
            for (var r = 0; r < rowCount; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            }
            var agentLabels = report?.AgentLabels();
            for (var i = 0; i < displayedSelectableAgents.Count; i++)
            {
                var agent = displayedSelectableAgents[i];
                var isChecked = activeCustomSelection.Contains(agent);
                var canToggle = _services.CanEditSubscriptions && !(isChecked && activeCustomSelection.Count <= 1);
                var label = agentLabels?.GetValueOrDefault(agent)
                            ?? AgentColors.DefaultLabels.GetValueOrDefault(agent, agent);

                var check = Ui.SmallCheckBox(isChecked, canToggle);
                check.VerticalAlignment = VerticalAlignment.Center;
                check.HorizontalAlignment = HorizontalAlignment.Left;
                check.IsCheckedChanged += (_, _) =>
                {
                    ToggleCustomFamilyAgent(agent, check.IsChecked == true, allSelectableAgents, activeCustomSelection);
                };

                var itemRow = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"),
                    Margin = new Thickness(i % 2 == 1 ? 6 : 0, 3, i % 2 == 0 ? 6 : 0, 3),
                };
                Grid.SetColumn(check, 0);
                itemRow.Children.Add(check);

                var dot = Ui.Dot(agent, 7);
                dot.Margin = new Thickness(6, 0, 6, 0);
                Grid.SetColumn(dot, 1);
                itemRow.Children.Add(dot);

                var text = Ui.Text(label, Type.CaptionSize, null,
                    _services.CanEditSubscriptions ? Palette.Foreground : Palette.Secondary, maxLines: 1);
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                text.VerticalAlignment = VerticalAlignment.Center;
                if (canToggle)
                {
                    var labelHit = new Clickable(text, () =>
                        ToggleCustomFamilyAgent(agent, !isChecked, allSelectableAgents, activeCustomSelection),
                        radius: 4, hoverFill: false);
                    Grid.SetColumn(labelHit, 2);
                    itemRow.Children.Add(labelHit);
                }
                else
                {
                    Grid.SetColumn(text, 2);
                    itemRow.Children.Add(text);
                }

                Grid.SetRow(itemRow, i / 2);
                Grid.SetColumn(itemRow, i % 2);
                grid.Children.Add(itemRow);
            }

            // 分组里再套一层淡底（分组本身已经是淡底，这里再叠 5% 前景色）。
            customBox.Children.Add(new Border
            {
                Child = grid,
                Background = Palette.Tint(0.05),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6),
            });
            if (allSelectableAgents.Count > compactSelectableAgents.Count)
            {
                var toggleLabel = _showAllCustomAgents
                    ? L10n.Tr("settings.family.scope.show_fewer_agents")
                    : L10n.TrL(null, "settings.family.scope.show_all_agents", allSelectableAgents.Count);
                var toggleLink = Ui.LinkButton(toggleLabel, () =>
                {
                    _showAllCustomAgents = !_showAllCustomAgents;
                    Rebuild();
                }, Type.CaptionSize);
                toggleLink.HorizontalAlignment = HorizontalAlignment.Left;
                customBox.Children.Add(toggleLink);
            }
            customBox.Children.Add(SettingsNote(L10n.Tr("settings.family.scope.custom_hint")));
            rows.Add(new Border
            {
                Child = customBox,
                Padding = new Thickness(Metrics.RowInset, 4, Metrics.RowInset, 10),
            });
        }

        rows.Add(DisclosureRow("family:advanced", L10n.Tr("settings.family.scope.advanced"), _familyAdvanced, () =>
        {
            _familyAdvanced = !_familyAdvanced;
            Rebuild();
        }));

        if (_familyAdvanced)
        {
            var advanced = Ui.V(6);
            var date = ParseSince(since);
            // 和 Mac 一样：日期选择器，选中即写入。还没设过时用水印显示今天（这样选今天也能触发写入）。
            var datePicker = new CalendarDatePicker
            {
                SelectedDate = date,
                DisplayDate = date ?? DateTime.Today,
                Watermark = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                SelectedDateFormat = CalendarDatePickerFormat.Custom,
                CustomDateFormatString = "yyyy-MM-dd",
                FontSize = Type.CaptionSize,
                MinHeight = 32,
                Width = 150,
                IsEnabled = _services.CanEditSubscriptions,
                Tag = new Ui.FieldTag("family.since", ""),
            };
            datePicker.SelectedDateChanged += (_, _) =>
            {
                if (_rebuilding || datePicker.SelectedDate is not { } picked) return;
                var value = picked.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (date is { } previous && previous == picked.Date) return;
                SetFamilySince(value);
            };
            var dateRow = Ui.H(8);
            dateRow.Children.Add(datePicker);
            if (!string.IsNullOrEmpty(since))
            {
                dateRow.Children.Add(Ui.StandardButton(L10n.Tr("settings.family.scope.clear_date"),
                    () => SetFamilySince(null), enabled: _services.CanEditSubscriptions));
            }
            var dateBlock = Ui.V(4);
            dateBlock.Children.Add(Ui.Text(L10n.Tr("settings.family.scope.start_date"), Type.CaptionSize,
                FontWeight.SemiBold, Palette.Secondary));
            dateBlock.Children.Add(dateRow);
            advanced.Children.Add(dateBlock);
            advanced.Children.Add(SettingsNote(L10n.Tr("settings.family.scope.advanced_note")));
            rows.Add(new Border
            {
                Child = advanced,
                Padding = new Thickness(Metrics.RowInset, 4, Metrics.RowInset, 12),
            });
        }

        if (_familyScopeError is { } scopeError)
        {
            rows.Add(InfoRow(Ui.Text(scopeError, Type.CaptionSize, null, Palette.Bad, wrap: true,
                selectable: true)));
        }
        return rows;
    }

    private static DateTime? ParseSince(string? since) =>
        since is { Length: >= 10 } && DateTime.TryParseExact(since[..10], "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : null;

    /// <summary>写 <c>family.since</c>：写完重读报告前先按新值显示；失败时撤回并把原因写在下面。</summary>
    private void SetFamilySince(string? value)
    {
        _familyScopeError = null;
        _pendingSince = new PendingSince(value);
        _familySinceWrites++;
        Rebuild();
        Task.Run(() =>
        {
            string? error = null;
            try
            {
                _services.Config.SetFamilySince(value);
                _services.Refresh();
            }
            catch (Exception e)
            {
                error = e.Message;
            }
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _familySinceWrites--;
                if (error is not null)
                {
                    _pendingSince = null;
                    _familyScopeError = error;
                }
                if (!_detached) Rebuild();
            });
            _services.NotifyChanged();
        });
    }

    private static Control FamilyStatusRow(TextBlock status, StateButton reportNow)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(status, 0);
        row.Children.Add(status);
        Grid.SetColumn(reportNow, 1);
        row.Children.Add(reportNow);
        return new Border
        {
            Child = row,
            Padding = new Thickness(Metrics.RowInset, 8, Metrics.RowInset, 10),
        };
    }

    private void ToggleCustomFamilyAgent(
        string agent,
        bool isSelected,
        IReadOnlyList<string> selectableAgents,
        IReadOnlySet<string> currentSelected)
    {
        if (!_services.CanEditSubscriptions) return;
        var next = FamilyScopeText.ToggleCustomAgent(currentSelected, agent, isSelected);
        if (next is null) return;
        _editingCustomFamilyAgents = true;
        _selectedCustomFamilyAgents = next;
        _pendingFamilyScopeChoice = null;
        var ordered = FamilyScopeText.OrderedCustomAgents(next, selectableAgents);
        Rebuild();
        EnqueueFamilyAgentsWrite(string.Join(",", ordered));
    }

    /// <summary>串行合并连续的 family.agents 写入，避免快速连点复选框时并发写配置文件。</summary>
    private void EnqueueFamilyAgentsWrite(string? agentsArg)
    {
        _familyScopeError = null;
        lock (_familyAgentsWriteLock)
        {
            _pendingFamilyAgentsArg = agentsArg;
            _hasPendingFamilyAgentsWrite = true;
            if (_writingFamilyAgents) return;
            _writingFamilyAgents = true;
        }
        Task.Run(() =>
        {
            while (true)
            {
                string? next;
                lock (_familyAgentsWriteLock)
                {
                    if (!_hasPendingFamilyAgentsWrite)
                    {
                        _writingFamilyAgents = false;
                        break;
                    }
                    next = _pendingFamilyAgentsArg;
                    _hasPendingFamilyAgentsWrite = false;
                }
                try
                {
                    _services.Config.SetFamilyAgents(next);
                    _services.Refresh();
                }
                catch (Exception e)
                {
                    // 和 Mac 一样：显示原因，丢掉排队的写入和没落盘的选择。
                    lock (_familyAgentsWriteLock)
                    {
                        _hasPendingFamilyAgentsWrite = false;
                        _writingFamilyAgents = false;
                    }
                    var message = e.Message;
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        _familyScopeError = message;
                        _pendingFamilyScopeChoice = null;
                        _editingCustomFamilyAgents = false;
                        _selectedCustomFamilyAgents.Clear();
                        if (!_detached) Rebuild();
                    });
                    _services.NotifyChanged();
                    return;
                }
                _services.NotifyChanged();
            }
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                bool idle;
                lock (_familyAgentsWriteLock)
                {
                    idle = !_writingFamilyAgents && !_hasPendingFamilyAgentsWrite;
                }
                if (idle) _pendingFamilyScopeChoice = null;
                if (!_detached) Rebuild();
            });
        });
    }

    // MARK: - Projects

    private Control ProjectsSection()
    {
        var hidden = ProjectPrefs.Parse(S.Str(SettingsKeys.HiddenProjects, ""));
        var unhide = Ui.StandardButton(L10n.Tr("settings.unhide_all"), () =>
        {
            Set(SettingsKeys.HiddenProjects, "");
        }, enabled: hidden.Count > 0);
        return GroupedSection(L10n.Tr("settings.section.projects"),
        [
            RowControl(L10n.TrL(null, "settings.hidden_projects_count", hidden.Count),
                L10n.Tr("settings.projects_note"), unhide),
        ]);
    }

    // MARK: - Quota reset

    private Control QuotaSection()
    {
        // 和 Mac 一样收在「Edit reset times」折叠组里，默认收起。
        var rows = new List<Control>
        {
            DisclosureRow("quota:manage", L10n.Tr("settings.quota.manage"), _showQuotaSettings, () =>
            {
                _showQuotaSettings = !_showQuotaSettings;
                Rebuild();
            }),
        };
        if (!_showQuotaSettings) return GroupedSection(L10n.Tr("settings.section.quota_reset"), rows);

        if (_services.Report is { } report)
        {
            var agents = SettingsAgentList.QuotaAgents(report);
            if (agents.Count == 0)
            {
                rows.Add(InfoRow(Ui.Text(L10n.Tr("settings.no_reset_info"), Type.CaptionSize, null,
                    Palette.Secondary)));
            }
            // 每个 agent 一张独立卡片（Windows 11 设置页里一项一卡）。
            foreach (var agent in agents)
            {
                if (_quotaCache.TryGetValue(agent, out var cached))
                {
                    Detached(cached).Update(report);
                }
                else
                {
                    cached = _quotaCache[agent] = new QuotaResetRow(_services, agent, report);
                }
                rows.Add(cached);
            }
        }
        else
        {
            rows.Add(InfoRow(SettingsNote(L10n.Tr("settings.no_data_loaded"))));
        }
        rows.Add(InfoRow(SettingsNote(L10n.Tr("settings.quota_note"))));
        return GroupedSection(L10n.Tr("settings.section.quota_reset"), rows);
    }

    // MARK: - Subscriptions

    private Control SubscriptionsSection()
    {
        var rows = new List<Control>();
        if (_services.Report is { } report)
        {
            var agentLabels = report.AgentLabels();
            string LabelOf(string agent) => agentLabels.GetValueOrDefault(agent)
                                            ?? AgentColors.DefaultLabels.GetValueOrDefault(agent, agent);

            var agents = SettingsAgentList.SubscriptionAgents(report, _editingAgent);
            if (_routedAgent is { } routed && !agents.Contains(routed)) agents.Add(routed);
            var visible = SettingsTabs.VisibleSubscriptionAgents(agents, report, _editingAgent, _routedAgent,
                _addingSubscriptionAgent);

            foreach (var agent in visible)
            {
                var current = report.Subscriptions?.TryGetValue(agent, out var sub) == true ? sub : null;
                var accounts = agent == "antigravity" ? report.AntigravityAccounts : null;
                if (_subscriptionCache.TryGetValue(agent, out var row))
                {
                    Detached(row).Update(LabelOf(agent), current, report.Currency, accounts);
                }
                else
                {
                    var editing = agent == _editingAgent || agent == _addingSubscriptionAgent;
                    row = _subscriptionCache[agent] = new SubscriptionSettingsRow(_services, agent, LabelOf(agent),
                        current, report.Currency, editing, accounts,
                        expanded: editing || agent == _routedAgent);
                    row.CancelledUnconfigured = () => CancelAddedSubscription(agent);
                }
                _subscriptionRows[agent] = row;
                rows.Add(row);
            }

            if (visible.Count == 0)
            {
                rows.Add(InfoRow(Ui.Text(L10n.Tr("settings.no_subscription_info"), Type.CaptionSize, null,
                    Palette.Secondary, wrap: true)));
            }
            var available = agents.Where(a => !visible.Contains(a)).ToList();
            if (available.Count > 0) rows.Add(AddSubscriptionRow(available, LabelOf));
        }
        else
        {
            rows.Add(InfoRow(SettingsNote(L10n.Tr("settings.no_data_loaded"))));
        }
        rows.Add(InfoRow(SettingsNote(L10n.Tr("settings.subscriptions_note"))));
        return GroupedSection(L10n.Tr("settings.section.subscriptions"), rows);
    }

    /// <summary>「Add subscription」菜单：列出还没有任何订阅 / 额度信息的 agent。</summary>
    private Control AddSubscriptionRow(IReadOnlyList<string> available, Func<string, string> labelOf)
    {
        var add = Ui.StandardButton(L10n.Tr("settings.add_subscription"), () => { },
            enabled: _services.CanEditSubscriptions && !_services.IsLoading, size: Type.CaptionSize);
        if (add is Button button)
        {
            var menu = new MenuFlyout();
            foreach (var agent in available)
            {
                var item = new MenuItem { Header = labelOf(agent) };
                item.Click += (_, _) => AddSubscription(agent);
                menu.Items.Add(item);
            }
            button.Flyout = menu;
        }
        add.HorizontalAlignment = HorizontalAlignment.Left;
        return new Border { Child = add, Padding = new Thickness(Metrics.RowInset, 8) };
    }

    private void AddSubscription(string agent)
    {
        _addingSubscriptionAgent = agent;
        // 之前删掉过订阅的行还在缓存里：丢掉它，新行直接打开编辑表单。
        _subscriptionCache.Remove(agent);
        Rebuild();
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!_detached && _subscriptionRows.TryGetValue(agent, out var row)) row.BringIntoView();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void CancelAddedSubscription(string agent)
    {
        if (_addingSubscriptionAgent != agent) return;
        _addingSubscriptionAgent = null;
        _subscriptionCache.Remove(agent);
        Rebuild();
    }

    // MARK: - 卡片的组织方式

    /// <summary>一个分组（Mac <c>PanelSection(inset: true)</c>）：标题 + 一层淡底里依次排开的行。</summary>
    private static Control GroupedSection(string title, IEnumerable<Control> rows)
    {
        var column = new StackPanel { Orientation = Orientation.Vertical };
        foreach (var row in rows) column.Children.Add(row);

        var group = Chrome.Group(column, 0, 2);
        group.ClipToBounds = true;
        var box = new StackPanel { Orientation = Orientation.Vertical, Spacing = 6 };
        box.Children.Add(Chrome.SectionHeader(title, Metrics.RowInset));
        box.Children.Add(group);
        return box;
    }
}

/// <summary>让对象初始化的写法短一点（只在设置页内部用）。</summary>
internal static class ControlExtensions
{
    public static T Also<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }
}
