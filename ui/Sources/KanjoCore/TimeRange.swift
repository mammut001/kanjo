import Foundation

// 时间范围（CONTRACT.md 6.1）：纯函数，不依赖 SwiftUI。
// 项目的 cost / tokens 由 by_day 的 by_agent / by_agent_tokens 逐天逐 agent 累加；
// sessions 按在范围内有用量计（优先按日数据，否则按 [started, ended] 区间重叠）。

public enum TimeRange: String, CaseIterable, Identifiable {
    case all, today, days7, days30, lastWeek, sinceReset, billingCycle
    /// 自选起止日期。日期不在枚举里，在存储值里（见 `CustomRange`）。
    case custom

    /// 固定范围。`custom` 要带日期才有意义，由选择器单独画，不在这份列表里（iOS 菜单、parity dump 也用它）。
    public static var allCases: [TimeRange] {
        [.all, .today, .days7, .days30, .lastWeek, .sinceReset, .billingCycle]
    }

    public var id: String { rawValue }

    /// 分段控件上的短名。
    public var shortLabel: String {
        switch self {
        case .all: return L10n.tr("timerange.all.short")
        case .today: return L10n.tr("timerange.today.short")
        case .days7: return L10n.tr("timerange.days7.short")
        case .days30: return L10n.tr("timerange.days30.short")
        case .lastWeek: return L10n.tr("timerange.lastWeek.short")
        case .sinceReset: return L10n.tr("timerange.sinceReset.short")
        case .billingCycle: return L10n.tr("timerange.billingCycle.short")
        case .custom: return L10n.tr("timerange.custom")
        }
    }

    /// 菜单栏范围后缀：固定时间窗口（Today / 7d / 30d）显示本地化后缀，其他范围（All、Last week、Since reset、Billing cycle）无后缀。
    public var menuBarSuffix: String? {
        switch self {
        case .today:
            return L10n.tr("timerange.today.suffix")
        case .days7, .days30:
            return shortLabel
        case .all, .lastWeek, .sinceReset, .billingCycle, .custom:
            return nil
        }
    }

    /// 兼容旧调用。
    public var menuBarPrefix: String? {
        menuBarSuffix
    }

    public var longLabel: String {
        switch self {
        case .all: return L10n.tr("timerange.all.long")
        case .today: return L10n.tr("timerange.today.long")
        case .days7: return L10n.tr("timerange.days7.long")
        case .days30: return L10n.tr("timerange.days30.long")
        case .lastWeek: return L10n.tr("timerange.lastWeek.long")
        case .sinceReset: return L10n.tr("timerange.sinceReset.long")
        case .billingCycle: return L10n.tr("timerange.billingCycle.long")
        case .custom: return L10n.tr("timerange.custom")
        }
    }
}

/// 一个范围的具体区间。区间一律半开 [start, end)；nil 端表示无界。
/// `sinceReset` / `billingCycle` 下每个 agent 有自己的起点（`agentStarts`），不在字典里的 agent 不计入。
public struct RangeSpec: Equatable {
    public var range: TimeRange
    public var calendar: Calendar
    public var start: Date?
    public var end: Date?
    public var agentStarts: [String: Date]

    public init(range: TimeRange, calendar: Calendar, start: Date? = nil, end: Date? = nil,
                agentStarts: [String: Date] = [:]) {
        self.range = range
        self.calendar = calendar
        self.start = start
        self.end = end
        self.agentStarts = agentStarts
    }

    public var isAll: Bool { range == .all }

    /// 某 agent 的有效区间；nil = 该 agent 在此范围下不计入（sinceReset / billingCycle 下没有窗口的 agent）。
    public func window(for agent: String) -> (start: Date?, end: Date?)? {
        switch range {
        case .all: return (nil, nil)
        case .sinceReset, .billingCycle: return agentStarts[agent].map { ($0, end) }
        default: return (start, end)
        }
    }

    /// 某天 [dayStart, dayEnd) 与该 agent 的区间相交即算。
    public func includes(dayStart: Date, dayEnd: Date, agent: String) -> Bool {
        guard let w = window(for: agent) else { return false }
        if let s = w.start, dayEnd <= s { return false }
        if let e = w.end, dayStart >= e { return false }
        return true
    }

    public func includes(_ row: ModelDayCost) -> Bool {
        if isAll { return true }
        guard let start = HeatStrip.parseDay(row.day, calendar: calendar),
              let end = calendar.date(byAdding: .day, value: 1, to: start) else { return false }
        return includes(dayStart: start, dayEnd: end, agent: row.agent)
    }

