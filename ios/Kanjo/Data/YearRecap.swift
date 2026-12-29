import Foundation
import KanjoCore

/// 年度账单的数字。全部从手机快照现有字段算出来，算不出的项目为 nil，界面上直接不画。
struct YearRecap: Equatable {
    /// 参与勾选的一行：一个项目，或「未归属」（unattributed 和 excluded 两个桶合成一行）。
    struct Entry: Equatable, Identifiable {
        var id: String
        var name: String
        var isUnattributed: Bool
        var tokens: Int
        var cost: Double
    }

    struct Month: Equatable, Identifiable {
        var key: String     // yyyy-MM
        var tokens: Int
        var cost: Double
        var id: String { key }
    }

    struct Day: Equatable {
        var day: String
        var tokens: Int
        var cost: Double
    }

    var tokens = 0
    var cost = 0.0
    /// 输入 / 输出 / 缓存读 / 缓存写。只要有一块用量拆不出来就整体为 nil。
    var breakdown: Tokens?
    var sessions = 0
    var projectCount = 0
    /// 只含项目（不含未归属），按花费、token 降序。
    var topProjects: [Entry] = []
    var months: [Month] = []
    var busiestDay: Day?
    var topAgent: (label: String, share: Double)?
    var cacheHitRate: Double?
    /// 范围内第一天有记录的日期。晚于所选起点时界面要标出来。
    var firstDay: String?
    var lastDay: String?

    static func == (a: YearRecap, b: YearRecap) -> Bool {
        a.tokens == b.tokens && a.cost == b.cost && a.breakdown == b.breakdown && a.sessions == b.sessions
            && a.projectCount == b.projectCount && a.topProjects == b.topProjects && a.months == b.months
            && a.busiestDay == b.busiestDay && a.topAgent?.label == b.topAgent?.label
            && a.topAgent?.share == b.topAgent?.share && a.cacheHitRate == b.cacheHitRate
            && a.firstDay == b.firstDay && a.lastDay == b.lastDay
    }

    static let unattributedID = "recap.unattributed"
}

extension YearRecap {
    private struct Usage {
        var tokens = 0
        var cost = 0.0
        static func += (a: inout Usage, b: Usage) { a.tokens += b.tokens; a.cost += b.cost }
    }

    /// 一个项目或桶在日期范围内的用量。
    private struct Slice {
        var entry: Entry
        var days: [String: Usage] = [:]
        var agents: [String: Usage] = [:]
        var breakdown: Tokens?
        var sessions = 0
    }

    /// 可勾选的行（范围内有用量的），项目按花费降序，未归属排最后。
    static func entries(report: UsageReport, from: String, to: String) -> [Entry] {
        let all = slices(report: report, from: from, to: to).map(\.entry)
        var entries = all.filter { !$0.isUnattributed }
        let buckets = all.filter(\.isUnattributed)
        if var row = buckets.first {
            row.tokens = buckets.reduce(0) { $0 + $1.tokens }
            row.cost = buckets.reduce(0) { $0 + $1.cost }
            entries.append(row)
        }
        return entries
            .sorted { a, b in
                if a.isUnattributed != b.isUnattributed { return b.isUnattributed }
                return ranksBefore(a, b)
            }
    }

    static func build(report: UsageReport, from: String, to: String, excluded: Set<String> = [],
                      includeUnattributed: Bool = true) -> YearRecap {
        let included = slices(report: report, from: from, to: to).filter {
            $0.entry.isUnattributed ? includeUnattributed : !excluded.contains($0.entry.name)
        }
        var recap = YearRecap()
        var days: [String: Usage] = [:]
        var agents: [String: Usage] = [:]
        var breakdown: Tokens? = .zero
        for slice in included {
            recap.tokens += slice.entry.tokens
            recap.cost += slice.entry.cost
            recap.sessions += slice.sessions
            for (day, usage) in slice.days { days[day, default: Usage()] += usage }
            for (agent, usage) in slice.agents { agents[agent, default: Usage()] += usage }
            if let part = slice.breakdown, let sum = breakdown { breakdown = sum + part } else { breakdown = nil }
        }
        if let breakdown, breakdown.input + breakdown.output + breakdown.cacheRead + breakdown.cacheWrite > 0 {
            recap.breakdown = breakdown
            recap.cacheHitRate = AgentSummary.cacheHitRate(for: breakdown)
        }
        let projects = included.map(\.entry).filter { !$0.isUnattributed }
        recap.projectCount = projects.count
        recap.topProjects = projects.sorted(by: ranksBefore)

        let active = days.filter { $0.value.tokens > 0 || $0.value.cost > 0 }
        recap.firstDay = active.keys.min()
        recap.lastDay = active.keys.max()
        if let busiest = active.max(by: { a, b in
            if a.value.cost != b.value.cost { return a.value.cost < b.value.cost }
            if a.value.tokens != b.value.tokens { return a.value.tokens < b.value.tokens }
            return a.key > b.key
        }) {
            recap.busiestDay = Day(day: busiest.key, tokens: busiest.value.tokens, cost: busiest.value.cost)
        }
        if let first = recap.firstDay {
            // 从第一条记录所在月画起：之前的月份是「没有记录」，不能画成零。
            var months: [String: Usage] = [:]
            for (day, usage) in active { months[String(day.prefix(7)), default: Usage()] += usage }
            recap.months = monthKeys(from: first, to: to).map {
                Month(key: $0, tokens: months[$0]?.tokens ?? 0, cost: months[$0]?.cost ?? 0)
            }
        }

        // 有 agent 归属信息的部分才参与占比；分母是总量，缺归属的不会被算给别人。
        let byCost = recap.cost > 0
        let weight: (Usage) -> Double = { byCost ? $0.cost : Double($0.tokens) }
        let total = byCost ? recap.cost : Double(recap.tokens)
        if total > 0, let top = agents.max(by: {
            weight($0.value) != weight($1.value) ? weight($0.value) < weight($1.value) : $0.key > $1.key
        }), weight(top.value) > 0 {
            let label = report.agentLabels[top.key] ?? AgentColors.label(for: top.key)
            recap.topAgent = (label, min(1, weight(top.value) / total))
        }
        return recap
    }

