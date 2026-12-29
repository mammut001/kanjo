import KanjoCore
import SwiftUI

/// 订阅本子存在手机本地；示例数据用单独的一份，免得试玩时改到自己的。
enum SubscriptionBookStorage {
    static let key = "ios.subscriptionBook"
    static let sampleKey = "ios.subscriptionBook.sample"

    static func key(isSample: Bool) -> String { isSample ? sampleKey : key }
}

/// 「订阅」页：每月一共付多少、什么时候续费，可以添加 Mac 认不出的订阅；下面接原来的「订阅价值」。
struct SubscriptionsView: View {
    let report: UsageReport
    @AppStorage private var bookRaw: String
    @State private var editor: Editor?
    @Environment(\.dynamicTypeSize) private var typeSize

    private enum Editor: Identifiable {
        case add
        case phone(CustomSubscription)
        case mac(agent: String, sub: Subscription)

        var id: String {
            switch self {
            case .add: return "add"
            case .phone(let item): return "phone:" + item.id
            case .mac(let agent, _): return "mac:" + agent
            }
        }
    }

    init(report: UsageReport, isSample: Bool = false) {
        self.report = report
        _bookRaw = AppStorage(wrappedValue: "", SubscriptionBookStorage.key(isSample: isSample), store: AppDefaults.store)
    }

    private var book: SubscriptionBook { SubscriptionBook.parse(bookRaw) }
    private var timezone: TimeZone { RangeEngine.timezone(of: report) }