    /// 时刻落在该 agent 的区间内。
    public func includes(_ instant: Date, agent: String) -> Bool {
        guard let w = window(for: agent) else { return false }
        if let s = w.start, instant < s { return false }
        if let e = w.end, instant >= e { return false }
        return true
    }

    /// 会话是否计入此范围：在范围内有用量。
    /// 优先使用会话的按日数据（若有）；否则按 [started, ended] 与范围区间有重叠计入。
    public func includes(_ session: Session) -> Bool {
        guard let w = window(for: session.agent) else { return false }
        if let byDay = session.byDay, !byDay.isEmpty {
            for d in byDay {
                guard let d0 = HeatStrip.parseDay(d.day, calendar: calendar),
                      let d1 = calendar.date(byAdding: .day, value: 1, to: d0) else { continue }
                if includes(dayStart: d0, dayEnd: d1, agent: session.agent),
                   d.cost > 0 || d.tokens > 0 || d.credits > 0 {
                    return true
                }
            }
            return false
        }
        guard let s = session.startedDate ?? session.endedDate,
              let e = session.endedDate ?? session.startedDate else {
            return false
        }
        let sessionStart = min(s, e)
        let sessionEnd = max(s, e)
        // 半开区间 [start, end)。正时长会话恰好在 start 结束时没有重叠；
        // 零时长会话落在 start 上仍然计入。
        if let start = w.start, sessionEnd < start || (sessionEnd == start && sessionStart < sessionEnd) {
            return false
        }
        if let end = w.end, sessionStart >= end { return false }
        return true
    }

    /// 计算会话在当前范围内的花费、token 与 credits 份额。
    /// 1. 优先使用会话的按日数据（若有）；
    /// 2. 否则按会话时间区间 [started, ended] 与范围窗口的重叠比例（timeShare）缩放。
    public func inRangeCostAndTokens(for session: Session) -> (cost: Double, tokens: Int, credits: Double) {
        if isAll {
            return (session.cost, session.tokens.total, session.credits)
        }
        guard includes(session) else {
            return (0.0, 0, 0.0)
        }
        if let byDay = session.byDay, !byDay.isEmpty {
            var c: Double = 0
            var t: Int = 0
            var cr: Double = 0
            for d in byDay {
                guard let d0 = HeatStrip.parseDay(d.day, calendar: calendar),
                      let d1 = calendar.date(byAdding: .day, value: 1, to: d0) else { continue }
                if includes(dayStart: d0, dayEnd: d1, agent: session.agent) {
                    c += d.cost
                    t += d.tokens
                    cr += d.credits
                }
            }
            return (c, t, cr)
        }
        guard let s = session.startedDate ?? session.endedDate,
              let e = session.endedDate ?? session.startedDate else {
            return (session.cost, session.tokens.total, session.credits)
        }
        let s0 = min(s, e)
        let s1 = max(s, e)
        let dur = s1.timeIntervalSince(s0)
        guard dur > 0 else {
            return (session.cost, session.tokens.total, session.credits)
        }
        guard let w = window(for: session.agent) else {
            return (0.0, 0, 0.0)
        }
        let r0 = w.start ?? s0
        let r1 = w.end ?? s1
        let overlap0 = max(s0, r0)
        let overlap1 = min(s1, r1)
        if overlap1 <= overlap0 {
            return (0.0, 0, 0.0)
        }
        let share = min(1.0, max(0.0, overlap1.timeIntervalSince(overlap0) / dur))
        return (session.cost * share, Int(round(Double(session.tokens.total) * share)), session.credits * share)
    }
}

/// 一个项目在范围内的数字。`projected` 是把这些数字填回去的 Project（tokens 只有 total；by_model / by_branch 不过滤），
/// 方便直接交给只认 Project 的视图。
public struct FilteredProject: Identifiable, Equatable {
    public var project: Project
    public var cost: Double
    public var credits: Double = 0
    public var tokens: Int
    public var sessions: Int
    public var byAgent: [AgentCost]          // 范围下 tokens 只填 total
    public var byDay: [DayCost]
    public var sessionsDetail: [Session]
    public var firstActive: String?
    public var lastActive: String?

    public var id: String { project.id }
    public var hasUsage: Bool { cost > 0 || tokens > 0 || sessions > 0 || credits > 0 }

