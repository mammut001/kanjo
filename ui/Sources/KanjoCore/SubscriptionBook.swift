import Foundation

// iPhone 的订阅管理：把 Mac 同步来的套餐和手机上手动添加的订阅合成一张清单，算出每月 / 全年要付多少钱。
// 纯函数加一个可序列化的小本子（SubscriptionBook）；改动只存在手机上，不写回 Mac。

public enum BillingPeriod: String, Codable, CaseIterable, Identifiable, Sendable {
    case monthly, quarterly, halfYearly, yearly
    public var id: String { rawValue }

    /// 两次扣费隔几个月。都能整除 12，所以每年扣费的月份固定。
    public var months: Int {
        switch self {
        case .monthly: return 1
        case .quarterly: return 3
        case .halfYearly: return 6
        case .yearly: return 12
        }
    }
}

public enum SubscriptionCategory: String, Codable, CaseIterable, Identifiable, Sendable {
    case ai, video, music, cloud, software, games, reading, fitness, other
    public var id: String { rawValue }

    /// 不认识的分类（以后版本写入的）当作「其他」，不让整本读不出来。
    public init(from decoder: Decoder) throws {
        let raw = try decoder.singleValueContainer().decode(String.self)
        self = SubscriptionCategory(rawValue: raw) ?? .other
    }
}

/// 手机上手动添加的订阅。分类、币种、提醒是后来加的，旧数据里没有。
public struct CustomSubscription: Codable, Equatable, Identifiable, Sendable {
    public var id: String
    public var name: String
    /// 有对应 agent 时显示它的品牌图标。
    public var agent: String?
    /// 每个扣费周期的价格（按年付的就是一年的价格）。
    public var price: Double
    public var period: BillingPeriod
    /// 任意一次扣费的日期，`yyyy-MM-dd`。后续续费日从它推出。
    public var billingDay: String
    public var category: SubscriptionCategory?
    /// ISO 4217；nil 表示和报告同一币种。
    public var currency: String?
    public var reminder: Bool?
    /// 续费提醒提前几天；nil 表示 1 天。免费试用到期的提醒不受它影响。
    public var reminderDays: Int?
    /// 不计入合计，比如别人付钱的。
    public var excluded: Bool?
    /// 免费试用到期、第一次扣费的日期，`yyyy-MM-dd`；不是试用时为 nil。过了这天就是普通订阅。
    public var trialEnds: String?

    public init(id: String = UUID().uuidString, name: String, agent: String? = nil, price: Double,
                period: BillingPeriod, billingDay: String, category: SubscriptionCategory? = nil,
                currency: String? = nil, reminder: Bool? = nil, reminderDays: Int? = nil, excluded: Bool? = nil,
                trialEnds: String? = nil) {
        self.id = id
        self.name = name
        self.agent = agent
        self.price = price
        self.period = period
        self.billingDay = billingDay
        self.category = category
        self.currency = currency
        self.reminder = reminder
        self.reminderDays = reminderDays
        self.excluded = excluded
        self.trialEnds = trialEnds
    }

    /// 还在试用时，到期日的零点；不是试用、已经到期或日期读不懂时为 nil。
    public func activeTrialEnd(now: Date, calendar: Calendar) -> Date? {
        let parts = (trialEnds ?? "").split(separator: "-").compactMap { Int($0) }
        guard parts.count == 3,
              let end = calendar.date(from: DateComponents(year: parts[0], month: parts[1], day: parts[2])),
              end > calendar.startOfDay(for: now) else { return nil }
        return end
    }

    /// 旧数据没有分类：从 AI 套餐选的带 agent，其余算「其他」。
    public var resolvedCategory: SubscriptionCategory { category ?? (agent == nil ? .other : .ai) }

    /// 每次扣费的规律；日期读不懂时为 nil。
    public var schedule: RenewalSchedule? {
        let parts = billingDay.split(separator: "-").compactMap { Int($0) }
        guard parts.count == 3 else { return nil }
        return RenewalSchedule(day: parts[2], month: parts[1], every: period.months)
    }
}

