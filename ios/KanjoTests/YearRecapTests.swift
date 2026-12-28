import XCTest
import KanjoCore
@testable import Kanjo

final class YearRecapTests: XCTestCase {
    /// 两个项目 + 未归属桶；alpha 有按天按模型数据，beta 没有。
    private func report() throws -> UsageReport {
        func tokens(_ i: Int, _ o: Int, _ r: Int, _ w: Int) -> String {
            #"{"input":\#(i),"output":\#(o),"cache_read":\#(r),"cache_write":\#(w),"total":\#(i + o + r + w)}"#
        }
        func project(_ name: String, total: String, days: String, rows: String) -> String {
            #"{"id":"\#(name)","name":"\#(name)","cost":0,"tokens":\#(total),"sessions":1,"by_agent":[],"by_model":[],"by_day":[\#(days)],"by_model_by_day":[\#(rows)],"sessions_detail":[]}"#
        }
        func day(_ d: String, _ cost: Double, _ t: Int) -> String {
            #"{"day":"\#(d)","cost":\#(cost),"tokens":\#(t),"by_agent":{"claude":\#(cost)},"by_agent_tokens":{"claude":\#(t)}}"#
        }
        func row(_ d: String, _ t: String) -> String {
            #"{"day":"\#(d)","model":"m","agent":"claude","cost":0,"tokens":\#(t),"estimated":false}"#
        }
        let alpha = project("alpha", total: tokens(20, 20, 140, 20),
                            days: day("2025-12-31", 1, 100) + "," + day("2026-03-02", 3, 100),
                            rows: row("2025-12-31", tokens(10, 10, 70, 10)) + "," + row("2026-03-02", tokens(10, 10, 70, 10)))
        let beta = project("beta", total: tokens(5, 5, 30, 10), days: day("2026-05-01", 2, 50), rows: "")
        let empty = #"{"cost":0,"tokens":\#(tokens(0, 0, 0, 0)),"sessions":0,"sessions_detail":[]}"#
        let json = """
        {"schema_version":1,"generated_at":"2026-12-01T00:00:00Z","timezone":"UTC","currency":"USD","cost_note":"",
         "totals":{"cost":6,"tokens":\(tokens(25, 25, 170, 30)),"sessions":2},
         "projects":[\(alpha),\(beta)],
         "buckets":{"unattributed":\(empty),"excluded":\(empty),"parse_failed":{"sessions":0}}}
        """
        return try JSONDecoder().decode(UsageReport.self, from: Data(json.utf8))
    }

    /// config 里排除的目录和未归属的用量合成一行，和 Mac 的年度回顾同一个总数。
    func testExcludedFoldersCountAsUnattributed() throws {
        var report = try report()
        func bucket(_ json: String) throws -> SessionBucket { try JSONDecoder().decode(SessionBucket.self, from: Data(json.utf8)) }
        func json(_ cost: Int, _ day: String) -> String {
            let tokens = #"{"input":\#(cost),"output":0,"cache_read":0,"cache_write":0,"total":\#(cost)}"#
            return #"{"cost":\#(cost),"tokens":\#(tokens),"sessions":1,"sessions_detail":[],"by_model_by_day":[{"day":"\#(day)","model":"m","agent":"codex","cost":\#(cost),"tokens":\#(tokens),"estimated":false}]}"#
        }
        report.buckets.unattributed = try bucket(json(10, "2026-04-01"))
        report.buckets.excluded = try bucket(json(20, "2026-04-02"))
        let entries = YearRecap.entries(report: report, from: "2026-01-01", to: "2026-12-01")
        XCTAssertEqual(entries.filter(\.isUnattributed).map(\.cost), [30])
        XCTAssertEqual(entries.count, 3)
        XCTAssertEqual(YearRecap.build(report: report, from: "2026-01-01", to: "2026-12-01").cost, 35, accuracy: 0.0001)
        XCTAssertEqual(YearRecap.build(report: report, from: "2026-01-01", to: "2026-12-01", includeUnattributed: false).cost,
                       5, accuracy: 0.0001)
    }

    func testYearTotalsStartDateAndBreakdown() throws {
        let recap = YearRecap.build(report: try report(), from: "2026-01-01", to: "2026-12-01")
        XCTAssertEqual(recap.tokens, 150)
        XCTAssertEqual(recap.cost, 5, accuracy: 0.0001)
        XCTAssertEqual(recap.firstDay, "2026-03-02")
        XCTAssertEqual(recap.months.first?.key, "2026-03")
        XCTAssertEqual(recap.months.count, 10)
        XCTAssertEqual(recap.busiestDay?.day, "2026-03-02")
        XCTAssertEqual(recap.topProjects.map(\.name), ["alpha", "beta"])
        XCTAssertEqual(recap.breakdown?.input, 15)
        XCTAssertEqual(recap.breakdown?.cacheRead, 100)
        XCTAssertEqual(recap.topAgent?.share ?? 0, 1, accuracy: 0.0001)
    }

    func testExcludedProjectLeavesEveryTotal() throws {
        let recap = YearRecap.build(report: try report(), from: "2026-01-01", to: "2026-12-01", excluded: ["alpha"])
        XCTAssertEqual(recap.tokens, 50)
        XCTAssertEqual(recap.cost, 2, accuracy: 0.0001)
        XCTAssertEqual(recap.projectCount, 1)
        XCTAssertEqual(recap.firstDay, "2026-05-01")
        XCTAssertEqual(recap.breakdown?.cacheWrite, 10)
    }

    /// beta 只取一部分日期又没有按天明细时，拆分整体省略，不做估算。
    func testBreakdownOmittedWhenItCannotBeSplit() throws {
        let base = try report()
        var trimmed = base
        trimmed.projects[1].byDay.append(DayCost(day: "2025-01-01", cost: 0, tokens: 1))
        let recap = YearRecap.build(report: trimmed, from: "2026-01-01", to: "2026-12-01")
        XCTAssertNil(recap.breakdown)
        XCTAssertNil(recap.cacheHitRate)
        XCTAssertEqual(recap.tokens, 150)
    }
}
