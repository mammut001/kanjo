import KanjoCore
import SwiftUI

/// 手动添加 / 修改一个订阅。
struct CustomSubscriptionEditor: View {
    let item: CustomSubscription?
    let onSave: (CustomSubscription) -> Void
    let onDelete: (() -> Void)?
    private let calendar: Calendar
    private let currencies: [String]

    @Environment(\.dismiss) private var dismiss
    @State private var name: String
    @State private var agent: String?
    @State private var category: SubscriptionCategory
    @State private var priceText: String
    @State private var currency: String
    @State private var period: BillingPeriod
    @State private var date: Date
    @State private var isTrial: Bool
    @State private var reminds: Bool
    @State private var reminderDays: Int
    @State private var included: Bool

    init(item: CustomSubscription?, reportCurrency: String, timezone: TimeZone,
         onSave: @escaping (CustomSubscription) -> Void, onDelete: (() -> Void)? = nil) {
        self.item = item
        self.onSave = onSave
        self.onDelete = onDelete
        let calendar = RangeEngine.calendar(timezone: timezone)
        self.calendar = calendar
        let lastUsed = AppDefaults.store.string(forKey: SubscriptionBookStorage.currencyKey)
        let local = Locale.current.currency?.identifier
        let initial = item.map { $0.currency ?? reportCurrency } ?? lastUsed ?? local ?? reportCurrency
        var seen = Set<String>()
        currencies = ([initial, lastUsed, local, reportCurrency].compactMap { $0 } + Self.commonCurrencies)
            .filter { seen.insert($0).inserted }
        _name = State(initialValue: item?.name ?? "")
        _agent = State(initialValue: item?.agent)
        _category = State(initialValue: item?.resolvedCategory ?? .other)
        _priceText = State(initialValue: SubscriptionLedger.priceText(item?.price))
        _currency = State(initialValue: initial)
        _period = State(initialValue: item?.period ?? .monthly)
        let trialEnd = item?.activeTrialEnd(now: Date(), calendar: calendar)
        _date = State(initialValue: trialEnd ?? item?.schedule?.next(onOrAfter: Date(), calendar: calendar) ?? Date())
        _isTrial = State(initialValue: trialEnd != nil)
        _reminds = State(initialValue: item.map { $0.reminder ?? false } ?? true)
        _reminderDays = State(initialValue: item?.reminderDays ?? 1)
        _included = State(initialValue: !(item?.excluded ?? false))
    }

    private static let commonCurrencies = ["USD", "CNY", "CAD", "EUR", "GBP", "JPY", "HKD", "TWD", "KRW", "INR", "AUD"]

    /// 常见 AI 套餐，点一下填好名称和标价。别名和免费档不列。
    private static let plans: [(agent: String, plans: [KnownPlan])] = KnownPlan.fallbackPlans
        .map { agent, plans -> (agent: String, plans: [KnownPlan]) in
            var seen = Set<String>()
            return (agent, plans.filter { ($0.monthlyPriceUsd ?? 0) > 0 && seen.insert($0.label).inserted })
        }
        .filter { !$0.plans.isEmpty }
        .sorted { AgentColors.label(for: $0.agent) < AgentColors.label(for: $1.agent) }

    private var trimmedName: String { name.trimmingCharacters(in: .whitespacesAndNewlines) }

    private var result: CustomSubscription? {
        guard !trimmedName.isEmpty, let price = SubscriptionLedger.parsePrice(priceText) else { return nil }
        return CustomSubscription(id: item?.id ?? UUID().uuidString, name: trimmedName, agent: agent, price: price,
                                  period: period, billingDay: billingDay, category: category, currency: currency,
                                  reminder: reminds, reminderDays: reminderDays == 1 ? nil : reminderDays,
                                  excluded: included ? nil : true,
                                  trialEnds: isTrial ? SubscriptionLedger.dayString(date, calendar: calendar) : nil)
    }

    private var tomorrow: Date {
        calendar.date(byAdding: .day, value: 1, to: calendar.startOfDay(for: Date())) ?? Date()
    }

    /// 打开试用时，今天或更早的日期换成一周后，并打开提醒。
    private var trialBinding: Binding<Bool> {
        Binding(get: { isTrial }, set: { on in
            isTrial = on
            guard on else { return }
            reminds = true
            if date < tomorrow { date = calendar.date(byAdding: .day, value: 6, to: tomorrow) ?? tomorrow }
        })
    }

    /// 日期和周期都没动过就留着原来的扣费日：31 号的订阅在短月里不会被改成 28 号。
    private var billingDay: String {
        if !isTrial, let item, item.period == period, let next = item.schedule?.next(onOrAfter: Date(), calendar: calendar),
           calendar.isDate(next, inSameDayAs: date) {
            return item.billingDay
        }
        return SubscriptionLedger.dayString(date, calendar: calendar)
    }

