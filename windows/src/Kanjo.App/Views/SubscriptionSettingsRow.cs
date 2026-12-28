using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// 订阅行（SubscriptionSettingsRow）：折叠时只有一行摘要（Mac 的 <c>DisclosureGroup</c>），
/// 展开后是展示 / 空 / 编辑三种形态之一。
/// 展示：Renews on day N 步进、Apply / Reset / Edit、来源、billing 链接。
/// 编辑：档位下拉（来自 `config plans --json`）+ 自定义文本、月费、续费日、Apply / Cancel / Remove。
///
/// 续费日用的是两个 30×30 的步进按钮；指针停在上面时滚轮滚页面（<see cref="WheelPolicy"/> 会拦下来），
/// 不会像以前那样「滚一下就悄悄改了续费日」。
/// </summary>
public sealed class SubscriptionSettingsRow : StackPanel
{
    private readonly AppServices _services;
    private readonly string _agent;
    private string _label;
    private string _currency;
    private AntigravityAccounts? _antigravityAccounts;
    private readonly bool _initiallyEditing;
    /// <summary>上一次画这一行时用的订阅，用来判断数据是不是真的变了。</summary>
    private Subscription? _seen;
    private bool _editing;
    private bool _saving;
    private bool _expanded;
    private string? _error;
    private int _day;
    /// <summary>表单是从「手动设置续订日」打开的：即使没动步进器，也要保存显示的日期。</summary>
    private bool _settingDay;
    private string _planKey;
    private string _customPlan;
    private string _price;

    public SubscriptionSettingsRow(AppServices services, string agent, string label, Subscription? sub,
        string currency, bool initiallyEditing, AntigravityAccounts? antigravityAccounts = null,
        bool expanded = true)
    {
        _expanded = expanded;
        _services = services;
        _agent = agent;
        _label = label;
        _currency = currency;
        _antigravityAccounts = antigravityAccounts;
        _initiallyEditing = initiallyEditing;
        _seen = sub;
        _editing = initiallyEditing;
        _day = SubscriptionRenewalDay.StepperValue(sub?.AnchorDay);

        var plans = KnownPlans;
        var (key, custom) = initiallyEditing
            ? SubscriptionPlanForm.InitialSelection(sub, plans)
            : SubscriptionPlanForm.SyncSelection(sub, plans);
        _planKey = key;
        _customPlan = custom;
        _price = sub?.MonthlyPriceUsd is { } priceText
            ? SubscriptionPlanForm.FormatPrice(priceText)
            : (initiallyEditing && plans.Count > 0 && plans[0].MonthlyPriceUsd is { } list
                ? SubscriptionPlanForm.FormatPrice(list)
                : "");

        Orientation = Orientation.Vertical;
        Spacing = 4;
        Build(sub);
    }

    /// <summary>
    /// 档位表在后台预热完成后调用：重建这一行，让编辑表单用上真实的档位列表
    /// （之前用的是内置兜底表）。不阻塞打开设置的那一帧。
    /// 用户自己点开的编辑表单不重读（Mac 的 <c>onChange(of: store.knownPlans)</c>）。
    /// </summary>
    public void PlansLoaded()
    {
        if (!_editing || _initiallyEditing) SyncInputs(Current);
        Rebuild();
    }

    /// <summary>
    /// 页面重建时用新数据刷新这一行。行实例保留，所以打开着的编辑表单、敲了一半的套餐 / 月费、
    /// 步进器上选的续费日都不丢（Mac 上它们是 <c>@State</c>）。
    /// </summary>
    public void Update(string label, Subscription? sub, string currency,
        AntigravityAccounts? antigravityAccounts)
    {
        _label = label;
        _currency = currency;
        _antigravityAccounts = antigravityAccounts;
        if (sub?.AnchorDay != _seen?.AnchorDay) _day = SubscriptionRenewalDay.StepperValue(sub?.AnchorDay);
        if (!Equals(sub, _seen) && !_editing) SyncInputs(sub);
        _seen = sub;
        Build(sub);
    }

    private IReadOnlyList<KnownPlan>? LoadedPlans => _services.Config.CachedPlans?.GetValueOrDefault(_agent);

    private IReadOnlyList<KnownPlan> KnownPlans =>
        LoadedPlans ?? KnownPlan.FallbackPlans.GetValueOrDefault(_agent) ?? [];

    private bool HasKnownPlans => KnownPlans.Count > 0;

    private bool CanEdit => _services.CanEditSubscriptions && !_saving && !_services.IsLoading;

    private Subscription? Current => _services.Report?.Subscriptions?.GetValueOrDefault(_agent);