/// 每隔几个月的某一天扣费。短月落到当月最后一天，和 CLI 的账期同一规则。
public struct RenewalSchedule: Equatable, Sendable {
    /// 1…31
    public let day: Int
    /// 其中一个扣费月份，1…12。
    public let month: Int
    public let every: Int

    public init?(day: Int, month: Int = 1, every: Int = 1) {
        guard (1...31).contains(day), (1...12).contains(month), every > 0, 12 % every == 0 else { return nil }
        self.day = day
        self.month = month
        self.every = every
    }

    public func isDue(inMonth number: Int) -> Bool { (number - month) % every == 0 }

    /// `date` 当天或之后的第一个续费日（零点）。
    public func next(onOrAfter date: Date, calendar: Calendar) -> Date? {
        let start = calendar.startOfDay(for: date)
        let current = calendar.dateComponents([.year, .month], from: start)
        guard let year = current.year, let month = current.month else { return nil }
        for offset in 0...12 {
            let index = month - 1 + offset
            let y = year + index / 12, m = index % 12 + 1
            guard isDue(inMonth: m),
                  let first = calendar.date(from: DateComponents(year: y, month: m, day: 1)),
                  let length = calendar.range(of: .day, in: .month, for: first)?.count,
                  let due = calendar.date(from: DateComponents(year: y, month: m, day: min(day, length))),
                  due >= start else { continue }
            return due
        }
        return nil
    }
}

/// 手机上对某个 Mac 套餐的修改。nil 表示沿用 Mac 的值。
public struct SubscriptionOverride: Codable, Equatable, Sendable {
    public var monthlyPrice: Double?
    /// 1…31；短月自动落到当月最后一天。
    public var renewalDay: Int?
    /// 不计入合计，比如公司付钱的套餐。
    public var excluded: Bool
    public var reminder: Bool?
    /// 续费提醒提前几天；nil 表示 1 天。
    public var reminderDays: Int?

    public init(monthlyPrice: Double? = nil, renewalDay: Int? = nil, excluded: Bool = false, reminder: Bool? = nil,
                reminderDays: Int? = nil) {
        self.monthlyPrice = monthlyPrice
        self.renewalDay = renewalDay
        self.excluded = excluded
        self.reminder = reminder
        self.reminderDays = reminderDays
    }

    public var isEmpty: Bool { monthlyPrice == nil && renewalDay == nil && !excluded && reminder != true }
}

public struct SubscriptionBook: Codable, Equatable, Sendable {
    public var custom: [CustomSubscription]
    /// agent id → 修改。
    public var overrides: [String: SubscriptionOverride]

    public init(custom: [CustomSubscription] = [], overrides: [String: SubscriptionOverride] = [:]) {
        self.custom = custom
        self.overrides = overrides
    }

    /// 读不出来时返回空本子。
    public static func parse(_ raw: String) -> SubscriptionBook {
        (try? JSONDecoder().decode(SubscriptionBook.self, from: Data(raw.utf8))) ?? SubscriptionBook()
    }

    public func serialized() -> String {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys]
        return (try? encoder.encode(self)).map { String(decoding: $0, as: UTF8.self) } ?? ""
    }

    /// 同 id 的替换，否则加到末尾。
    public mutating func save(_ item: CustomSubscription) {
        if let index = custom.firstIndex(where: { $0.id == item.id }) {
            custom[index] = item
        } else {
            custom.append(item)
        }
    }

    public mutating func setOverride(_ value: SubscriptionOverride, for agent: String) {
        overrides[agent] = value.isEmpty ? nil : value
    }

    /// 把手机上改过的月费代入报告，「订阅价值」的倍数就和清单用同一个价格。
    public func applyingPrices(to report: UsageReport) -> UsageReport {
        guard var subs = report.subscriptions else { return report }
        for (agent, change) in overrides {
            if let price = change.monthlyPrice { subs[agent]?.monthlyPriceUsd = price }
        }
        var out = report
        out.subscriptions = subs
        return out
    }
}