    /// 按现在选的日期和周期算；名称和价格还没填也能算。
    private var schedule: RenewalSchedule? {
        CustomSubscription(name: "", price: 0, period: period, billingDay: billingDay).schedule
    }

    var body: some View {
        EditorPage(title: L10n.tr(item == nil ? "settings.add_subscription" : "settings.edit"), canSave: result != nil) {
            if let result {
                AppDefaults.store.set(currency, forKey: SubscriptionBookStorage.currencyKey)
                onSave(result)
            }
        } content: {
            PriceHero(title: L10n.tr(isTrial ? "ios.subs.trial.charge" : "ios.subs.charge"), text: $priceText,
                      currency: $currency, currencies: currencies, period: period.title)
            serviceCard
            ToggleCard(title: L10n.tr("ios.subs.trial"), detail: L10n.tr("ios.subs.trial_detail"), isOn: trialBinding)
                .accessibilityIdentifier("subscriptions.trial")
            billingCard
            if isTrial {
                ToggleCard(title: L10n.tr("ios.subs.reminder"), detail: L10n.tr("ios.subs.trial.reminder_detail"),
                           isOn: $reminds)
            } else {
                ReminderCard(isOn: $reminds, days: $reminderDays, schedule: schedule, timezone: calendar.timeZone)
            }
            ToggleCard(title: L10n.tr("ios.subs.include"), detail: L10n.tr("ios.subs.include_detail"), isOn: $included)
            if let onDelete {
                CardButton(title: L10n.tr("settings.remove_subscription"), role: .destructive) {
                    onDelete()
                    dismiss()
                }
            }
        }
    }

    private var serviceCard: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(L10n.tr("ios.subs.what")).font(.system(.title3, design: .rounded).bold())
            TextField(L10n.tr("ios.subs.name"), text: $name)
                .padding(14)
                .background(Tide.well, in: RoundedRectangle(cornerRadius: Tide.controlRadius, style: .continuous))
                .accessibilityIdentifier("subscriptions.name")
            if item == nil {
                Text(L10n.tr("ios.subs.services"))
                    .font(.system(.subheadline, design: .rounded))
                    .foregroundStyle(Tide.secondary)
                ChipRow {
                    planMenu
                    ForEach(SubscriptionService.common(language: L10n.currentLanguage)) { service in
                        Button {
                            name = service.name
                            category = service.category
                            agent = nil
                        } label: {
                            TideChip(title: service.name, isSelected: name == service.name, inCard: true)
                        }
                        .buttonStyle(.plain)
                    }
                }
            }
            Rectangle().fill(Tide.divider).frame(height: 1)
            Menu {
                Picker(L10n.tr("ios.subs.category"), selection: $category) {
                    ForEach(SubscriptionCategory.allCases) { Label($0.title, systemImage: $0.symbol).tag($0) }
                }
            } label: {
                HStack(spacing: 12) {
                    SubscriptionTile(category: category, agent: agent)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(L10n.tr("ios.subs.category"))
                            .font(.system(.caption, design: .rounded))
                            .foregroundStyle(Tide.secondary)
                        Text(category.title)
                            .font(.system(.body, design: .rounded).weight(.semibold))
                            .foregroundStyle(Tide.primary)
                    }
                    Spacer(minLength: 0)
                    Image(systemName: "chevron.down")
                        .font(.system(.footnote, design: .rounded).weight(.bold))
                        .foregroundStyle(Tide.primary)
                        .accessibilityHidden(true)
                }
                .contentShape(Rectangle())
            }
        }
        .tideCard()
    }

    private var planMenu: some View {
        Menu {
            ForEach(Self.plans, id: \.agent) { group in
                Menu(AgentColors.label(for: group.agent)) {
                    ForEach(group.plans) { plan in
                        Button("\(plan.label) · \(Fmt.perMonth(plan.monthlyPriceUsd))") {
                            name = plan.label
                            agent = group.agent
                            category = .ai
                            priceText = SubscriptionLedger.priceText(plan.monthlyPriceUsd)
                            currency = "USD"
                            period = .monthly
                        }
                    }
                }
            }
        } label: {
            TideChip(title: L10n.tr("ios.subs.ai_plans") + " ▾", isSelected: agent != nil, inCard: true)
        }
        .accessibilityLabel(L10n.tr("ios.subs.ai_plans"))
    }

    private var billingCard: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(L10n.tr("ios.subs.period")).font(.system(.title3, design: .rounded).bold())
            ChipRow {
                ForEach(BillingPeriod.allCases) { option in
                    Button { period = option } label: {
                        TideChip(title: option.title, isSelected: period == option, inCard: true)
                    }
                    .buttonStyle(.plain)
                }
            }
            Rectangle().fill(Tide.divider).frame(height: 1)
            DatePicker(L10n.tr(isTrial ? "ios.subs.trial.ends" : "ios.subs.next_renewal"), selection: $date,
                       in: (isTrial ? tomorrow : .distantPast)..., displayedComponents: .date)
                .environment(\.timeZone, calendar.timeZone)
                .environment(\.locale, L10n.dateFieldLocale)
        }
        .tideCard()
    }
}

