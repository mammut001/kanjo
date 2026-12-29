import Foundation

/// 额度重置设置里的星期和时刻（Windows 的 `QuotaResetValue.Parse` 相同）。
public struct QuotaResetValue: Equatable {
    public let weekday: String
    public let time: String

    /// `weekly_resets_at` →（星期 key，HH:mm，取最近的一分钟）；没有额度信息时是（tue, 05:00）。
    /// 服务端的时间每次差几毫秒，04:59:59 和 05:00:00 是同一个重置时刻。
    public init(quota: QuotaWindow?, calendar: Calendar) {
        guard let quota, let date = ReportDates.parseTimestamp(quota.weeklyResetsAt) else {
            weekday = "tue"
            time = "05:00"
            return
        }
        let keys = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"]
        let parts = calendar.dateComponents([.weekday, .hour, .minute], from: date.addingTimeInterval(30))
        let index = parts.weekday ?? 0
        weekday = (1...7).contains(index) ? keys[index - 1] : "tue"
        time = String(format: "%02d:%02d", parts.hour ?? 0, parts.minute ?? 0)
    }
}