    private static func ranksBefore(_ a: Entry, _ b: Entry) -> Bool {
        if a.cost != b.cost { return a.cost > b.cost }
        if a.tokens != b.tokens { return a.tokens > b.tokens }
        return a.name < b.name
    }

    private static func monthKeys(from: String, to: String) -> [String] {
        func parse(_ s: String) -> Int? {
            let parts = s.split(separator: "-")
            guard parts.count >= 2, let y = Int(parts[0]), let m = Int(parts[1]) else { return nil }
            return y * 12 + m - 1
        }
        guard let start = parse(from), let end = parse(to), start <= end else { return [] }
        return (start...end).map { String(format: "%04d-%02d", $0 / 12, $0 % 12 + 1) }
    }

    private static func slices(report: UsageReport, from: String, to: String) -> [Slice] {
        let timezone = RangeEngine.timezone(of: report)
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.calendar = Calendar(identifier: .gregorian)
        formatter.timeZone = timezone
        formatter.dateFormat = "yyyy-MM-dd"
        func dayKey(_ date: Date?) -> String? { date.map(formatter.string(from:)) }
        func inRange(_ day: String) -> Bool { day >= from && day <= to }
        func sessionCount(_ sessions: [Session]) -> Int {
            sessions.filter { session in
                guard let start = dayKey(session.startedDate) else { return false }
                return start <= to && (dayKey(session.endedDate) ?? start) >= from
            }.count
        }

        var out: [Slice] = []
        for project in report.projects {
            var slice = Slice(entry: Entry(id: project.id, name: project.name, isUnattributed: false,
                                           tokens: 0, cost: 0))
            for day in project.byDay where inRange(day.day) {
                slice.days[day.day, default: Usage()] += Usage(tokens: day.tokens, cost: day.cost)
                for agent in Set((day.byAgent ?? [:]).keys).union((day.byAgentTokens ?? [:]).keys) {
                    slice.agents[agent, default: Usage()] += Usage(tokens: day.byAgentTokens?[agent] ?? 0,
                                                                   cost: day.byAgent?[agent] ?? 0)
                }
            }
            let coversAll = !project.byDay.isEmpty && project.byDay.allSatisfy { inRange($0.day) }
            slice.breakdown = breakdown(whole: coversAll ? project.tokens : nil,
                                        rows: project.byModelByDay, allTokens: project.tokens.total, inRange: inRange)
            slice.sessions = sessionCount(project.sessionsDetail)
            out.append(slice)
        }

        // 和 Mac 一样，两个桶都算「未归属」：config 里排除的目录也是用掉的量。
        for bucket in [report.buckets.unattributed, report.buckets.excluded] {
            var slice = Slice(entry: Entry(id: unattributedID, name: "", isUnattributed: true, tokens: 0, cost: 0))
            if let rows = bucket.byModelByDay, !rows.isEmpty {
                for row in rows where inRange(row.day) {
                    let usage = Usage(tokens: row.tokens.total, cost: row.cost)
                    slice.days[row.day, default: Usage()] += usage
                    slice.agents[row.agent, default: Usage()] += usage
                }
            } else {
                // 旧快照的桶没有按日数据，只能按会话开始那天算。
                for session in bucket.sessionsDetail {
                    guard let day = dayKey(session.startedDate), inRange(day) else { continue }
                    let usage = Usage(tokens: session.tokens.total, cost: session.cost)
                    slice.days[day, default: Usage()] += usage
                    slice.agents[session.agent, default: Usage()] += usage
                }
            }
            let coversAll = !bucket.sessionsDetail.isEmpty && bucket.sessionsDetail.allSatisfy {
                guard let start = dayKey($0.startedDate), let end = dayKey($0.endedDate) else { return false }
                return inRange(start) && inRange(end)
            }
            slice.breakdown = breakdown(whole: coversAll ? bucket.tokens : nil,
                                        rows: bucket.byModelByDay, allTokens: bucket.tokens.total, inRange: inRange)
            slice.sessions = sessionCount(bucket.sessionsDetail)
            out.append(slice)
        }

        return out.compactMap { slice in
            var slice = slice
            slice.entry.tokens = slice.days.values.reduce(0) { $0 + $1.tokens }
            slice.entry.cost = slice.days.values.reduce(0) { $0 + $1.cost }
            return slice.entry.tokens > 0 || slice.entry.cost > 0 ? slice : nil
        }
    }

    /// 整段都在范围内时直接用汇总的四项；否则按天按模型累加，且只在按天数据和总量对得上时才用。
    private static func breakdown(whole: Tokens?, rows: [ModelDayCost]?, allTokens: Int,
                                  inRange: (String) -> Bool) -> Tokens? {
        func parts(_ t: Tokens) -> Int { t.input + t.output + t.cacheRead + t.cacheWrite }
        if let whole, parts(whole) > 0 { return whole }
        guard let rows, !rows.isEmpty, allTokens > 0 else { return nil }
        let all = rows.reduce(0) { $0 + parts($1.tokens) }
        guard abs(all - allTokens) <= max(allTokens / 100, rows.count * 4) else { return nil }
        return rows.filter { inRange($0.day) }.reduce(Tokens.zero) { $0 + $1.tokens }
    }
}
