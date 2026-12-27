import Foundation

// iPhone 的订阅管理：把 Mac 同步来的套餐和手机上手动添加的订阅合成一张清单，算出每月 / 全年要付多少钱。
// 纯函数加一个可序列化的小本子（SubscriptionBook）；改动只存在手机上，不写回 Mac。

public enum BillingPeriod: String, Codable, CaseIterable, Identifiable, Sendable {
    case monthly, yearly
    public var id: String { rawValue }
}

/// 手机上手动添加的订阅。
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

    public init(id: String = UUID().uuidString, name: String, agent: String? = nil, price: Double,
                period: BillingPeriod, billingDay: String) {
        self.id = id
        self.name = name
        self.agent = agent
        self.price = price
        self.period = period
        self.billingDay = billingDay
    }
}

/// 手机上对某个 Mac 套餐的修改。nil 表示沿用 Mac 的值。
public struct SubscriptionOverride: Codable, Equatable, Sendable {
    public var monthlyPrice: Double?
    /// 1…31；短月自动落到当月最后一天。
    public var renewalDay: Int?
    /// 不计入合计，比如公司付钱的套餐。
    public var excluded: Bool

    public init(monthlyPrice: Double? = nil, renewalDay: Int? = nil, excluded: Bool = false) {
        self.monthlyPrice = monthlyPrice
        self.renewalDay = renewalDay
        self.excluded = excluded
    }

    public var isEmpty: Bool { monthlyPrice == nil && renewalDay == nil && !excluded }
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
    /// 每个扣费周期的价格；未知时为 nil。
    public var price: Double?
    public var period: BillingPeriod
    /// 下次续费日的零点；不知道续费日时为 nil。
    public var nextRenewal: Date?
    public var isExcluded: Bool

    public var id: String {
        switch source {
        case .mac(let agent): return "mac:" + agent
        case .phone(let id): return "phone:" + id
        }
    }

    /// 折算到每月。
    public var monthlyCost: Double? {
        price.map { period == .yearly ? $0 / 12 : $0 }
    }
}

public struct SubscriptionTotals: Equatable, Sendable {
    /// 计入合计的条数。
    public var count = 0
    public var monthly = 0.0
    /// 从今天到本月底还会扣的钱（只算知道续费日的）。
    public var dueThisMonth = 0.0
    public var missingPrice = 0
    public var missingDate = 0

    public var yearly: Double { monthly * 12 }
}

public enum SubscriptionLedger {
    /// 知道续费日的按日期先后，其余按月费从高到低。
    public static func lines(report: UsageReport, book: SubscriptionBook, now: Date = Date()) -> [SubscriptionLine] {
        let calendar = RangeEngine.calendar(timezone: RangeEngine.timezone(of: report))
        var out: [SubscriptionLine] = (report.subscriptions ?? [:]).map { agent, sub in
            let change = book.overrides[agent]
            let day = change?.renewalDay ?? (SubscriptionValue.needsRenewalDay(sub) ? nil : sub.anchorDay)
            return SubscriptionLine(
                source: .mac(agent: agent), name: sub.planLabel, agent: agent,
                price: change?.monthlyPrice ?? sub.monthlyPriceUsd, period: .monthly,
                nextRenewal: day.flatMap { nextRenewal(day: $0, month: nil, now: now, calendar: calendar) },
                isExcluded: change?.excluded ?? false)
        }
        out += book.custom.map { item in
            SubscriptionLine(
                source: .phone(id: item.id), name: item.name, agent: item.agent,
                price: item.price, period: item.period,
                nextRenewal: nextRenewal(of: item, now: now, calendar: calendar),
                isExcluded: false)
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

    public static func totals(_ lines: [SubscriptionLine], timezone: TimeZone, now: Date = Date()) -> SubscriptionTotals {
        let calendar = RangeEngine.calendar(timezone: timezone)
        var out = SubscriptionTotals()
        for line in lines where !line.isExcluded {
            out.count += 1
            if line.nextRenewal == nil { out.missingDate += 1 }
            guard let price = line.price, let monthly = line.monthlyCost else {
                out.missingPrice += 1
                continue
            }
            out.monthly += monthly
            if let next = line.nextRenewal, calendar.isDate(next, equalTo: now, toGranularity: .month) {
                out.dueThisMonth += price
            }
        }
        return out
    }

    public static func nextRenewal(of item: CustomSubscription, now: Date, calendar: Calendar) -> Date? {
        guard let (_, month, day) = dayParts(item.billingDay) else { return nil }
        return nextRenewal(day: day, month: item.period == .yearly ? month : nil, now: now, calendar: calendar)
    }

    /// 今天或之后的第一个续费日。month 为 nil 时按月，否则按年。短月落到当月最后一天，和 CLI 的账期同一规则。
    public static func nextRenewal(day: Int, month: Int?, now: Date, calendar: Calendar) -> Date? {
        guard (1...31).contains(day) else { return nil }
        let today = calendar.startOfDay(for: now)
        let current = calendar.dateComponents([.year, .month], from: today)
        guard let year = current.year, let thisMonth = current.month else { return nil }
        let candidates = month.map { [(year, $0), (year + 1, $0)] }
            ?? [(year, thisMonth), (thisMonth == 12 ? year + 1 : year, thisMonth % 12 + 1)]
        for (y, m) in candidates {
            guard let first = calendar.date(from: DateComponents(year: y, month: m, day: 1)),
                  let length = calendar.range(of: .day, in: .month, for: first)?.count,
                  let date = calendar.date(from: DateComponents(year: y, month: m, day: min(day, length)))
            else { continue }
            if date >= today { return date }
        }
        return nil
    }

    public static func dayString(_ date: Date, calendar: Calendar) -> String {
        let c = calendar.dateComponents([.year, .month, .day], from: date)
        return String(format: "%04d-%02d-%02d", c.year ?? 0, c.month ?? 0, c.day ?? 0)
    }

    private static func dayParts(_ raw: String) -> (year: Int, month: Int, day: Int)? {
        let parts = raw.split(separator: "-").compactMap { Int($0) }
        guard parts.count == 3, (1...12).contains(parts[1]), (1...31).contains(parts[2]) else { return nil }
        return (parts[0], parts[1], parts[2])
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