    var body: some View {
        let book = self.book
        let lines = SubscriptionLedger.lines(report: report, book: book)
        let totals = SubscriptionLedger.totals(lines, timezone: timezone)
        ScrollView {
            VStack(alignment: .leading, spacing: 22) {
                receipt(totals)
                list(lines)
                if !(report.subscriptions ?? [:]).isEmpty {
                    VStack(alignment: .leading, spacing: 8) {
                        SectionHeader(title: L10n.tr("overview.section.subscription_value"))
                        SubscriptionValueSection(report: book.applyingPrices(to: report))
                    }
                }
            }
            .padding(16)
        }
        .background(ReceiptPalette.desk)
        .navigationTitle(L10n.tr("settings.section.subscriptions"))
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Button { editor = .add } label: { Image(systemName: "plus") }
                    .accessibilityLabel(L10n.tr("settings.add_subscription"))
                    .accessibilityIdentifier("subscriptions.add")
            }
        }
        .sheet(item: $editor) { editor in
            switch editor {
            case .add:
                CustomSubscriptionEditor(item: nil, currency: report.currency, timezone: timezone,
                                         onSave: { item in update { $0.save(item) } })
            case .phone(let item):
                CustomSubscriptionEditor(item: item, currency: report.currency, timezone: timezone,
                                         onSave: { item in update { $0.save(item) } },
                                         onDelete: { update { $0.custom.removeAll { $0.id == item.id } } })
            case .mac(let agent, let sub):
                MacSubscriptionEditor(agent: agent, sub: sub, current: book.overrides[agent], currency: report.currency,
                                      onSave: { change in update { $0.setOverride(change, for: agent) } })
            }
        }
    }

    private func update(_ change: (inout SubscriptionBook) -> Void) {
        var next = book
        change(&next)
        bookRaw = next.serialized()
    }

    private func receipt(_ totals: SubscriptionTotals) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(L10n.tr("ios.subs.monthly_total"))
                .font(.caption)
                .foregroundStyle(.secondary)
            Text(Fmt.money(totals.monthly, currency: report.currency))
                .font(.system(size: 44, weight: .heavy, design: .monospaced))
                .monospacedDigit()
                .lineLimit(1)
                .minimumScaleFactor(0.5)
            ReceiptLine(label: L10n.tr("ios.subs.yearly_total"),
                        value: Fmt.money(totals.yearly, currency: report.currency))
            ReceiptLine(label: L10n.tr("ios.subs.due_this_month"),
                        value: Fmt.money(totals.dueThisMonth, currency: report.currency))
            ReceiptLine(label: L10n.tr("ios.subs.count"), value: "\(totals.count)")
            if totals.missingPrice > 0 {
                note(L10n.tr("ios.subs.missing_price", totals.missingPrice))
            }
            if totals.missingDate > 0 {
                note(L10n.tr("ios.subs.missing_date", totals.missingDate))
            }
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 18)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(ReceiptPalette.paper, in: TornPaper())
        .accessibilityIdentifier("subscriptions.total")
    }

    private func note(_ text: String) -> some View {
        Text(text)
            .font(.caption)
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)
    }

    private func list(_ lines: [SubscriptionLine]) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            VStack(spacing: 0) {
                ForEach(lines) { line in
                    Button { open(line) } label: { row(line) }
                        .buttonStyle(.plain)
                    Divider().padding(.leading, 14)
                }
                Button { editor = .add } label: {
                    Label(L10n.tr("settings.add_subscription"), systemImage: "plus")
                        .font(.subheadline)
                        .foregroundStyle(Color.accentColor)
                        .padding(.horizontal, 14)
                        .frame(maxWidth: .infinity, minHeight: 48, alignment: .leading)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
            }
            .kanjoCard()
            note(L10n.tr("ios.subs.local_note"))
        }
    }

    private func row(_ line: SubscriptionLine) -> some View {
        HStack(spacing: 10) {
            icon(line)
            // 辅助功能大字号下价格放到名称下面，否则名称会被挤断。
            let layout = typeSize.isAccessibilitySize
                ? AnyLayout(VStackLayout(alignment: .leading, spacing: 3))
                : AnyLayout(HStackLayout(spacing: 8))
            layout {
                VStack(alignment: .leading, spacing: 3) {
                    Text(line.name)
                        .font(.subheadline.weight(.semibold))
                        .lineLimit(2)
                    Text(caption(line))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                Text(price(line))
                    .font(.subheadline.weight(.medium))
                    .monospacedDigit()
                    .strikethrough(line.isExcluded)
                    .lineLimit(1)
                    .minimumScaleFactor(0.6)
                    .layoutPriority(1)
            }
            Image(systemName: "chevron.right")
                .font(.caption.weight(.semibold))
                .foregroundStyle(.tertiary)
                .accessibilityHidden(true)
        }
        .opacity(line.isExcluded ? 0.55 : 1)
        .padding(14)
        .contentShape(Rectangle())
        .accessibilityElement(children: .combine)
    }

    @ViewBuilder
    private func icon(_ line: SubscriptionLine) -> some View {
        if let agent = line.agent {
            BrandMarkView(id: agent, size: 20)
        } else {
            Image(systemName: "creditcard")
                .font(.footnote)
                .foregroundStyle(.secondary)
                .frame(width: 20, height: 20)
                .accessibilityHidden(true)
        }
    }

    private func price(_ line: SubscriptionLine) -> String {
        guard let price = line.price else { return "—" }
        switch line.period {
        case .monthly: return Fmt.perMonth(price, currency: report.currency)
        case .yearly: return L10n.tr("ios.subs.per_year", Fmt.money(price, currency: report.currency))
        }
    }

    private func caption(_ line: SubscriptionLine) -> String {
        if line.isExcluded { return L10n.tr("ios.subs.excluded") }
        guard let next = line.nextRenewal else { return L10n.tr("ios.subs.no_date") }
        let calendar = RangeEngine.calendar(timezone: timezone)
        let days = calendar.dateComponents([.day], from: calendar.startOfDay(for: Date()), to: next).day ?? 0
        let relative: String
        switch days {
        case ...0: relative = L10n.tr("fmt.renews_today")
        case 1: relative = L10n.tr("fmt.renews_tomorrow")
        default: relative = L10n.tr("fmt.renews_in_days", days)
        }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: L10n.currentLanguage)
        formatter.calendar = calendar
        formatter.timeZone = timezone
        formatter.setLocalizedDateFormatFromTemplate("MMMd")
        return formatter.string(from: next) + " · " + relative
    }

    private func open(_ line: SubscriptionLine) {
        switch line.source {
        case .mac(let agent):
            guard let sub = report.subscriptions?[agent] else { return }
            editor = .mac(agent: agent, sub: sub)
        case .phone(let id):
            guard let item = book.custom.first(where: { $0.id == id }) else { return }
            editor = .phone(item)
        }
    }
}

