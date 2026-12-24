import XCTest
@testable import KanjoCore

final class CustomRangeTests: KanjoTestCase {
    func testRoundTripAndOrder() throws {
        let r = try XCTUnwrap(CustomRange(first: "2026-06-30", last: "2026-01-01"))
        XCTAssertEqual(r.raw, "custom:2026-01-01..2026-06-30")
        XCTAssertEqual(CustomRange(raw: r.raw), r)
    }

    func testBadValuesFallBackToAll() throws {
        for raw in ["custom", "custom:", "custom:2026-02-30..2026-03-01", "custom:2026-1-1..2026-03-01", "custom:2026-01-01"] {
            XCTAssertNil(CustomRange(raw: raw), raw)
            XCTAssertEqual(RangeEngine.resolve(raw: raw, report: try RecapFixture.report(), now: Date()).range, .all, raw)
        }
    }

    func testBothEndsAreIncluded() throws {
        let report = try RecapFixture.report()
        let raw = "custom:2026-03-01..2026-03-02"
        let spec = RangeEngine.resolve(raw: raw, report: report, now: Date()).spec
        let filtered = RangeEngine.filtered(report, range: spec, fallbackAgentFor: RangeEngine.fallbackAgent)
        XCTAssertEqual(filtered.project("alpha")?.byDay.map(\.day), ["2026-03-01", "2026-03-02"])
    }

    /// 只改结束日期时，面板不能拿旧的计算结果来用。
    func testPanelDataDistinguishesEndDate() throws {
        let report = try RecapFixture.report()
        let data = try XCTUnwrap(PanelData.compute(report: report, rangeRaw: "custom:2026-03-01..2026-03-02", now: Date()))
        func spec(_ raw: String) -> RangeSpec { RangeEngine.resolve(raw: raw, report: report, now: Date()).spec }
        XCTAssertTrue(data.matches(report: report, spec: spec("custom:2026-03-01..2026-03-02")))
        XCTAssertFalse(data.matches(report: report, spec: spec("custom:2026-03-01..2026-03-03")))
    }

    func testCustomIsNotAFixedRange() {
        XCTAssertFalse(TimeRange.allCases.contains(.custom))
        XCTAssertEqual(TimeRange.allCases.count, 7)
    }
}

final class UsageRecapTests: KanjoTestCase {
    private func recap(_ options: RecapOptions, _ report: UsageReport? = nil) throws -> UsageRecap {
        try XCTUnwrap(UsageRecap.build(report: report ?? RecapFixture.report(), options: options))
    }

    func testYearTotalsLeaveOutOtherYears() throws {
        let r = try recap(RecapOptions(year: 2026))
        XCTAssertEqual(r.tokens, 1000 + 500 + 300 + 200)     // alpha 的 2025-12-31 不算
        XCTAssertEqual(r.cost, 20, accuracy: 1e-9)
        XCTAssertEqual(r.projectCount, 2)
        XCTAssertEqual(r.topProjects.map(\.name), ["Alpha Secret", "Beta Secret"])
        XCTAssertEqual(r.topProjects[0].share, 0.75, accuracy: 1e-9)
        XCTAssertEqual(r.breakdown?.total, 2000)
        XCTAssertEqual(r.breakdown?.cacheRead, 1600)
        XCTAssertEqual(r.cacheHitRate ?? 0, 1600.0 / 1800.0, accuracy: 1e-9)
        XCTAssertNil(r.recordsStart, "records began before January 1")
    }

    func testMonthsBusiestDayAndAgent() throws {
        let r = try recap(RecapOptions(year: 2026))
        XCTAssertEqual(r.barUnit, .month)
        XCTAssertEqual(r.bars.count, 12)
        XCTAssertEqual(r.bars[2], .init(start: "2026-03-01", tokens: 1500))
        XCTAssertEqual(r.bars[3].tokens, 500)
        XCTAssertEqual(r.bars.reduce(0) { $0 + $1.tokens }, r.tokens)
        XCTAssertEqual(r.busiestDay, .init(day: "2026-03-01", tokens: 1000, cost: 10))
        XCTAssertEqual(r.topAgent?.agent, "claude")
        XCTAssertEqual(r.topAgent?.share ?? 0, 0.85, accuracy: 1e-9)
    }

    func testExcludedProjectCountsNowhere() throws {
        let r = try recap(RecapOptions(year: 2026, excluded: ["alpha"]))
        XCTAssertEqual(r.tokens, 500)
        XCTAssertEqual(r.breakdown?.total, 500)
        XCTAssertEqual(r.bars.reduce(0) { $0 + $1.tokens }, 500)
        XCTAssertEqual(r.busiestDay?.day, "2026-04-10")
        XCTAssertEqual(r.topAgent?.agent, "codex")
        XCTAssertEqual(r.plan?.value ?? 0, 2, accuracy: 1e-9)   // 只剩未归属的 claude
        XCTAssertFalse(String(reflecting: r).contains("Alpha"))
        XCTAssertEqual(r.recordsStart, "2026-04-10", "start date must not reveal the excluded project")
    }

