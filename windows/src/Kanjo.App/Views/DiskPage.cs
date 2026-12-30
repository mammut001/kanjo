using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// 磁盘页（DiskView.swift）：警告 / 刷新失败横幅 → Hero（总量 / 可回收 / 扫描时间 + 重扫提示 / ledger 说明）
/// → 已合并的工作树 → Older than 分段 → By agent（可展开、逐条勾选、状态徽章）→ 清理条 → dry-run 计划卡 → 结果卡。
/// </summary>
public sealed class DiskPage : Grid, ISnapshotPage
{
    /// <summary>构造次数。磁盘数据更新应在原页面上重建，选中和展开才不会丢。</summary>
    public static int ConstructionCount;

    /// <summary>截图模式：交出页面内容（不含滚动容器），由面板按整页高度渲染。</summary>
    public Control SnapshotBody
    {
        get
        {
            var content = _scroll.Content as Control ?? new Panel();
            _scroll.Content = null;
            // 顶部横幅和底部清理条（选中条目时）也一起拼进整页高度。
            var banners = _bannerHost.Child;
            var bar = _barHost.Child;
            if (banners is null && bar is null) return content;
            _bannerHost.Child = null;
            _barHost.Child = null;
            var box = Ui.V(0);
            if (banners is not null) box.Children.Add(banners);
            box.Children.Add(content);
            if (bar is not null) box.Children.Add(bar);
            return box;
        }
    }

    private readonly AppServices _services;
    private readonly bool _expandAll;
    private readonly bool _snapshot;
    private readonly Action _onBack;
    private readonly Action _onSettings;

    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    private DiskAge _age = DiskAge.Any;
    private bool _checking;
    private bool _applying;
    private DiskCleanPreview? _pending;
    private CleanResult? _finished;
    /// <summary>结果卡来自「清理已合并的工作树」（标题不同，过滤 not_merged 跳过项）。</summary>
    private bool _finishedMerged;
    private string? _actionError;

    // 顶部横幅 + 一个固定的滚动容器 + 底部清理条（对应 Mac 的 VStack { banners; ScrollView; cleanBar }）。
    // 滚动容器必须放在 Grid 的 `*` 行里：放进 StackPanel 拿到的是无限高度，整页就滚不动；
    // 而且它要活过每次重建，勾选 / 展开 / 换时间范围后才不会跳回顶部。
    private readonly Border _bannerHost = new();
    private readonly ScrollPage _scroll;
    private readonly Border _barHost = new();
    private readonly Panel _overlay = new();

    /// <summary>当前计划 / 结果卡里的列表，和这张卡画的是哪份计划 / 结果。</summary>
    private ScrollViewer? _cardList;
    private object? _cardKey;
    /// <summary>卡片重建后还没来得及恢复的列表位置。</summary>
    private double? _cardOffset;

    /// <summary>「Scanned N min ago」每 60 秒走一次（Mac 的 TimelineView(.periodic)）。</summary>
    private TextBlock? _scanCaption;
    private DispatcherTimer? _captionTimer;

    public DiskPage(AppServices services, bool expandAll, bool snapshot, Action onBack, Action onSettings)
    {
        ConstructionCount++;
        _services = services;
        _expandAll = expandAll;
        _snapshot = snapshot;
        _onBack = onBack;
        _onSettings = onSettings;

        if (expandAll && services.Disk.Report is { } report)
        {
            foreach (var agent in report.Agents) _expanded.Add(agent.Agent);
        }
        _selected.IntersectWith(Services.Disk.Report?.AllEntries.Where(e => e.IsReclaimable).Select(e => e.Id)
                                ?? []);

        RowDefinitions = new RowDefinitions("*");
        _scroll = new ScrollPage(snapshot);
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        layout.Children.Add(_bannerHost);
        Grid.SetRow(_scroll, 1);
        layout.Children.Add(_scroll);
        Grid.SetRow(_barHost, 2);
        layout.Children.Add(_barHost);
        Children.Add(layout);
        Children.Add(_overlay);
        _services.Disk.Changed += OnDiskChanged;
        // 面板重建会换掉整个页面：脱离视觉树时退订，避免旧页面越积越多。
        DetachedFromVisualTree += (_, _) =>
        {
            _services.Disk.Changed -= OnDiskChanged;
            _captionTimer?.Stop();
            _captionTimer = null;
        };
        if (!snapshot)
        {
            AttachedToVisualTree += (_, _) =>
            {
                _captionTimer?.Stop();
                _captionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
                _captionTimer.Tick += (_, _) => UpdateScanCaption();
                _captionTimer.Start();
            };
        }
        Rebuild();

        if (!snapshot && !_services.Disk.IsLoading &&
            ((!_services.Disk.HasReport && _services.Disk.Error is null) || _services.Disk.IsStale()))
        {
            _services.Disk.Refresh();
        }
    }

    private AppServices Services => _services;

