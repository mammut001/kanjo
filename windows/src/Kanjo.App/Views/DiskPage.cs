using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// 磁盘页（DiskView.swift）：Hero（总量 / 可回收 / 扫描时间 + 重扫提示 / ledger 说明）→ Older than 分段
/// → By agent（可展开、逐条勾选、状态徽章）→ 清理条 → dry-run 计划卡 → 结果卡。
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
            if (_page.Children.Count > 0 && _page.Children[0] is Grid container)
            {
                ScrollViewer? scroll = null;
                foreach (var child in container.Children)
                {
                    if (child is ScrollViewer candidate && candidate.Content is Control)
                    {
                        scroll = candidate;
                        break;
                    }
                }
                if (scroll is not null && scroll.Content is Control content)
                {
                    scroll.Content = null;
                    // 选中条目时页面底部还有一条清除条，出错时顶部还有横幅，一起拼进整页高度。
                    if (container.Children.Count > 1)
                    {
                        var items = container.Children
                            .OrderBy(Grid.GetRow)
                            .Select(c => ReferenceEquals(c, scroll) ? content : c)
                            .ToList();
                        container.Children.Clear();
                        var stack = Ui.V(0);
                        foreach (var item in items) stack.Children.Add(item);
                        return stack;
                    }
                    return content;
                }
            }
            return _page;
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
    private string? _actionError;

    private readonly Grid _page = new() { RowDefinitions = new RowDefinitions("*") };
    private readonly Panel _overlay = new();
    private ScrollPage? _scroll;
    private double? _pendingScrollOffset;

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
        Children.Add(_page);
        Children.Add(_overlay);
        _services.Disk.Changed += OnDiskChanged;
        // 面板重建会换掉整个页面：脱离视觉树时退订，避免旧页面越积越多。
        DetachedFromVisualTree += (_, _) => _services.Disk.Changed -= OnDiskChanged;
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

        var keepOffset = !_snapshot && _scroll is { } previous
            ? _pendingScrollOffset ?? previous.VerticalOffset
            : 0;
        _scroll = null;
        _pendingScrollOffset = null;
        _page.Children.Clear();
        if (_services.Disk.Report is { } report)
        {
            _page.Children.Add(LoadedContent(report));
            if (keepOffset > 0 && _scroll is { } scroll)
            {
                _pendingScrollOffset = keepOffset;
                scroll.RestoreOffsetLater(keepOffset);
                // 同一帧里若连续 Rebuild（例如扫描开始和结束各通知一次），
                // 第二次重建前 Loaded 回调还没跑，先留着目标偏移，等 RestoreOffsetLater 执行完再清掉。
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_scroll, scroll)) _pendingScrollOffset = null;
                }, Avalonia.Threading.DispatcherPriority.Loaded);
            }
        }
        else if (_services.Disk.Error is { } error) _page.Children.Add(Failure(error));
        else _page.Children.Add(Loading());

        RebuildOverlay();
    }

    private Control Back() => Widgets.BackButton(L10n.Tr("disk.navigation.overview"), _onBack);

    private Control Loading()
    {
        var box = Ui.V(8);
        box.VerticalAlignment = VerticalAlignment.Top;
        box.Margin = new Thickness(Metrics.PagePadding, 12, Metrics.PagePadding, 0);
        var back = Back();
        back.Margin = new Thickness(Metrics.BackInset, 0, 0, 0);
        box.Children.Add(back);
        box.Children.Add(new Panel { Height = 60 });
        var spinner = new Spinner(16) { HorizontalAlignment = HorizontalAlignment.Center };
        box.Children.Add(spinner);
        var text = Ui.Text(L10n.Tr("disk.loading"), 12, null, Palette.Secondary);
        text.TextAlignment = TextAlignment.Center;
        box.Children.Add(text);
        return box;
    }

    private Control Failure(string message)
    {
        var box = Ui.V(12);
        box.VerticalAlignment = VerticalAlignment.Top;
        box.Margin = new Thickness(Metrics.PagePadding, 12, Metrics.PagePadding, 10);
        var back = Back();
        back.Margin = new Thickness(Metrics.BackInset, 0, 0, 0);
        box.Children.Add(back);
        var title = Ui.H(4);
        title.Children.Add(Icons.WarnTriangle(11, Palette.Bad));
        title.Children.Add(Ui.Text(L10n.Tr("disk.error_title"), 15, FontWeight.SemiBold, Palette.Bad));
        box.Children.Add(title);
        box.Children.Add(new Border
        {
            Child = Ui.Text(message, 12, null, Palette.Foreground, wrap: true, mono: true),
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(8),
            Background = Palette.BadFill,
        });
        box.Children.Add(Ui.Text(L10n.TrL(null, "settings.current_source", _services.Disk.SourceDescription), 12, null, Palette.Secondary, wrap: true));
        var actions = Ui.H(8);
        actions.Children.Add(Ui.ProminentButton(L10n.Tr("common.retry"), () => _services.Disk.Refresh(rescan: true)));
        actions.Children.Add(Ui.BorderedButton(L10n.Tr("menu.open_settings"), _onSettings));
        box.Children.Add(actions);
        box.Children.Add(Ui.Text(L10n.Tr("disk.expected_json"), 12, null, Palette.Secondary, wrap: true));
        return box;
    }

    private Control LoadedContent(DiskReport report)
    {
        var agents = report.Agents.OrderByDescending(a => a.Bytes).ToList();
        var maxBytes = agents.Count == 0 ? 0 : agents.Max(a => a.Bytes);

        // 用 ScrollPage（不是裸 ScrollViewer）：这样滚轮策略和别的页面一致，
        // 指针停在下拉 / 输入框上时也滚页面。
        var scroll = new ScrollPage(_snapshot);
        _scroll = scroll;

        var root = Ui.V(Metrics.SectionSpacing);
        var back = Back();
        back.Margin = new Thickness(Metrics.BackInset, 0, 0, 0);
        root.Children.Add(back);
        root.Children.Add(Hero(report).WithMargin(Metrics.RowInset, 0, Metrics.RowInset, 0));
        root.Children.Add(AgePicker().WithMargin(Metrics.RowInset, 0, Metrics.RowInset, 0));

        var content = Ui.V(12);
        if (agents.Count == 0)
        {
            content.Children.Add(Ui.Text(L10n.Tr("disk.no_disk_usage"), 12, null, Palette.Secondary));
        }
        foreach (var agent in agents) content.Children.Add(AgentBlock(agent, maxBytes));
        var section = Chrome.LegacySection(L10n.Tr("disk.by_agent"), content);
        root.Children.Add(section);

        if (_actionError is { } banner && _pending is null)
        {
            root.Children.Add(Widgets.StatusBlock(true,
                [Ui.Text(banner, 12, null, Palette.Bad, wrap: true)])
                .WithMargin(Metrics.RowInset, 0, Metrics.RowInset, 0));
        }

        var footer = Ui.Text(
            L10n.TrL(null, "overview.generated_footer", Fmt.Timestamp(report.GeneratedAt), report.SchemaVersion),
            10, null, Palette.Tertiary);
        ToolTip.SetTip(footer, _services.Disk.SourceDescription);
        root.Children.Add(footer.WithMargin(Metrics.RowInset, 0, Metrics.RowInset, 0));

        root.Margin = new Thickness(Metrics.PagePadding, 12, Metrics.PagePadding, 10);
        scroll.Content = root;

        var container = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        if (_services.Disk.Error is { } error)
        {
            var errorBlock = Widgets.StatusBlock(true,
            [
                Ui.Text(L10n.Tr("menu.refresh_failed_banner"), 12, FontWeight.SemiBold, Palette.Bad),
                Ui.Text(error, 12, null, Palette.Bad, wrap: true),
            ]).WithMargin(Metrics.PagePadding, 10, Metrics.PagePadding, 0);
            Grid.SetRow(errorBlock, 0);
            container.Children.Add(errorBlock);
        }
        Grid.SetRow(scroll, 1);
        container.Children.Add(scroll);
        if (_selected.Count > 0)
        {
            var bar = CleanBar(report);
            Grid.SetRow(bar, 2);
            container.Children.Add(bar);
        }
        return container;
    }

    private Control Hero(DiskReport report)
    {
        var box = Ui.V(6);
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var left = Ui.V(1);
        left.Children.Add(Ui.Text(L10n.Tr("disk.total"), 12, null, Palette.Secondary));
        left.Children.Add(Widgets.HeroAmount(Fmt.Bytes(report.TotalBytes), 28));
        Grid.SetColumn(left, 0);
        top.Children.Add(left);

        var right = Ui.V(1);
        right.HorizontalAlignment = HorizontalAlignment.Right;
        var reclaimLabel = Ui.Text(L10n.Tr("disk.reclaimable"), 12, null, Palette.Secondary);
        reclaimLabel.TextAlignment = TextAlignment.Right;
        right.Children.Add(reclaimLabel);
        var reclaim = Widgets.HeroAmount(Fmt.Bytes(report.ReclaimableBytes), 28, Palette.Accent);
        reclaim.TextAlignment = TextAlignment.Right;
        right.Children.Add(reclaim);
        Grid.SetColumn(right, 1);
        top.Children.Add(right);
        box.Children.Add(top);

        var captionRow = Ui.H(4);
        // 和 Mac 一样按真实时钟算「Scanned N min ago」（DiskView 里是 TimelineView(.now)），
        // 不用截图模式的固定时间：扫描时间本身就是数据里的值。
        captionRow.Children.Add(Ui.Text(DiskScanCaption.Text(report, DateTimeOffset.UtcNow), 12, null,
            Palette.Secondary));
        // `disk:expanded` 的 Mac 参考图是在重扫过程中截的：这里同样显示「· rescanning…」+ 转圈。
        if (_services.Disk.IsRescanning || (_snapshot && _expandAll))
        {
            // 资源串本身带「· 」前缀（Swift 里是独立的一段 Text）。
            captionRow.Children.Add(Ui.Text(L10n.Tr("disk.rescanning"), 12, null, Palette.Secondary));
            captionRow.Children.Add(new Spinner(9));
        }
        box.Children.Add(captionRow);

        var note = Ui.H(4);
        note.Children.Add(Icons.InfoCircle(10, Palette.Tertiary));
        note.Children.Add(Ui.Text(L10n.Tr("disk.ledger_note"), 12, null, Palette.Tertiary, wrap: true));
        box.Children.Add(note);
        return box;
    }

    private Control AgePicker()
    {
        var box = Ui.V(4);
        box.Children.Add(Ui.Text(L10n.Tr("disk.older_than"), 12, null, Palette.Secondary));
        var options = DiskAges.All.Select(a => a.Label()).ToList();
        var locked = _checking || _applying || _pending is not null;
        var segmented = new SegmentedControl(options, DiskAges.All.ToList().IndexOf(_age), index =>
        {
            if (_checking || _applying || _pending is not null) return;
            _age = DiskAges.All[index];
            Rebuild();
        })
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = !locked,
            Opacity = locked ? 0.55 : 1,
        };
        ToolTip.SetTip(segmented, L10n.Tr("disk.age_help"));
        box.Children.Add(segmented);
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
        left.Children.Add(new Avalonia.Controls.Shapes.Ellipse
        {
            Width = 6, Height = 6, Fill = Palette.Agent(agent.Agent), VerticalAlignment = VerticalAlignment.Center,
        });
        left.Children.Add(Ui.Text(agent.Label, 12));
        left.Children.Add(Ui.Text("·", 14, null, Palette.Tertiary));
        left.Children.Add(Ui.Text(Fmt.Bytes(agent.Bytes), 14, FontWeight.Medium, family: Type.Rounded));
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
            ToolTip.SetTip(check, L10n.TrL(null, "disk.clean_path", entry.Path));
            Grid.SetColumn(check, 0);
            top.Children.Add(check);
        }
        else
        {
            var spacer = new Panel { Width = slot, Height = slot };
            Grid.SetColumn(spacer, 0);
            top.Children.Add(spacer);
        }

        var badge = Widgets.Badge(entry.RawKind);
        badge.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(badge, 1);
        top.Children.Add(badge);

        var pill = StatePill(entry);
        pill.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(pill, 3);
        top.Children.Add(pill);
        box.Children.Add(top);

        var detail = Ui.V(2);
        detail.Margin = new Thickness(slot + 6, 0, 0, 0);
        var path = Ui.Text(entry.Path, 12, null, Palette.Secondary, maxLines: 1, mono: true);
        path.TextTrimming = TextTrimming.CharacterEllipsis;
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
        ToolTip.SetTip(button, WindowsL10n.Tr("disk.clean_help"));

        var box = Ui.V(0);
        box.Children.Add(Widgets.RowDivider(0, 0));
        var pad = new Border
        {
            Child = button,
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
        _overlay.Children.Clear();
        if (_pending is null && _finished is null) return;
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
    }

    private Control PlanCard(DiskCleanPreview preview)
    {
        var result = preview.Result;
        var box = Ui.V(10);
        box.Children.Add(Ui.Text(WindowsL10n.Tr("disk.card.confirm_title"), 15, FontWeight.SemiBold));
        box.Children.Add(Ui.Text(CaptionForOlderThan(preview.OlderThan), 12, null, Palette.Secondary));
        box.Children.Add(PlanBody(result));
        box.Children.Add(Ui.Text(WindowsL10n.Tr("disk.card.warning"), 12, null, Palette.Secondary, wrap: true));
        if (_actionError is { } error)
        {
            box.Children.Add(Ui.Text(error, 12, null, Palette.Bad, wrap: true, mono: true));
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
        var move = Ui.ProminentButton(WindowsL10n.Tr("disk.card.move_button"), Move, canMove, Palette.Bad);
        Grid.SetColumn(move, 2);
        actions.Children.Add(move);
        if (_applying)
        {
            actions.Children.Add(new Spinner(10) { HorizontalAlignment = HorizontalAlignment.Right });
        }
        box.Children.Add(actions);
        return box;
    }

    private Control ResultCard(CleanResult result)
    {
        var box = Ui.V(10);
        box.Children.Add(Ui.Text(WindowsL10n.Tr("disk.card.moved_title"), 15, FontWeight.SemiBold));
        box.Children.Add(Widgets.HeroAmount(
            L10n.TrL(null, "disk.card.freed", Fmt.Bytes(result.FreedBytes)), 20, Palette.Accent));
        // 部分成功也列出 moved + 本地化后的 skipped，不当总失败。
        box.Children.Add(PlanBody(result));
        var done = Ui.ProminentButton(L10n.Tr("common.done"), () =>
        {
            _finished = null;
            _actionError = null;
            Rebuild();
        });
        done.HorizontalAlignment = HorizontalAlignment.Right;
        box.Children.Add(done);
        return box;
    }

    private Control PlanBody(CleanResult result)
    {
        var wrap = Ui.V(8);
        var body = Ui.V(8);
        var groups = CleanPlan.Groups(_services.Disk.Report ?? DiskReport.Empty, result.Moved);
        if (result.Moved.Count == 0)
        {
            body.Children.Add(Ui.Text(L10n.Tr("disk.card.nothing_moved"), 14, null, Palette.Secondary));
        }
        foreach (var group in groups)
        {
            var block = Ui.V(2);
            block.Children.Add(Ui.Text(group.Title, 14, FontWeight.Medium));
            foreach (var path in group.Paths)
            {
                var text = Ui.Text(path, 12, null, Palette.Secondary, maxLines: 1, mono: true);
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                ToolTip.SetTip(text, path);
                block.Children.Add(text);
            }
            block.Children.Add(Ui.Text(CleanPlan.CountAndSize(group.Paths.Count, group.Bytes), 12, null,
                Palette.Secondary));
            body.Children.Add(block);
        }
        body.Children.Add(Ui.Text(L10n.TrL(null, "disk.card.total",
                CleanPlan.CountAndSize(result.Moved.Count, result.FreedBytes)), 11, FontWeight.Medium));
        body.Children.Add(SkippedList(result));
        wrap.Children.Add(new ScrollViewer
        {
            Content = body,
            MaxHeight = 320,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        });
        return wrap;
    }

    private static Control SkippedList(CleanResult result)
    {
        var box = Ui.V(3);
        if (result.Skipped.Count == 0) return box;
        box.Children.Add(Ui.Text(L10n.Tr("disk.card.skipped"), 12, FontWeight.SemiBold, Palette.Secondary));
        foreach (var skip in result.Skipped)
        {
            var item = Ui.V(1);
            item.Children.Add(Ui.Text($"{skip.Id} — {DiskBlock.Short(skip.Reason)}", 12, null,
                Palette.WarnInk, wrap: true));
            item.Children.Add(Ui.Text(DiskBlock.Explanation(skip.Reason), 12, null, Palette.Secondary,
                wrap: true));
            if (!string.IsNullOrEmpty(skip.Detail))
            {
                item.Children.Add(Ui.Text(skip.Detail, 12, null, Palette.Secondary, wrap: true, mono: true));
            }
            box.Children.Add(item);
        }
        return box;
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
                var result = _services.Disk.Clean(preview.Ids, preview.OlderThan, confirmed: true,
                    onlyPaths: preview.Result.Moved);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    _ = DiskCleanFlow.PresentsAsResultCard(result);
                    _pending = null;
                    _finished = result;
                    if (_services.Disk.Report is { } report)
                    {
                        var keep = DiskCleanFlow.SelectionAfter(_selected, report, result);
                        _selected.Clear();
                        foreach (var id in keep) _selected.Add(id);
                    }
                    else _selected.Clear();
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
            _finished = null;
            _actionError = null;
            Rebuild();
            return true;
        }
        return false;
    }

    /// <summary>测试 / 截图用：当前选中的条目。</summary>
    public IReadOnlyCollection<string> Selected => _selected;
}