    public var projected: Project {
        var p = project
        p.cost = cost
        p.credits = credits
        if tokens != project.tokens.total { p.tokens = Tokens(total: tokens) }
        p.sessions = sessions
        p.byAgent = byAgent
        p.byDay = byDay
        p.sessionsDetail = sessionsDetail
        p.firstActive = firstActive
        p.lastActive = lastActive
        return p
    }
}

extension Sequence where Element == ModelDayCost {
    /// 按日数据带不带 credits。旧报告的行没有这个字段，credits 只能估算。
    var recordsCredits: Bool { contains { $0.credits > 0 } }
}

/// unattributed / excluded 在范围内：有 `by_model_by_day` 时按它计花费和 token，否则按 sessions_detail 计。
public struct FilteredBucket: Equatable {
    public var byModelByDay: [ModelDayCost]? = nil
    public var cost: Double
    public var credits: Double = 0
    public var tokens: Int
    public var sessions: Int
    public var sessionsDetail: [Session]
    public var firstActive: String?
    public var lastActive: String?

    /// 按 agent 拆开的用量，与 `cost` / `tokens` / `credits` 同口径，各 agent 相加等于桶的合计。
    /// 会话的份额只是按时长估的，有按日数据时不能用它来算花费和 token。
    public func usageByAgent(in spec: RangeSpec) -> [String: (cost: Double, tokens: Int, credits: Double)] {
        var out: [String: (cost: Double, tokens: Int, credits: Double)] = [:]
        func add(_ agent: String, _ cost: Double, _ tokens: Int, _ credits: Double) {
            let old = out[agent] ?? (0, 0, 0)
            out[agent] = (old.cost + cost, old.tokens + tokens, old.credits + credits)
        }
        let rows = spec.isAll ? nil : byModelByDay
        for row in rows ?? [] where spec.includes(row) {
            add(row.agent, row.cost, row.tokens.total, row.credits)
        }
        let recordedCredits = rows?.recordsCredits ?? false
        for s in sessionsDetail {
            let part = spec.inRangeCostAndTokens(for: s)
            add(s.agent, rows == nil ? part.cost : 0, rows == nil ? part.tokens : 0, recordedCredits ? 0 : part.credits)
        }
        return out
    }
}

public struct FilteredReport: Equatable {
    public var spec: RangeSpec
    public var projects: [FilteredProject]   // 按范围内 cost 降序
    public var unattributed: FilteredBucket
    public var excluded: FilteredBucket
    public var cost: Double
    public var credits: Double = 0
    public var tokens: Int
    public var sessions: Int
    public var firstActive: String?
    public var lastActive: String?

    public func project(_ id: String) -> FilteredProject? { projects.first { $0.id == id } }
}

public enum RangeEngine {
    /// 报告时区的公历日历（周一为一周开始）。时区名无效时用本机时区。
    public static func calendar(timezone: TimeZone) -> Calendar {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = timezone
        c.firstWeekday = 2
        c.locale = Locale(identifier: "en_US_POSIX")
        return c
    }

    public static func timezone(of report: UsageReport) -> TimeZone {
        report.timezone.flatMap(TimeZone.init(identifier:)) ?? .current
    }

    public static func resolve(raw: String, report: UsageReport, now: Date) -> (range: TimeRange, spec: RangeSpec, resetAvailable: Bool, cycleAvailable: Bool) {
        let reset = !(report.quotaWindows ?? [:]).isEmpty
        let cycle = !(report.subscriptions ?? [:]).isEmpty
        if let custom = CustomRange(raw: raw) {
            return (.custom, custom.spec(timezone: timezone(of: report)), reset, cycle)
        }
        let wanted = TimeRange(rawValue: raw) ?? .all
        let range: TimeRange
        switch wanted {
        case .custom: range = .all  // 没带日期（或日期坏了）
        case .sinceReset where !reset: range = .all
        case .billingCycle where !cycle: range = .all
        default: range = wanted
        }
        let spec = RangeEngine.spec(range, report: report, now: now)
        return (range, spec, reset, cycle)
    }