    func testUnassignedUsageCanBeLeftOut() throws {
        XCTAssertEqual(UsageRecap.unassignedTokens(report: try RecapFixture.report(), range: CustomRange(year: 2026)), 200)
        XCTAssertEqual(try recap(RecapOptions(year: 2026, includeUnassigned: false)).tokens, 1800)
    }

    func testMaskingLeavesNoNameIdOrPath() throws {
        for language in L10n.supportedLanguages {
            AppDefaults.store.set(language, forKey: SettingsKeys.appLanguage)
            let r = try recap(RecapOptions(year: 2026, maskNames: true))
            let dump = String(reflecting: r)
            for secret in ["Secret", "alpha", "beta", "github.com", "/Users/", "branch-x", "title-x"] {
                XCTAssertFalse(dump.contains(secret), "\(language): \(secret)")
            }
            XCTAssertTrue(r.topProjects[0].name.hasSuffix("A"), r.topProjects[0].name)
        }
    }

    func testMaskedNamesPastZ() {
        XCTAssertEqual([0, 25, 26, 51, 52].map(UsageRecap.maskedName),
                       ["Project A", "Project Z", "Project AA", "Project AZ", "Project BA"])
    }

    func testTopCountLimitsRowsNotTotals() throws {
        let r = try recap(RecapOptions(year: 2026, topCount: 1))
        XCTAssertEqual(r.topProjects.count, 1)
        XCTAssertEqual(r.otherProjects, 1)
        XCTAssertEqual(r.tokens, 2000)
        XCTAssertEqual(RecapOptions(year: 2026, topCount: 99).topCount, 10)
    }

    func testLateStartIsReported() throws {
        let r = try recap(RecapOptions(range: XCTUnwrap(CustomRange(first: "2025-01-01", last: "2026-12-31"))))
        XCTAssertEqual(r.recordsStart, "2025-12-31")
        XCTAssertEqual(r.covered, CustomRange(first: "2025-12-31", last: "2026-04-20"))
    }

    func testShortRangeUsesDays() throws {
        let r = try recap(RecapOptions(range: XCTUnwrap(CustomRange(first: "2026-03-01", last: "2026-03-05"))))
        XCTAssertEqual(r.barUnit, .day)
        XCTAssertEqual(r.bars.map(\.tokens), [1000, 500, 0, 0, 0])
        XCTAssertNil(r.plan, "the range does not reach the current billing cycle")
    }

    func testMissingDataIsOmitted() throws {
        var report = try RecapFixture.report()
        report.projects[0].byModelByDay = nil    // alpha 跨年，没有按天模型数据就拆不出 2026 的输入输出
        report.subscriptions = nil
        let r = try recap(RecapOptions(year: 2026), report)
        XCTAssertNil(r.breakdown)
        XCTAssertNil(r.cacheHitRate)
        XCTAssertNil(r.plan)
        XCTAssertNil(UsageRecap.build(report: report, options: RecapOptions(year: 2024)))
    }

    func testPlanUsesCurrentCycleOnly() throws {
        let plan = try XCTUnwrap(recap(RecapOptions(year: 2026)).plan)
        XCTAssertEqual(plan.fees, 5)
        XCTAssertEqual(plan.value, 17, accuracy: 1e-9)   // 3 月 1 日起的 claude：alpha 15 + 未归属 2
        XCTAssertEqual(plan.multiplier, 3.4, accuracy: 1e-9)
    }

    func testYears() throws {
        var report = try RecapFixture.report()
        XCTAssertEqual(UsageRecap.years(report: report), [2026, 2025])
        XCTAssertEqual(UsageRecap.defaultYear(report: report), 2026)
        report.generatedAt = "2026-01-05T12:00:00Z"
        XCTAssertEqual(UsageRecap.defaultYear(report: report), 2025)
    }

    func testHiddenProjectsStartUncheckedAndCanBeChecked() {
        var s = RecapSelection()
        XCTAssertEqual(s.effectiveExcluded(hidden: ["h"]), ["h"])
        s.set("h", included: true, hidden: ["h"])
        XCTAssertEqual(s.effectiveExcluded(hidden: ["h", "later"]), ["later"])
        s.set("h", included: false, hidden: ["h"])
        s.set("p", included: false, hidden: ["h"])
        XCTAssertEqual(s.effectiveExcluded(hidden: ["h"]), ["h", "p"])
        s.set("p", included: true, hidden: ["h"])
        XCTAssertEqual(s.effectiveExcluded(hidden: []), ["h"])
    }
}

