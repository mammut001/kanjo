import Foundation

// 年度账单 / 自选范围账单的数字。纯函数，不依赖 SwiftUI。
//
// 两条规则：
// - 被排除的项目先从报告里删掉，再算任何数，所以合计、图表、最常用 agent、订阅对比都不可能带上它；
// - 打码在这里做，`UsageRecap` 里根本没有真名，画图的一侧想漏也漏不出去。

public enum RecapStyle: String, CaseIterable, Identifiable, Sendable {
    case dark, light, receipt

    public var id: String { rawValue }

    public var label: String {
        switch self {
        case .dark: return L10n.tr("settings.appearance.dark")
        case .light: return L10n.tr("settings.appearance.light")
        case .receipt: return L10n.tr("recap.style.receipt")
        }
    }
}

public struct RecapOptions: Equatable, Sendable {
    public static let topCountRange = 1...10
    public static let defaultTopCount = 5

    public var range: CustomRange
    /// 整年时是年份（标题写「2026 recap」）；自选日期为 nil。
    public var year: Int?
    public var excluded: Set<String>
    /// 未归属到项目的用量（unattributed 和 excluded 两个桶）是否计入。
    public var includeUnassigned: Bool
    public var topCount: Int
    public var maskNames: Bool

    public init(year: Int, excluded: Set<String> = [], includeUnassigned: Bool = true,
                topCount: Int = defaultTopCount, maskNames: Bool = false) {
        self.init(range: CustomRange(year: year), excluded: excluded, includeUnassigned: includeUnassigned,
                  topCount: topCount, maskNames: maskNames)
        self.year = year
    }

    public init(range: CustomRange, excluded: Set<String> = [], includeUnassigned: Bool = true,
                topCount: Int = defaultTopCount, maskNames: Bool = false) {
        self.range = range
        self.excluded = excluded
        self.includeUnassigned = includeUnassigned
        self.topCount = min(max(topCount, Self.topCountRange.lowerBound), Self.topCountRange.upperBound)
        self.maskNames = maskNames
    }
}

/// 哪些项目不算。面板里隐藏的项目默认不算，除非用户在账单里专门勾上。
public struct RecapSelection: Equatable, Sendable {
    public var excluded: Set<String>
    public var includedHidden: Set<String>

    public init(excluded: Set<String> = [], includedHidden: Set<String> = []) {
        self.excluded = excluded
        self.includedHidden = includedHidden
    }

    public func effectiveExcluded(hidden: Set<String>) -> Set<String> {
        excluded.union(hidden.subtracting(includedHidden))
    }

    public mutating func set(_ id: String, included: Bool, hidden: Set<String>) {
        if included {
            excluded.remove(id)
            if hidden.contains(id) { includedHidden.insert(id) }
        } else {
            includedHidden.remove(id)
            excluded.insert(id)
        }
    }
}

/// 勾选列表的一行。只给设置界面用，不进图片。
public struct RecapCandidate: Equatable, Identifiable, Sendable {
    public var id: String
    public var name: String
    public var tokens: Int
    public var cost: Double
}

public struct UsageRecap: Equatable, Sendable {
    public struct ProjectRow: Equatable, Sendable {
        public var name: String
        public var tokens: Int
        public var cost: Double
        public var share: Double    // 占总 token
    }

    public struct Bar: Equatable, Sendable {
        public var start: String    // 当天，或当月 1 号
        public var tokens: Int
    }

    public enum BarUnit: Equatable, Sendable { case day, month }

    public struct Day: Equatable, Sendable {
        public var day: String
        public var tokens: Int
        public var cost: Double
    }

    public struct Agent: Equatable, Sendable {
        public var agent: String
        public var label: String
        public var share: Double    // 占总 token
    }

    /// 当前账期的订阅费和同期 API 等价金额。报告里没有过去各月的订阅记录，所以不推算全年。
    public struct Plan: Equatable, Sendable {
        public var fees: Double
        public var value: Double
        public var multiplier: Double
    }

