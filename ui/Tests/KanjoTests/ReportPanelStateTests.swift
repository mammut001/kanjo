import Foundation
import XCTest
@testable import KanjoCore

final class ReportPanelStateTests: KanjoTestCase {
    private func makeReport(
        generatedAt: String = "2026-11-18T10:00:00Z",
        antigravityAccounts: [AntigravityAccount]? = nil
    ) throws -> UsageReport {
        var report = try JSONDecoder().decode(UsageReport.self, from: Data("""
        {
            "schema_version": 1,
            "generated_at": "\(generatedAt)",
            "currency": "USD",
            "cost_note": "",
            "config": {"dominant_threshold": 0.8},
            "totals": {"cost": 10, "tokens": {"total": 100}, "sessions": 1},
            "projects": [],
            "buckets": {
                "unattributed": {"cost": 0, "tokens": {"total": 0}, "sessions": 0, "sessions_detail": []},
                "excluded": {"cost": 0, "tokens": {"total": 0}, "sessions": 0, "sessions_detail": []},
                "parse_failed": {"sessions": 0, "files": []}
            }
        }
        """.utf8))
        if let accounts = antigravityAccounts {
            report.antigravityAccounts = AntigravityAccounts(
                windowStart: "2026-11-01T00:00:00Z",
                windowKind: "month",
                current: accounts.first?.email,
                accounts: accounts,
                byDay: []
            )
        }
        return report
    }

    func testFallbackTimeRangeDoesNotChurnOnUnrelatedDefaultsChange() throws {
        // Report has no quota_windows and no subscriptions, so sinceReset and billingCycle fall back to .all.
        let report = try makeReport()
        let now = Date(timeIntervalSince1970: 1_763_460_000)

        for fallbackRange in [TimeRange.sinceReset.rawValue, TimeRange.billingCycle.rawValue] {
            let panelData = try XCTUnwrap(
                PanelData.compute(report: report, rangeRaw: fallbackRange, now: now)
            )
            XCTAssertEqual(panelData.rangeSpec.range, .all)
            XCTAssertEqual(panelData.requestedRangeRaw, fallbackRange)
            XCTAssertTrue(panelData.matchesRequestedRange(fallbackRange))

            var state = ReportPanelState(panelLanguage: "en")
            // Unrelated UserDefaults write with same stored timeRange and language -> must be ignored.
            let action = state.actionForDefaultsChange(
                newRangeRaw: fallbackRange,
                newLanguage: "en",
                currentPanelData: panelData
            )
            XCTAssertEqual(action, .ignore, "Expected no churn for fallback range \(fallbackRange)")

            // Genuine switch to another range still triggers prepare.
            let switchAction = state.actionForDefaultsChange(
                newRangeRaw: TimeRange.days7.rawValue,
                newLanguage: "en",
                currentPanelData: panelData
            )
            XCTAssertEqual(switchAction, .prepare(rangeRaw: TimeRange.days7.rawValue, clearCache: false))

            // Language change clears cache and prepares.
            let langAction = state.actionForDefaultsChange(
                newRangeRaw: fallbackRange,
                newLanguage: "zh-Hans",
                currentPanelData: panelData
            )
            XCTAssertEqual(langAction, .prepare(rangeRaw: fallbackRange, clearCache: true))
            XCTAssertEqual(state.panelLanguage, "zh-Hans")
        }
    }

    func testUnrelatedDefaultsChangeIgnoredWhileSameRangePending() throws {
        let report = try makeReport()
        var state = ReportPanelState(panelLanguage: "en")
        state.pendingReport = PendingReportPayload(report: report, isStale: false, staleAt: nil)
        state.inFlightRangeRaw = TimeRange.sinceReset.rawValue

        let ignored = state.actionForDefaultsChange(
            newRangeRaw: TimeRange.sinceReset.rawValue,
            newLanguage: "en",
            currentPanelData: nil
        )
        XCTAssertEqual(ignored, .ignore)

        let changed = state.actionForDefaultsChange(
            newRangeRaw: TimeRange.days30.rawValue,
            newLanguage: "en",
            currentPanelData: nil
        )
        XCTAssertEqual(changed, .prepare(rangeRaw: TimeRange.days30.rawValue, clearCache: false))
    }

    func testCommitPendingReportReconcilesPendingAntigravityAccountPlans() throws {
        let report = try makeReport(antigravityAccounts: [
            AntigravityAccount(
                email: "alice@example.com",
                tokens: 100,
                costUsd: 1.0,
                messages: 1,
                plan: AntigravityAccountPlan(plan: "google_ai_pro", planLabel: "Google AI Pro", monthlyPriceUsd: 19.99)
            ),
            AntigravityAccount(
                email: "bob@example.com",
                tokens: 200,
                costUsd: 2.0,
                messages: 2,
                plan: AntigravityAccountPlan(plan: "google_ai_ultra", planLabel: "Google AI Ultra", monthlyPriceUsd: 249.99)
            ),
            AntigravityAccount(
                email: "carol@example.com",
                tokens: 50,
                costUsd: 0.5,
                messages: 1,
                plan: nil
            ),
        ])

        var state = ReportPanelState(panelLanguage: "en")
        state.pendingReport = PendingReportPayload(report: report, isStale: false, staleAt: nil)
        state.inFlightRangeRaw = TimeRange.days7.rawValue

        var pendingPlans: [String: String] = [
            "alice@example.com": "google_ai_pro",   // matches report, not busy -> should reconcile & clear
            "bob@example.com": "google_ai_ultra",   // matches report, but busy -> must remain pending
            "carol@example.com": "google_ai_pro",   // not yet reflected in report -> must remain pending
        ]

        state.commitReport(
            report,
            pendingAccountPlans: &pendingPlans,
            busyEmails: ["bob@example.com"]
        )

        XCTAssertNil(state.pendingReport)
        XCTAssertNil(state.inFlightRangeRaw)
        XCTAssertNil(pendingPlans["alice@example.com"], "Reconciled account plan should be cleared")
        XCTAssertEqual(pendingPlans["bob@example.com"], "google_ai_ultra", "Busy account must stay pending")
        XCTAssertEqual(pendingPlans["carol@example.com"], "google_ai_pro", "Unreflected account must stay pending")
    }

    func testCommitReportClearsPendingNoneWhenAntigravityAccountsBecomesNil() throws {
        let report = try makeReport(antigravityAccounts: nil)

        var state = ReportPanelState(panelLanguage: "en")
        state.pendingReport = PendingReportPayload(report: report, isStale: false, staleAt: nil)
        state.inFlightRangeRaw = TimeRange.days7.rawValue

        var pendingPlans: [String: String] = [
            "ghost@example.com": "",
            "pending@example.com": "google_ai_pro",
        ]

        state.commitReport(
            report,
            pendingAccountPlans: &pendingPlans,
            busyEmails: []
        )

        XCTAssertNil(pendingPlans["ghost@example.com"], "Cleared config-only account should drop from pending when antigravity_accounts is nil")
        XCTAssertEqual(pendingPlans["pending@example.com"], "google_ai_pro")
    }
}
