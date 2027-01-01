import KanjoCore
import SwiftUI
import UIKit

/// 订阅本子存在手机本地；示例数据用单独的一份，免得试玩时改到自己的。
enum SubscriptionBookStorage {
    static let key = "ios.subscriptionBook"
    static let sampleKey = "ios.subscriptionBook.sample"
    /// 上次添加时选的币种。
    static let currencyKey = "ios.subscriptionCurrency"

    static func key(isSample: Bool) -> String { isSample ? sampleKey : key }
}

/// 「订阅」页：所有个人订阅加上 Mac 同步来的套餐，每月一共付多少、什么时候续费。
struct SubscriptionsView: View {
    let report: UsageReport
    let isSample: Bool
    @AppStorage private var bookRaw: String
    @State private var editor: Editor?
    @State private var filter: SubscriptionCategory?
    @State private var notificationsDenied = false
    @Environment(\.dynamicTypeSize) private var typeSize
    @Environment(\.scenePhase) private var scenePhase
    @Environment(\.openURL) private var openURL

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

    /// 主金额跟着系统字号放大，不会比下面的小字还小。
    @ScaledMetric(relativeTo: .largeTitle) private var amountSize: CGFloat = 46

    init(report: UsageReport, isSample: Bool = false) {
        self.report = report
        self.isSample = isSample
        _bookRaw = AppStorage(wrappedValue: "", SubscriptionBookStorage.key(isSample: isSample), store: AppDefaults.store)
    }

    private var book: SubscriptionBook { SubscriptionBook.parse(bookRaw) }
    private var timezone: TimeZone { RangeEngine.timezone(of: report) }
    private var calendar: Calendar { RangeEngine.calendar(timezone: timezone) }