    /// 范围 → 区间。
    /// - all：无界；today：[今天零点, now)；days7 / days30：[今天往前 6 / 29 天的零点, now)；
    /// - lastWeek：上一个周一零点到本周一零点；
    /// - sinceReset：每个 agent 的起点 = 当前周窗口的开始（见 `windowStart`），没有 quota 的 agent 不计入。
    /// - billingCycle：每个 agent 的起点 = `subscriptions[agent].cycle_start`，没有订阅（或起点解析不了）的 agent 不计入。
    public static func dateInterval(for range: TimeRange, now: Date, timezone: TimeZone,
                                    quota: [String: QuotaWindow]?,
                                    subscriptions: [String: Subscription]? = nil) -> RangeSpec {
        let cal = calendar(timezone: timezone)
        let today = cal.startOfDay(for: now)
        func daysBack(_ n: Int) -> Date { cal.date(byAdding: .day, value: -n, to: today) ?? today }
        switch range {
        case .all:
            return RangeSpec(range: .all, calendar: cal)
        case .today:
            return RangeSpec(range: .today, calendar: cal, start: daysBack(0), end: now)
        case .days7:
            return RangeSpec(range: .days7, calendar: cal, start: daysBack(6), end: now)
        case .days30:
            return RangeSpec(range: .days30, calendar: cal, start: daysBack(29), end: now)
        case .lastWeek:
            let thisMonday = mondayOnOrBefore(today, calendar: cal)
            let lastMonday = cal.date(byAdding: .day, value: -7, to: thisMonday) ?? thisMonday
            return RangeSpec(range: .lastWeek, calendar: cal, start: lastMonday, end: thisMonday)
        case .sinceReset:
            var starts: [String: Date] = [:]
            for (agent, q) in quota ?? [:] {
                if let s = windowStart(q, now: now, calendar: cal) { starts[agent] = s }
            }
            return RangeSpec(range: .sinceReset, calendar: cal, end: now, agentStarts: starts)
        case .billingCycle:
            var starts: [String: Date] = [:]
            for (agent, sub) in subscriptions ?? [:] {
                if let s = ReportDates.parseTimestamp(sub.cycleStart) { starts[agent] = s }
            }
            return RangeSpec(range: .billingCycle, calendar: cal, end: now, agentStarts: starts)
        case .custom:
            // 日期由 `CustomRange.spec` 给；只有枚举值时等于不设界。
            return RangeSpec(range: .custom, calendar: cal)
        }
    }

    /// 报告上的便捷入口：时区、quota、订阅都取自报告。
    public static func spec(_ range: TimeRange, report: UsageReport, now: Date = Date()) -> RangeSpec {
        dateInterval(for: range, now: now, timezone: timezone(of: report),
                     quota: report.quotaWindows, subscriptions: report.subscriptions)
    }

    /// `day` 所在周的周一零点（day 应已是零点）。
    public static func mondayOnOrBefore(_ day: Date, calendar cal: Calendar) -> Date {
        // weekday：周日 = 1 … 周六 = 7；换算成「距本周一的天数」。
        let offset = (cal.component(.weekday, from: day) + 5) % 7
        return cal.date(byAdding: .day, value: -offset, to: cal.startOfDay(for: day)) ?? day
    }

    /// 当前周窗口的起点：weekly_resets_at - window。起点在未来就再往前推整窗口；
    /// weekly_resets_at 已经过去（缓存过期）就往后推到最近一个 ≤ now 的起点。结果满足 start ≤ now < start + window。
    public static func windowStart(_ q: QuotaWindow, now: Date, calendar: Calendar? = nil) -> Date? {
        guard q.weeklyWindowHours > 0, let reset = ReportDates.parseTimestamp(q.weeklyResetsAt) else { return nil }
        if q.weeklyWindowHours == 168, let calendar = calendar {
            var k = Int((now.timeIntervalSince(reset) / (7 * 86400)).rounded(.down))
            guard var start = calendar.date(byAdding: .weekOfYear, value: k, to: reset) else {
                return reset.addingTimeInterval(Double(k) * 7 * 86400)
            }
            while start > now {
                k -= 1
                guard let prev = calendar.date(byAdding: .weekOfYear, value: k, to: reset) else { break }
                start = prev
            }
            while let next = calendar.date(byAdding: .weekOfYear, value: k + 1, to: reset), next <= now {
                k += 1
                start = next
            }
            return start
        } else {
            let w = TimeInterval(q.weeklyWindowHours) * 3600
            let k = (now.timeIntervalSince(reset) / w).rounded(.down)
            return reset.addingTimeInterval(k * w)
        }
    }

    public static func windowStart(_ q: QuotaWindow, now: Date, timezone: TimeZone) -> Date? {
        windowStart(q, now: now, calendar: calendar(timezone: timezone))
    }

    // MARK: - 过滤