    public var year: Int?
    /// 图上写的日期：从首条记录（或范围起点）到最后一天（不超过报告日期）。
    public var covered: CustomRange
    /// 记录晚于范围起点才开始时，首条记录的日期。
    public var recordsStart: String?
    public var currency: String
    public var tokens: Int
    public var cost: Double
    public var credits: Double
    public var sessions: Int
    public var projectCount: Int
    /// 输入 / 输出 / 缓存拆分；报告里这段时间拿不到完整拆分时为 nil。
    public var breakdown: Tokens?
    public var topProjects: [ProjectRow]
    public var otherProjects: Int
    public var barUnit: BarUnit
    public var bars: [Bar]          // 拿不到按天数据时为空
    public var busiestDay: Day?
    public var topAgent: Agent?
    public var cacheHitRate: Double?
    public var plan: Plan?

    /// 选定范围里没有任何用量时返回 nil。
    public static func build(report full: UsageReport, options: RecapOptions) -> UsageRecap? {
        let report = stripped(full, options: options)
        let timezone = RangeEngine.timezone(of: report)
        let calendar = RangeEngine.calendar(timezone: timezone)
        let now = ReportDates.parseTimestamp(report.generatedAt) ?? Date()
        let today = RangeEngine.dayString(now, calendar: calendar)
        let spec = options.range.spec(timezone: timezone)
        let filtered = RangeEngine.filtered(report, range: spec, fallbackAgentFor: RangeEngine.fallbackAgent)
        let projects = filtered.projects.filter(\.hasUsage).sorted { a, b in
            a.tokens != b.tokens ? a.tokens > b.tokens : a.cost > b.cost
        }
        let total = filtered.tokens
        guard total > 0 || filtered.cost > 0 || filtered.credits > 0 else { return nil }

        let daily = dailyUsage(filtered: filtered, calendar: calendar)
        let firstRecord = earliestDay(report)
        let firstDay = max(options.range.first, firstRecord ?? options.range.first)
        let lastDay = max(firstDay, min(options.range.last, today))
        let covered = CustomRange(first: firstDay, last: lastDay) ?? options.range
        let (unit, bars) = barsFor(daily, options: options, covered: covered, calendar: calendar)
        let breakdown = tokenBreakdown(filtered: filtered, options: options)

        let rows = projects.prefix(options.topCount).enumerated().map { index, p in
            ProjectRow(name: options.maskNames ? maskedName(index) : p.project.name,
                       tokens: p.tokens, cost: p.cost, share: ratio(p.tokens, total))
        }
        let busiest = daily?.max { a, b in
            a.value.tokens != b.value.tokens ? a.value.tokens < b.value.tokens : a.key > b.key
        }
        return UsageRecap(
            year: options.year, covered: covered,
            recordsStart: firstRecord.flatMap { $0 > options.range.first ? $0 : nil },
            currency: report.currency, tokens: total, cost: filtered.cost, credits: filtered.credits,
            sessions: filtered.sessions, projectCount: projects.count, breakdown: breakdown,
            topProjects: rows, otherProjects: projects.count - rows.count,
            barUnit: unit, bars: bars,
            busiestDay: busiest.flatMap { $0.value.tokens > 0 ? Day(day: $0.key, tokens: $0.value.tokens, cost: $0.value.cost) : nil },
            topAgent: topAgent(filtered: filtered, labels: full.agentLabels, total: total),
            cacheHitRate: breakdown.flatMap(AgentSummary.cacheHitRate),
            plan: options.range.contains(today) ? plan(report: report, now: now) : nil)
    }

    /// 范围内有用量的项目，按 token 降序。
    public static func candidates(report: UsageReport, range: CustomRange) -> [RecapCandidate] {
        let spec = range.spec(timezone: RangeEngine.timezone(of: report))
        return report.projects
            .map { RangeEngine.filter($0, range: spec, fallbackAgent: RangeEngine.fallbackAgent(for: $0)) }
            .filter(\.hasUsage)
            .map { RecapCandidate(id: $0.id, name: $0.project.name, tokens: $0.tokens, cost: $0.cost) }
            .sorted { $0.tokens != $1.tokens ? $0.tokens > $1.tokens : $0.cost > $1.cost }
    }

    /// 未归属到项目的 token；为 0 时设置界面不列这一行。
    public static func unassignedTokens(report: UsageReport, range: CustomRange) -> Int {
        let spec = range.spec(timezone: RangeEngine.timezone(of: report))
        return RangeEngine.filter(report.buckets.unattributed, range: spec).tokens
            + RangeEngine.filter(report.buckets.excluded, range: spec).tokens
    }