/// 手动添加 / 修改一个订阅。
struct CustomSubscriptionEditor: View {
    let item: CustomSubscription?
    let currency: String
    let onSave: (CustomSubscription) -> Void
    let onDelete: (() -> Void)?
    private let calendar: Calendar

    @Environment(\.dismiss) private var dismiss
    @State private var name: String
    @State private var agent: String?
    @State private var priceText: String
    @State private var period: BillingPeriod
    @State private var date: Date

    init(item: CustomSubscription?, currency: String, timezone: TimeZone,
         onSave: @escaping (CustomSubscription) -> Void, onDelete: (() -> Void)? = nil) {
        self.item = item
        self.currency = currency
        self.onSave = onSave
        self.onDelete = onDelete
        let calendar = RangeEngine.calendar(timezone: timezone)
        self.calendar = calendar
        _name = State(initialValue: item?.name ?? "")
        _agent = State(initialValue: item?.agent)
        _priceText = State(initialValue: SubscriptionLedger.priceText(item?.price))
        _period = State(initialValue: item?.period ?? .monthly)
        let next = item.flatMap { SubscriptionLedger.nextRenewal(of: $0, now: Date(), calendar: calendar) }
        _date = State(initialValue: next ?? Date())
    }

    /// 常见 AI 套餐，点一下填好名称和标价。别名和免费档不列。
    private static let presets: [(agent: String, plans: [KnownPlan])] = KnownPlan.fallbackPlans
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
                                  period: period, billingDay: billingDay)
    }

    /// 日期和周期都没动过就留着原来的扣费日：31 号的订阅在短月里不会被改成 28 号。
    private var billingDay: String {
        if let item, item.period == period, let next = SubscriptionLedger.nextRenewal(of: item, now: Date(), calendar: calendar),
           calendar.isDate(next, inSameDayAs: date) {
            return item.billingDay
        }
        return SubscriptionLedger.dayString(date, calendar: calendar)
    }

    var body: some View {
        NavigationStack {
            Form {
                Group {
                    Section {
                        if item == nil {
                            Menu {
                                ForEach(Self.presets, id: \.agent) { group in
                                    Menu(AgentColors.label(for: group.agent)) {
                                        ForEach(group.plans) { plan in
                                            Button("\(plan.label) · \(Fmt.perMonth(plan.monthlyPriceUsd))") {
                                                name = plan.label
                                                agent = group.agent
                                                priceText = SubscriptionLedger.priceText(plan.monthlyPriceUsd)
                                                period = .monthly
                                            }
                                        }
                                    }
                                }
                            } label: {
                                Label(L10n.tr("ios.subs.presets"), systemImage: "list.bullet")
                            }
                        }
                        TextField(L10n.tr("ios.subs.name"), text: $name)
                            .accessibilityIdentifier("subscriptions.name")
                        PriceField(text: $priceText, currency: currency)
                        Picker(L10n.tr("ios.subs.period"), selection: $period) {
                            Text(L10n.tr("ios.subs.period.monthly")).tag(BillingPeriod.monthly)
                            Text(L10n.tr("ios.subs.period.yearly")).tag(BillingPeriod.yearly)
                        }
                        DatePicker(L10n.tr("ios.subs.next_renewal"), selection: $date, displayedComponents: .date)
                            .environment(\.timeZone, calendar.timeZone)
                    } footer: {
                        Text(L10n.tr("ios.subs.local_note"))
                    }
                    if let onDelete {
                        Section {
                            Button(L10n.tr("settings.remove_subscription"), role: .destructive) {
                                onDelete()
                                dismiss()
                            }
                        }
                    }
                }
                .listRowBackground(ReceiptPalette.paper)
            }
            .editorChrome(title: L10n.tr(item == nil ? "settings.add_subscription" : "settings.edit"),
                          canSave: result != nil,
                          onCancel: { dismiss() },
                          onSave: {
                              if let result { onSave(result) }
                              dismiss()
                          })
        }
        .receiptSkin()
    }
}