    public static func filtered(_ report: UsageReport, range spec: RangeSpec,
                                fallbackAgentFor: (Project) -> String) -> FilteredReport {
        let ps = report.projects.map { filter($0, range: spec, fallbackAgent: fallbackAgentFor($0)) }
        let u = filter(report.buckets.unattributed, range: spec)
        let e = filter(report.buckets.excluded, range: spec)
        if spec.isAll {
            let t = report.totals
            return FilteredReport(spec: spec, projects: ps, unattributed: u, excluded: e,
                                  cost: t.cost, credits: t.credits, tokens: t.tokens.total, sessions: t.sessions,
                                  firstActive: t.firstActive, lastActive: t.lastActive)
        }
        let sorted = ps.enumerated().sorted { a, b in
            a.element.cost != b.element.cost ? a.element.cost > b.element.cost : a.offset < b.offset
        }.map(\.element)
        let days = sorted.flatMap { [$0.firstActive, $0.lastActive] }
            + [u.firstActive, u.lastActive, e.firstActive, e.lastActive]
        let known = days.compactMap { $0 }
        return FilteredReport(
            spec: spec, projects: sorted, unattributed: u, excluded: e,
            cost: sorted.reduce(0) { $0 + $1.cost } + u.cost + e.cost,
            credits: sorted.reduce(0) { $0 + $1.credits } + u.credits + e.credits,
            tokens: sorted.reduce(0) { $0 + $1.tokens } + u.tokens + e.tokens,
            sessions: sorted.reduce(0) { $0 + $1.sessions } + u.sessions + e.sessions,
            firstActive: known.min(), lastActive: known.max())
    }

    /// 单个项目。某天缺 by_agent（或为空）时那天的 cost 全记到 `fallbackAgent`；缺 by_agent_tokens 时 tokens 同理。
    /// by_day 的 credits 只有当天合计：按 by_model_by_day 当天的记录分给各 agent；旧报告没有记录时，按项目里各 agent 的全量 credits 占比估算。
    public static func filter(_ p: Project, range spec: RangeSpec, fallbackAgent: String) -> FilteredProject {
        if spec.isAll {
            return FilteredProject(project: p, cost: p.cost, credits: p.credits, tokens: p.tokens.total,
                                   sessions: p.sessions, byAgent: p.byAgent, byDay: p.byDay,
                                   sessionsDetail: p.sessionsDetail,
                                   firstActive: p.firstActive, lastActive: p.lastActive)
        }
        let cal = spec.calendar
        var agentCost: [String: Double] = [:], agentTokens: [String: Int] = [:], agentSessions: [String: Int] = [:]
        var agentCredits: [String: Double] = [:]
        var creditsTotal: Double = 0
        var days: [DayCost] = []
        var creditWeights: [String: Double] = [:]
        for a in p.byAgent where a.credits > 0 { creditWeights[a.agent] = a.credits }
        let creditWeightTotal = creditWeights.values.reduce(0, +)
        var recordedCredits: [String: [String: Double]] = [:]
        for row in p.byModelByDay ?? [] where row.credits > 0 {
            recordedCredits[row.day, default: [:]][row.agent, default: 0] += row.credits
        }
        for d in p.byDay {
            guard let d0 = HeatStrip.parseDay(d.day, calendar: cal),
                  let d1 = cal.date(byAdding: .day, value: 1, to: d0) else { continue }
            let costSplit = (d.byAgent?.isEmpty == false) ? d.byAgent! : [fallbackAgent: d.cost]
            let tokenSplit = (d.byAgentTokens?.isEmpty == false) ? d.byAgentTokens! : [fallbackAgent: d.tokens]
            let creditSplit: [String: Double]
            if d.credits <= 0 { creditSplit = [:] }
            else if let recorded = recordedCredits[d.day] { creditSplit = recorded }
            else if creditWeights.isEmpty { creditSplit = [fallbackAgent: d.credits] }
            else { creditSplit = creditWeights.mapValues { d.credits * $0 / creditWeightTotal } }
            let candidates = Set(costSplit.keys).union(tokenSplit.keys).union(creditSplit.keys)
            let included = candidates.filter { spec.includes(dayStart: d0, dayEnd: d1, agent: $0) }
            guard !included.isEmpty else { continue }
            var dc: [String: Double] = [:], dt: [String: Int] = [:]
            var dayCredits: Double = 0
            for agent in included {
                if let c = costSplit[agent] { dc[agent] = c }
                if let t = tokenSplit[agent] { dt[agent] = t }
                if let part = creditSplit[agent] {
                    agentCredits[agent, default: 0] += part
                    dayCredits += part
                }
            }
            creditsTotal += dayCredits
            for (a, c) in dc { agentCost[a, default: 0] += c }
            for (a, t) in dt { agentTokens[a, default: 0] += t }
            days.append(DayCost(day: d.day, cost: dc.values.reduce(0, +), tokens: dt.values.reduce(0, +),
                                credits: dayCredits, byAgent: dc, byAgentTokens: dt))
        }
        let sessions = p.sessionsDetail.filter { s in
            spec.includes(s)
        }
        for s in sessions { agentSessions[s.agent, default: 0] += 1 }

        var labels: [String: String] = [:]
        for s in p.sessionsDetail { labels[s.agent] = s.label }
        for a in p.byAgent { labels[a.agent] = a.label }
        let keys = Set(agentCost.keys).union(agentTokens.keys).union(agentSessions.keys).union(agentCredits.keys)
        var byAgent: [AgentCost] = []
        for k in keys {
            let a = AgentCost(agent: k, label: labels[k] ?? k, cost: agentCost[k] ?? 0,
                              credits: agentCredits[k] ?? 0,
                              tokens: Tokens(total: agentTokens[k] ?? 0), sessions: agentSessions[k] ?? 0)
            if a.cost > 0 || a.tokens.total > 0 || a.sessions > 0 || a.credits > 0 { byAgent.append(a) }
        }
        byAgent.sort { $0.cost != $1.cost ? $0.cost > $1.cost : $0.agent < $1.agent }

        return FilteredProject(project: p, cost: days.reduce(0) { $0 + $1.cost }, credits: creditsTotal,
                               tokens: days.reduce(0) { $0 + $1.tokens }, sessions: sessions.count,
                               byAgent: byAgent, byDay: days, sessionsDetail: sessions,
                               firstActive: days.first?.day, lastActive: days.last?.day)
    }

