import XCTest
@testable import KanjoCore

final class QuotaResetValueTests: XCTestCase {
    private var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "America/Los_Angeles")!
        return calendar
    }

    func testReadsWeekdayAndTimeInTheReportTimezone() {
        let quota = QuotaWindow(weeklyResetsAt: "2026-10-27T03:30:00Z")
        let value = QuotaResetValue(quota: quota, calendar: calendar)
        XCTAssertEqual(value.weekday, "mon")
        XCTAssertEqual(value.time, "20:30")
    }

    func testDefaultsWithoutAResetTime() {
        for quota in [nil, QuotaWindow(weeklyResetsAt: "soon")] {
            let value = QuotaResetValue(quota: quota, calendar: calendar)
            XCTAssertEqual(value.weekday, "tue")
            XCTAssertEqual(value.time, "05:00")
        }
    }

    /// 设置页按这个值判断要不要重读：只有用量变化时必须相等，否则会清掉选好还没应用的时刻。
    func testUsageAloneDoesNotChangeTheValue() {
        var quota = QuotaWindow(weeklyResetsAt: "2026-10-27T12:00:00Z")
        let before = QuotaResetValue(quota: quota, calendar: calendar)
        quota.weeklyUsedPercent = 42
        quota.fiveHourUsedPercent = 7
        // 服务端每次返回的时间差几毫秒，截到秒之后可能是前一秒。
        quota.weeklyResetsAt = "2026-10-27T11:59:59Z"
        XCTAssertEqual(QuotaResetValue(quota: quota, calendar: calendar), before)
        quota.weeklyResetsAt = "2026-10-28T12:00:00Z"
        XCTAssertNotEqual(QuotaResetValue(quota: quota, calendar: calendar), before)
    }
}
