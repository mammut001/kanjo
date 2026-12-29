import XCTest
@testable import KanjoCore

/// 未归属 / 已排除桶按 agent 拆开后要等于桶的合计；有按日数据时不按会话时长估算。
final class BucketAgentUsageTests: KanjoTestCase {
    /// 一个会话从 11-26 01:00 到 11-27 11:00（UTC），大部分用量在 26 日。
    private func report(withModelDays: Bool) throws -> UsageReport {
        let rows = withModelDays ? """
        ,"by_model_by_day":[
          {"day":"2026-11-26","model":"m","agent":"codex","cost":3.5,"tokens":{"total":350},"estimated":false},
          {"day":"2026-11-27","model":"m","agent":"codex","cost":0.5,"tokens":{"total":50},"estimated":false}]
        """ : ""
        let json = """
        {"schema_version":1,"generated_at":"2026-11-27T12:00:00Z","timezone":"UTC","currency":"USD","cost_note":"",
         "totals":{"cost":4,"credits":6,"tokens":{"total":400},"sessions":1},"projects":[],
         "subscriptions":{"codex":{"plan":"p","plan_label":"P","monthly_price_usd":1,"cycle_start":"2026-11-27T00:00:00Z",
           "cycle_end":"2026-12-27T00:00:00Z","cycle_source":"manual","extra_usage_enabled":false,"source":"manual"}},
         "buckets":{
           "unattributed":{"cost":4,"credits":6,"tokens":{"total":400},"sessions":1\(rows),"sessions_detail":[
             {"id":"s1","agent":"codex","label":"Codex","started":"2026-11-26T01:00:00Z","ended":"2026-11-27T11:00:00Z",
              "models":["m"],"cost":4,"credits":6,"tokens":{"total":400},"share":1,"attribution":"none","subagents":0}]},
           "excluded":{"cost":0,"tokens":{"total":0},"sessions":0,"sessions_detail":[]},
           "parse_failed":{"sessions":0,"files":[]}}}
        """
        return try ReportDecoder.decode(Data(json.utf8))
    }

    private let now = ReportDates.parseTimestamp("2026-11-27T12:00:00Z")!

    func testAgentRowsAddUpToTheTotal() throws {
        for withModelDays in [true, false] {
            let report = try report(withModelDays: withModelDays)
            for range in TimeRange.allCases {
                let filtered = RangeEngine.filtered(report, range: RangeEngine.spec(range, report: report, now: now),
                                                    fallbackAgentFor: RangeEngine.fallbackAgent(for:))
                let summary = AgentSummary.build(report: report, filtered: filtered, now: now)
                XCTAssertEqual(summary.rows.reduce(0) { $0 + $1.cost }, filtered.cost, accuracy: 1e-9, "\(range)")
                XCTAssertEqual(summary.rows.reduce(0) { $0 + $1.tokens }, filtered.tokens, "\(range)")
                XCTAssertEqual(summary.rows.reduce(0) { $0 + $1.credits }, filtered.credits, accuracy: 1e-9, "\(range)")
            }
        }
    }

    /// credits 也按记录的日期算，不分给当天没用过的 agent。
    func testCreditsUseTheRecordedDayAndAgent() throws {
        let project = """
        "projects":[
           {"id":"p","name":"p","cost":0,"credits":400,"tokens":{"total":0},"sessions":0,"sessions_detail":[],"by_model":[],
            "by_agent":[{"agent":"qoderwork","label":"QoderWork","cost":0,"credits":100,"tokens":{"total":0},"sessions":0},
                        {"agent":"workbuddy","label":"WorkBuddy","cost":0,"credits":300,"tokens":{"total":0},"sessions":0}],
            "by_day":[{"day":"2026-11-13","cost":0,"tokens":0,"credits":300},{"day":"2026-11-27","cost":0,"tokens":0,"credits":100}],
            "by_model_by_day":[
              {"day":"2026-11-13","model":"m","agent":"workbuddy","cost":0,"credits":300,"tokens":{"total":0},"estimated":false},
              {"day":"2026-11-27","model":"m","agent":"qoderwork","cost":0,"credits":100,"tokens":{"total":0},"estimated":false}]}],
        """
        let base = """
        {"schema_version":1,"generated_at":"2026-11-27T12:00:00Z","timezone":"UTC","currency":"USD","cost_note":"",
         "totals":{"cost":0,"credits":500,"tokens":{"total":0},"sessions":1},\(project)
         "buckets":{
           "unattributed":{"cost":0,"credits":100,"tokens":{"total":0},"sessions":1,"by_model_by_day":[
               {"day":"2026-11-26","model":"m","agent":"trae","cost":0,"credits":90,"tokens":{"total":0},"estimated":false},
               {"day":"2026-11-27","model":"m","agent":"trae","cost":0,"credits":10,"tokens":{"total":0},"estimated":false}],
             "sessions_detail":[
             {"id":"s1","agent":"trae","label":"Trae","started":"2026-11-26T12:00:00Z","ended":"2026-11-27T12:00:00Z",
              "models":["m"],"cost":0,"credits":100,"tokens":{"total":0},"share":1,"attribution":"none","subagents":0}]},
           "excluded":{"cost":0,"tokens":{"total":0},"sessions":0,"sessions_detail":[]},
           "parse_failed":{"sessions":0,"files":[]}}}
        """
        let report = try ReportDecoder.decode(Data(base.utf8))
        let filtered = RangeEngine.filtered(report, range: RangeEngine.spec(.today, report: report, now: now),
                                            fallbackAgentFor: RangeEngine.fallbackAgent(for:))
        XCTAssertEqual(filtered.credits, 110, accuracy: 1e-9)
        let rows = AgentSummary.build(report: report, filtered: filtered, now: now).rows.filter { $0.credits > 0 }
        XCTAssertEqual(Dictionary(uniqueKeysWithValues: rows.map { ($0.agent, $0.credits) }), ["qoderwork": 100, "trae": 10])
    }

    func testTodayAndSubscriptionUseTheRecordedDay() throws {
        let report = try report(withModelDays: true)
        let filtered = RangeEngine.filtered(report, range: RangeEngine.spec(.today, report: report, now: now),
                                            fallbackAgentFor: RangeEngine.fallbackAgent(for:))
        let row = try XCTUnwrap(AgentSummary.build(report: report, filtered: filtered, now: now).rows.first)
        XCTAssertEqual(row.label, "Codex CLI")
        XCTAssertEqual(row.cost, 0.5, accuracy: 1e-9)
        XCTAssertEqual(row.tokens, 50)
        XCTAssertEqual(try XCTUnwrap(SubscriptionValue.rows(of: report, now: now).first).usage, 0.5, accuracy: 1e-9)
    }
}