/// 清单里的一行。
public struct SubscriptionLine: Equatable, Identifiable, Sendable {
    public enum Source: Equatable, Sendable {
        case mac(agent: String)
        case phone(id: String)
    }

    public var source: Source
    public var name: String
    public var agent: String?
    public var category: SubscriptionCategory
    /// 每个扣费周期的价格；未知时为 nil。
    public var price: Double?
    public var currency: String
    public var period: BillingPeriod
    /// 不知道续费日时为 nil。
    public var schedule: RenewalSchedule?
    /// 下次续费日的零点；试用中是第一次扣费的日子。
    public var nextRenewal: Date?
    /// 免费试用到期日的零点；不在试用时为 nil。
    public var trialEnd: Date?
    public var hasReminder: Bool
    /// 续费提醒提前几天。
    public var reminderDays = 1
    public var isExcluded: Bool

    public var id: String {
        switch source {
        case .mac(let agent): return "mac:" + agent
        case .phone(let id): return "phone:" + id
        }
    }

    /// 折算到每月。
    public var monthlyCost: Double? {
        price.map { $0 / Double(period.months) }
    }
}

/// 一种币种的合计。不同币种不换算、不相加。
public struct CurrencyTotal: Equatable, Identifiable, Sendable {
    public var currency: String
    public var monthly = 0.0
    /// 本月所有扣费（只算知道续费日的）。
    public var chargesThisMonth = 0.0
    /// 其中从今天到月底还没扣的。
    public var dueThisMonth = 0.0

    public init(currency: String) {
        self.currency = currency
    }

    public var id: String { currency }
    public var yearly: Double { monthly * 12 }

    /// 本月已经扣掉的比例；本月没有扣费时为 nil。
    public var paidShare: Double? {
        chargesThisMonth > 0 ? min(1, max(0, 1 - dueThisMonth / chargesThisMonth)) : nil
    }
}

public struct SubscriptionTotals: Equatable, Sendable {
    /// 计入合计的条数。
    public var count = 0
    /// 报告币种在前，其余按月费从高到低。
    public var currencies: [CurrencyTotal] = []
    public var missingPrice = 0
    public var missingDate = 0
    /// 还在免费试用的条数。没开始扣费，所以不在上面的条数和金额里。
    public var trials = 0
}

/// 一条要安排的续费通知。
public struct SubscriptionReminder: Equatable, Identifiable, Sendable {
    public var id: String
    public var name: String
    public var price: Double?
    public var currency: String
    /// 免费试用还剩几天到期；普通续费为 nil。
    public var trialDaysLeft: Int?
    /// 提醒当天离扣费还有几天。
    public var daysLeft: Int
    /// 提醒当天，本地时间 9 点。只有年月日时分，按手机当时的时区触发。
    public var fireAt: DateComponents
}

public enum SubscriptionLedger {
    /// 续费提醒可以选的提前天数。
    public static let reminderChoices = [1, 2, 3, 7, 14]

    /// 存下的提前天数；没有或超出范围时为 1 天。
    static func reminderDays(_ stored: Int?) -> Int {
        stored.flatMap { (1...28).contains($0) ? $0 : nil } ?? 1
    }

