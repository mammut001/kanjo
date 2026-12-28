import XCTest
@testable import KanjoCore

/// 小组件要把未归属 / 已排除两个桶算进去，并且与总览按天筛选的合计一致。
final class BucketDaysTests: KanjoTestCase {
    private func report(withModelDays: Bool) throws -> UsageReport {
        let rows = withModelDays ? """
        ,"by_model_by_day":[
          {"day":"2026-11-25","model":"m","agent":"codex","cost":3,"tokens":{"total":300},"estimated":false},
          {"day":"2026-11-26","model":"m","agent":"codex","cost":1,"tokens":{"total":100},"estimated":false}]
        """ : ""
        let json = """
        {"schema_version":1,"generated_at":"2026-11-26T18:00:00Z","timezone":"Asia/Tokyo","currency":"USD","cost_note":"",
         "totals":{"cost":0,"tokens":{"total":0},"sessions":0},
         "projects":[{"id":"p","name":"p","paths":[],"path_missing":false,"cost":2,"tokens":{"total":200},"sessions":1,
           "by_agent":[],"by_model":[],"by_branch":[],"sessions_detail":[],
           "by_day":[{"day":"2026-11-27","cost":2,"tokens":200,"by_agent":{"claude":2}}]}],
         "buckets":{
           "unattributed":{"cost":4,"credits":6,"tokens":{"total":400},"sessions":1\(rows),"sessions_detail":[
             {"id":"s1","agent":"codex","label":"Codex","started":"2026-11-25T14:00:00Z","ended":"2026-11-25T18:00:00Z",
              "models":[],"cost":4,"credits":6,"tokens":{"total":400},"share":1,"attribution":"none","subagents":0}]},
           "excluded":{"cost":5,"tokens":{"total":500},"sessions":1,"sessions_detail":[
             {"id":"s2","agent":"claude","label":"Claude","started":"2026-11-26T16:00:00Z","ended":"2026-11-26T17:00:00Z",
              "models":[],"cost":5,"tokens":{"total":500},"share":1,"attribution":"excluded","subagents":0}]},
           "parse_failed":{"sessions":0,"files":[]}}}
        """
        return try ReportDecoder.decode(Data(json.utf8))
    }

    func testWidgetDaysMatchTheOverviewForEachDay() throws {
        for withModelDays in [true, false] {
            let report = try report(withModelDays: withModelDays)
            let now = try XCTUnwrap(ReportDates.parseTimestamp(report.generatedAt))
            let calendar = RangeEngine.calendar(timezone: RangeEngine.timezone(of: report))
            let snapshot = WidgetSnapshot(report: report)
            XCTAssertEqual(snapshot.days.count, WidgetSnapshot.defaultDayCount)
            for day in snapshot.days {
                let start = try XCTUnwrap(HeatStrip.parseDay(day.day, calendar: calendar))
                let end = try XCTUnwrap(calendar.date(byAdding: .day, value: 1, to: start))
                let shown = RangeEngine.filtered(
                    report, range: RangeSpec(range: .custom, calendar: calendar, start: start, end: end),
                    fallbackAgentFor: RangeEngine.fallbackAgent(for:))
                XCTAssertEqual(day.cost, shown.cost, accuracy: 1e-9, "\(day.day) \(withModelDays)")
                XCTAssertEqual(day.tokens, shown.tokens, "\(day.day) \(withModelDays)")
                XCTAssertEqual(day.credits, shown.credits, accuracy: 1e-9, "\(day.day) \(withModelDays)")
            }
            // 今天：项目 $2 加已排除的 $5，都是 Claude。
            XCTAssertEqual(try XCTUnwrap(snapshot.todayCost(now: now)), 7, accuracy: 1e-9)
            let split = try XCTUnwrap(snapshot.todayAgentCosts(now: now))
            XCTAssertEqual(split.map(\.agent), ["claude"])
            XCTAssertEqual(split[0].cost, 7, accuracy: 1e-9)
        }
    }

    func testRecordedCreditsKeepTheirDay() throws {
        var bucket = try report(withModelDays: true).buckets.unattributed
        bucket.byModelByDay?[0].credits = 5
        bucket.byModelByDay?[1].credits = 1
        let calendar = RangeEngine.calendar(timezone: TimeZone(identifier: "Asia/Tokyo")!)
        let days = ["2026-11-25", "2026-11-26"].compactMap { HeatStrip.parseDay($0, calendar: calendar) }
        let usage = BucketDays.usage(of: [bucket], dayStarts: days, calendar: calendar)
        XCTAssertEqual(usage.mapValues(\.credits), ["2026-11-25": 5, "2026-11-26": 1])
    }

    func testYesterdayIsCountedWhateverTheDayCount() throws {
        let report = try report(withModelDays: false)
        let now = try XCTUnwrap(ReportDates.parseTimestamp(report.generatedAt)).addingTimeInterval(86400)
        let summary = WidgetSnapshot.dailyCosts(from: report, now: now, dayCount: 1)
        XCTAssertEqual(summary.days.count, 1)
        XCTAssertEqual(summary.yesterdayCost, 7, accuracy: 1e-9)
    }

    /// 智利 2026-09-06 没有零点，那天从 01:00 开始：前一天的用量只能算在前一天。
    func testADayWithoutAMidnightDoesNotCountTheDayBeforeTwice() throws {
        let zone = try XCTUnwrap(TimeZone(identifier: "America/Santiago"))
        let calendar = RangeEngine.calendar(timezone: zone)
        let today = calendar.startOfDay(for: try XCTUnwrap(ReportDates.parseTimestamp("2026-09-06T15:00:00Z")))
        let json = """
        {"cost":4,"credits":6,"tokens":{"total":400},"sessions":1,"sessions_detail":[
          {"id":"s1","agent":"codex","label":"Codex","started":"2026-09-05T14:00:00Z","ended":"2026-09-05T18:00:00Z",
           "models":[],"cost":4,"credits":6,"tokens":{"total":400},"share":1,"attribution":"none","subagents":0,
           "by_day":[{"day":"2026-09-05","cost":4,"credits":6,"tokens":400}]}]}
        """
        let bucket = try JSONDecoder().decode(SessionBucket.self, from: Data(json.utf8))
        let days = (0..<4).reversed().compactMap { calendar.date(byAdding: .day, value: -$0, to: today) }
        let usage = BucketDays.usage(of: [bucket], dayStarts: days, calendar: calendar)
        XCTAssertEqual(usage, ["2026-09-05": BucketDays.Usage(cost: 4, tokens: 400, credits: 6, costByAgent: ["codex": 4])])
    }
}
