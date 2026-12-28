import XCTest
@testable import KanjoCore

final class SubscriptionBookTests: KanjoTestCase {
    private let utc = TimeZone(identifier: "UTC")!
    private var calendar: Calendar { RangeEngine.calendar(timezone: utc) }

    private func date(_ day: String) -> Date { ReportDates.parseTimestamp(day + "T00:00:00Z")! }

    private func sub(_ label: String, price: Double?, anchor: Int?) -> Subscription {
        Subscription(plan: "p", planLabel: label, monthlyPriceUsd: price,
                     cycleStart: "2026-12-01T00:00:00Z", cycleEnd: "2027-01-01T00:00:00Z", anchorDay: anchor,
                     cycleSource: anchor == nil ? "rolling_30d" : "subscription_date",
                     extraUsageEnabled: false, source: "detected")
    }

    private func report(_ subs: [String: Subscription]) throws -> UsageReport {
        let zero = #"{"input":0,"output":0,"cache_read":0,"cache_write":0,"total":0}"#
        let bucket = #"{"cost":0,"tokens":\#(zero),"sessions":0,"sessions_detail":[]}"#
        let json = """
        {"schema_version":1,"generated_at":"2026-12-01T00:00:00Z","timezone":"UTC","currency":"USD","cost_note":"",
         "totals":{"cost":0,"tokens":\(zero),"sessions":0},"projects":[],
         "buckets":{"unattributed":\(bucket),"excluded":\(bucket),"parse_failed":{"sessions":0}}}
        """
        var out = try JSONDecoder().decode(UsageReport.self, from: Data(json.utf8))
        out.subscriptions = subs
        return out
    }

    func testMonthlyRenewalClampsAndRolls() {
        func next(_ day: Int, _ now: String) -> Date? {
            SubscriptionLedger.nextRenewal(day: day, month: nil, now: date(now).addingTimeInterval(3600), calendar: calendar)
        }
        XCTAssertEqual(next(27, "2026-12-27"), date("2026-12-27"), "a renewal today still counts as today")
        XCTAssertEqual(next(5, "2026-12-27"), date("2027-01-05"))
        XCTAssertEqual(next(31, "2027-02-10"), date("2027-02-28"))
        XCTAssertEqual(next(31, "2028-02-10"), date("2028-02-29"))
        XCTAssertNil(next(0, "2026-12-27"))
    }

    func testYearlyRenewal() {
        func next(_ day: String, _ now: String) -> Date? {
            let item = CustomSubscription(name: "x", price: 1, period: .yearly, billingDay: day)
            return SubscriptionLedger.nextRenewal(of: item, now: date(now), calendar: calendar)
        }
        XCTAssertEqual(next("2025-03-10", "2026-12-27"), date("2027-03-10"))
        XCTAssertEqual(next("2024-02-29", "2027-01-01"), date("2027-02-28"))
        XCTAssertNil(next("bad", "2027-01-01"))
    }

    func testLinesAndTotals() throws {
        let report = try report([
            "claude": sub("Claude Max 5x", price: 100, anchor: 29),
            "codex": sub("ChatGPT Plus", price: 20, anchor: nil),
            "grok": sub("X Premium+", price: nil, anchor: nil),
            "copilot": sub("Copilot Business", price: 19, anchor: 28),
        ])
        var book = SubscriptionBook()
        book.setOverride(SubscriptionOverride(excluded: true), for: "copilot")
        book.save(CustomSubscription(id: "c", name: "Cursor", price: 240, period: .yearly, billingDay: "2026-12-30"))
        let now = date("2026-12-27")

        let lines = SubscriptionLedger.lines(report: report, book: book, now: now)
        XCTAssertEqual(lines.map(\.name), ["Copilot Business", "Claude Max 5x", "Cursor", "ChatGPT Plus", "X Premium+"])

        let totals = SubscriptionLedger.totals(lines, timezone: utc, now: now)
        XCTAssertEqual(totals.count, 4)
        XCTAssertEqual(totals.monthly, 140, accuracy: 0.001)
        XCTAssertEqual(totals.yearly, 1680, accuracy: 0.001)
        XCTAssertEqual(totals.dueThisMonth, 340, accuracy: 0.001, "the yearly plan is charged in full this month")
        XCTAssertEqual(totals.missingPrice, 1)
        XCTAssertEqual(totals.missingDate, 2)
    }

    func testOverridesReplaceMacValuesAndCanBeCleared() throws {
        let report = try report(["codex": sub("ChatGPT Plus", price: 20, anchor: nil)])
        var book = SubscriptionBook()
        book.setOverride(SubscriptionOverride(monthlyPrice: 25, renewalDay: 3), for: "codex")
        let line = try XCTUnwrap(SubscriptionLedger.lines(report: report, book: book, now: date("2026-12-27")).first)
        XCTAssertEqual(line.price, 25)
        XCTAssertEqual(line.nextRenewal, date("2027-01-03"))
        XCTAssertEqual(book.applyingPrices(to: report).subscriptions?["codex"]?.monthlyPriceUsd, 25)

        book.setOverride(SubscriptionOverride(), for: "codex")
        XCTAssertTrue(book.overrides.isEmpty)
    }

    func testBookRoundTripAndDamagedData() {
        var book = SubscriptionBook()
        book.save(CustomSubscription(id: "a", name: "A", price: 5, period: .monthly, billingDay: "2026-12-01"))
        book.save(CustomSubscription(id: "a", name: "B", price: 6, period: .monthly, billingDay: "2026-12-01"))
        XCTAssertEqual(book.custom.map(\.name), ["B"])
        XCTAssertEqual(SubscriptionBook.parse(book.serialized()), book)
        XCTAssertEqual(SubscriptionBook.parse("{oops"), SubscriptionBook())
    }

    func testPriceInput() {
        XCTAssertEqual(SubscriptionLedger.parsePrice(" 19,99 "), 19.99)
        XCTAssertEqual(SubscriptionLedger.parsePrice("20"), 20)
        XCTAssertNil(SubscriptionLedger.parsePrice(""))
        XCTAssertNil(SubscriptionLedger.parsePrice("-1"))
        XCTAssertNil(SubscriptionLedger.parsePrice("nan"))
        XCTAssertEqual(SubscriptionLedger.priceText(100), "100")
        XCTAssertEqual(SubscriptionLedger.priceText(19.99), "19.99")
    }
}