    /// 知道续费日的按日期先后，其余按月费从高到低。
    public static func lines(report: UsageReport, book: SubscriptionBook, now: Date = Date()) -> [SubscriptionLine] {
        let calendar = RangeEngine.calendar(timezone: RangeEngine.timezone(of: report))
        var out: [SubscriptionLine] = (report.subscriptions ?? [:]).map { agent, sub in
            let change = book.overrides[agent]
            let day = change?.renewalDay ?? (SubscriptionValue.needsRenewalDay(sub) ? nil : sub.anchorDay)
            let schedule = day.flatMap { RenewalSchedule(day: $0) }
            return SubscriptionLine(
                source: .mac(agent: agent), name: sub.planLabel, agent: agent, category: .ai,
                price: change?.monthlyPrice ?? sub.monthlyPriceUsd, currency: report.currency, period: .monthly,
                schedule: schedule, nextRenewal: schedule?.next(onOrAfter: now, calendar: calendar),
                hasReminder: change?.reminder ?? false,
                reminderDays: SubscriptionLedger.reminderDays(change?.reminderDays), isExcluded: change?.excluded ?? false)
        }
        out += book.custom.map { item in
            let schedule = item.schedule
            let trialEnd = item.activeTrialEnd(now: now, calendar: calendar)
            return SubscriptionLine(
                source: .phone(id: item.id), name: item.name, agent: item.agent, category: item.resolvedCategory,
                price: item.price, currency: item.currency ?? report.currency, period: item.period,
                schedule: schedule, nextRenewal: trialEnd ?? schedule?.next(onOrAfter: now, calendar: calendar),
                trialEnd: trialEnd,
                hasReminder: item.reminder ?? false,
                reminderDays: SubscriptionLedger.reminderDays(item.reminderDays), isExcluded: item.excluded ?? false)
        }
        return out.sorted { a, b in
            switch (a.nextRenewal, b.nextRenewal) {
            case let (x?, y?) where x != y: return x < y
            case (.some, nil): return true
            case (nil, .some): return false
            default: break
            }
            let x = a.monthlyCost ?? -1, y = b.monthlyCost ?? -1
            return x != y ? x > y : a.id < b.id
        }
    }

    public static func totals(_ lines: [SubscriptionLine], report: UsageReport, now: Date = Date()) -> SubscriptionTotals {
        let calendar = RangeEngine.calendar(timezone: RangeEngine.timezone(of: report))
        let month = calendar.component(.month, from: now)
        var out = SubscriptionTotals()
        var byCurrency: [String: CurrencyTotal] = [:]
        for line in lines where !line.isExcluded {
            if line.trialEnd != nil {
                out.trials += 1
                continue
            }
            out.count += 1
            if line.nextRenewal == nil { out.missingDate += 1 }
            guard let price = line.price, let monthly = line.monthlyCost else {
                out.missingPrice += 1
                continue
            }
            var total = byCurrency[line.currency] ?? CurrencyTotal(currency: line.currency)
            total.monthly += monthly
            if line.schedule?.isDue(inMonth: month) == true {
                total.chargesThisMonth += price
                if let next = line.nextRenewal, calendar.isDate(next, equalTo: now, toGranularity: .month) {
                    total.dueThisMonth += price
                }
            }
            byCurrency[line.currency] = total
        }
        out.currencies = byCurrency.values.sorted { a, b in
            if (a.currency == report.currency) != (b.currency == report.currency) { return a.currency == report.currency }
            return a.monthly != b.monthly ? a.monthly > b.monthly : a.currency < b.currency
        }
        return out
    }

    /// 接下来一年内要发的通知，最近的在前。续费按每个订阅选的天数提前；免费试用到期提前 2 天和 1 天各一次，
    /// 因为有的服务要求至少提前 24 小时取消。系统最多留 64 条，这里只用一部分；打开 App 时会重新安排。
    public static func reminders(_ lines: [SubscriptionLine], timezone: TimeZone, now: Date = Date(),
                                 limit: Int = 48) -> [SubscriptionReminder] {
        let calendar = RangeEngine.calendar(timezone: timezone)
        guard let horizon = calendar.date(byAdding: .year, value: 1, to: now) else { return [] }
        var out: [(date: Date, reminder: SubscriptionReminder)] = []
        for line in lines where line.hasReminder {
            // 试用期内不扣费，从到期日开始算。
            var cursor = line.trialEnd ?? now
            while let due = line.schedule?.next(onOrAfter: cursor, calendar: calendar), due <= horizon,
                  let after = calendar.date(byAdding: .day, value: 1, to: due) {
                let isTrial = due == line.trialEnd
                for days in isTrial ? [2, 1] : [line.reminderDays] {
                    guard let fire = fireDate(due: due, days: days, calendar: calendar), fire > now else { continue }
                    out.append((fire, SubscriptionReminder(
                        id: line.id + ":" + dayString(due, calendar: calendar) + (isTrial ? ":trial\(days)" : ""),
                        name: line.name, price: line.price, currency: line.currency,
                        trialDaysLeft: isTrial ? days : nil, daysLeft: days,
                        fireAt: calendar.dateComponents([.year, .month, .day, .hour, .minute], from: fire))))
                }
                cursor = after
            }
        }
        return out.sorted { $0.date != $1.date ? $0.date < $1.date : $0.reminder.id < $1.reminder.id }
            .prefix(limit).map(\.reminder)
    }

