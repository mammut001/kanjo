import Foundation

/// 自选日期范围，两端都含。存成 `custom:2026-01-01..2026-06-30`，和 `TimeRange.rawValue` 共用同一个设置项，
/// 所以面板、菜单栏和分享图都不用另传参数。日期是报告时区里的公历日。
public struct CustomRange: Equatable, Hashable, Sendable {
    public let first: String    // YYYY-MM-DD
    public let last: String

    private static let prefix = "custom:"

    /// 顺序反了就换过来；不是真实日期返回 nil。
    public init?(first: String, last: String) {
        guard Self.isDay(first), Self.isDay(last) else { return nil }
        self.first = min(first, last)
        self.last = max(first, last)
    }

    public init?(raw: String) {
        guard raw.hasPrefix(Self.prefix) else { return nil }
        let days = raw.dropFirst(Self.prefix.count).components(separatedBy: "..")
        guard days.count == 2 else { return nil }
        self.init(first: days[0], last: days[1])
    }

    public init(from a: Date, through b: Date, timezone: TimeZone) {
        let cal = RangeEngine.calendar(timezone: timezone)
        first = RangeEngine.dayString(min(a, b), calendar: cal)
        last = RangeEngine.dayString(max(a, b), calendar: cal)
    }

    /// 1 月 1 日到 12 月 31 日。
    public init(year: Int) {
        first = String(format: "%04d-01-01", year)
        last = String(format: "%04d-12-31", year)
    }

    public var raw: String { "\(Self.prefix)\(first)..\(last)" }

    public func contains(_ day: String) -> Bool { first <= day && day <= last }

    public func startDate(timezone: TimeZone) -> Date {
        HeatStrip.parseDay(first, calendar: RangeEngine.calendar(timezone: timezone)) ?? .distantPast
    }

    /// 最后一天的零点。
    public func lastDate(timezone: TimeZone) -> Date {
        HeatStrip.parseDay(last, calendar: RangeEngine.calendar(timezone: timezone)) ?? .distantFuture
    }

    /// 半开区间 [第一天零点, 最后一天的次日零点)。
    public func spec(timezone: TimeZone) -> RangeSpec {
        let cal = RangeEngine.calendar(timezone: timezone)
        let end = lastDate(timezone: timezone)
        return RangeSpec(range: .custom, calendar: cal, start: startDate(timezone: timezone),
                         end: cal.date(byAdding: .day, value: 1, to: end) ?? end)
    }

    /// 「Mar 3 – Dec 24, 2026」，按语言排。
    public func label(language: String? = nil) -> String {
        let utc = TimeZone(secondsFromGMT: 0)!
        let f = DateIntervalFormatter()
        f.locale = Locale(identifier: language ?? L10n.currentLanguage)
        f.calendar = RangeEngine.calendar(timezone: utc)
        f.timeZone = utc
        f.dateTemplate = "yMMMd"
        return f.string(from: startDate(timezone: utc), to: lastDate(timezone: utc))
    }

    private static func isDay(_ s: String) -> Bool {
        let cal = RangeEngine.calendar(timezone: TimeZone(secondsFromGMT: 0)!)
        guard s.utf8.count == 10, let d = HeatStrip.parseDay(s, calendar: cal) else { return false }
        return RangeEngine.dayString(d, calendar: cal) == s
    }
}
