import Foundation
import XCTest
import KanjoCore

/// iOS-side decode of a live `kanjo export --mobile` JSON.
/// `scripts/e2e-smoke.sh` sets `KANJO_E2E_MOBILE_JSON` (and `SIMCTL_CHILD_…` for the simulator).
final class MobileExportDecodeTests: XCTestCase {
    func testTodayUsesOnlyTheModelBilledThatDay() throws {
        let data = Data("""
        {
          "schema_version": 1,
          "generated_at": "2026-12-09T12:00:00Z",
          "timezone": "UTC",
          "currency": "USD",
          "cost_note": "",
          "totals": {"cost": 9, "tokens": {"total": 900}, "sessions": 1},
          "projects": [],
          "buckets": {
            "unattributed": {
              "cost": 9, "tokens": {"total": 900}, "sessions": 1,
              "sessions_detail": [
                {"agent": "codex", "started": "2026-12-08T12:00:00Z",
                 "ended": "2026-12-09T12:00:00Z", "cost": 9, "tokens": {"total": 900},
                 "models": ["previous", "current"]}
              ],
              "by_model_by_day": [
                {"day": "2026-12-08", "model": "previous", "agent": "codex",
                 "cost": 1, "tokens": {"total": 100}, "estimated": true},
                {"day": "2026-12-09", "model": "current", "agent": "codex",
                 "cost": 8, "tokens": {"total": 800}, "estimated": false}
              ]
            },
            "excluded": {"cost": 0, "tokens": {"total": 0}, "sessions": 0, "sessions_detail": []},
            "parse_failed": {"sessions": 0}
          }
        }
        """.utf8)
        let report = try ReportDecoder.decode(data)
        let now = try XCTUnwrap(ReportDates.parseTimestamp(report.generatedAt))
        let spec = RangeEngine.spec(.today, report: report, now: now)
        let filtered = RangeEngine.filtered(report, range: spec, fallbackAgentFor: { _ in "codex" })
        let models = ModelAggregation.aggregate(in: filtered)
        XCTAssertEqual(models.map(\.model), ["current"])
        XCTAssertEqual(models.first?.estimated, false)
        XCTAssertEqual(models.first?.tokens.total, 800)
        XCTAssertEqual(filtered.tokens, 800)
        XCTAssertEqual(filtered.cost, 8)
    }

    func testLiveMobileExportDecodes() throws {
        guard let path = ProcessInfo.processInfo.environment["KANJO_E2E_MOBILE_JSON"],
              !path.isEmpty else {
            throw XCTSkip("KANJO_E2E_MOBILE_JSON not set (e2e-smoke only)")
        }
        let data = try Data(contentsOf: URL(fileURLWithPath: path))
        let report = try ReportDecoder.decode(data)
        XCTAssertEqual(report.schemaVersion, 1)
        let sessions = report.projects.flatMap(\.sessionsDetail)
            + report.buckets.unattributed.sessionsDetail
            + report.buckets.excluded.sessionsDetail
        XCTAssertFalse(sessions.isEmpty)
        let session = try XCTUnwrap(sessions.first)
        // Slim mobile sessions omit id; decoder falls back to agent@started.
        XCTAssertEqual(session.id, "\(session.agent)@\(session.started)")
        XCTAssertGreaterThanOrEqual(session.tokens.total, 0)
        XCTAssertGreaterThan(report.totals.cost, 0)
    }
}