private enum RecapFixture {
    /// alpha：2025-12-31 400、2026-03-01 1000、03-02 500（claude）；beta：04-10 300（codex）；未归属：04-10 200（claude）。
    static func report() throws -> UsageReport {
        func tokens(_ n: Int) -> String {
            "{\"input\": \(n / 10), \"output\": \(n / 20), \"cache_read\": \(n * 8 / 10), \"cache_write\": \(n / 20), \"thinking\": 0, \"total\": \(n)}"
        }
        func day(_ d: String, _ agent: String, _ n: Int) -> String {
            "{\"day\": \"\(d)\", \"cost\": \(Double(n) / 100), \"tokens\": \(n), \"by_agent\": {\"\(agent)\": \(Double(n) / 100)}, \"by_agent_tokens\": {\"\(agent)\": \(n)}}"
        }
        func modelDay(_ d: String, _ agent: String, _ n: Int) -> String {
            "{\"day\": \"\(d)\", \"model\": \"m\", \"agent\": \"\(agent)\", \"cost\": \(Double(n) / 100), \"tokens\": \(tokens(n)), \"estimated\": false}"
        }
        func session(_ agent: String, _ at: String, _ n: Int) -> String {
            """
            {"id": "s-\(at)", "agent": "\(agent)", "label": "\(agent)", "started": "\(at)T10:00:00Z", "ended": "\(at)T11:00:00Z",
             "cwd": "/Users/x/alpha", "branch": "branch-x", "title": "title-x",
             "cost": \(Double(n) / 100), "tokens": \(tokens(n)), "share": 1, "attribution": "files", "subagents": 0}
            """
        }
        func project(_ id: String, _ name: String, _ agent: String, _ days: [(String, Int)]) -> String {
            let sum = days.reduce(0) { $0 + $1.1 }
            return """
            {"id": "\(id)", "name": "\(name)", "remote": "github.com/x/\(id)", "paths": ["/Users/x/\(id)"],
             "cost": \(Double(sum) / 100), "tokens": \(tokens(sum)), "sessions": \(days.count),
             "first_active": "\(days[0].0)", "last_active": "\(days[days.count - 1].0)",
             "by_agent": [{"agent": "\(agent)", "label": "\(agent)", "cost": \(Double(sum) / 100), "tokens": \(tokens(sum)), "sessions": \(days.count)}],
             "by_model": [], "by_day": [\(days.map { day($0.0, agent, $0.1) }.joined(separator: ","))],
             "by_model_by_day": [\(days.map { modelDay($0.0, agent, $0.1) }.joined(separator: ","))],
             "sessions_detail": [\(days.map { session(agent, $0.0, $0.1) }.joined(separator: ","))]}
            """
        }
        let json = """
        {"schema_version": 1, "generated_at": "2026-04-20T12:00:00Z", "timezone": "UTC", "currency": "USD", "cost_note": "",
         "subscriptions": {"claude": {"plan": "pro", "plan_label": "Claude Pro", "monthly_price_usd": 5,
             "cycle_start": "2026-03-01T00:00:00Z", "cycle_end": "2026-05-01T00:00:00Z", "anchor_day": 1,
             "cycle_source": "manual", "extra_usage_enabled": false, "source": "manual"},
            "codex": {"plan": "x", "plan_label": "X", "monthly_price_usd": null,
             "cycle_start": "2026-03-01T00:00:00Z", "cycle_end": "2026-05-01T00:00:00Z", "anchor_day": 1,
             "cycle_source": "manual", "extra_usage_enabled": false, "source": "manual"}},
         "totals": {"cost": 24, "tokens": \(tokens(2400)), "sessions": 5},
         "projects": [\(project("alpha", "Alpha Secret", "claude", [("2025-12-31", 400), ("2026-03-01", 1000), ("2026-03-02", 500)])),
                      \(project("beta", "Beta Secret", "codex", [("2026-04-10", 300)]))],
         "buckets": {
            "unattributed": {"cost": 2, "tokens": \(tokens(200)), "sessions": 1, "first_active": "2026-04-10", "last_active": "2026-04-10",
                             "sessions_detail": [\(session("claude", "2026-04-10", 200))],
                             "by_model_by_day": [\(modelDay("2026-04-10", "claude", 200))]},
            "excluded": {"cost": 0, "tokens": \(tokens(0)), "sessions": 0, "sessions_detail": []},
            "parse_failed": {"sessions": 0, "files": []}}}
        """
        return try JSONDecoder().decode(UsageReport.self, from: Data(json.utf8))
    }
}