/// 修改 Mac 同步来的套餐：实际付的价格、续费日、提醒、算不算进合计。只改手机上的显示。
struct MacSubscriptionEditor: View {
    let agent: String
    let sub: Subscription
    let onSave: (SubscriptionOverride) -> Void
    private let hasChanges: Bool
    private let timezone: TimeZone

    @Environment(\.dismiss) private var dismiss
    @State private var priceText: String
    @State private var currency: String
    /// 0 = 不知道。
    @State private var day: Int
    @State private var reminds: Bool
    @State private var reminderDays: Int
    @State private var included: Bool

    init(agent: String, sub: Subscription, current: SubscriptionOverride?, currency: String, timezone: TimeZone,
         onSave: @escaping (SubscriptionOverride) -> Void) {
        self.agent = agent
        self.sub = sub
        self.onSave = onSave
        self.timezone = timezone
        hasChanges = current != nil
        _priceText = State(initialValue: SubscriptionLedger.priceText(current?.monthlyPrice ?? sub.monthlyPriceUsd))
        _currency = State(initialValue: currency)
        _day = State(initialValue: current?.renewalDay ?? Self.macDay(sub))
        _reminds = State(initialValue: current?.reminder ?? false)
        _reminderDays = State(initialValue: current?.reminderDays ?? 1)
        _included = State(initialValue: !(current?.excluded ?? false))
    }

    private static func macDay(_ sub: Subscription) -> Int {
        SubscriptionValue.needsRenewalDay(sub) ? 0 : (sub.anchorDay ?? 0)
    }

    private var isPriceEmpty: Bool { priceText.trimmingCharacters(in: .whitespaces).isEmpty }

    private var result: SubscriptionOverride? {
        let price = SubscriptionLedger.parsePrice(priceText)
        guard price != nil || isPriceEmpty else { return nil }
        let isMacPrice = SubscriptionLedger.priceText(price) == SubscriptionLedger.priceText(sub.monthlyPriceUsd)
        let reminder = reminds && day != 0
        return SubscriptionOverride(monthlyPrice: isMacPrice ? nil : price,
                                    renewalDay: day == 0 || day == Self.macDay(sub) ? nil : day,
                                    excluded: !included, reminder: reminder ? true : nil,
                                    reminderDays: reminder && reminderDays != 1 ? reminderDays : nil)
    }

    var body: some View {
        EditorPage(title: sub.planLabel, canSave: result != nil) {
            if let result { onSave(result) }
        } content: {
            PriceHero(title: L10n.tr("ios.subs.charge"), text: $priceText, currency: $currency, currencies: [currency],
                      period: BillingPeriod.monthly.title)
            HStack {
                Text(L10n.tr("ios.subs.renewal_day"))
                Spacer(minLength: 8)
                Picker(L10n.tr("ios.subs.renewal_day"), selection: $day) {
                    if Self.macDay(sub) == 0 {
                        Text(L10n.tr("ios.subs.no_date")).tag(0)
                    }
                    ForEach(1...31, id: \.self) { Text(verbatim: "\($0)").tag($0) }
                }
                .labelsHidden()
            }
            .tideCard()
            ReminderCard(isOn: $reminds, days: $reminderDays, schedule: RenewalSchedule(day: day), timezone: timezone)
            ToggleCard(title: L10n.tr("ios.subs.include"), detail: L10n.tr("ios.subs.include_detail"), isOn: $included)
            if let url = SubscriptionValue.billingPage(for: agent) {
                Link(destination: url) {
                    Text(L10n.tr("settings.open_billing_page"))
                        .font(.system(.body, design: .rounded).weight(.semibold))
                        .tideCard()
                }
            }
            if hasChanges {
                CardButton(title: L10n.tr("ios.subs.restore"), role: .destructive) {
                    onSave(SubscriptionOverride())
                    dismiss()
                }
            }
        }
    }
}

// MARK: - 两个编辑页共用的部件

private struct EditorPage<Content: View>: View {
    let title: String
    let canSave: Bool
    let onSave: () -> Void
    @ViewBuilder let content: Content
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 14) {
                    content
                    Text(L10n.tr("ios.subs.local_note"))
                        .font(.system(.footnote, design: .rounded))
                        .foregroundStyle(Tide.tertiary)
                        .fixedSize(horizontal: false, vertical: true)
                        .padding(.horizontal, 4)
                }
                .padding(16)
            }
            .scrollDismissesKeyboard(.interactively)
            .background(Tide.canvas.ignoresSafeArea())
            .navigationTitle(title)
            .tideNavigationBar()
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button(L10n.tr("common.cancel")) { dismiss() }
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button(L10n.tr("common.done")) {
                        onSave()
                        dismiss()
                    }
                    .disabled(!canSave)
                    .accessibilityIdentifier("subscriptions.save")
                }
            }
        }
        .tideSkin()
    }
}