    /// 有记录的年份，新的在前；总包含报告当年。
    public static func years(report: UsageReport) -> [Int] {
        let calendar = RangeEngine.calendar(timezone: RangeEngine.timezone(of: report))
        let current = calendar.component(.year, from: ReportDates.parseTimestamp(report.generatedAt) ?? Date())
        let first = earliestDay(report).flatMap { Int($0.prefix(4)) } ?? current
        return Array((min(first, current)...current).reversed())
    }

    /// 1 月里大家要看的是刚过完的一年。
    public static func defaultYear(report: UsageReport) -> Int {
        let years = years(report: report)
        let calendar = RangeEngine.calendar(timezone: RangeEngine.timezone(of: report))
        let month = calendar.component(.month, from: ReportDates.parseTimestamp(report.generatedAt) ?? Date())
        return month == 1 && years.count > 1 ? years[1] : years[0]
    }

    /// 0 → A … 25 → Z，26 → AA。
    static func maskedName(_ index: Int) -> String {
        var n = index + 1, letters = ""
        while n > 0 {
            letters = String(UnicodeScalar(UInt8(65 + (n - 1) % 26))) + letters
            n = (n - 1) / 26
        }
        return L10n.tr("recap.masked_name", letters)
    }

    // MARK: - 内部

    private static func stripped(_ report: UsageReport, options: RecapOptions) -> UsageReport {
        var r = report
        r.projects.removeAll { options.excluded.contains($0.id) }
        if !options.includeUnassigned {
            let empty = SessionBucket(cost: 0, tokens: .zero, sessions: 0, sessionsDetail: [])
            r.buckets.unattributed = empty
            r.buckets.excluded = empty
        }
        return r
    }

    private static func ratio(_ part: Int, _ total: Int) -> Double {
        total > 0 ? Double(part) / Double(total) : 0
    }

    private static func earliestDay(_ report: UsageReport) -> String? {
        (report.projects.compactMap { $0.byDay.map(\.day).min() ?? $0.firstActive }
            + [report.buckets.unattributed.firstActive, report.buckets.excluded.firstActive].compactMap { $0 }).min()
    }

    /// 每天的用量。旧报告的桶没有按天数据，跨天的会话分不到某一天；这部分超过 1% 就返回 nil，不画图也不猜。
    private static func dailyUsage(filtered: FilteredReport, calendar: Calendar) -> [String: (tokens: Int, cost: Double)]? {
        var days: [String: (tokens: Int, cost: Double)] = [:]
        func add(_ day: String, _ tokens: Int, _ cost: Double) {
            let old = days[day] ?? (0, 0)
            days[day] = (old.tokens + tokens, old.cost + cost)
        }
        for d in filtered.projects.flatMap(\.byDay) { add(d.day, d.tokens, d.cost) }
        for bucket in [filtered.unattributed, filtered.excluded] {
            if let rows = bucket.byModelByDay {
                for row in rows where filtered.spec.includes(row) { add(row.day, row.tokens.total, row.cost) }
                continue
            }
            for s in bucket.sessionsDetail {
                if let byDay = s.byDay, !byDay.isEmpty {
                    for d in byDay {
                        guard let start = HeatStrip.parseDay(d.day, calendar: calendar) else { continue }
                        if filtered.spec.includes(start, agent: s.agent) { add(d.day, d.tokens, d.cost) }
                    }
                } else if let a = s.startedDate, let b = s.endedDate, calendar.isDate(a, inSameDayAs: b) {
                    add(RangeEngine.dayString(a, calendar: calendar), s.tokens.total, s.cost)
                }
            }
        }
        let placed = days.values.reduce(0) { $0 + $1.tokens }
        return closeEnough(placed, filtered.tokens) ? days : nil
    }

    private static func closeEnough(_ a: Int, _ b: Int) -> Bool {
        abs(a - b) <= b / 100
    }

