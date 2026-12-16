import XCTest
@testable import KanjoCore

final class UsageQuotaBoardTests: KanjoTestCase {
    private func sampleReport() throws -> UsageReport {
        try ReportDecoder.decode(Data(contentsOf: DefaultPaths.sampleFixture))
    }

    func testBuildOrdersCardsAndStripsRedundantPlanBadges() throws {
        var report = try sampleReport()
        let now = try XCTUnwrap(ReportDates.parseTimestamp("2026-10-27T18:00:00Z"))
        report.quotaWindows = [
            "copilot": QuotaWindow(
                weeklyResetsAt: "2026-11-26T00:00:00Z",
                weeklyWindowHours: 720,
                weeklyUsedPercent: 100.0,
                weeklyUsed: 20000,
                weeklyLimit: 20000,
                weeklyUnit: "credits",
                source: "live"
            ),
            "codex": QuotaWindow(
                weeklyResetsAt: "2026-11-02T15:00:00Z",
                weeklyWindowHours: 168,
                weeklyUsedPercent: 31.0,
                fiveHourResetsAt: "2026-10-27T21:00:00Z",
                fiveHourWindowHours: 5,
                fiveHourUsedPercent: 10.0,
                source: "live"
            ),
            "claude": QuotaWindow(
                weeklyResetsAt: "2026-11-02T15:00:00Z",
                weeklyWindowHours: 168,
                weeklyUsedPercent: 0.0,
                fiveHourResetsAt: "2026-10-27T22:00:00Z",
                fiveHourWindowHours: 5,
                fiveHourUsedPercent: 0.0,
                source: "live",
                extraWindows: [
                    ExtraQuotaWindow(id: "claude-7d-fable", title: "7d · Fable", usedPercent: 0.0, resetsAt: "2026-11-02T15:00:00Z", windowHours: 168)
                ]
            ),
            "antigravity": QuotaWindow(
                weeklyResetsAt: "2026-11-01T12:00:00Z",
                weeklyWindowHours: 168,
                weeklyUsedPercent: 42.0,
                fiveHourResetsAt: "2026-10-27T22:24:00Z",
                fiveHourWindowHours: 5,
                fiveHourUsedPercent: 1.0,
                source: "live",
                extraWindows: [
                    ExtraQuotaWindow(id: "antigravity-3p-weekly", title: "Claude/GPT Weekly", usedPercent: 50.0, resetsAt: "2026-11-03T03:00:00Z", windowHours: 168),
                    ExtraQuotaWindow(id: "antigravity-3p-5h", title: "Claude/GPT 5h", usedPercent: 0.0, resetsAt: "2026-10-27T22:00:00Z", windowHours: 5)
                ]
            ),
        ]
        report.subscriptions?["antigravity"]?.planLabel = "Google AI Ultra"
        report.providerBalances = [
            ProviderBalance(provider: "deepseek", label: "DeepSeek", balance: 36.63, currency: "CNY", granted: 0, toppedUp: 36.63, fetchedAt: "2026-10-27T18:00:00Z", source: "live")
        ]

        let board = UsageQuotaBoard.build(report: report, now: now, language: "en")
        XCTAssertEqual(board.cards.map(\.agent), ["claude", "antigravity", "codex", "copilot"])
        XCTAssertEqual(board.cards[0].planBadge, "Max 5x")
        XCTAssertEqual(board.cards[1].planBadge, "AI Ultra")
        XCTAssertEqual(board.cards[2].planBadge, "Plus")
        XCTAssertEqual(board.cards[3].planBadge, "Pro")

        // Claude rows
        XCTAssertEqual(board.cards[0].rows.map(\.label), ["5h", "7d", "7d · Fable"])
        XCTAssertEqual(board.cards[0].rows[0].remainingPercent, 100)

        // Antigravity dual-pool ordering: Gemini 5h, Gemini 7d, Claude 5h, Claude 7d
        XCTAssertEqual(board.cards[1].rows.map(\.label), ["Gemini · 5h", "Gemini · 7d", "Claude · 5h", "Claude · 7d"])
        XCTAssertEqual(board.cards[1].rows[0].remainingPercent, 99)
        XCTAssertEqual(board.cards[1].rows[0].countdownText, "4h 24m")
        XCTAssertEqual(board.cards[1].rows[1].remainingPercent, 58)
        XCTAssertEqual(board.cards[1].rows[3].remainingPercent, 50)

        // Copilot AI Credits exhausted
        let copilotRow = try XCTUnwrap(board.cards[3].rows.first)
        XCTAssertEqual(copilotRow.label, "AI Credits")
        XCTAssertEqual(copilotRow.remainingPercent, 0)
        XCTAssertEqual(copilotRow.level, .critical)
        XCTAssertEqual(copilotRow.countText, "Left 0/20k")

        // Balances
        XCTAssertEqual(board.balances.count, 1)
        XCTAssertEqual(Fmt.balance(board.balances[0].balance, currency: board.balances[0].currency), "¥36.63")
    }

