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

    func testMonthlyRenewalClampsAndRolls() throws {
        func next(_ day: Int, _ now: String) -> Date? {
            RenewalSchedule(day: day)?.next(onOrAfter: date(now).addingTimeInterval(3600), calendar: calendar)
        }
        XCTAssertEqual(next(27, "2026-12-27"), date("2026-12-27"), "a renewal today still counts as today")
        XCTAssertEqual(next(5, "2026-12-27"), date("2027-01-05"))
        XCTAssertEqual(next(31, "2027-02-10"), date("2027-02-28"))
        XCTAssertEqual(next(31, "2028-02-10"), date("2028-02-29"))
        XCTAssertNil(next(0, "2026-12-27"))
    }

    func testLongerPeriods() {
        func next(_ day: String, _ period: BillingPeriod, _ now: String) -> Date? {
            CustomSubscription(name: "x", price: 1, period: period, billingDay: day)
                .schedule?.next(onOrAfter: date(now), calendar: calendar)
        }
        XCTAssertEqual(next("2025-03-10", .yearly, "2026-12-27"), date("2027-03-10"))
        XCTAssertEqual(next("2026-12-20", .yearly, "2026-12-27"), date("2027-12-20"))
        XCTAssertEqual(next("2024-02-29", .yearly, "2027-01-01"), date("2027-02-28"))
        XCTAssertEqual(next("2026-11-30", .quarterly, "2026-12-27"), date("2027-02-28"))
        XCTAssertEqual(next("2026-08-15", .halfYearly, "2026-12-27"), date("2027-02-15"))
        XCTAssertNil(next("bad", .monthly, "2027-01-01"))
    }

    func testCurrenciesAreNeverAddedTogether() throws {
        let report = try report(["claude": sub("Claude Max 5x", price: 100, anchor: 10)])
        var book = SubscriptionBook()
        book.save(CustomSubscription(id: "n", name: "Netflix", price: 30, period: .monthly,
                                     billingDay: "2026-12-28", category: .video, currency: "USD"))
        book.save(CustomSubscription(id: "q", name: "QQ", price: 60, period: .quarterly,
                                     billingDay: "2026-11-28", category: .music, currency: "CNY"))
        book.save(CustomSubscription(id: "f", name: "Family", price: 500, period: .monthly,
                                     billingDay: "2026-12-28", currency: "CNY", excluded: true))
        let now = date("2026-12-27")
        let totals = SubscriptionLedger.totals(SubscriptionLedger.lines(report: report, book: book, now: now),
                                               report: report, now: now)
        XCTAssertEqual(totals.count, 3)
        XCTAssertEqual(totals.currencies.map(\.currency), ["USD", "CNY"], "the report currency leads")
        XCTAssertEqual(totals.currencies[0].monthly, 130, accuracy: 0.001)
        XCTAssertEqual(totals.currencies[0].dueThisMonth, 30, accuracy: 0.001)
        XCTAssertEqual(try XCTUnwrap(totals.currencies[0].paidShare), 100.0 / 130, accuracy: 0.001)
        XCTAssertEqual(totals.currencies[1].monthly, 20, accuracy: 0.001)
        XCTAssertNil(totals.currencies[1].paidShare, "the quarterly plan is not charged in December")
    }

    func testRemindersFireTheMorningBefore() throws {
        let report = try report([:])
        var book = SubscriptionBook()
        book.save(CustomSubscription(id: "a", name: "A", price: 5, period: .monthly, billingDay: "2026-12-28", reminder: true))
        book.save(CustomSubscription(id: "b", name: "B", price: 5, period: .yearly, billingDay: "2026-03-01", reminder: true))
        book.save(CustomSubscription(id: "c", name: "C", price: 5, period: .monthly, billingDay: "2026-12-28"))
        let now = date("2026-12-27").addingTimeInterval(10 * 3600)
        let lines = SubscriptionLedger.lines(report: report, book: book, now: now)
        let reminders = SubscriptionLedger.reminders(lines, timezone: utc, now: now)
        XCTAssertEqual(reminders.first?.id, "phone:a:2027-01-28", "9 o'clock on the 27th has already passed")
        let first = try XCTUnwrap(reminders.first?.fireAt)
        XCTAssertEqual([first.year, first.month, first.day, first.hour], [2027, 1, 27, 9])
        XCTAssertEqual(reminders.filter { $0.name == "B" }.map(\.id), ["phone:b:2027-03-01"])
        XCTAssertFalse(reminders.contains { $0.name == "C" })
        XCTAssertEqual(SubscriptionLedger.reminders(lines, timezone: utc, now: now, limit: 2).count, 2)
    }

    func testRemindersFollowTheChosenLeadTime() throws {
        let report = try report(["claude": sub("Claude Max 5x", price: 100, anchor: 20)])
        var book = SubscriptionBook()
        book.save(CustomSubscription(id: "y", name: "Y", price: 99, period: .yearly, billingDay: "2026-03-01",
                                     reminder: true, reminderDays: 7))
        // 读到不合理的天数时按 1 天算。
        book.save(CustomSubscription(id: "z", name: "Z", price: 5, period: .yearly, billingDay: "2026-06-10",
                                     reminder: true, reminderDays: 400))
        book.setOverride(SubscriptionOverride(reminder: true, reminderDays: 14), for: "claude")
        XCTAssertEqual(SubscriptionBook.parse(book.serialized()), book)

        let now = date("2027-01-10")
        let lines = SubscriptionLedger.lines(report: report, book: book, now: now)
        let reminders = SubscriptionLedger.reminders(lines, timezone: utc, now: now)
        func first(_ name: String) -> [Int?] {
            let item = reminders.first { $0.name == name }
            return [item?.daysLeft, item?.fireAt.year, item?.fireAt.month, item?.fireAt.day, item?.fireAt.hour]
        }
        XCTAssertEqual(first("Y"), [7, 2027, 2, 22, 9])
        XCTAssertEqual(first("Z"), [1, 2027, 6, 9, 9])
        XCTAssertEqual(first("Claude Max 5x"), [14, 2027, 2, 6, 9], "January 6 has already passed")

        // 编辑页显示的下一次通知和真正安排的是同一天。
        let schedule = try XCTUnwrap(RenewalSchedule(day: 20))
        XCTAssertEqual(SubscriptionLedger.nextReminder(for: schedule, days: 14, timezone: utc, now: now),
                       date("2027-02-06").addingTimeInterval(9 * 3600))
        XCTAssertEqual(SubscriptionLedger.nextReminder(for: schedule, days: 3, timezone: utc, now: now),
                       date("2027-01-17").addingTimeInterval(9 * 3600))
    }

    func testFreeTrial() throws {
        let report = try report([:])
        var book = SubscriptionBook()
        book.save(CustomSubscription(id: "t", name: "Video", price: 15, period: .monthly, billingDay: "2027-02-10",
                                     currency: "USD", reminder: true, trialEnds: "2027-02-10"))
        XCTAssertEqual(SubscriptionBook.parse(book.serialized()), book)

        // 到期日在一个多月后：中间不算续费，也不提醒。
        let now = date("2026-12-27")
        let lines = SubscriptionLedger.lines(report: report, book: book, now: now)
        XCTAssertEqual(lines.first?.nextRenewal, date("2027-02-10"))
        let totals = SubscriptionLedger.totals(lines, report: report, now: now)
        XCTAssertEqual([totals.trials, totals.count, totals.currencies.count], [1, 0, 0])
        let reminders = SubscriptionLedger.reminders(lines, timezone: utc, now: now)
        XCTAssertEqual(reminders.prefix(3).map(\.id),
                       ["phone:t:2027-02-10:trial2", "phone:t:2027-02-10:trial1", "phone:t:2027-03-10"])
        XCTAssertEqual(reminders.prefix(3).map(\.trialDaysLeft), [2, 1, nil])
        XCTAssertEqual(reminders.prefix(3).map(\.fireAt.day), [8, 9, 9])

        // 到期当天开始就是普通订阅。
        let ended = SubscriptionLedger.lines(report: report, book: book, now: date("2027-02-10"))
        XCTAssertNil(ended.first?.trialEnd)
        XCTAssertEqual(ended.first?.nextRenewal, date("2027-02-10"))
        XCTAssertEqual(SubscriptionLedger.totals(ended, report: report, now: date("2027-02-10")).count, 1)
    }

    func testMoneyTellsSimilarSymbolsApart() {
        XCTAssertEqual(SubscriptionLedger.money(1234.5, currency: "USD", language: "en"), "$1,234.50")
        XCTAssertEqual(SubscriptionLedger.money(21, currency: "CNY", language: "zh-Hans"), "¥21.00")
        XCTAssertEqual(SubscriptionLedger.money(1000, currency: "JPY", language: "zh-Hans"), "JP¥1,000")
        XCTAssertEqual(SubscriptionLedger.money(1000, currency: "JPY", language: "ja"), "¥1,000")
        XCTAssertEqual(SubscriptionLedger.money(9.9, currency: "CHF", language: "en"), "CHF 9.90")
    }

    /// 0.6.27 存下的数据没有分类、币种和提醒。
    func testReadsBooksSavedByTheFirstVersion() throws {
        let raw = """
        {"custom":[{"agent":"cursor","billingDay":"2026-03-10","id":"c","name":"Cursor","period":"yearly","price":192}],
         "overrides":{"claude":{"excluded":true}}}
        """
        let book = SubscriptionBook.parse(raw)
        XCTAssertEqual(book.custom.first?.resolvedCategory, .ai)
        XCTAssertNil(book.custom.first?.currency)
        XCTAssertEqual(book.overrides["claude"]?.excluded, true)

        let future = raw.replacingOccurrences(of: #""id":"c""#, with: #""id":"c","category":"pets""#)
        XCTAssertEqual(SubscriptionBook.parse(future).custom.first?.category, .other)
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

        let totals = SubscriptionLedger.totals(lines, report: report, now: now)
        XCTAssertEqual(totals.count, 4)
        XCTAssertEqual(totals.currencies[0].monthly, 140, accuracy: 0.001)
        XCTAssertEqual(totals.currencies[0].yearly, 1680, accuracy: 0.001)
        XCTAssertEqual(totals.currencies[0].dueThisMonth, 340, accuracy: 0.001, "the yearly plan is charged in full this month")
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