    public static func filter(_ b: SessionBucket, range spec: RangeSpec) -> FilteredBucket {
        if spec.isAll {
            return FilteredBucket(byModelByDay: b.byModelByDay, cost: b.cost, credits: b.credits, tokens: b.tokens.total, sessions: b.sessions,
                                  sessionsDetail: b.sessionsDetail, firstActive: b.firstActive, lastActive: b.lastActive)
        }
        let ss = b.sessionsDetail.filter { s in
            spec.includes(s)
        }
        let cal = spec.calendar
        // 会话起止夹到该 agent 的区间内，否则跨范围起点的会话会把日期跨度带到范围之外。
        let days: [String] = ss.flatMap { s -> [String] in
            let w = spec.window(for: s.agent)
            let start = s.startedDate.map { d in w?.start.map { max(d, $0) } ?? d }
            let end = s.endedDate.map { d in w?.end.map { min(d, $0.addingTimeInterval(-1)) } ?? d }
            return [start, end].compactMap { $0.map { dayString($0, calendar: cal) } }
        }
        var totalCost: Double = 0
        var totalTokens: Int = 0
        var totalCredits: Double = 0
        if let rows = b.byModelByDay {
            for row in rows where spec.includes(row) {
                totalCost += row.cost
                totalTokens += row.tokens.total
                totalCredits += row.credits
            }
            // 日模型数据没有 credits 的旧报告：credits 仍按会话的范围内份额算。
            if !rows.recordsCredits { for s in ss { totalCredits += spec.inRangeCostAndTokens(for: s).credits } }
        } else {
            for s in ss {
                let (cost, tokens, credits) = spec.inRangeCostAndTokens(for: s)
                totalCost += cost
                totalTokens += tokens
                totalCredits += credits
            }
        }
        return FilteredBucket(byModelByDay: b.byModelByDay, cost: totalCost, credits: totalCredits, tokens: totalTokens,
                              sessions: ss.count, sessionsDetail: ss,
                              firstActive: days.min(), lastActive: days.max())
    }

    /// 时刻 → 该日历时区下的 "YYYY-MM-DD"。
    public static func dayString(_ d: Date, calendar cal: Calendar) -> String {
        let c = cal.dateComponents([.year, .month, .day], from: d)
        return String(format: "%04d-%02d-%02d", c.year ?? 0, c.month ?? 0, c.day ?? 0)
    }

    public static func fallbackAgent(for p: Project) -> String {
        dominantAgent(p.byAgent)?.agent ?? p.byAgent.first?.agent ?? "unknown"
    }
}
