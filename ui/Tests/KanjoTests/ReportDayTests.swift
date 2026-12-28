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

    func testOtherTextIsNotADay() {
        for text in ["", "2026", "2026-02-31", "2026-13-01", "2026-00-10", "2026-10-22T08:00:00Z", "--", "a-b-c"] {
            XCTAssertNil(ReportDates.parseDay(text), text)
        }
    }
}