/// 修改 Mac 同步来的套餐：实际付的价格、续费日、算不算进合计。只改手机上的显示。
struct MacSubscriptionEditor: View {
    let agent: String
    let sub: Subscription
    let currency: String
    let onSave: (SubscriptionOverride) -> Void
    private let hasChanges: Bool

    @Environment(\.dismiss) private var dismiss
    @State private var priceText: String
    /// 0 = 不知道。
    @State private var day: Int
    @State private var included: Bool

    init(agent: String, sub: Subscription, current: SubscriptionOverride?, currency: String,
         onSave: @escaping (SubscriptionOverride) -> Void) {
        self.agent = agent
        self.sub = sub
        self.currency = currency
        self.onSave = onSave
        hasChanges = current != nil
        _priceText = State(initialValue: SubscriptionLedger.priceText(current?.monthlyPrice ?? sub.monthlyPriceUsd))
        _day = State(initialValue: current?.renewalDay ?? Self.macDay(sub))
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
        return SubscriptionOverride(monthlyPrice: isMacPrice ? nil : price,
                                    renewalDay: day == 0 || day == Self.macDay(sub) ? nil : day,
                                    excluded: !included)
    }

    var body: some View {
        NavigationStack {
            Form {
                Group {
                    Section {
                        PriceField(text: $priceText, currency: currency)
                        Picker(L10n.tr("ios.subs.renewal_day"), selection: $day) {
                            if Self.macDay(sub) == 0 {
                                Text(L10n.tr("ios.subs.no_date")).tag(0)
                            }
                            ForEach(1...31, id: \.self) { Text(verbatim: "\($0)").tag($0) }
                        }
                        Toggle(L10n.tr("ios.subs.include"), isOn: $included)
                    } footer: {
                        Text(L10n.tr("ios.subs.local_note"))
                    }
                    Section {
                        if let url = SubscriptionValue.billingPage(for: agent) {
                            Link(L10n.tr("settings.open_billing_page"), destination: url)
                        }
                        if hasChanges {
                            Button(L10n.tr("ios.subs.restore"), role: .destructive) {
                                onSave(SubscriptionOverride())
                                dismiss()
                            }
                        }
                    }
                }
                .listRowBackground(ReceiptPalette.paper)
            }
            .editorChrome(title: sub.planLabel, canSave: result != nil,
                          onCancel: { dismiss() },
                          onSave: {
                              if let result { onSave(result) }
                              dismiss()
                          })
        }
        .receiptSkin()
    }
}

private struct PriceField: View {
    @Binding var text: String
    let currency: String

    var body: some View {
        LabeledContent("\(L10n.tr("ios.subs.price")) (\(currency))") {
            TextField("0", text: $text)
                .keyboardType(.decimalPad)
                .multilineTextAlignment(.trailing)
                .monospacedDigit()
                .accessibilityIdentifier("subscriptions.price")
        }
    }
}

private extension View {
    func editorChrome(title: String, canSave: Bool, onCancel: @escaping () -> Void,
                      onSave: @escaping () -> Void) -> some View {
        scrollContentBackground(.hidden)
            .background(ReceiptPalette.desk)
            .navigationTitle(title)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button(L10n.tr("common.cancel"), action: onCancel)
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button(L10n.tr("common.done"), action: onSave)
                        .disabled(!canSave)
                        .accessibilityIdentifier("subscriptions.save")
                }
            }
    }
}