    /// 整年固定 12 根月柱；自选范围不超过两个月画日柱，否则画月柱。
    private static func barsFor(_ daily: [String: (tokens: Int, cost: Double)]?, options: RecapOptions,
                                covered: CustomRange, calendar: Calendar) -> (BarUnit, [Bar]) {
        let range = options.year == nil ? covered : options.range
        let start = range.startDate(timezone: calendar.timeZone), end = range.lastDate(timezone: calendar.timeZone)
        let length = calendar.dateComponents([.day], from: start, to: end).day ?? 0
        let unit: BarUnit = options.year == nil && length < 62 ? .day : .month
        guard let daily, daily.values.contains(where: { $0.tokens > 0 }) else { return (unit, []) }

        var sums: [String: Int] = [:]
        for (day, usage) in daily {
            sums[unit == .day ? day : String(day.prefix(7)) + "-01", default: 0] += usage.tokens
        }
        var bars: [Bar] = []
        var cursor = unit == .day ? start : calendar.dateInterval(of: .month, for: start)?.start ?? start
        while cursor <= end {
            let key = RangeEngine.dayString(cursor, calendar: calendar)
            bars.append(Bar(start: key, tokens: sums[key] ?? 0))
            guard let next = calendar.date(byAdding: unit == .day ? .day : .month, value: 1, to: cursor) else { break }
            cursor = next
        }
        return (unit, bars)
    }

    /// 范围内的 token 拆分。整段落在范围内的项目直接用它的合计；跨出范围的要靠按天的模型数据。
    /// 有一项拿不到，或加起来和总数对不上，就整个不给。
    private static func tokenBreakdown(filtered: FilteredReport, options: RecapOptions) -> Tokens? {
        func part(_ whole: Tokens, _ first: String?, _ last: String?, _ rows: [ModelDayCost]?) -> Tokens? {
            if let first, let last, options.range.contains(first), options.range.contains(last) { return whole }
            return rows.map { $0.filter(filtered.spec.includes).reduce(Tokens.zero) { $0 + $1.tokens } }
        }
        var sum = Tokens.zero
        for p in filtered.projects where p.tokens > 0 {
            guard let t = part(p.project.tokens, p.project.firstActive, p.project.lastActive, p.project.byModelByDay) else { return nil }
            sum = sum + t
        }
        for b in [filtered.unattributed, filtered.excluded] where b.tokens > 0 {
            // 桶过滤后只剩范围内的会话；没有按天数据时，只有完全落在范围内的会话才有准确拆分。
            if let rows = b.byModelByDay {
                sum = rows.filter(filtered.spec.includes).reduce(sum) { $0 + $1.tokens }
            } else {
                for s in b.sessionsDetail {
                    guard filtered.spec.inRangeCostAndTokens(for: s).tokens == s.tokens.total else { return nil }
                    sum = sum + s.tokens
                }
            }
        }
        let parts = sum.input + sum.output + sum.cacheRead + sum.cacheWrite
        return parts > 0 && closeEnough(parts, filtered.tokens) ? sum : nil
    }

    private static func topAgent(filtered: FilteredReport, labels: [String: String], total: Int) -> Agent? {
        var tokens: [String: Int] = [:]
        for a in filtered.projects.flatMap(\.byAgent) { tokens[a.agent, default: 0] += a.tokens.total }
        for b in [filtered.unattributed, filtered.excluded] {
            if let rows = b.byModelByDay {
                for row in rows where filtered.spec.includes(row) { tokens[row.agent, default: 0] += row.tokens.total }
            } else {
                for s in b.sessionsDetail { tokens[s.agent, default: 0] += filtered.spec.inRangeCostAndTokens(for: s).tokens }
            }
        }
        guard let best = tokens.max(by: { $0.value != $1.value ? $0.value < $1.value : $0.key > $1.key }),
              best.value > 0 else { return nil }
        return Agent(agent: best.key, label: labels[best.key] ?? AgentColors.label(for: best.key),
                     share: ratio(best.value, total))
    }

    /// 只看月费已知的订阅；没有就不给。
    private static func plan(report: UsageReport, now: Date) -> Plan? {
        let priced = SubscriptionValue.rows(of: report, now: now).filter { ($0.monthlyPriceUsd ?? 0) > 0 }
        let fees = priced.reduce(0) { $0 + ($1.monthlyPriceUsd ?? 0) }
        let value = priced.reduce(0) { $0 + $1.usage }
        guard value > 0, let m = SubscriptionValue.multiplier(usage: value, monthlyPriceUsd: fees) else { return nil }
        return Plan(fees: fees, value: value, multiplier: m)
    }
}
