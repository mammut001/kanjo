import XCTest
@testable import KanjoCore

final class ReportDayTests: XCTestCase {
    /// Daylight saving time starts at midnight on these days, so they begin at 01:00.
    func testDaysWithoutAMidnightAreRead() throws {
        for (zone, day, hour) in [("America/Santiago", "2026-09-06", 1), ("Asia/Beirut", "2026-03-29", 1),
                                  ("Africa/Cairo", "2026-04-24", 1), ("America/Havana", "2026-03-08", 1),
                                  ("America/Santiago", "2026-09-07", 0), ("Europe/Berlin", "2026-03-29", 0)] {
            let timeZone = try XCTUnwrap(TimeZone(identifier: zone))
            let date = try XCTUnwrap(ReportDates.parseDay(day, timeZone: timeZone), "\(day) in \(zone)")
            var calendar = Calendar(identifier: .gregorian)
            calendar.timeZone = timeZone
            let parts = calendar.dateComponents([.year, .month, .day, .hour], from: date)
            XCTAssertEqual(String(format: "%04d-%02d-%02d", parts.year!, parts.month!, parts.day!), day)
            XCTAssertEqual(parts.hour, hour, "\(day) in \(zone)")
        }
    }

    /// Every range must hold exactly its own days, also on and after a day that starts at 01:00.
    func testRangesAroundADayWithoutAMidnight() throws {
        for (zone, first) in [("America/Santiago", "2026-08-20"), ("Asia/Beirut", "2026-03-12"),
                              ("Africa/Cairo", "2026-04-08"), ("America/Havana", "2026-02-22"), ("Europe/Berlin", "2026-03-12")] {
            let timeZone = try XCTUnwrap(TimeZone(identifier: zone))
            let calendar = RangeEngine.calendar(timezone: timeZone)
            var noon = try XCTUnwrap(ReportDates.parseDay(first, timeZone: timeZone)).addingTimeInterval(12 * 3600)
            var days: [String] = []
            for _ in 0..<34 {
                days.append(RangeEngine.dayString(noon, calendar: calendar))
                noon = try XCTUnwrap(calendar.date(byAdding: .day, value: 1, to: noon))
            }
            func included(_ spec: RangeSpec) throws -> [String] {
                try days.filter { day in
                    let start = try XCTUnwrap(HeatStrip.parseDay(day, calendar: calendar))
                    return spec.includes(dayStart: start, dayEnd: try XCTUnwrap(calendar.dayStart(1, from: start)), agent: "claude")
                }
            }
            for index in 14..<days.count {
                let now = try XCTUnwrap(ReportDates.parseDay(days[index], timeZone: timeZone)).addingTimeInterval(9 * 3600)
                let label = "\(zone) \(days[index])"
                func spec(_ range: TimeRange) -> RangeSpec {
                    RangeEngine.dateInterval(for: range, now: now, timezone: timeZone, quota: nil)
                }
                XCTAssertEqual(try included(spec(.today)), [days[index]], label)
                XCTAssertEqual(try included(spec(.days7)), Array(days[(index - 6)...index]), label)
                let monday = index - (calendar.component(.weekday, from: now) + 5) % 7
                XCTAssertEqual(RangeEngine.mondayOnOrBefore(now, calendar: calendar),
                               HeatStrip.parseDay(days[monday], calendar: calendar), label)
                XCTAssertEqual(try included(spec(.lastWeek)), Array(days[(monday - 7)..<monday]), label)
                XCTAssertEqual(HeatStrip.weekStarts(endingOn: now, weeks: 2, calendar: calendar),
                               [monday - 7, monday].compactMap { HeatStrip.parseDay(days[$0], calendar: calendar) }, label)
            }
        }
    }

    func testOtherTextIsNotADay() {
        for text in ["", "2026", "2026-02-31", "2026-13-01", "2026-00-10", "2026-10-22T08:00:00Z", "--", "a-b-c"] {
            XCTAssertNil(ReportDates.parseDay(text), text)
        }
    }
}
