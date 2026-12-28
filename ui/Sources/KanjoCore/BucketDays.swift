import Foundation

/// 未归属 / 已排除桶按天拆开的用量，口径与 `RangeEngine.filter(_:range:)` 对单日范围的结果一致：
/// 有 `by_model_by_day` 就用它的花费和 token，没有时按会话在当天的份额算；旧报告的 `by_model_by_day` 不带 credits，这时 credits 也按会话份额算。
enum BucketDays {
    struct Usage: Equatable {
        var cost = 0.0
        var tokens = 0
        var credits = 0.0
        var costByAgent: [String: Double] = [:]
    }

    /// `dayStarts` 是要统计的各天零点（`calendar` 的时区），须连续且从早到晚。没有用量的天不在结果里。
    static func usage(of buckets: [SessionBucket], dayStarts: [Date], calendar: Calendar) -> [String: Usage] {
        // 夏令时从零点开始的地方，那天从 01:00 算起；加减天数会把 01:00 带到别的日子，所以都取当天的开始。
        let dayStarts = dayStarts.map(calendar.startOfDay(for:))
        func next(_ day: Date) -> Date? { calendar.date(byAdding: .day, value: 1, to: day).map(calendar.startOfDay(for:)) }
        guard let first = dayStarts.first, let last = dayStarts.last, let end = next(last) else { return [:] }
        let whole = RangeSpec(range: .custom, calendar: calendar, start: first, end: end)
        let days = dayStarts.compactMap { start -> (key: String, spec: RangeSpec)? in
            guard let end = next(start) else { return nil }
            return (RangeEngine.dayString(start, calendar: calendar),
                    RangeSpec(range: .custom, calendar: calendar, start: start, end: end))
        }
        var out: [String: Usage] = [:]
        func add(_ key: String, agent: String, cost: Double, tokens: Int) {
            guard cost.isFinite, cost != 0 || tokens > 0 else { return }
            out[key, default: Usage()].cost += cost
            out[key, default: Usage()].tokens += max(0, tokens)
            if cost > 0 { out[key, default: Usage()].costByAgent[agent, default: 0] += cost }
        }
        for bucket in buckets {
            let recordedCredits = bucket.byModelByDay?.contains { $0.credits > 0 } ?? false
            let sessions = bucket.sessionsDetail.filter { whole.includes($0) }
            for (key, spec) in days {
                for session in sessions {
                    let part = spec.inRangeCostAndTokens(for: session)
                    if !recordedCredits, part.credits.isFinite, part.credits > 0 {
                        out[key, default: Usage()].credits += part.credits
                    }
                    if bucket.byModelByDay == nil {
                        add(key, agent: session.agent, cost: part.cost, tokens: part.tokens)
                    }
                }
            }
            let keys = Set(days.map(\.key))
            for row in bucket.byModelByDay ?? [] where keys.contains(row.day) {
                add(row.day, agent: row.agent, cost: row.cost, tokens: row.tokens.total)
                if row.credits > 0 { out[row.day, default: Usage()].credits += row.credits }
            }
        }
        return out
    }
}