    var body: some View {
        let book = self.book
        let all = SubscriptionLedger.lines(report: report, book: book)
        let categories = SubscriptionCategory.allCases.filter { category in all.contains { $0.category == category } }
        // 筛选的分类被删空了就回到全部。
        let selected = filter.flatMap { categories.count > 1 && categories.contains($0) ? $0 : nil }
        let lines = selected.map { category in all.filter { $0.category == category } } ?? all
        ScrollView {
            VStack(alignment: .leading, spacing: 20) {
                if all.isEmpty {
                    emptyState
                } else {
                    hero(SubscriptionLedger.totals(lines, report: report), category: selected)
                    if categories.count > 1 { filterBar(categories, selected: selected) }
                    if notificationsDenied, all.contains(where: \.hasReminder) { deniedNote }
                    ForEach(sections(lines), id: \.title) { section in
                        VStack(alignment: .leading, spacing: 10) {
                            Text(section.title)
                                .font(.system(.title3, design: .rounded).bold())
                                .padding(.leading, 4)
                                .accessibilityAddTraits(.isHeader)
                            ForEach(section.lines) { line in
                                Button { open(line) } label: { row(line) }
                                    .buttonStyle(.plain)
                            }
                        }
                    }
                }
                if !(report.subscriptions ?? [:]).isEmpty { valueLink }
                Text(L10n.tr("ios.subs.local_note"))
                    .font(.system(.footnote, design: .rounded))
                    .foregroundStyle(Tide.tertiary)
                    .fixedSize(horizontal: false, vertical: true)
                    .padding(.horizontal, 4)
            }
            .padding(16)
        }
        .background(Tide.canvas.ignoresSafeArea())
        .navigationTitle(L10n.tr("settings.section.subscriptions"))
        .tideNavigationBar()
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Button { editor = .add } label: { Image(systemName: "plus") }
                    .accessibilityLabel(L10n.tr("settings.add_subscription"))
                    .accessibilityIdentifier("subscriptions.add")
            }
        }
        .tideSkin()
        .sheet(item: $editor) { editor in
            switch editor {
            case .add:
                CustomSubscriptionEditor(item: nil, reportCurrency: report.currency, timezone: timezone, onSave: save)
            case .phone(let item):
                CustomSubscriptionEditor(item: item, reportCurrency: report.currency, timezone: timezone, onSave: save,
                                         onDelete: { update { $0.custom.removeAll { $0.id == item.id } } })
            case .mac(let agent, let sub):
                MacSubscriptionEditor(agent: agent, sub: sub, current: book.overrides[agent], currency: report.currency,
                                      timezone: timezone,
                                      onSave: { change in
                                          update { $0.setOverride(change, for: agent) }
                                          if change.reminder == true { askForNotifications() }
                                      })
            }
        }
        .task(id: scenePhase) {
            // 从系统设置改完权限回来时，提示跟着更新。
            notificationsDenied = await SubscriptionReminderScheduler.shared.isDenied()
        }
    }

    // MARK: - 修改

    private func save(_ item: CustomSubscription) {
        update { $0.save(item) }
        if item.reminder == true { askForNotifications() }
    }

    private func update(_ change: (inout SubscriptionBook) -> Void) {
        var next = book
        change(&next)
        bookRaw = next.serialized()
        syncReminders(next)
    }

    private func syncReminders(_ book: SubscriptionBook) {
        guard !isSample else { return }
        SubscriptionReminderScheduler.shared.sync(report: report, book: book)
    }

    private func askForNotifications() {
        guard !isSample else { return }
        Task {
            await SubscriptionReminderScheduler.shared.requestPermission()
            // 还没授权时加的通知系统不收，所以授权后再排一次。
            syncReminders(book)
            notificationsDenied = await SubscriptionReminderScheduler.shared.isDenied()
        }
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

    // MARK: - 合计

    /// 水位是主要币种本月已经扣掉的比例。
    private func hero(_ totals: SubscriptionTotals, category: SubscriptionCategory?) -> some View {
        let main = totals.currencies.first ?? CurrencyTotal(currency: report.currency)
        let others = totals.currencies.dropFirst()
        let shown = [main] + others
        let label = L10n.tr("ios.subs.monthly_total")
        return VStack(alignment: .leading, spacing: 6) {
            Text(category.map { $0.title + " · " + label } ?? label)
                .font(.system(.subheadline, design: .rounded).weight(.medium))
                .foregroundStyle(Tide.secondary)
            Text(money(main.monthly, main.currency))
                .font(.system(size: amountSize, weight: .bold, design: .rounded))
                .monospacedDigit()
                .lineLimit(1)
                .minimumScaleFactor(0.5)
            if !others.isEmpty {
                Text(others.map { "+ " + money($0.monthly, $0.currency) }.joined(separator: "  "))
                    .font(.system(.title3, design: .rounded).weight(.semibold))
                    .monospacedDigit()
                note(L10n.tr("ios.subs.currencies_apart"))
            }
            let layout = typeSize.isAccessibilitySize
                ? AnyLayout(VStackLayout(alignment: .leading, spacing: 10))
                : AnyLayout(HStackLayout(alignment: .top, spacing: 12))
            layout {
                stat(L10n.tr("ios.subs.yearly_total"), shown.map { money($0.yearly, $0.currency) })
                stat(L10n.tr("ios.subs.due_this_month"), shown.map { money($0.dueThisMonth, $0.currency) })
                stat(L10n.tr("ios.subs.count"), ["\(totals.count)"])
            }
            .padding(.top, 10)
            if totals.trials > 0 { note(L10n.tr("ios.subs.trial.not_counted", totals.trials)) }
            if totals.missingPrice > 0 { note(L10n.tr("ios.subs.missing_price", totals.missingPrice)) }
            if totals.missingDate > 0 { note(L10n.tr("ios.subs.missing_date", totals.missingDate)) }
        }
        .tideHero(level: main.paidShare ?? 0)
        .accessibilityElement(children: .combine)
        .accessibilityIdentifier("subscriptions.total")
    }

    private func stat(_ label: String, _ values: [String]) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(label)
                .font(.system(.caption, design: .rounded))
                .foregroundStyle(Tide.secondary)
                .fixedSize(horizontal: false, vertical: true)
            ForEach(values, id: \.self) { value in
                Text(value)
                    .font(.system(.subheadline, design: .rounded).weight(.semibold))
                    .monospacedDigit()
                    .lineLimit(1)
                    .minimumScaleFactor(0.7)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func note(_ text: String) -> some View {
        Text(text)
            .font(.system(.caption, design: .rounded))
            .foregroundStyle(Tide.secondary)
            .fixedSize(horizontal: false, vertical: true)
    }

    private func money(_ value: Double, _ currency: String) -> String {
        SubscriptionLedger.money(value, currency: currency)
    }

    private func filterBar(_ categories: [SubscriptionCategory], selected: SubscriptionCategory?) -> some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 8) {
                Button { filter = nil } label: { TideChip(title: L10n.tr("ios.subs.all"), isSelected: selected == nil) }
                ForEach(categories) { category in
                    Button { filter = category } label: {
                        TideChip(title: category.title, isSelected: selected == category)
                    }
                }
            }
            .buttonStyle(.plain)
            .padding(.horizontal, 16)
        }
        .padding(.horizontal, -16)
    }

    // MARK: - 清单

    private func sections(_ lines: [SubscriptionLine]) -> [(title: String, lines: [SubscriptionLine])] {
        let active = lines.filter { !$0.isExcluded }
        let counted = active.filter { $0.trialEnd == nil }
        return [
            (L10n.tr("ios.subs.trial"), active.filter { $0.trialEnd != nil }),
            (L10n.tr("ios.subs.section.soon"), counted.filter { daysLeft($0).map { $0 <= 7 } ?? false }),
            (L10n.tr("ios.subs.section.later"), counted.filter { daysLeft($0).map { $0 > 7 } ?? false }),
            (L10n.tr("ios.subs.no_date"), counted.filter { $0.nextRenewal == nil }),
            (L10n.tr("ios.subs.excluded"), lines.filter(\.isExcluded)),
        ].filter { !$0.lines.isEmpty }
    }

    private func daysLeft(_ line: SubscriptionLine) -> Int? {
        line.nextRenewal.flatMap {
            calendar.dateComponents([.day], from: calendar.startOfDay(for: Date()), to: $0).day
        }
    }

    private func row(_ line: SubscriptionLine) -> some View {
        HStack(spacing: 12) {
            SubscriptionTile(category: line.category, agent: line.agent)
            // 辅助功能大字号下价格放到名称下面，否则名称会被挤断。
            let stacked = typeSize.isAccessibilitySize
            let layout = stacked
                ? AnyLayout(VStackLayout(alignment: .leading, spacing: 4))
                : AnyLayout(HStackLayout(spacing: 8))
            layout {
                VStack(alignment: .leading, spacing: 3) {
                    Text(line.name)
                        .font(.system(.body, design: .rounded).weight(.semibold))
                        .lineLimit(2)
                    caption(line)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                VStack(alignment: stacked ? .leading : .trailing, spacing: 3) {
                    Text(line.price.map { money($0, line.currency) } ?? "—")
                        .font(.system(.body, design: .rounded).weight(.semibold))
                        .monospacedDigit()
                    Text(perMonth(line))
                        .font(.system(.caption, design: .rounded))
                        .foregroundStyle(Tide.tertiary)
                }
                .lineLimit(1)
                .minimumScaleFactor(0.7)
                .layoutPriority(1)
            }
        }
        .opacity(line.isExcluded ? 0.6 : 1)
        .tideCard()
        .contentShape(Rectangle())
        .accessibilityElement(children: .combine)
    }

    /// 按月付的写「每月」，其余写折算到每月多少。
    private func perMonth(_ line: SubscriptionLine) -> String {
        guard line.period != .monthly, let monthly = line.monthlyCost else { return line.period.title }
        return "≈ " + money(monthly, line.currency) + L10n.tr("fmt.per_month_suffix")
    }

    private func caption(_ line: SubscriptionLine) -> some View {
        let days = daysLeft(line)
        var parts: [String] = []
        let isTrial = line.trialEnd != nil
        switch days {
        case .some(...1) where isTrial: parts.append(L10n.tr("ios.subs.trial.ends_tomorrow"))
        case .some where isTrial: parts.append(L10n.tr("ios.subs.trial.days_left", days ?? 0))
        case .some(...0): parts.append(L10n.tr("fmt.renews_today"))
        case .some(1): parts.append(L10n.tr("fmt.renews_tomorrow"))
        case .some(2...7): parts.append(L10n.tr("fmt.renews_in_days", days ?? 0))
        default: break
        }
        if let next = line.nextRenewal {
            parts.append(isTrial ? L10n.tr("ios.subs.trial.first_charge", shortDate(next)) : shortDate(next))
        }
        if line.period != .monthly { parts.append(line.period.title) }
        if case .mac = line.source { parts.append(L10n.tr("ios.subs.from_mac")) }
        let isSoon = !line.isExcluded && (days.map { $0 <= 7 } ?? false)
        return HStack(alignment: .firstTextBaseline, spacing: 4) {
            if line.hasReminder {
                Image(systemName: "bell.fill")
                    .imageScale(.small)
                    .accessibilityLabel(L10n.tr("ios.subs.reminder"))
            }
            Text(parts.joined(separator: " · "))
                .fixedSize(horizontal: false, vertical: true)
        }
        .font(.system(.caption, design: .rounded))
        .foregroundStyle(isSoon ? Tide.warning : Tide.tertiary)
    }

    private func shortDate(_ date: Date) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: L10n.currentLanguage)
        formatter.calendar = calendar
        formatter.timeZone = timezone
        formatter.setLocalizedDateFormatFromTemplate("MMMd")
        return formatter.string(from: date)
    }

    // MARK: - 其他卡片

    private var emptyState: some View {
        VStack(alignment: .leading, spacing: 12) {
            SubscriptionTile(category: .other, size: 52)
            Text(L10n.tr("ios.subs.empty_title"))
                .font(.system(.title3, design: .rounded).bold())
            Text(L10n.tr("ios.subs.empty_detail"))
                .font(.system(.subheadline, design: .rounded))
                .foregroundStyle(Tide.secondary)
                .fixedSize(horizontal: false, vertical: true)
            Button { editor = .add } label: {
                TideChip(title: L10n.tr("settings.add_subscription"), isSelected: true)
            }
            .buttonStyle(.plain)
            .padding(.top, 4)
        }
        .tideHero(level: 0.3)
    }

    private var deniedNote: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(L10n.tr("ios.subs.notifications_off"))
                .font(.system(.subheadline, design: .rounded))
                .fixedSize(horizontal: false, vertical: true)
            Button(L10n.tr("ios.empty.signed_out.open_settings")) {
                if let url = URL(string: UIApplication.openNotificationSettingsURLString) { openURL(url) }
            }
            .font(.system(.subheadline, design: .rounded).weight(.semibold))
        }
        .tideCard()
    }

    private var valueLink: some View {
        NavigationLink {
            SubscriptionValuePage(report: book.applyingPrices(to: report))
        } label: {
            HStack(spacing: 12) {
                Text(L10n.tr("overview.section.subscription_value"))
                    .font(.system(.body, design: .rounded).weight(.semibold))
                Spacer(minLength: 0)
                Image(systemName: "chevron.right")
                    .font(.system(.footnote, design: .rounded).weight(.semibold))
                    .foregroundStyle(Tide.tertiary)
                    .accessibilityHidden(true)
            }
            .tideCard()
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityIdentifier("subscriptions.value")
    }
}

/// 「订阅价值」：套餐月费和按量价格的比较，和总览同一套外观。
private struct SubscriptionValuePage: View {
    let report: UsageReport

    var body: some View {
        ScrollView {
            SubscriptionValueSection(report: report).padding(16)
        }
        .background(Tide.canvas)
        .navigationTitle(L10n.tr("overview.section.subscription_value"))
        .navigationBarTitleDisplayMode(.inline)
        .tideSkin()
    }
}