    private static func fireDate(due: Date, days: Int, calendar: Calendar) -> Date? {
        calendar.date(byAdding: .day, value: -days, to: due)
            .flatMap { calendar.date(bySettingHour: 9, minute: 0, second: 0, of: $0) }
    }

    /// 下一次续费提醒的时间。这一期的提醒时间已经过了时，是下一期的。
    public static func nextReminder(for schedule: RenewalSchedule, days: Int, timezone: TimeZone,
                                    now: Date = Date()) -> Date? {
        let calendar = RangeEngine.calendar(timezone: timezone)
        var cursor = now
        // 提前天数不到一个月，最多跳过一期。
        for _ in 0..<3 {
            guard let due = schedule.next(onOrAfter: cursor, calendar: calendar),
                  let fire = fireDate(due: due, days: days, calendar: calendar),
                  let after = calendar.date(byAdding: .day, value: 1, to: due) else { return nil }
            if fire > now { return fire }
            cursor = after
        }
        return nil
    }

    /// 带币种的金额。几种「¥」和「$」在清单里会并排出现，所以写成分得清的样子；日元、韩元没有小数。
    public static func money(_ value: Double, currency: String, language: String = L10n.currentLanguage) -> String {
        guard value.isFinite else { return "—" }
        let code = currency.uppercased()
        let symbol: String
        switch code {
        case "USD": symbol = "$"
        case "CNY": symbol = language == "ja" ? "CN¥" : "¥"
        case "JPY": symbol = language == "ja" ? "¥" : "JP¥"
        case "EUR": symbol = "€"
        case "GBP": symbol = "£"
        case "INR": symbol = "₹"
        case "KRW": symbol = "₩"
        case "CAD": symbol = "CA$"
        case "AUD": symbol = "A$"
        case "HKD": symbol = "HK$"
        case "TWD": symbol = "NT$"
        default: symbol = code + " "
        }
        let formatter = NumberFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.numberStyle = .decimal
        formatter.usesGroupingSeparator = true
        formatter.groupingSeparator = ","
        formatter.groupingSize = 3
        let digits = code == "JPY" || code == "KRW" ? 0 : 2
        formatter.minimumFractionDigits = digits
        formatter.maximumFractionDigits = digits
        formatter.roundingMode = .halfUp
        return symbol + (formatter.string(from: NSNumber(value: value)) ?? String(format: "%.2f", value))
    }

    public static func dayString(_ date: Date, calendar: Calendar) -> String {
        let c = calendar.dateComponents([.year, .month, .day], from: date)
        return String(format: "%04d-%02d-%02d", c.year ?? 0, c.month ?? 0, c.day ?? 0)
    }

    /// 输入框里的价格。小数点和小数逗号都接受；空、负数或读不懂时为 nil。
    public static func parsePrice(_ raw: String) -> Double? {
        let text = raw.trimmingCharacters(in: .whitespacesAndNewlines).replacingOccurrences(of: ",", with: ".")
        guard let value = Double(text), value.isFinite, value >= 0, value < 1_000_000 else { return nil }
        return value
    }

    /// 填进输入框的价格：整数不带小数。
    public static func priceText(_ value: Double?) -> String {
        guard let value, value.isFinite else { return "" }
        return value == value.rounded() ? String(format: "%.0f", value) : String(format: "%.2f", value)
    }
}