    private void OnDiskChanged()
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild);
            return;
        }
        Rebuild();
    }

    public void Rebuild()
    {
        if (_expandAll && _services.Disk.Report is { } r)
        {
            foreach (var agent in r.Agents) _expanded.Add(agent.Agent);
        }
        var reclaimable = _services.Disk.Report?.AllEntries.Where(e => e.IsReclaimable).Select(e => e.Id)
            .ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal);
        _selected.IntersectWith(reclaimable);

        var keepOffset = !_snapshot ? _scroll.TargetOffset : 0;
        var report = _services.Disk.Report;
        _scanCaption = null;
        _bannerHost.Child = report is not null ? Banners(report) : null;
        _scroll.KeepKeyboardFocus();
        _scroll.Content = report is not null ? LoadedContent(report)
            : _services.Disk.Error is { } error ? Failure(error)
            : Loading();
        _barHost.Child = report is not null && _selected.Count > 0 ? CleanBar(report) : null;
        if (keepOffset > 0) _scroll.RestoreOffsetLater(keepOffset);

        RebuildOverlay();
    }

    private void UpdateScanCaption()
    {
        if (_scanCaption is null || _services.Disk.Report is not { } report) return;
        _scanCaption.Text = DiskScanCaption.Text(report, DateTimeOffset.UtcNow);
    }

    /// <summary>有旧数据时的两条横幅：报告版本比应用新 / 最近一次扫描失败。</summary>
    private Control? Banners(DiskReport report)
    {
        var error = _services.Disk.Error;
        if (!report.IsNewerSchema && error is null) return null;
        var box = Ui.V(6);
        box.Margin = new Thickness(Metrics.PagePadding, 10, Metrics.PagePadding, 0);
        if (report.IsNewerSchema)
        {
            box.Children.Add(Widgets.StatusBlock(false,
            [
                Ui.Text(L10n.TrL(null, "disk.schema_warning", report.SchemaVersion, Contract.SupportedSchemaVersion),
                    10.5, FontWeight.Medium, Palette.WarnInk, wrap: true),
            ], Icons.WarnTriangle(10.5, Palette.WarnInk)));
        }
        if (error is not null)
        {
            box.Children.Add(Widgets.StatusBlock(true,
            [
                Ui.Text(L10n.Tr("menu.refresh_failed_banner"), 10.5, FontWeight.SemiBold, Palette.Bad),
                Ui.Text(error, 10.5, FontWeight.Medium, Palette.Bad, wrap: true, selectable: true),
            ], Icons.ErrorOctagon(10.5, Palette.Bad)));
        }
        return box;
    }

    private Control Back() => Widgets.BackButton(L10n.Tr("disk.navigation.overview"), _onBack);

    /// <summary>Mac：<c>VStack { back; Spacer; 转圈; 文字; Spacer }</c> —— 返回按钮水平居中，其余在剩下的高度里居中。</summary>
    private Control Loading()
    {
        var page = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Margin = new Thickness(Metrics.PagePadding, 12, Metrics.PagePadding, 0),
            // 滚动页会把内容拉到视口高；截图模式没有视口，和 LoadingPage 一样靠最小高度。
            MinHeight = Metrics.PanelHeight - 110,
        };
        var back = Back();
        back.HorizontalAlignment = HorizontalAlignment.Center;
        back.Margin = new Thickness(Metrics.BackInset, 0, 0, 0);
        page.Children.Add(back);

        var box = Ui.V(8);
        box.VerticalAlignment = VerticalAlignment.Center;
        box.Children.Add(new Spinner(16) { HorizontalAlignment = HorizontalAlignment.Center });
        var text = Ui.Text(L10n.Tr("disk.loading"), 11, null, Palette.Secondary);
        text.TextAlignment = TextAlignment.Center;
        box.Children.Add(text);
        Grid.SetRow(box, 1);
        page.Children.Add(box);
        return page;
    }

    private Control Failure(string message)
    {
        var box = Ui.V(12);
        // Mac：.padding(pagePadding).padding(.top, 12)。
        box.Margin = new Thickness(Metrics.PagePadding, Metrics.PagePadding + 12, Metrics.PagePadding,
            Metrics.PagePadding);
        var back = Back();
        back.Margin = new Thickness(Metrics.BackInset, 0, 0, 0);
        box.Children.Add(back);
        var title = Ui.H(4);
        title.Children.Add(Icons.ErrorOctagon(14, Palette.Bad));
        title.Children.Add(Ui.Text(L10n.Tr("disk.error_title"), 14, FontWeight.SemiBold, Palette.Bad));
        box.Children.Add(title);
        box.Children.Add(new Border
        {
            Child = Ui.Text(message, 11, null, Palette.Foreground, wrap: true, mono: true, selectable: true),
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(8),
            Background = Palette.BadFill,
        });
        box.Children.Add(Ui.Text(L10n.TrL(null, "settings.current_source", _services.Disk.SourceDescription), 10.5, null,
            Palette.Secondary, wrap: true, selectable: true));
        var actions = Ui.H(8);
        actions.Children.Add(Ui.ProminentButton(L10n.Tr("common.retry"), () => _services.Disk.Refresh(rescan: true)));
        actions.Children.Add(Ui.BorderedButton(L10n.Tr("menu.open_settings"), _onSettings));
        box.Children.Add(actions);
        box.Children.Add(Ui.Text(L10n.Tr("disk.expected_json"), 10.5, null, Palette.Secondary, wrap: true));
        return box;
    }

    private Control LoadedContent(DiskReport report)
    {
        var agents = report.Agents.OrderByDescending(a => a.Bytes).ToList();
        var maxBytes = agents.Count == 0 ? 0 : agents.Max(a => a.Bytes);

        var root = Ui.V(Metrics.SectionSpacing);
        var back = Back();
        back.Margin = new Thickness(Metrics.BackInset, 0, 0, 0);
        root.Children.Add(back);
        root.Children.Add(Hero(report));
        if (report.AllEntries.Any(e => e.Kind == DiskKind.Worktrees) || AutoCleanMerged ||
            _services.Disk.AutoCleanRecord is not null)
        {
            root.Children.Add(MergedSection(report));
        }
        root.Children.Add(AgePicker().WithMargin(Metrics.RowInset, 0, Metrics.RowInset, 0));

        var content = Ui.V(12);
        if (agents.Count == 0)
        {
            content.Children.Add(Ui.Text(L10n.Tr("disk.no_disk_usage"), 11, null, Palette.Secondary));
        }
        foreach (var agent in agents) content.Children.Add(AgentBlock(agent, maxBytes));
        var section = Chrome.Section(L10n.Tr("disk.by_agent"), content);
        root.Children.Add(section);

        if (_actionError is { } banner && _pending is null)
        {
            root.Children.Add(Widgets.StatusBlock(true,
                [Ui.Text(banner, 10.5, FontWeight.Medium, Palette.Bad, wrap: true, selectable: true)],
                Icons.ErrorOctagon(10.5, Palette.Bad))
                .WithMargin(Metrics.RowInset, 0, Metrics.RowInset, 0));
        }

        var footer = Ui.Text(
            L10n.TrL(null, "overview.generated_footer", Fmt.Timestamp(report.GeneratedAt), report.SchemaVersion),
            10, null, Palette.Tertiary);
        ToolTip.SetTip(footer, _services.Disk.SourceDescription);
        root.Children.Add(footer.WithMargin(Metrics.RowInset, 0, Metrics.RowInset, 0));

        root.Margin = new Thickness(Metrics.PagePadding, 12, Metrics.PagePadding, 10);
        return root;
    }

    private Control Hero(DiskReport report)
    {
        var box = Ui.V(6);
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 8 };
        var left = Ui.V(1);
        left.Children.Add(Ui.Text(L10n.Tr("disk.total"), 11, null, Palette.Secondary));
        left.Children.Add(Widgets.HeroAmount(Fmt.Bytes(report.TotalBytes), 24));
        var share = report.TotalBytes > 0 ? report.ReclaimableBytes / (double)report.TotalBytes : 0;
        top.Children.Add(Tide.Card(TideTone.Quota, 0.5, left));

        var right = Ui.V(1);
        var reclaimLabel = Ui.Text(L10n.Tr("disk.reclaimable"), 11, null, Palette.Secondary);
        right.Children.Add(reclaimLabel);
        var reclaim = Widgets.HeroAmount(Fmt.Bytes(report.ReclaimableBytes), 24);
        right.Children.Add(reclaim);
        // 水位 = 可清理的占总占用的比例。
        var reclaimCard = Tide.Card(TideTone.Plan, share, right);
        Grid.SetColumn(reclaimCard, 1);
        top.Children.Add(reclaimCard);
        box.Children.Add(top);

        var captionRow = Ui.H(4);
        // 和 Mac 一样按真实时钟算「Scanned N min ago」（DiskView 里是 TimelineView(.now)），
        // 不用截图模式的固定时间：扫描时间本身就是数据里的值。
        _scanCaption = Ui.Text(DiskScanCaption.Text(report, DateTimeOffset.UtcNow), 10.5, null, Palette.Secondary);
        captionRow.Children.Add(_scanCaption);
        // `disk:expanded` 的 Mac 参考图是在重扫过程中截的：这里同样显示「· rescanning…」+ 转圈。
        if (_services.Disk.IsRescanning || (_snapshot && _expandAll))
        {
            // 资源串本身带「· 」前缀（Swift 里是独立的一段 Text）。
            captionRow.Children.Add(Ui.Text(L10n.Tr("disk.rescanning"), 10.5, null, Palette.Secondary));
            captionRow.Children.Add(new Spinner(9));
        }
        captionRow.Margin = new Thickness(Metrics.RowInset, 0);
        box.Children.Add(captionRow);

        // Grid 而不是横向 StackPanel：说明要能换行。
        var note = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Margin = new Thickness(Metrics.RowInset, 0),
        };
        var info = Icons.InfoCircle(10, Palette.Tertiary);
        info.VerticalAlignment = VerticalAlignment.Top;
        info.Margin = new Thickness(0, 3, 4, 0);
        note.Children.Add(info);
        var noteText = Ui.Text(L10n.Tr("disk.ledger_note"), 10.5, null, Palette.Tertiary, wrap: true,
            selectable: true);
        Grid.SetColumn(noteText, 1);
        note.Children.Add(noteText);
        box.Children.Add(note);
        return box;
    }

    private bool AutoCleanMerged => _services.Settings.Bool(SettingsKeys.DiskAutoCleanMergedWorktrees, false);

    /// <summary>已合并的工作树：一行汇总、清理按钮、自动清理开关和上一次自动清理的结果。</summary>
    private Control MergedSection(DiskReport report)
    {
        var summary = new MergedWorktreeSummary(report);
        var box = Ui.V(8);
        if (!summary.IsEmpty)
        {
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            var icon = Icons.Merge(11, Palette.Good);
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(0, 3, 6, 0);
            line.Children.Add(icon);
            var text = Ui.Text(summary.Text, 12, FontWeight.Medium, wrap: true);
            Grid.SetColumn(text, 1);
            line.Children.Add(text);
            box.Children.Add(line);

            if (summary.ReclaimableCount > 0)
            {
                var clean = Ui.StandardButton(L10n.Tr("disk.merged.clean_button"), DryRunMerged,
                    enabled: !_checking && !_applying && _pending is null, size: 11.5);
                box.Children.Add(HoverTip.Around(clean, L10n.Tr("disk.merged.clean_help")));
            }
            else
            {
                box.Children.Add(Ui.Text(L10n.Tr("disk.merged.none_ready"), 10.5, null, Palette.Secondary,
                    wrap: true));
            }
        }

        if (_services.Disk.AutoCleanRecord is { } record)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            var check = Icons.CheckCircle(11, Palette.Good);
            check.VerticalAlignment = VerticalAlignment.Top;
            check.Margin = new Thickness(0, 3, 6, 0);
            row.Children.Add(check);
            var line = Ui.Text(MergedWorktreeAutoClean.Line(record.Result, record.Date), 11, null, wrap: true);
            Grid.SetColumn(line, 1);
            row.Children.Add(line);
            var dismiss = new Clickable(Icons.Close(9, Palette.Tertiary), _services.Disk.DismissAutoCleanRecord,
                L10n.Tr("disk.merged.dismiss"), radius: 4)
            {
                VerticalAlignment = VerticalAlignment.Top,
                Padding = new Thickness(4),
                Margin = new Thickness(4, 0, 0, 0),
            };
            Grid.SetColumn(dismiss, 2);
            row.Children.Add(dismiss);
            box.Children.Add(row);
        }

        var option = Ui.V(3);
        var toggle = new CheckBox
        {
            Content = L10n.Tr("disk.merged.auto_toggle"),
            IsChecked = AutoCleanMerged,
            FontSize = 11.5,
            MinHeight = 24,
            MinWidth = 0,
        };
        toggle.IsCheckedChanged += (_, _) =>
        {
            var on = toggle.IsChecked == true;
            _services.Settings.Set(SettingsKeys.DiskAutoCleanMergedWorktrees, on);
            // 打开后立刻扫描一次，扫描结束时 DiskStore 会按开关运行清理。
            if (on && !_snapshot) _services.Disk.Refresh(rescan: true);
            Rebuild();
        };
        option.Children.Add(toggle);
        option.Children.Add(Ui.Text(L10n.Tr("disk.merged.auto_explanation"), 10.5, null, Palette.Secondary, wrap: true)
            .WithMargin(28, 0, 0, 0));
        box.Children.Add(option);

        return Chrome.Section(L10n.Tr("disk.merged.section"), box);
    }

    private Control AgePicker()
    {
        var box = Ui.V(4);
        box.Children.Add(Ui.Text(L10n.Tr("disk.older_than"), 11, null, Palette.Secondary));
        var options = DiskAges.All.Select(a => a.Label()).ToList();
        var locked = _checking || _applying || _pending is not null;
        var segmented = new SegmentedControl(options, DiskAges.All.ToList().IndexOf(_age), index =>
        {
            if (_checking || _applying || _pending is not null) return;
            _age = DiskAges.All[index];
            Rebuild();
        }, onCanvas: true)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = !locked,
            Opacity = locked ? 0.55 : 1,
        };
        box.Children.Add(HoverTip.Around(segmented, L10n.Tr("disk.age_help")));
        return box;
    }

    private Control AgentBlock(DiskAgent agent, long maxBytes)
    {
        var open = _expanded.Contains(agent.Agent);
        var fraction = maxBytes > 0 ? agent.Bytes / (double)maxBytes : 0;

        var box = Ui.V(6);
        var header = Ui.V(5);
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };
        var left = Ui.H(6);
        left.Children.Add(BrandTile.Create(agent.Agent, 24));
        // 名称、分隔点、大小放进同一个 TextBlock：共用一条基线（Mac 的 .firstTextBaseline）。
        var title = Ui.Text("", 12);
        title.Text = null;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Inlines!.Add(new Run(agent.Label));
        title.Inlines.Add(new Run("  ·  ") { Foreground = Palette.Tertiary });
        title.Inlines.Add(new Run(Fmt.Bytes(agent.Bytes))
        {
            FontWeight = FontWeight.Medium,
            FontFamily = Type.Rounded,
        });
        left.Children.Add(title);
        Grid.SetColumn(left, 0);
        line.Children.Add(left);
        var chevron = Icons.Chevron(open, 9, Palette.Tertiary);
        chevron.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(chevron, 3);
        line.Children.Add(chevron);
        header.Children.Add(line);
        header.Children.Add(new FractionBar(Palette.Agent(agent.Agent), fraction));

        var toggle = new Clickable(header, () =>
        {
            if (!_expanded.Remove(agent.Agent)) _expanded.Add(agent.Agent);
            Rebuild();
        }, open ? L10n.TrL(null, "disk.hide_agent_entries", agent.Label)
            : L10n.TrL(null, "disk.show_agent_entries", agent.Label), radius: 4);
        box.Children.Add(toggle);

        if (open)
        {
            var list = Ui.V(0);
            list.Margin = new Thickness(0, 2, 0, 0);
            for (var i = 0; i < agent.Entries.Count; i++)
            {
                list.Children.Add(EntryRow(agent.Entries[i]));
                if (i < agent.Entries.Count - 1) list.Children.Add(Widgets.RowDivider(0, 0));
            }
            box.Children.Add(list);
        }
        return box;
    }

    private Control EntryRow(DiskEntry entry)
    {
        const double slot = 16;
        var box = Ui.V(3);
        box.Margin = new Thickness(0, 6, 0, 6);

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions($"{slot},Auto,*,Auto") };
        if (entry.IsReclaimable)
        {
            // 磁盘行是「勾选若干条」的语义，所以仍然是 CheckBox（不是 ToggleSwitch）。
            var checkedNow = _selected.Contains(entry.Id);
            var locked = _checking || _applying || _pending is not null;
            var check = Ui.SmallCheckBox(checkedNow, !locked);
            check.VerticalAlignment = VerticalAlignment.Center;
            check.HorizontalAlignment = HorizontalAlignment.Center;
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true) _selected.Add(entry.Id);
                else _selected.Remove(entry.Id);
                Rebuild();
            };
            // 和 Mac 的隐藏标签一样只给读屏软件（「Clean <路径>」），不弹提示。
            AutomationProperties.SetName(check, L10n.TrL(null, "disk.clean_path", entry.Path));
            Grid.SetColumn(check, 0);
            top.Children.Add(check);
        }
        else
        {
            var spacer = new Panel { Width = slot, Height = slot };
            Grid.SetColumn(spacer, 0);
            top.Children.Add(spacer);
        }

        var badges = Ui.H(6);
        badges.Margin = new Thickness(6, 0, 0, 0);
        badges.Children.Add(Widgets.Badge(entry.RawKind));
        if (entry.IsMergedWorktree)
        {
            badges.Children.Add(Widgets.Badge(L10n.Tr("disk.badge.merged"), BadgeStyle.Good,
                L10n.TrL(null, "disk.badge.merged_help", entry.MergedInto ?? "main")));
        }
        Grid.SetColumn(badges, 1);
        top.Children.Add(badges);

        var pill = StatePill(entry);
        pill.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(pill, 3);
        top.Children.Add(pill);
        box.Children.Add(top);

        var detail = Ui.V(2);
        detail.Margin = new Thickness(slot + 6, 0, 0, 0);
        var path = new MiddleCopyText(entry.Path, 10.5, Palette.Secondary);
        ToolTip.SetTip(path, entry.Path);
        detail.Children.Add(path);
        var key = entry.Files == 1 ? "disk.file.singular" : "disk.file.plural";
        var meta = Ui.Text(
            $"{Fmt.Bytes(entry.Bytes)} · {L10n.TrL(null, key, entry.Files)} · {ShortDate.Day(entry.Newest)}",
            10.5, null, Palette.Secondary);
        if (!string.IsNullOrEmpty(entry.Note)) ToolTip.SetTip(meta, entry.Note);
        detail.Children.Add(meta);
        box.Children.Add(detail);
        return box;
    }

    private static Control StatePill(DiskEntry entry)
    {
        if (entry.Deletable == DiskDeletable.Never)
        {
            return Widgets.Badge(L10n.Tr("disk.badge.kept"), BadgeStyle.Neutral,
                L10n.Tr("disk.badge.kept_help"));
        }
        if (entry.Blocked.Count == 0)
        {
            return Widgets.Badge(L10n.Tr("disk.badge.reclaimable"), BadgeStyle.Good,
                WindowsL10n.Tr("disk.badge.reclaimable_help"));
        }
        var column = Ui.V(2);
        foreach (var reason in entry.Blocked)
        {
            var badge = Widgets.Badge(L10n.TrL(null, "disk.blocked_reason", DiskBlock.Short(reason)),
                BadgeStyle.Warn, DiskBlock.Explanation(reason));
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            column.Children.Add(badge);
        }
        return column;
    }

    private Control CleanBar(DiskReport report)
    {
        var entries = report.AllEntries.Where(e => _selected.Contains(e.Id)).ToList();
        var bytes = entries.Sum(e => e.Bytes);
        var n = entries.Count;
        var title = _checking
            ? L10n.Tr("disk.checking")
            : L10n.TrL(null, n == 1 ? "disk.clean_button.singular" : "disk.clean_button.plural", n,
                Fmt.Bytes(bytes));

        var button = Ui.ProminentButton(title, DryRun, enabled: !_checking && !_applying && _pending is null);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (button is Button enabledButton)
        {
            enabledButton.HorizontalContentAlignment = HorizontalAlignment.Center;
            enabledButton.VerticalContentAlignment = VerticalAlignment.Center;
        }
        else if (button is Border { Child: TextBlock label })
        {
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.VerticalAlignment = VerticalAlignment.Center;
            label.TextAlignment = TextAlignment.Center;
        }
        if (_checking || _applying) button.Opacity = 0.6;

        var box = Ui.V(0);
        box.Children.Add(Widgets.RowDivider(0, 0));
        var pad = new Border
        {
            Child = HoverTip.Around(button, WindowsL10n.Tr("disk.clean_help")),
            Padding = new Thickness(12, 8, 12, 8),
        };
        box.Children.Add(pad);
        return new Border
        {
            Child = box,
            Background = Palette.PanelBackground,
        };
    }

    // MARK: - 计划 / 结果卡

    private void RebuildOverlay()
    {
        // 卡片是整个重建的。同一张卡（同一份计划 / 结果）的列表要停在原处：Mac 的 ScrollView
        // 身份不变，后台重扫完、按钮换成转圈、出错时位置都不动。换了一张卡才从顶部开始。
        var key = (object?)_finished ?? _pending;
        var offset = key is not null && ReferenceEquals(key, _cardKey)
            ? _cardOffset ?? _cardList?.Offset.Y ?? 0
            : 0;
        _cardKey = key;
        _cardList = null;
        _cardOffset = null;

        _overlay.Children.Clear();
        // 没有卡片时必须清掉蒙层：有背景的空 Panel 会盖住整页、挡住点击。
        _overlay.Background = null;
        if (key is null) return;
        _overlay.Background = Palette.Scrim;
        var card = new Border
        {
            Child = _finished is { } finished ? ResultCard(finished) : PlanCard(_pending!),
            Background = Palette.CardBackground,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            Margin = new Thickness(12),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _overlay.Children.Add(card);
        if (offset > 0) RestoreCardOffset(offset);
    }

    /// <summary>布局完成后把卡里的列表滚回原处（布局前内容高度是 0，现在设会被夹回顶部）。</summary>
    private void RestoreCardOffset(double offset)
    {
        if (_cardList is not { } list) return;
        _cardOffset = offset;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            // 期间卡片又重建过：由那一次来恢复。
            if (!ReferenceEquals(list, _cardList)) return;
            list.UpdateLayout();
            _cardOffset = null;
            list.Offset = new Vector(list.Offset.X, offset);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// 卡片里的竖排（间距 10）。<paramref name="list"/> 那一行是 <c>*</c>：面板高度不够时先缩它，
    /// 下面的按钮一直留在面板里（Mac 的 VStack 里也只有 ScrollView 能被压缩）。
    /// </summary>
    private static Grid CardColumn(Control list, IReadOnlyList<Control> rows)
    {
        var column = new Grid();
        for (var i = 0; i < rows.Count; i++)
        {
            column.RowDefinitions.Add(new RowDefinition(
                ReferenceEquals(rows[i], list) ? new GridLength(1, GridUnitType.Star) : GridLength.Auto));
            if (i > 0) rows[i].Margin += new Thickness(0, 10, 0, 0);
            Grid.SetRow(rows[i], i);
            column.Children.Add(rows[i]);
        }
        return column;
    }

    private Control PlanCard(DiskCleanPreview preview)
    {
        var result = preview.Result;
        var merged = preview.Merged;
        var list = CardScroll(PlanBody(result, merged));
        var rows = new List<Control>
        {
            Ui.Text(
                merged ? L10n.Tr("disk.merged.confirm_title") : WindowsL10n.Tr("disk.card.confirm_title"),
                14, FontWeight.SemiBold),
            Ui.Text(
                merged ? L10n.Tr("disk.merged.caption") : CaptionForOlderThan(preview.OlderThan),
                10.5, null, Palette.Secondary, wrap: true),
            list,
            Ui.Text(
                merged ? L10n.Tr("disk.merged.warning") : WindowsL10n.Tr("disk.card.warning"),
                10.5, null, Palette.Secondary, wrap: true),
        };
        if (_actionError is { } error)
        {
            // 命令失败的信息带着整条命令行和 stderr：再长也只在自己这一块里滚，不能把按钮挤出去。
            rows.Add(new ScrollViewer
            {
                Content = Ui.Text(error, 10.5, null, Palette.Bad, wrap: true, mono: true, selectable: true),
                MaxHeight = 150,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            });
        }

        var actions = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var cancel = Ui.BorderedButton(L10n.Tr("common.cancel"), () =>
        {
            _pending = null;
            _actionError = null;
            Rebuild();
        }, enabled: !_applying);
        Grid.SetColumn(cancel, 0);
        actions.Children.Add(cancel);
        var canMove = DiskCleanFlow.CanBeginMove(_applying, result.Moved.Count);
        // 移到回收站是破坏性动作：用危险色而不是强调色。禁用时不能再开第二次清理。
        var move = _applying
            ? ApplyingButton()
            : Ui.ProminentButton(
                merged ? L10n.Tr("disk.merged.remove_button") : WindowsL10n.Tr("disk.card.move_button"),
                Move, canMove, Palette.Bad);
        Grid.SetColumn(move, 2);
        actions.Children.Add(move);
        rows.Add(actions);
        return CardColumn(list, rows);
    }

    /// <summary>执行中：确认按钮的位置换成里面带转圈的禁用按钮（Mac 的 ProgressView，宽 88）。</summary>
    private static Control ApplyingButton() => new Border
    {
        Child = new Spinner(14) { HorizontalAlignment = HorizontalAlignment.Center },
        Width = 88 + 32,
        MinHeight = 32,
        CornerRadius = new CornerRadius(4),
        Background = Palette.DisabledFill,
        BorderBrush = Palette.DisabledStroke,
        BorderThickness = new Thickness(1),
        IsEnabled = false,
    };

    private ScrollViewer CardScroll(Control content) => _cardList = new ScrollViewer
    {
        Content = content,
        MaxHeight = 320,
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
    };

    private Control ResultCard(CleanResult result)
    {
        // 部分成功也列出 moved + 本地化后的 skipped，不当总失败（合并模式会滤掉 not_merged）。
        var body = Ui.V(10);
        body.Children.Add(PlanBody(new CleanResult(result.Moved, result.FreedBytes, RoList<CleanSkip>.Empty),
            _finishedMerged));
        body.Children.Add(SkippedList(result, _finishedMerged));
        var list = CardScroll(body);
        var done = Ui.ProminentButton(L10n.Tr("common.done"), CloseResult);
        done.HorizontalAlignment = HorizontalAlignment.Left;
        return CardColumn(list,
        [
            Ui.Text(
                _finishedMerged ? L10n.Tr("disk.merged.removed_title") : WindowsL10n.Tr("disk.card.moved_title"),
                14, FontWeight.SemiBold),
            Widgets.HeroAmount(L10n.TrL(null, "disk.card.freed", Fmt.Bytes(result.FreedBytes)), 20, Palette.Accent),
            list,
            done,
        ]);
    }

    private void CloseResult()
    {
        _finished = null;
        _finishedMerged = false;
        _actionError = null;
        Rebuild();
    }

    private Control PlanBody(CleanResult result, bool mergedMode)
    {
        var body = Ui.V(8);
        var groups = CleanPlan.Groups(_services.Disk.Report ?? DiskReport.Empty, result.Moved);
        if (result.Moved.Count == 0)
        {
            body.Children.Add(Ui.Text(L10n.Tr("disk.card.nothing_moved"), 12, null, Palette.Secondary));
        }
        foreach (var group in groups)
        {
            var block = Ui.V(2);
            block.Children.Add(Ui.Text(group.Title, 12, FontWeight.Medium));
            AddRows(block, group.Paths, path =>
            {
                var text = new MiddleCopyText(path, 10, Palette.Secondary);
                ToolTip.SetTip(text, path);
                return text;
            });
            block.Children.Add(Ui.Text(CleanPlan.CountAndSize(group.Paths.Count, group.Bytes), 10.5, null,
                Palette.Secondary));
            body.Children.Add(block);
        }
        body.Children.Add(Ui.Text(L10n.TrL(null, "disk.card.total",
                CleanPlan.CountAndSize(result.Moved.Count, result.FreedBytes)), 11, FontWeight.Medium));
        body.Children.Add(SkippedList(result, mergedMode));
        return body;
    }

    private static Control SkippedList(CleanResult result, bool mergedMode)
    {
        var box = Ui.V(3);
        // 清理已合并的工作树时，未合并的 worktree 本来就不在候选里，不逐条列出。
        var skipped = result.Skipped.Where(s => !mergedMode || s.Reason != "not_merged").ToList();
        if (skipped.Count == 0) return box;
        box.Children.Add(Ui.Text(L10n.Tr("disk.card.skipped"), 10, FontWeight.SemiBold, Palette.Secondary));
        AddRows(box, skipped, skip =>
        {
            var item = Ui.V(1);
            item.Children.Add(Ui.Text($"{skip.Id} — {DiskBlock.Short(skip.Reason)}", 11, null,
                Palette.WarnInk, wrap: true));
            item.Children.Add(Ui.Text(DiskBlock.Explanation(skip.Reason), 10, null, Palette.Secondary,
                wrap: true));
            if (!string.IsNullOrEmpty(skip.Detail))
            {
                item.Children.Add(Ui.Text(skip.Detail, 10, null, Palette.Secondary, wrap: true, mono: true,
                    selectable: true));
            }
            return item;
        });
        return box;
    }

    /// <summary>超过这么多行就只创建看得见的那些。</summary>
    private const int VirtualizeAbove = 200;

    /// <summary>
    /// 往 <paramref name="panel"/> 里加一组行。按文件清理会列出几千条路径，全部创建会让界面长时间没有响应；
    /// 行数多时交给 <see cref="VirtualizingStackPanel"/>，由外面的滚动区域决定创建哪些。
    /// </summary>
    private static void AddRows<T>(StackPanel panel, IReadOnlyList<T> items, Func<T, Control> build) where T : class
    {
        if (items.Count <= VirtualizeAbove)
        {
            foreach (var item in items) panel.Children.Add(build(item));
            return;
        }
        var gap = new Thickness(0, 0, 0, panel.Spacing);
        panel.Children.Add(new ItemsControl
        {
            ItemsSource = items.ToList(),
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<T>((item, _) =>
            {
                // 滚出去的行回收时，模板会收到空的项。
                if (item is null) return null;
                var row = build(item);
                row.Margin = gap;
                return row;
            }),
        });
    }

    private static string CaptionForOlderThan(string? olderThan)
    {
        if (string.IsNullOrEmpty(olderThan)) return DiskAge.Any.Caption();
        foreach (var age in DiskAges.All)
        {
            if (age.Argument() == olderThan) return age.Caption();
        }
        return L10n.TrL(null, "disk.age.caption.older", olderThan);
    }

    /// <summary>先 dry-run 出计划；用户看过之后再带 --yes。</summary>
    private void DryRun()
    {
        if (_checking || _applying) return;
        var ids = _selected.OrderBy(i => i, StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return;
        _checking = true;
        _actionError = null;
        Rebuild();
        var older = _age.Argument();
        Task.Run(() =>
        {
            try
            {
                var result = _services.Disk.Clean(ids, older, confirmed: false);
                // 冻结 ids / olderThan / moved，确认步不再读可变的勾选与年龄档。
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    _pending = new DiskCleanPreview(ids, older, result);
                    _checking = false;
                    Rebuild();
                });
            }
            catch (Exception e)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    _actionError = e.Message;
                    _checking = false;
                    Rebuild();
                });
            }
        });
    }

    /// <summary>「清理已合并的工作树…」：<c>disk clean --merged-worktrees --dry-run</c>，再进同一张确认卡。</summary>
    private void DryRunMerged()
    {
        if (_checking || _applying) return;
        _checking = true;
        _actionError = null;
        Rebuild();
        Task.Run(() =>
        {
            try
            {
                var result = _services.Disk.CleanMergedWorktrees(confirmed: false);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    _pending = new DiskCleanPreview([], null, result, Merged: true);
                    _checking = false;
                    Rebuild();
                });
            }
            catch (Exception e)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    _actionError = e.Message;
                    _checking = false;
                    Rebuild();
                });
            }
        });
    }

    /// <summary>用户已经看过 dry-run 计划，这一步才带 --yes。</summary>
    private void Move()
    {
        if (_pending is null || !DiskCleanFlow.CanBeginMove(_applying, _pending.Result.Moved.Count)) return;
        var preview = _pending;
        _applying = true;
        _actionError = null;
        Rebuild();
        Task.Run(() =>
        {
            try
            {
                var result = preview.Merged
                    ? _services.Disk.CleanMergedWorktrees(confirmed: true, onlyPaths: preview.Result.Moved)
                    : _services.Disk.Clean(preview.Ids, preview.OlderThan, confirmed: true,
                        onlyPaths: preview.Result.Moved);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    _ = DiskCleanFlow.PresentsAsResultCard(result);
                    _pending = null;
                    _finished = result;
                    _finishedMerged = preview.Merged;
                    // 合并清理不动勾选（和 Mac 一样）。
                    if (!preview.Merged && _services.Disk.Report is { } report)
                    {
                        var keep = DiskCleanFlow.SelectionAfter(_selected, report, result);
                        _selected.Clear();
                        foreach (var id in keep) _selected.Add(id);
                    }
                    else if (!preview.Merged) _selected.Clear();
                    _applying = false;
                    Rebuild();
                    _services.Disk.RefreshAfterClean();
                });
            }
            catch (Exception e)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    _actionError = e.Message;
                    _applying = false;
                    Rebuild();
                });
            }
        });
    }

    /// <summary>Esc 取消计划 / Enter 关闭结果卡（面板窗口转发键事件到页面）。</summary>
    public bool HandleKey(Key key)
    {
        if (key == Key.Escape && _pending is not null && !_applying)
        {
            _pending = null;
            _actionError = null;
            Rebuild();
            return true;
        }
        if (key is Key.Enter or Key.Return && _finished is not null)
        {
            CloseResult();
            return true;
        }
        return false;
    }

    /// <summary>测试 / 截图用：当前选中的条目。</summary>
    public IReadOnlyCollection<string> Selected => _selected;
}