    func testDecodeProviderBalancesIsLossyPerEntry() throws {
        let json = """
        {
          "schema_version": 1,
          "generated_at": "2026-12-15T01:00:00Z",
          "currency": "USD",
          "cost_note": "",
          "provider_balances": [
            {"provider": "deepseek", "label": "DeepSeek", "balance": 36.63, "currency": "CNY", "fetched_at": "2026-12-15T01:00:00Z", "source": "live"},
            {"provider": "broken", "balance": "not-a-number"}
          ],
          "totals": {"cost": 0, "tokens": {"input": 0, "output": 0, "cache_read": 0, "cache_write": 0, "thinking": 0, "total": 0}, "sessions": 0},
          "projects": [],
          "buckets": {
            "unattributed": {"cost": 0, "tokens": {"input": 0, "output": 0, "cache_read": 0, "cache_write": 0, "thinking": 0, "total": 0}, "sessions": 0, "sessions_detail": []},
            "excluded": {"cost": 0, "tokens": {"input": 0, "output": 0, "cache_read": 0, "cache_write": 0, "thinking": 0, "total": 0}, "sessions": 0, "sessions_detail": []},
            "parse_failed": {"sessions": 0}
          }
        }
        """
        let report = try ReportDecoder.decode(Data(json.utf8))
        XCTAssertEqual(report.providerBalances?.count, 1)
        XCTAssertEqual(report.providerBalances?.first?.provider, "deepseek")
        XCTAssertEqual(report.providerBalances?.first?.balance, 36.63)
    }

    func testEndedWindowClearsRemainingPercent() throws {
        var report = try sampleReport()
        let past = "2026-10-20T00:00:00Z"
        let now = try XCTUnwrap(ReportDates.parseTimestamp("2026-10-27T18:00:00Z"))
        report.quotaWindows = [
            "codex": QuotaWindow(
                weeklyResetsAt: past,
                weeklyWindowHours: 168,
                weeklyUsedPercent: 40.0,
                fiveHourResetsAt: past,
                fiveHourWindowHours: 5,
                fiveHourUsedPercent: 20.0,
                source: "cache"
            )
        ]
        let board = UsageQuotaBoard.build(report: report, now: now, language: "en")
        XCTAssertEqual(board.cards.count, 1)
        XCTAssertTrue(board.cards[0].rows.allSatisfy { $0.isEnded && $0.remainingPercent == nil })
    }

    func testPrimaryRowPrefersActiveWeeklyThenAnyActiveWindow() {
        let weekly = UsageQuotaBarRow(id: "weekly", label: "7d", remainingPercent: 40, usedPercent: 60, countdownText: "2d 3h", level: .normal, isEnded: false)
        let fiveHour = UsageQuotaBarRow(id: "five_hour", label: "5h", remainingPercent: 90, usedPercent: 10, countdownText: "1h 2m", level: .normal, isEnded: false)
        let endedWeekly = UsageQuotaBarRow(id: "weekly", label: "7d", remainingPercent: nil, usedPercent: nil, countdownText: nil, level: .normal, isEnded: true)

        let both = UsageQuotaCard(agent: "claude", title: "Claude", planBadge: nil, rows: [fiveHour, weekly])
        XCTAssertEqual(both.primaryRow?.id, "weekly")

        let weeklyEnded = UsageQuotaCard(agent: "claude", title: "Claude", planBadge: nil, rows: [endedWeekly, fiveHour])
        XCTAssertEqual(weeklyEnded.primaryRow?.id, "five_hour")

        let allEnded = UsageQuotaCard(agent: "claude", title: "Claude", planBadge: nil, rows: [endedWeekly])
        XCTAssertEqual(allEnded.primaryRow?.isEnded, true)
    }

    func testOverallLevelAndLowRowCountFollowActiveWindows() {
        let healthy = UsageQuotaBarRow(id: "weekly", label: "7d", remainingPercent: 70, usedPercent: 30, countdownText: "2d", level: .normal, isEnded: false)
        let warning = UsageQuotaBarRow(id: "five_hour", label: "5h", remainingPercent: 15, usedPercent: 85, countdownText: "1h", level: .warning, isEnded: false)
        let critical = UsageQuotaBarRow(id: "weekly", label: "Credits", remainingPercent: 0, usedPercent: 100, countdownText: "9d", level: .critical, isEnded: false)
        let ended = UsageQuotaBarRow(id: "x", label: "x", remainingPercent: nil, usedPercent: nil, countdownText: nil, level: .critical, isEnded: true)

        let calm = UsageQuotaBoard(cards: [UsageQuotaCard(agent: "codex", title: "Codex", planBadge: nil, rows: [healthy, ended])], balances: [])
        XCTAssertEqual(calm.overallLevel, .normal)
        XCTAssertEqual(calm.lowRowCount, 0)

        let busy = UsageQuotaBoard(cards: [
            UsageQuotaCard(agent: "claude", title: "Claude", planBadge: nil, rows: [healthy, warning]),
            UsageQuotaCard(agent: "copilot", title: "Copilot", planBadge: nil, rows: [critical]),
        ], balances: [])
        XCTAssertEqual(busy.overallLevel, .critical)
        XCTAssertEqual(busy.lowRowCount, 2)
        XCTAssertEqual(busy.lowestRemainingRow?.card.agent, "copilot")

        XCTAssertEqual(UsageQuotaBoard(cards: [], balances: []).overallLevel, .normal)
    }
}
