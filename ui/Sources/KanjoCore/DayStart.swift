import Foundation

extension Calendar {
    /// `day` 之后第 `days` 天（可为负）的开始。
    /// 智利、埃及等地夏令时开始那天从 01:00 算起；只用 `date(byAdding:)` 会把这个 01:00 带到别的日子，
    /// 相邻两天的区间就错开一小时，同一天的用量会算进两天，或在一周的开头漏掉。
    func dayStart(_ days: Int, from day: Date) -> Date? {
        date(byAdding: .day, value: days, to: day).map(startOfDay(for:))
    }
}