/// 每次扣多少钱：币种、大号输入框、周期。
private struct PriceHero: View {
    let title: String
    @Binding var text: String
    @Binding var currency: String
    let currencies: [String]
    let period: String
    @Environment(\.dynamicTypeSize) private var typeSize

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(title)
                .font(.system(.subheadline, design: .rounded).weight(.medium))
                .foregroundStyle(Tide.secondary)
            let layout = typeSize.isAccessibilitySize
                ? AnyLayout(VStackLayout(alignment: .leading, spacing: 10))
                : AnyLayout(HStackLayout(spacing: 12))
            layout {
                if currencies.count > 1 {
                    Menu {
                        Picker(L10n.tr("ios.subs.currency"), selection: $currency) {
                            ForEach(currencies, id: \.self) { Text(verbatim: $0).tag($0) }
                        }
                    } label: {
                        TideChip(title: currency + " ▾")
                    }
                    .accessibilityLabel(L10n.tr("ios.subs.currency"))
                    .accessibilityValue(currency)
                } else {
                    TideChip(title: currency)
                }
                TextField("0", text: $text)
                    .font(.system(size: 42, weight: .bold, design: .rounded))
                    .monospacedDigit()
                    .keyboardType(.decimalPad)
                    .minimumScaleFactor(0.5)
                    .accessibilityLabel(L10n.tr("ios.subs.price"))
                    .accessibilityIdentifier("subscriptions.price")
                Text(period)
                    .font(.system(.subheadline, design: .rounded).weight(.medium))
                    .foregroundStyle(Tide.secondary)
            }
        }
        .tideHero(level: 0.5)
    }
}

/// 横向滚动的一排胶囊，滚到卡片边缘。
struct ChipRow<Content: View>: View {
    @ViewBuilder let content: Content

    var body: some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 8) { content }
                .padding(.horizontal, 16)
        }
        .padding(.horizontal, -16)
    }
}

/// 续费提醒：开关、提前几天，以及下一次通知是哪天。不知道续费日时不能打开。
private struct ReminderCard: View {
    @Binding var isOn: Bool
    @Binding var days: Int
    let schedule: RenewalSchedule?
    let timezone: TimeZone

    private var detail: String {
        guard let schedule else { return L10n.tr("ios.subs.no_date") }
        guard isOn, let next = SubscriptionLedger.nextReminder(for: schedule, days: days, timezone: timezone) else {
            return L10n.tr("ios.subs.reminder_detail")
        }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: L10n.currentLanguage)
        formatter.timeZone = timezone
        formatter.setLocalizedDateFormatFromTemplate("yMMMd")
        return L10n.tr("ios.subs.reminder.next", formatter.string(from: next))
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            ToggleRow(title: L10n.tr("ios.subs.reminder"), detail: detail, isOn: $isOn)
                .disabled(schedule == nil)
            if isOn, schedule != nil {
                ChipRow {
                    ForEach(SubscriptionLedger.reminderChoices, id: \.self) { choice in
                        Button { days = choice } label: {
                            TideChip(title: choice == 1 ? L10n.tr("ios.subs.reminder.day_before")
                                         : L10n.tr("ios.subs.reminder.days_before", choice),
                                     isSelected: days == choice, inCard: true)
                        }
                        .buttonStyle(.plain)
                        .accessibilityIdentifier("subscriptions.reminder.\(choice)")
                    }
                }
            }
        }
        .tideCard()
    }
}

private struct ToggleCard: View {
    let title: String
    let detail: String
    @Binding var isOn: Bool

    var body: some View {
        ToggleRow(title: title, detail: detail, isOn: $isOn).tideCard()
    }
}

private struct ToggleRow: View {
    let title: String
    let detail: String
    @Binding var isOn: Bool

    var body: some View {
        Toggle(isOn: $isOn) {
            VStack(alignment: .leading, spacing: 3) {
                Text(title).font(.system(.body, design: .rounded).weight(.semibold))
                Text(detail)
                    .font(.system(.caption, design: .rounded))
                    .foregroundStyle(Tide.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }
}

private struct CardButton: View {
    let title: String
    let role: ButtonRole?
    let action: () -> Void

    var body: some View {
        Button(role: role, action: action) {
            Text(title)
                .font(.system(.body, design: .rounded).weight(.semibold))
                .foregroundStyle(.red)
                .tideCard()
        }
        .buttonStyle(.plain)
    }
}