    /// <summary>这一行是哪个 agent。</summary>
    public string Agent => _agent;

    /// <summary>展开 / 折叠。行实例跨页面重建保留，所以展开状态不会丢。</summary>
    public bool Expanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            _expanded = value;
            Rebuild();
        }
    }

    /// <summary>还没有订阅的行点了「取消」：页面据此撤掉刚从「添加订阅」里加出来的那一行。</summary>
    public Action? CancelledUnconfigured { get; set; }

    private void Build(Subscription? sub)
    {
        var focus = KeyboardFocus.Capture(this);
        BuildRows(sub);
        focus?.Restore(this);
    }

    private void BuildRows(Subscription? sub)
    {
        Children.Clear();
        Children.Add(Header(sub));
        if (!_expanded) return;

        // 账号数 / 还没落进报告的套餐选择：Mac 写在展开内容的开头。
        if (ExpandedSummary(sub) is { } summaryCaption) Children.Add(summaryCaption);

        if (_editing) Children.Add(EditingForm(sub));
        else if (sub is not null) Children.Add(DisplayForm(sub));
        else Children.Add(EmptyForm());

        if (_agent == "antigravity" && _services.AccountPlanError is { } accountPlanError)
        {
            var accountErr = Widgets.StatusBlock(true,
            [
                Ui.Text(L10n.TrL(null, "settings.error.account_plan_failed", accountPlanError),
                    Type.CaptionSize, null, Palette.Bad, wrap: true),
            ]);
            accountErr.Margin = new Thickness(Metrics.RowInset, 0, Metrics.RowInset, 6);
            Children.Add(accountErr);
        }

        if ((_error ?? _services.ConfigWriteError(ConfigWriteKind.Subscription, _agent)) is { } error)
        {
            var block = Widgets.StatusBlock(true,
            [
                Ui.Text(error, Type.CaptionSize, null, Palette.Bad, wrap: true, selectable: true),
            ]);
            block.Margin = new Thickness(Metrics.RowInset, 0, Metrics.RowInset, 10);
            Children.Add(block);
        }
        else
        {
            Children.Add(new Border { Height = 6 });
        }
    }

    /// <summary>
    /// 折叠行：箭头、色点、名称，右边是「套餐 · 月费」（套餐名放不下时省略，月费不截断）。
    /// </summary>
    private Control Header(Subscription? sub)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto") };
        var chevron = Icons.Chevron(_expanded, 10, Palette.Secondary);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        chevron.Margin = new Thickness(0, 0, 8, 0);
        grid.Children.Add(chevron);

        var dot = Ui.Dot(_agent, 8);
        dot.VerticalAlignment = VerticalAlignment.Center;
        dot.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(dot, 1);
        grid.Children.Add(dot);

        var name = Ui.Text(_label, Type.BodySize, FontWeight.SemiBold, maxLines: 1);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.VerticalAlignment = VerticalAlignment.Center;
        name.MaxWidth = 150;
        Grid.SetColumn(name, 2);
        grid.Children.Add(name);

        if (SummaryHeader(sub) is { } summary)
        {
            var plan = CaptionLine(summary.Label);
            plan.HorizontalAlignment = HorizontalAlignment.Right;
            plan.VerticalAlignment = VerticalAlignment.Center;
            plan.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(plan, 3);
            grid.Children.Add(plan);
            if (summary.Price is { } price)
            {
                var amount = Ui.Text($"· {price}", Type.CaptionSize, null, Palette.Secondary, maxLines: 1);
                amount.VerticalAlignment = VerticalAlignment.Center;
                amount.Margin = new Thickness(4, 0, 0, 0);
                Grid.SetColumn(amount, 4);
                grid.Children.Add(amount);
            }
        }

        var toggle = new Clickable(
            new Border { Child = grid, Padding = new Thickness(Metrics.RowInset, 10, Metrics.RowInset, 10) },
            () => Expanded = !Expanded, radius: 0)
        {
            MinHeight = 40,
        };
        Avalonia.Automation.AutomationProperties.SetName(toggle, _label);
        return toggle;
    }

    /// <summary>展开后的账号数；账号套餐刚改过还没落进报告时，再写一遍按选择重算的合计。</summary>
    private Control? ExpandedSummary(Subscription? sub)
    {
        if (SummaryHeader(sub) is not { } summary) return null;
        var pending = _agent == "antigravity" && _antigravityAccounts?.Accounts is { } accounts &&
                      accounts.Any(a => _services.PendingAntigravityAccountPlans.ContainsKey(a.Email.ToLowerInvariant()));
        if (!pending && summary.AccountCount is not > 1) return null;
        // 选择全清掉了：只有原来就按账号汇总的订阅才在这里写「无」（Mac 同样，标题行照常写）。
        if (pending && summary.Price is null && sub?.AccountsPriced is null) return null;

        var box = Ui.V(0);
        if (pending)
        {
            AddSummaryCaption(box, summary.Label, summary.Price, Metrics.RowContentWidth);
        }
        if (summary.AccountCount is > 1)
        {
            box.Children.Add(Ui.Text(L10n.TrL(null, "overview.accounts_count", summary.AccountCount.Value),
                Type.CaptionSize, null, Palette.Secondary, maxLines: 1));
        }
        return new Border { Child = box, Padding = new Thickness(Metrics.RowInset, 0, Metrics.RowInset, 6) };
    }

    private Control DisplayForm(Subscription sub)
    {
        var box = Ui.V(8);

        if (_agent == "antigravity" && EffectiveAntigravityAccounts() is { Count: > 0 } accounts)
        {
            box.Children.Add(AntigravityAccountPickers(accounts));
        }

        if (SubscriptionRenewalDay.AllowsManualStepper(sub))
        {
            var stepper = Stepper(CanEdit);
            ToolTip.SetTip(stepper, CanEdit
                ? L10n.Tr("settings.renews_day_help")
                : L10n.Tr("settings.renews_day_disabled_help"));
            box.Children.Add(stepper);

            // 四个按钮（Apply / Reset / Edit / Remove）右对齐，法语等长文案自动折行，避免右侧被裁剪。
            // 左右 12px 内边距**只由外层 Border 提供一次**。
            var actions = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 0, -6),
            };
            var apply = Ui.AccentButton(L10n.Tr("common.apply"), () => SaveAnchor(_day), enabled: CanEdit);
            var reset = Ui.StandardButton(L10n.Tr("common.reset"), ResetAll, enabled: CanEdit, compact: true);
            // 和 Mac 一样：数据来自文件 / --data 时四个按钮一起禁用。
            var edit = Ui.StandardButton(L10n.Tr("settings.edit"), () =>
            {
                SyncInputs(sub);
                _editing = true;
                Rebuild();
            }, enabled: CanEdit, compact: true);
            // 移除直接放在展示态，不用先进编辑表单（和 Mac 一致）。
            var remove = Ui.StandardButton(L10n.Tr("settings.remove_subscription"), RemoveAll,
                enabled: CanEdit, compact: true);
            foreach (var btn in new[] { apply, reset, edit, remove })
            {
                btn.Margin = new Thickness(6, 0, 0, 6);
                actions.Children.Add(btn);
            }
            box.Children.Add(actions);
        }
        else if (sub.AnchorDay is { } detected)
        {
            // 检测续费日 29–31：只读展示真实日与账期，避免步进器压成 28 后点 Apply 写坏 overrides。
            box.Children.Add(Ui.Text(L10n.Tr("settings.renews_on_detected_day", detected),
                Type.CaptionSize, mono: true, wrap: true));
            var tz = _services.Report is { } report
                ? RangeEngine.TimezoneOf(report)
                : TimeZoneInfo.Local;
            box.Children.Add(Ui.Text(Fmt.CycleCaption(sub, tz, _services.Now), Type.CaptionSize, null,
                Palette.Secondary, wrap: true));
            var setDay = Ui.StandardButton(L10n.Tr("settings.set_manual_renewal_day"), () =>
            {
                SyncInputs(sub);
                _settingDay = true;
                _editing = true;
                Rebuild();
            }, enabled: CanEdit, compact: true);
            var remove = Ui.StandardButton(L10n.Tr("settings.remove_subscription"), RemoveAll,
                enabled: CanEdit, compact: true);
            var setActions = Ui.H(8);
            setActions.Children.Add(setDay);
            setActions.Children.Add(remove);
            var setRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            Grid.SetColumn(setActions, 1);
            setRow.Children.Add(setActions);
            box.Children.Add(setRow);
        }

        var source = Ui.Text(_saving
                ? L10n.Tr("settings.saving")
                : SubscriptionValue.AnchorSource(sub), Type.CaptionSize, null, Palette.Secondary);
        box.Children.Add(source);

        if (SubscriptionValue.BillingPage(_agent) is { } url)
        {
            var link = Ui.SmallLink(L10n.Tr("settings.open_billing_page"), () => ProjectActions.OpenUrl(url));
            box.Children.Add(link);
            box.Children.Add(Ui.Text(L10n.Tr("settings.billing_page_hint"), Type.CaptionSize, null,
                Palette.Secondary, wrap: true));
        }

        return new Border
        {
            Child = box,
            Padding = new Thickness(Metrics.RowInset, 0, Metrics.RowInset, 10),
        };
    }

    private Control EmptyForm()
    {
        var box = Ui.V(8);
        // 说明和按钮不再挤在同一行（360px 里 "No subscription info" + "Add subscription"
        // 会超出卡片）：说明一行、按钮右对齐一行，和 Mac 的窄窗表现一致。
        box.Children.Add(Ui.Text(L10n.Tr("settings.no_subscription_info"), Type.CaptionSize, null,
            Palette.Secondary, wrap: true));
        var addButton = Ui.StandardButton(L10n.Tr("settings.add_subscription"), () =>
        {
            SyncInputs(null);
            _editing = true;
            Rebuild();
        }, enabled: CanEdit);
        var actionRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(addButton, 1);
        actionRow.Children.Add(addButton);
        box.Children.Add(actionRow);
        // 还没有订阅时也能直接给每个账号选套餐（和 Mac 一样）。
        if (_agent == "antigravity" && EffectiveAntigravityAccounts() is { Count: > 0 } accounts)
        {
            box.Children.Add(AntigravityAccountPickers(accounts));
        }
        if (SubscriptionValue.BillingPage(_agent) is { } url)
        {
            box.Children.Add(Ui.SmallLink(L10n.Tr("settings.open_billing_page"), () => ProjectActions.OpenUrl(url)));
        }
        return new Border
        {
            Child = box,
            Padding = new Thickness(Metrics.RowInset, 0, Metrics.RowInset, 10),
        };
    }

    private Control EditingForm(Subscription? sub)
    {
        var box = Ui.V(10);

        var plans = KnownPlans;
        if (plans.Count > 0)
        {
            var options = plans.Select(p => SubscriptionPlanForm.MenuLabel(p, _currency)).ToList();
            options.Add(L10n.Tr("settings.plan_other"));
            var index = plans.ToList().FindIndex(p => p.Key == _planKey);
            var picker = Ui.V(4);
            picker.Children.Add(Ui.Text(L10n.Tr("settings.plan"), Type.CaptionSize, FontWeight.SemiBold,
                Palette.Secondary));
            picker.Children.Add(Picker.Make(options, Math.Max(index, 0), i =>
            {
                _planKey = i < plans.Count ? plans[i].Key : SubscriptionPlanForm.OtherPlanTag;
                if (_planKey != SubscriptionPlanForm.OtherPlanTag) _customPlan = "";
                _price = SubscriptionPlanForm.PriceForSelection(_planKey, sub, plans);
                Rebuild();
            }, minWidth: 220).Named(L10n.Tr("settings.plan")));
            box.Children.Add(picker);

            if (_planKey == SubscriptionPlanForm.OtherPlanTag)
            {
                box.Children.Add(SmallField(L10n.Tr("settings.plan"), _customPlan, value => _customPlan = value));
            }
        }
        else
        {
            box.Children.Add(SmallField(L10n.Tr("settings.plan"), _customPlan, value => _customPlan = value));
        }

        var priceBlock = Ui.V(4);
        priceBlock.Children.Add(Ui.Text(L10n.Tr("settings.monthly_price_usd"), Type.CaptionSize,
            FontWeight.SemiBold, Palette.Secondary));
        var price = Ui.TextField(_price, L10n.Tr("settings.monthly_price_usd"), mono: true, width: 110);
        var priceField = price.Box;
        priceField.Tag = new Ui.FieldTag($"sub:{_agent}:price", _price);
        // 上面那行标题和框没有关联：读屏软件靠这个名称认它（Mac 是 TextField 的标题）。
        Avalonia.Automation.AutomationProperties.SetName(priceField, L10n.Tr("settings.monthly_price_usd"));
        priceField.TextChanged += (_, _) => _price = priceField.Text ?? "";
        priceBlock.Children.Add(price.Root);
        box.Children.Add(priceBlock);

        // 续费日步进器单独一行：和 110px 的价格框并排会超出 332px 的可用宽度
        // （旧版两个小箭头总宽才 52px 所以放得下，换成 96px 的数字框后必须落行）。
        box.Children.Add(Stepper(!_saving && !_services.IsLoading));

        var actions = Ui.H(8);
        var applyButton = Ui.AccentButton(L10n.Tr("common.apply"), ApplyManual, enabled: CanEdit);
        var cancelButton = Ui.StandardButton(L10n.Tr("common.cancel"), () =>
        {
            _editing = false;
            _error = null;
            _services.RecordConfigWriteError(ConfigWriteKind.Subscription, _agent, null);
            SyncInputs(Current);
            Rebuild();
            if (Current is null) CancelledUnconfigured?.Invoke();
        }, enabled: !_saving && !_services.IsLoading);
        actions.Children.Add(applyButton);
        actions.Children.Add(cancelButton);
        if (sub is not null)
        {
            actions.Children.Add(Ui.StandardButton(L10n.Tr("settings.remove_subscription"), RemoveAll,
                enabled: CanEdit));
        }
        var actionRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(actions, 1);
        // box 由外层 Border 统一提供左右内边距，这里不要再加一层（否则 12+12 双内缩）。
        actionRow.Children.Add(actions);
        box.Children.Add(actionRow);
        if (_saving) box.Opacity = 0.7;

        return new Border
        {
            Child = box,
            Padding = new Thickness(Metrics.RowInset, 0, Metrics.RowInset, 12),
        };
    }

    private Control SmallField(string label, string value, Action<string> onChange)
    {
        var box = Ui.V(4);
        box.Children.Add(Ui.Text(label, Type.CaptionSize, FontWeight.SemiBold, Palette.Secondary));
        var text = new TextBox
        {
            Text = value,
            FontSize = Type.CaptionSize,
            MinHeight = 32,
            Padding = new Thickness(10, 5, 10, 5),
            CornerRadius = new CornerRadius(4),
            Background = Palette.ControlFill,
            BorderBrush = new SolidColorBrush(Palette.CardStrokeColor),
            BorderThickness = new Thickness(1),
            Tag = new Ui.FieldTag($"sub:{_agent}:plan", value),
        }.Named(label);
        text.TextChanged += (_, _) => onChange(text.Text ?? "");
        box.Children.Add(text);
        return box;
    }

    /// <summary>
    /// 续费日步进控件：一行「Renews on day N」+ 两个并排的 30×30 步进按钮。
    ///
    /// 为什么不用 <see cref="NumericUpDown"/>：Avalonia 的 Fluent 模板把它画成并排的两个 10px 小箭头
    /// （比自己画还小、还淡），在 360px 面板里既不好点也不好认。这里按 WinUI 的观感自绘：
    /// 实色控件底 + 1px 描边 + 12px 的箭头，箭头用次要色（卡片上 6.6:1 / 5.9:1，深色 8.5 / 9.7），
    /// 两种外观下都看得清。数值本身就在左边的文字里（和 Mac 的 Stepper 一致）。
    ///
    /// 滚轮仍归页面：这两个是普通可点区域，<see cref="WheelPolicy"/> 不会把它们当成值控件。
    /// </summary>
    private Control Stepper(bool enabled)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var label = Ui.Text(L10n.TrL(null, "settings.renews_on_day", _day), Type.CaptionSize, null,
            enabled ? Palette.Foreground : Palette.Secondary);
        label.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(label, 0);
        row.Children.Add(label);

        var arrows = Ui.H(6);
        arrows.HorizontalAlignment = HorizontalAlignment.Right;
        arrows.VerticalAlignment = VerticalAlignment.Center;
        // 和 Mac 的 Stepper(in: 1...28) 一样到头就停，不绕回去。
        var canRaise = enabled && _day < 28;
        var canLower = enabled && _day > 1;
        arrows.Children.Add(SpinButton(Icons.ChevronUp(14, canRaise ? Palette.Secondary : Palette.Disabled, 1.8),
            () =>
            {
                _day = Math.Min(28, _day + 1);
                Rebuild();
            }, canRaise, Math.Min(28, _day + 1), "up"));
        arrows.Children.Add(SpinButton(Icons.ChevronDown(14, canLower ? Palette.Secondary : Palette.Disabled, 1.8),
            () =>
            {
                _day = Math.Max(1, _day - 1);
                Rebuild();
            }, canLower, Math.Max(1, _day - 1), "down"));
        Grid.SetColumn(arrows, 1);
        row.Children.Add(arrows);
        return row;
    }

    /// <summary>一个 30×30 的步进按钮：控件底 + 1px 描边 + 居中的箭头。</summary>
    private Control SpinButton(Control glyph, Action onClick, bool enabled, int result, string direction)
    {
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var button = new Clickable(new Panel { Width = 30, Height = 30, Children = { glyph } }, onClick,
            L10n.Tr("settings.renews_day_help"), radius: 4)
        {
            Width = 30,
            Height = 30,
            Background = enabled ? Palette.ControlSurface : Palette.DisabledFill,
            BorderBrush = new SolidColorBrush(enabled ? Palette.CardStrokeColor : Palette.DisabledColor),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = enabled,
            IsEnabled = enabled,
            Tag = new Ui.FieldTag($"sub:{_agent}:day:{direction}", ""),
        };
        // 只有箭头，读出来的是按下后会变成哪天。
        button.Named(L10n.TrL(null, "settings.renews_on_day", result));
        if (!enabled) button.Opacity = 0.9;
        return button;
    }

    private void Rebuild()
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Build(Current));
            return;
        }
        Build(Current);
    }

    /// <summary>
    /// 标题下那行摘要（Mac 的 <c>subscriptionHeaderSummary</c>）：有还没落进报告的账号套餐选择时按选择重算，
    /// 全清掉了就只写「无」；否则直接用报告里的订阅。没有订阅也没有待定选择时不显示。
    /// </summary>
    private (string Label, string? Price, int? AccountCount)? SummaryHeader(Subscription? sub)
    {
        if (_agent == "antigravity" && _antigravityAccounts?.Accounts is { } accounts)
        {
            var pending = _services.PendingAntigravityAccountPlans;
            if (accounts.Any(a => pending.ContainsKey(a.Email.ToLowerInvariant())))
            {
                var applied = AntigravityAggregation.ApplyPending(accounts, pending, KnownPlans);
                return AntigravityAggregation.Aggregate(applied) is { } agg
                    ? (agg.PlanLabel, Fmt.PerMonth(agg.MonthlyPriceUsd, _currency), agg.AccountsPriced)
                    : (L10n.Tr("settings.plan_none"), null, null);
            }
        }
        if (sub is null) return null;
        return (sub.PlanLabel, Fmt.PerMonth(sub.MonthlyPriceUsd, _currency), sub.AccountsPriced);
    }

    private IReadOnlyList<AntigravityAccount>? EffectiveAntigravityAccounts()
    {
        if (_antigravityAccounts?.Accounts is not { } list || list.Count == 0) return null;
        var pending = _services.PendingAntigravityAccountPlans;
        if (pending.Count == 0) return list;
        var known = KnownPlans;
        return AntigravityAggregation.ApplyPending(list, pending, known);
    }

    /// <summary>
    /// 套餐说明：一行放得下就一行；放不下时在「 · 」处把月费换到下一行，
    /// 套餐名仍超出则省略号（和总览订阅行同一套节奏）。
    /// </summary>
    private static void AddSummaryCaption(StackPanel box, string label, string? price, double width)
    {
        if (price is null)
        {
            box.Children.Add(CaptionLine(label));
            return;
        }
        var full = $"{label} · {price}";
        if (Type.MeasureWidth(full, Type.CaptionSize) <= width)
        {
            box.Children.Add(CaptionLine(full));
            return;
        }
        box.Children.Add(CaptionLine(label));
        box.Children.Add(CaptionLine(price));
    }

    private static TextBlock CaptionLine(string text)
    {
        var line = Ui.Text(text, Type.CaptionSize, null, Palette.Secondary, maxLines: 1);
        line.TextTrimming = TextTrimming.CharacterEllipsis;
        line.TextWrapping = TextWrapping.NoWrap;
        line.HorizontalAlignment = HorizontalAlignment.Stretch;
        line.MinWidth = 0;
        return line;
    }
    private Control AntigravityAccountPickers(IReadOnlyList<AntigravityAccount> accounts)
    {
        var plans = KnownPlans;
        // 先算各账号选项，再按最长文案定一列固定宽度，避免右对齐时左缘参差不齐。
        var rows = new List<(AntigravityAccount Acc, string Current, List<(string Key, string Label)> Options, int Index)>();
        var pickerWidth = 0d;
        foreach (var acc in accounts)
        {
            var current = _services.PendingAntigravityAccountPlans.GetValueOrDefault(acc.Email)
                          ?? _services.PendingAntigravityAccountPlans.GetValueOrDefault(
                              acc.Email.ToLowerInvariant())
                          ?? AntigravityAggregation.NormalizedPlanKey(acc.Plan?.Plan);
            var options = new List<(string Key, string Label)>
            {
                ("", L10n.Tr("settings.plan_none")),
            };
            foreach (var plan in plans)
            {
                options.Add((plan.Key, SubscriptionPlanForm.MenuLabel(plan, _currency)));
            }
            if (acc.Plan is { } custom &&
                AntigravityAggregation.NormalizedPlanKey(custom.Plan).Length > 0 &&
                plans.All(p => p.Key != custom.Plan))
            {
                var customLabel = custom.MonthlyPriceUsd is { } p
                    ? $"{custom.PlanLabel} · {Fmt.PerMonth(p, _currency)}"
                    : custom.PlanLabel;
                options.Add((custom.Plan, customLabel));
            }
            if (current.Length > 0 && current != acc.Plan?.Plan && plans.All(p => p.Key != current))
            {
                options.Add((current, current));
            }
            var index = Math.Max(0, options.FindIndex(o => o.Key == current));
            foreach (var (_, label) in options)
            {
                // 文案宽 + Fluent ComboBox 内边距 / 箭头。
                pickerWidth = Math.Max(pickerWidth, Type.MeasureWidth(label, Type.CaptionSize) + 44);
            }
            rows.Add((acc, current, options, index));
        }
        // 第三个 Auto 列放 32×32 的单条删除按钮；给账号名留 72px，否则长套餐文案会把名字挤成省略号。
        var maxPickerWidth = Math.Max(120, Metrics.RowContentWidth - 32 - 72);
        pickerWidth = Math.Max(120, Math.Min(Math.Ceiling(pickerWidth), maxPickerWidth));

        var box = Ui.V(6);
        foreach (var (acc, current, options, index) in rows)
        {
            // 右列定宽（不是 Auto）：ComboBox 本身会按选中文案收缩，靠列宽才能左右对齐。
            var row = new Grid
            {
                MinWidth = 0,
                ColumnDefinitions =
                {
                    new ColumnDefinition(new GridLength(1, GridUnitType.Star)) { MinWidth = 0 },
                    new ColumnDefinition(new GridLength(pickerWidth)),
                    new ColumnDefinition(GridLength.Auto),
                },
            };
            // Mac：truncationMode(.middle)，账号名头尾都认得出。
            var name = new MiddleTruncatedText(AntigravityAccountLogic.DisplayName(acc, accounts), 10.5,
                family: Type.Font)
            {
                UiBaseline = true,
            };
            name.HorizontalAlignment = HorizontalAlignment.Stretch;
            name.MinWidth = 0;
            name.Margin = new Thickness(0, 0, 8, 0);
            ToolTip.SetTip(name, acc.Email);
            name.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(name, 0);
            row.Children.Add(name);
            var captured = options;
            var picker = Picker.Make(captured.Select(o => o.Label).ToList(), index, i =>
            {
                var newKey = captured[i].Key;
                var normalized = AntigravityAggregation.NormalizedPlanKey(newKey);
                if (normalized == current) return;
                _services.SetAntigravityAccountPlan(acc.Email, normalized.Length == 0 ? null : normalized);
            }, enabled: _services.CanEditSubscriptions, minWidth: 0);
            picker.Named($"{L10n.Tr("settings.plan")}, {acc.Email}");
            picker.MinWidth = 0;
            picker.MaxWidth = pickerWidth;
            picker.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(picker, 1);
            row.Children.Add(picker);
            // 单条删除：只清掉这一个账号的套餐（写显式 "none"，不会回落到 attribution.toml）。
            var clearEnabled = _services.CanEditSubscriptions && current.Length > 0;
            var clearAccount = Ui.IconButton(
                Icons.Trash(11, clearEnabled ? Palette.Secondary : Palette.Disabled),
                () => _services.SetAntigravityAccountPlan(acc.Email, null),
                L10n.Tr("settings.remove_account_plan"));
            clearAccount.Named($"{L10n.Tr("settings.remove_account_plan")}, {acc.Email}");
            clearAccount.IsEnabled = clearEnabled;
            if (!clearEnabled) clearAccount.Opacity = 0.45;
            Grid.SetColumn(clearAccount, 2);
            row.Children.Add(clearAccount);
            box.Children.Add(row);
        }
        return new Border
        {
            Child = box,
            Margin = new Thickness(0, 0, 0, 4),
        };
    }

    private void SyncInputs(Subscription? sub)
    {
        _settingDay = false;
        _day = SubscriptionRenewalDay.StepperValue(sub?.AnchorDay);
        var plans = KnownPlans;
        var (key, custom) = SubscriptionPlanForm.SyncSelection(sub, plans);
        _planKey = key;
        _customPlan = custom;
        _price = sub?.MonthlyPriceUsd is { } price
            ? SubscriptionPlanForm.FormatPrice(price)
            : SubscriptionPlanForm.PriceForSelection(_planKey, sub, plans);
    }

    private void SaveAnchor(int? day)
    {
        if (!CanEdit) return;
        _saving = true;
        _error = null;
        _services.RecordConfigWriteError(ConfigWriteKind.Subscription, _agent, null);
        Rebuild();
        Task.Run(() =>
        {
            try
            {
                _services.Config.SetAnchorDay(_agent, day);
                _services.Refresh();
            }
            catch (Exception e)
            {
                _error = e.Message;
                _services.RecordConfigWriteError(ConfigWriteKind.Subscription, _agent, e.Message);
            }
            _saving = false;
            _services.NotifyChanged();
        });
    }

    private void ApplyManual()
    {
        // 写入路径也挡一次（Mac 的 ReportStore 在非 CLI 数据源下拒绝写配置）。
        if (!CanEdit) return;
        var (fields, error) = SubscriptionPlanForm.Validate(_planKey, _customPlan, _price, HasKnownPlans,
            KnownPlans, SubscriptionRenewalDay.DayToSave(_day, Current, _settingDay));
        if (error is not null)
        {
            _error = error;
            Rebuild();
            return;
        }
        if (fields is null) return;
        _saving = true;
        _error = null;
        _services.RecordConfigWriteError(ConfigWriteKind.Subscription, _agent, null);
        Rebuild();
        Task.Run(() =>
        {
            try
            {
                _services.Config.SetSubscription(_agent, fields.Plan, fields.MonthlyPriceUsd, fields.AnchorDay);
                _editing = false;
                _services.Refresh();
            }
            catch (Exception e)
            {
                _error = e.Message;
                _services.RecordConfigWriteError(ConfigWriteKind.Subscription, _agent, e.Message);
            }
            _saving = false;
            _services.NotifyChanged();
        });
    }

    /// <summary>
    /// 「移除」：删掉这一整条订阅。写入 <c>plan = "none"</c> 墓碑，挡掉检测源和 attribution.toml；
    /// Antigravity 的订阅由逐账号套餐聚合而来，所以连每个账号的套餐一起清掉。
    /// </summary>
    private void RemoveAll()
    {
        if (!CanEdit) return;
        _saving = true;
        _error = null;
        _services.RecordConfigWriteError(ConfigWriteKind.Subscription, _agent, null);
        var emailsToClear = new List<string>();
        if (_agent == "antigravity" && EffectiveAntigravityAccounts() is { } accounts)
        {
            foreach (var acc in accounts)
            {
                var current = _services.PendingAntigravityAccountPlans.GetValueOrDefault(acc.Email)
                              ?? _services.PendingAntigravityAccountPlans.GetValueOrDefault(
                                  acc.Email.ToLowerInvariant())
                              ?? AntigravityAggregation.NormalizedPlanKey(acc.Plan?.Plan);
                if (current.Length == 0) continue;
                emailsToClear.Add(acc.Email);
            }
        }
        Rebuild();
        Task.Run(() =>
        {
            try
            {
                if (emailsToClear.Count > 0)
                {
                    _services.ClearAntigravityAccountPlansSync(emailsToClear);
                }
                _services.Config.RemoveSubscription(_agent);
                _editing = false;
                _services.Refresh();
            }
            catch (Exception e)
            {
                _error = e.Message;
                _services.RecordConfigWriteError(ConfigWriteKind.Subscription, _agent, e.Message);
                _saving = false;
                _services.NotifyChanged();
                // 前几步可能已经写进配置，重新读一次。读完要几秒，所以先把错误显示出来。
                _services.Refresh(RefreshTrigger.Background);
                return;
            }
            _saving = false;
            _services.NotifyChanged();
        });
    }

    /// <summary>source 是 manual 时 Reset 等于清掉手动覆盖（恢复检测），否则是清掉续费日。</summary>
    private void ResetAll()
    {
        if (Current?.Source == "manual") ResetOverrides();
        else SaveAnchor(null);
    }

    /// <summary>只清掉手动覆盖，让检测源重新接管；和 Remove（写墓碑）相反。</summary>
    private void ResetOverrides()
    {
        if (!CanEdit) return;
        _saving = true;
        _error = null;
        _services.RecordConfigWriteError(ConfigWriteKind.Subscription, _agent, null);
        Rebuild();
        Task.Run(() =>
        {
            try
            {
                _services.Config.ResetSubscriptionOverrides(_agent);
                _editing = false;
                _services.Refresh();
            }
            catch (Exception e)
            {
                _error = e.Message;
                _services.RecordConfigWriteError(ConfigWriteKind.Subscription, _agent, e.Message);
            }
            _saving = false;
            _services.NotifyChanged();
        });
    }
}
