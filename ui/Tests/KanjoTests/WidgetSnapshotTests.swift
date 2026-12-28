import XCTest
@testable import KanjoCore

/// 小组件瘦身快照：按日花费、跨天、过期、默认 agent、编解码。
/// 期望值都从输入和日历推出来，不写死未推导的金额。
final class WidgetSnapshotTests: KanjoTestCase {
    private func iso(_ date: Date) -> String {
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime]
        formatter.timeZone = TimeZone(secondsFromGMT: 0)
        return formatter.string(from: date)
    }

    private func day(_ key: String, _ cost: Double) -> DayCost {
        DayCost(day: key, cost: cost, tokens: 0)
    }

    private func project(id: String, days: [DayCost]) -> Project {
        let cost = days.reduce(0.0) { partial, entry in
            partial + (entry.cost.isFinite ? entry.cost : 0)
        }
        return Project(
            id: id,
            name: "Project \(id)",
            remote: nil,
            paths: [],
            pathMissing: false,
            cost: cost,
            tokens: Tokens(),
            sessions: 0,
            byAgent: [],
            byModel: [],
            byDay: days,
            byBranch: [],
            sessionsDetail: []
        )
    }

    private func key(_ offset: Int, from now: Date, calendar: Calendar) -> String {
        let start = calendar.startOfDay(for: now)
        let date = calendar.date(byAdding: .day, value: offset, to: start)!
        return RangeEngine.dayString(date, calendar: calendar)
    }

    private func fiveHourWindow(reset: Date, percent: Double, source: String) -> QuotaWindow {
        QuotaWindow(
            weeklyResetsAt: iso(reset.addingTimeInterval(7 * 86400)),
            weeklyWindowHours: 168,
            weeklyUsedPercent: nil,
            fiveHourResetsAt: iso(reset),
            fiveHourWindowHours: 5,
            fiveHourUsedPercent: percent,
            source: source
        )
    }

    private func decodeReport(
        projects: [Project],
        generatedAt: String,
        timezone: String?,
        quota: [String: QuotaWindow]?
    ) throws -> UsageReport {
        let projectsJSON = try String(decoding: JSONEncoder().encode(projects), as: UTF8.self)
        let quotaJSON: String
        if let quota {
            quotaJSON = try String(decoding: JSONEncoder().encode(quota), as: UTF8.self)
        } else {
            quotaJSON = "null"
        }
        let timezoneJSON = timezone.map { "\"\($0)\"" } ?? "null"
        let json = """
        {"schema_version":1,"generated_at":"\(generatedAt)","timezone":\(timezoneJSON),"currency":"USD","cost_note":"","totals":{"cost":0,"tokens":{"total":0},"sessions":0},"projects":\(projectsJSON),"quota_windows":\(quotaJSON),"buckets":{"unattributed":{"cost":0,"tokens":{"total":0},"sessions":0,"sessions_detail":[]},"excluded":{"cost":0,"tokens":{"total":0},"sessions":0,"sessions_detail":[]},"parse_failed":{"sessions":0,"files":[]}}}
        """
        return try JSONDecoder().decode(UsageReport.self, from: Data(json.utf8))
    }

    func testDailyCostSumsProjectsFillsMissingDaysAndOrdersOldestFirst() {
        let timeZone = TimeZone(identifier: "UTC")!
        let calendar = RangeEngine.calendar(timezone: timeZone)
        let now = calendar.date(from: DateComponents(year: 2026, month: 11, day: 27, hour: 12))!
        let todayPartA = 1.5
        let todayPartB = 2.5
        let yesterdayCost = 0.75
        let olderCost = 4.0
        let dayCount = 4
        let projectA = project(id: "a", days: [
            day(key(0, from: now, calendar: calendar), todayPartA),
            day(key(-1, from: now, calendar: calendar), yesterdayCost),
            day(key(-3, from: now, calendar: calendar), olderCost),
        ])
        let projectB = project(id: "b", days: [
            day(key(0, from: now, calendar: calendar), todayPartB),
        ])
        let projects = [projectA, projectB]
        let summary = WidgetSnapshot.dailyCosts(
            projects: projects,
            timezoneIdentifier: "UTC",
            now: now,
            dayCount: dayCount
        )

        let offsets = (0..<dayCount).map { -(dayCount - 1 - $0) }
        let expectedKeys = offsets.map { key($0, from: now, calendar: calendar) }
        let expectedCosts = expectedKeys.map { dayKey in
            projects.flatMap(\.byDay).filter { $0.day == dayKey }.reduce(0.0) { $0 + $1.cost }
        }
        XCTAssertEqual(summary.days.map(\.day), expectedKeys)
        XCTAssertEqual(summary.days.map(\.cost), expectedCosts)
        XCTAssertEqual(summary.todayCost, todayPartA + todayPartB, accuracy: 1e-9)
        XCTAssertEqual(summary.yesterdayCost, yesterdayCost, accuracy: 1e-9)
        XCTAssertEqual(summary.days.first { $0.day == key(-2, from: now, calendar: calendar) }?.cost, 0)
        XCTAssertEqual(summary.days.last?.day, key(0, from: now, calendar: calendar))

        let stored = WidgetSnapshot(
            generatedAt: iso(now),
            timezone: "UTC",
            days: [WidgetDayCost(day: key(0, from: now, calendar: calendar), cost: todayPartA + todayPartB)]
        )
        let recent = stored.recentDays(count: 3, now: now)
        XCTAssertEqual(recent.map(\.day), [-2, -1, 0].map { key($0, from: now, calendar: calendar) })
        XCTAssertEqual(recent.map(\.cost), [0, 0, todayPartA + todayPartB])

        let current = WidgetSnapshot.dailyCosts(projects: projects, timezoneIdentifier: nil, now: now, dayCount: dayCount)
        let explicitCurrent = WidgetSnapshot.dailyCosts(projects: projects, timezone: .current, now: now, dayCount: dayCount)
        XCTAssertEqual(current, explicitCurrent)
        let unknownZone = WidgetSnapshot.dailyCosts(projects: projects, timezoneIdentifier: "Not/AZone", now: now, dayCount: dayCount)
        XCTAssertEqual(unknownZone, explicitCurrent)
    }

    func testDailyCostTimezoneBoundaryShanghaiVersusUTC() throws {
        let shanghai = TimeZone(identifier: "Asia/Shanghai")!
        let utc = TimeZone(identifier: "UTC")!
        let shanghaiCalendar = RangeEngine.calendar(timezone: shanghai)
        let now = shanghaiCalendar.date(from: DateComponents(year: 2026, month: 11, day: 27, hour: 0, minute: 30))!
        let shanghaiKey = RangeEngine.dayString(now, calendar: shanghaiCalendar)
        let utcKey = RangeEngine.dayString(now, calendar: RangeEngine.calendar(timezone: utc))
        XCTAssertNotEqual(shanghaiKey, utcKey)

        let amount = 6.5
        let projects = [project(id: "a", days: [day(shanghaiKey, amount)])]
        let dayCount = 3
        let inShanghai = WidgetSnapshot.dailyCosts(
            projects: projects,
            timezoneIdentifier: "Asia/Shanghai",
            now: now,
            dayCount: dayCount
        )
        let inUTC = WidgetSnapshot.dailyCosts(
            projects: projects,
            timezoneIdentifier: "UTC",
            now: now,
            dayCount: dayCount
        )

        XCTAssertEqual(inShanghai.todayCost, amount, accuracy: 1e-9)
        XCTAssertEqual(inShanghai.yesterdayCost, 0, accuracy: 1e-9)
        XCTAssertEqual(inShanghai.days.last?.day, shanghaiKey)
        XCTAssertEqual(try XCTUnwrap(inShanghai.days.last).cost, amount, accuracy: 1e-9)
        XCTAssertEqual(inUTC.todayCost, 0, accuracy: 1e-9)
        XCTAssertEqual(inUTC.days.last?.day, utcKey)
        XCTAssertFalse(inUTC.days.contains { $0.day == shanghaiKey })
        XCTAssertEqual(inUTC.days.map(\.cost), Array(repeating: 0, count: dayCount))
    }

    func testTodayIsUnknownWhenSnapshotIsFromThePreviousLocalDay() throws {
        let timeZone = TimeZone(identifier: "Asia/Shanghai")!
        let calendar = RangeEngine.calendar(timezone: timeZone)
        let now = calendar.date(from: DateComponents(year: 2026, month: 11, day: 28, hour: 9))!
        let yesterday = calendar.date(byAdding: .day, value: -1, to: now)!
        let todayKey = key(0, from: now, calendar: calendar)
        let staleToday = WidgetSnapshot(
            generatedAt: iso(yesterday),
            timezone: timeZone.identifier,
            days: [WidgetDayCost(day: todayKey, cost: 9)]
        )
        XCTAssertFalse(staleToday.isTodayKnown(now: now))
        XCTAssertNil(staleToday.todayCost(now: now))

        let earlierToday = calendar.date(from: DateComponents(year: 2026, month: 11, day: 28, hour: 1))!
        let known = WidgetSnapshot(
            generatedAt: iso(earlierToday),
            timezone: timeZone.identifier,
            days: [WidgetDayCost(day: todayKey, cost: 9)]
        )
        XCTAssertTrue(known.isTodayKnown(now: now))
        XCTAssertEqual(try XCTUnwrap(known.todayCost(now: now)), 9, accuracy: 1e-9)

        let utc = TimeZone(identifier: "UTC")!
        let generated = RangeEngine.calendar(timezone: utc).date(
            from: DateComponents(year: 2026, month: 11, day: 27, hour: 16, minute: 30)
        )!
        let sameInstantInShanghai = calendar.date(
            from: DateComponents(year: 2026, month: 11, day: 28, hour: 0, minute: 30)
        )!
        XCTAssertEqual(generated.timeIntervalSince(sameInstantInShanghai), 0, accuracy: 1)
        let laterThatShanghaiDay = calendar.date(from: DateComponents(year: 2026, month: 11, day: 28, hour: 10))!
        XCTAssertTrue(WidgetSnapshot.isTodayKnown(generatedAt: iso(generated), timezone: timeZone, now: laterThatShanghaiDay))
        XCTAssertFalse(WidgetSnapshot.isTodayKnown(generatedAt: iso(generated), timezone: utc, now: laterThatShanghaiDay))
        XCTAssertFalse(WidgetSnapshot.isTodayKnown(generatedAt: "not-a-timestamp", timezone: timeZone, now: now))
    }

    func testStaleThresholdIsJustOverTwoHours() {
        let now = Date(timeIntervalSince1970: 1_763_000_000)
        let threshold = WidgetSnapshot.staleThreshold
        XCTAssertEqual(threshold, 2 * 3600)
        XCTAssertFalse(WidgetSnapshot.isStale(generatedAt: iso(now.addingTimeInterval(-threshold)), now: now))
        XCTAssertFalse(WidgetSnapshot.isStale(generatedAt: iso(now.addingTimeInterval(-(threshold - 1))), now: now))
        XCTAssertTrue(WidgetSnapshot.isStale(generatedAt: iso(now.addingTimeInterval(-(threshold + 1))), now: now))
        XCTAssertTrue(WidgetSnapshot.isStale(generatedAt: "not-a-timestamp", now: now))
    }

    /// 期望顺序只从 `quotaAgentPriority` 和字母序推出来，不看窗口起点或来源。
    private func expectedQuotaAgents(_ agents: some Sequence<String>) -> [String] {
        let present = Set(agents)
        let pinned = WidgetSnapshot.quotaAgentPriority.filter { present.contains($0) }
        let rest = present.subtracting(pinned).sorted()
        return pinned + rest
    }

    func testQuotaAgentsFollowFixedPriorityAndSkipAgentsWithoutData() {
        let now = Date(timeIntervalSince1970: 1_763_000_000)
        // Codex 的 5 小时窗口比 Claude 更晚开始（3 小时后重置 vs 1 小时 20 分）。
        // 旧的“最新窗口起点”会选中 Codex；固定优先级不能跟着窗口时间走。
        let claudeReset = now.addingTimeInterval(80 * 60)
        let codexReset = now.addingTimeInterval(3 * 3600)
        let windowHours = 5.0
        XCTAssertGreaterThan(codexReset, claudeReset)
        XCTAssertGreaterThan(
            codexReset.addingTimeInterval(-windowHours * 3600),
            claudeReset.addingTimeInterval(-windowHours * 3600)
        )
        // zeta 的窗口最晚开始，旧启发式会把它排到最前。
        let zetaReset = now.addingTimeInterval(48 * 3600)
        XCTAssertGreaterThan(zetaReset, codexReset)

        let claude = fiveHourWindow(reset: claudeReset, percent: 20, source: "cache")
        let codex = fiveHourWindow(reset: codexReset, percent: 80, source: "live")
        let antigravity = fiveHourWindow(reset: now.addingTimeInterval(30 * 60), percent: 10, source: "manual")
        let copilot = fiveHourWindow(reset: now.addingTimeInterval(-60), percent: 99, source: "live")
        let beta = fiveHourWindow(reset: now.addingTimeInterval(10 * 3600), percent: 5, source: "live")
        let zeta = fiveHourWindow(reset: zetaReset, percent: 1, source: "manual")
        let grok = QuotaWindow(
            weeklyResetsAt: iso(now.addingTimeInterval(86400)),
            weeklyUsedPercent: nil,
            source: "manual"
        )
        XCTAssertFalse(WidgetSnapshot.hasQuotaData(grok))
        XCTAssertTrue(WidgetSnapshot.hasQuotaData(claude))
        XCTAssertTrue(WidgetSnapshot.hasQuotaData(copilot))

        let windows = [
            "zeta": zeta,
            "copilot": copilot,
            "beta": beta,
            "grok": grok,
            "antigravity": antigravity,
            "codex": codex,
            "claude": claude,
        ]
        let withData = windows.keys.filter { WidgetSnapshot.hasQuotaData(windows[$0]) }
        let expected = expectedQuotaAgents(withData)
        XCTAssertEqual(WidgetSnapshot.quotaAgentPriority, ["claude", "codex", "antigravity"])
        XCTAssertEqual(WidgetSnapshot.quotaAgents(in: windows, now: now), expected)
        XCTAssertEqual(WidgetSnapshot.defaultQuotaAgent(in: windows, now: now), expected.first)
        XCTAssertEqual(expected.first, "claude")
        XCTAssertFalse(expected.contains("grok"))
        XCTAssertNotEqual(expected.first, "zeta")
    }

    func testTodayAgentSplitRanksByCostAndIgnoresMissingSplits() {
        let timeZone = TimeZone(identifier: "UTC")!
        let calendar = RangeEngine.calendar(timezone: timeZone)
        let now = Date(timeIntervalSince1970: 1_763_000_000)
        let today = key(0, from: now, calendar: calendar)
        let costs = ["codex": 4.0, "claude": 9.0, "zeta": 1.0, "antigravity": 4.0, "empty": 0.0]
        let day = WidgetDayCost(
            day: today,
            cost: costs.values.reduce(0.0, +),
            byAgent: costs
        )
        let snapshot = WidgetSnapshot(
            generatedAt: iso(now),
            timezone: timeZone.identifier,
            days: [day]
        )
        let ranked = snapshot.todayAgentCosts(now: now)
        let expected = costs
            .filter { $0.value > 0 }
            .map { (agent: $0.key, cost: $0.value) }
            .sorted { lhs, rhs in
                if lhs.cost != rhs.cost { return lhs.cost > rhs.cost }
                return lhs.agent < rhs.agent
            }
        XCTAssertEqual(ranked?.map(\.agent), expected.map(\.agent))
        XCTAssertEqual(ranked?.map(\.cost) ?? [], expected.map(\.cost))

        let noSplit = WidgetSnapshot(
            generatedAt: iso(now),
            timezone: timeZone.identifier,
            days: [WidgetDayCost(day: today, cost: 3)]
        )
        XCTAssertNil(noSplit.todayAgentCosts(now: now))

        let yesterday = iso(now.addingTimeInterval(-36 * 3600))
        let unknownToday = WidgetSnapshot(
            generatedAt: yesterday,
            timezone: timeZone.identifier,
            days: [day]
        )
        XCTAssertNil(unknownToday.todayAgentCosts(now: now))
    }

    func testExtraQuotaCountsAndAResetTimeAloneDoesNot() {
        let now = Date(timeIntervalSince1970: 1_763_000_000)
        let extra = QuotaWindow(
            weeklyResetsAt: iso(now.addingTimeInterval(86400)),
            weeklyUsedPercent: nil,
            source: "live",
            extraWindows: [
                ExtraQuotaWindow(
                    id: "sonnet",
                    title: "Sonnet",
                    usedPercent: 12,
                    resetsAt: iso(now.addingTimeInterval(3600)),
                    windowHours: 5
                ),
            ]
        )
        let bare = QuotaWindow(weeklyResetsAt: iso(now.addingTimeInterval(86400)), source: "manual")
        XCTAssertEqual(WidgetSnapshot.quotaAgents(in: ["grok": bare, "claude": extra], now: now), ["claude"])
    }

    func testPassedResetDropsTheOldPercentAndUpcomingResetsSkipThePast() {
        let now = Date(timeIntervalSince1970: 1_763_000_000)
        let past = now.addingTimeInterval(-60)
        let future = now.addingTimeInterval(3600)
        let recordedPercent = 62.0
        let window = QuotaWindow(
            weeklyResetsAt: iso(future),
            weeklyWindowHours: 168,
            weeklyUsedPercent: 40,
            fiveHourResetsAt: iso(past),
            fiveHourWindowHours: 5,
            fiveHourUsedPercent: recordedPercent,
            source: "live"
        )
        let snapshot = WidgetSnapshot(
            generatedAt: iso(now),
            timezone: "UTC",
            days: [],
            quotaWindows: ["claude": window]
        )

        let before = snapshot.fiveHourQuotaBar(for: "claude", now: past.addingTimeInterval(-1))
        XCTAssertEqual(before?.isReset, false)
        XCTAssertEqual(before?.usedPercent, min(max(recordedPercent, 0), 100))
        let atReset = snapshot.fiveHourQuotaBar(for: "claude", now: past)
        XCTAssertEqual(atReset?.isReset, true)
        XCTAssertNil(atReset?.usedPercent)

        let weekly = snapshot.weeklyQuotaBar(for: "claude", now: now)
        XCTAssertEqual(weekly?.isReset, false)
        XCTAssertEqual(weekly?.usedPercent, 40)

        let fiveHourOnly = fiveHourWindow(reset: future, percent: 10, source: "live")
        let codex = WidgetSnapshot(
            generatedAt: iso(now),
            days: [],
            quotaWindows: ["codex": fiveHourOnly]
        )
        XCTAssertNil(codex.weeklyQuotaBar(for: "codex", now: now))
        XCTAssertEqual(codex.fiveHourQuotaBar(for: "codex", now: now)?.usedPercent, 10)
        XCTAssertNil(snapshot.fiveHourQuotaBar(for: "missing", now: now))

        let upcoming = snapshot.upcomingResetDates(after: now)
        let parsedFuture = ReportDates.parseTimestamp(iso(future))!
        XCTAssertEqual(upcoming.count, 1)
        XCTAssertEqual(upcoming[0].timeIntervalSince(parsedFuture), 0, accuracy: 0.001)
        XCTAssertTrue(snapshot.upcomingResetDates(after: future).isEmpty)
    }

    func testWidgetSnapshotBuilderAndEncodeDecodeRoundTrip() throws {
        let timeZone = TimeZone(identifier: "Asia/Shanghai")!
        let calendar = RangeEngine.calendar(timezone: timeZone)
        let now = calendar.date(from: DateComponents(year: 2026, month: 11, day: 27, hour: 15, minute: 4, second: 0))!
        let todayCosts = [1.25, 2.5]
        let yesterdayCost = 0.75
        let today = key(0, from: now, calendar: calendar)
        let yesterday = key(-1, from: now, calendar: calendar)
        let projects = [
            project(id: "a", days: [day(today, todayCosts[0]), day(yesterday, yesterdayCost)]),
            project(id: "b", days: [day(today, todayCosts[1])]),
        ]
        let generatedAt = iso(now)
        let fiveReset = now.addingTimeInterval(90 * 60)
        let weekReset = now.addingTimeInterval(3 * 86400)
        let quota = QuotaWindow(
            weeklyResetsAt: iso(weekReset),
            weeklyWindowHours: 168,
            weeklyUsedPercent: 41,
            fiveHourResetsAt: iso(fiveReset),
            fiveHourWindowHours: 5,
            fiveHourUsedPercent: 62,
            source: "live"
        )
        let report = try decodeReport(
            projects: projects,
            generatedAt: generatedAt,
            timezone: timeZone.identifier,
            quota: ["claude": quota]
        )
        let parsedNow = try XCTUnwrap(ReportDates.parseTimestamp(report.generatedAt))
        let snapshot = WidgetSnapshot(report: report, deviceName: "Studio")
        let expectedDays = WidgetSnapshot.dailyCosts(
            from: report,
            now: parsedNow,
            dayCount: WidgetSnapshot.defaultDayCount
        )

        XCTAssertEqual(snapshot.generatedAt, generatedAt)
        XCTAssertEqual(snapshot.deviceName, "Studio")
        XCTAssertEqual(snapshot.timezone, timeZone.identifier)
        XCTAssertEqual(snapshot.currency, report.currency)
        XCTAssertEqual(snapshot.days, expectedDays.days)
        XCTAssertEqual(snapshot.quotaWindows, report.quotaWindows)
        XCTAssertEqual(try XCTUnwrap(snapshot.todayCost(now: parsedNow)), todayCosts.reduce(0, +), accuracy: 1e-9)
        XCTAssertEqual(snapshot.yesterdayCost(now: parsedNow), yesterdayCost, accuracy: 1e-9)
        XCTAssertFalse(snapshot.days.contains { projects.map(\.name).contains($0.day) })

        let data = try JSONEncoder().encode(snapshot)
        let decoded = try JSONDecoder().decode(WidgetSnapshot.self, from: data)
        XCTAssertEqual(decoded, snapshot)
        let text = String(decoding: data, as: UTF8.self)
        XCTAssertTrue(text.contains("\"generated_at\""))
        XCTAssertTrue(text.contains("\"device_name\""))
        XCTAssertTrue(text.contains("\"quota_windows\""))
        XCTAssertTrue(text.contains("\"by_agent\"") || snapshot.days.allSatisfy { $0.byAgent == nil })
        for name in projects.map(\.name) {
            XCTAssertFalse(text.contains(name))
        }
    }

    // MARK: - 每日 token 与 credits

    func testDailyTokensAndCreditsSumAcrossProjects() throws {
        let tz = TimeZone(identifier: "Asia/Shanghai")!
        let cal = RangeEngine.calendar(timezone: tz)
        let now = Date(timeIntervalSince1970: 1_796_000_000)
        let today = key(0, from: now, calendar: cal)
        let a = DayCost(day: today, cost: 1.5, tokens: 1_000, credits: 12.5)
        let b = DayCost(day: today, cost: 2.0, tokens: 3_000, credits: 0)
        let summary = WidgetSnapshot.dailyCosts(
            projects: [project(id: "a", days: [a]), project(id: "b", days: [b])],
            timezone: tz, now: now, dayCount: 3)
        let last = try XCTUnwrap(summary.days.last)
        XCTAssertEqual(last.day, today)
        XCTAssertEqual(last.tokens, a.tokens + b.tokens)
        XCTAssertEqual(last.credits, a.credits + b.credits, accuracy: 1e-9)

        let snapshot = WidgetSnapshot(generatedAt: iso(now), timezone: tz.identifier, days: summary.days)
        XCTAssertEqual(snapshot.todayTokens(now: now), a.tokens + b.tokens)
        XCTAssertEqual(try XCTUnwrap(snapshot.todayCredits(now: now)), a.credits + b.credits, accuracy: 1e-9)
        // 跨天还没同步：今天的数字未知，不能拿昨天的顶上。
        let tomorrow = cal.date(byAdding: .day, value: 1, to: now)!
        XCTAssertNil(snapshot.todayTokens(now: tomorrow))
        XCTAssertNil(snapshot.todayCredits(now: tomorrow))
    }

    func testOldCacheWithoutTokensOrCreditsDecodes() throws {
        let json = #"{"day":"2026-12-01","cost":2.5,"by_agent":{"claude":2.5}}"#
        let decoded = try JSONDecoder().decode(WidgetDayCost.self, from: Data(json.utf8))
        XCTAssertEqual(decoded.cost, 2.5)
        XCTAssertEqual(decoded.tokens, 0)
        XCTAssertEqual(decoded.credits, 0)
        let roundTrip = try JSONDecoder().decode(WidgetDayCost.self, from: JSONEncoder().encode(decoded))
        XCTAssertEqual(roundTrip, decoded)
    }

    func testWidgetSnapshotPreservesPlanLabelsProviderBalancesAndBuildsBoard() throws {
        let now = Date(timeIntervalSince1970: 1_796_000_000)
        var report = try ReportDecoder.decode(Data(contentsOf: DefaultPaths.sampleFixture))
        report.generatedAt = iso(now)
        report.quotaWindows = [
            "claude": QuotaWindow(
                weeklyResetsAt: iso(now.addingTimeInterval(3 * 86400)),
                weeklyWindowHours: 168,
                weeklyUsedPercent: 20,
                fiveHourResetsAt: iso(now.addingTimeInterval(2 * 3600)),
                fiveHourWindowHours: 5,
                fiveHourUsedPercent: 10,
                source: "live",
                extraWindows: [
                    ExtraQuotaWindow(id: "claude-7d-sonnet", title: "7d · Sonnet", usedPercent: 30, resetsAt: iso(now.addingTimeInterval(4 * 86400)), windowHours: 168)
                ]
            )
        ]
        report.providerBalances = [
            ProviderBalance(provider: "deepseek", label: "DeepSeek", balance: 36.63, currency: "CNY", fetchedAt: iso(now), source: "live")
        ]

        let snapshot = WidgetSnapshot(report: report, deviceName: "Mac", now: now)
        XCTAssertEqual(snapshot.planLabels?["claude"], "Claude Max 5x")
        XCTAssertEqual(snapshot.providerBalances?.first?.balance, 36.63)

        let data = try JSONEncoder().encode(snapshot)
        let decoded = try JSONDecoder().decode(WidgetSnapshot.self, from: data)
        XCTAssertEqual(decoded, snapshot)

        let board = decoded.usageQuotaBoard(now: now, language: "en")
        XCTAssertEqual(board.cards.first?.agent, "claude")
        XCTAssertEqual(board.cards.first?.planBadge, "Max 5x")
        XCTAssertEqual(board.balances.first?.label, "DeepSeek")

        let resets = decoded.upcomingResetDates(after: now)
        XCTAssertEqual(resets.count, 3)

        // Old snapshot JSON without plan_labels / provider_balances still decodes cleanly
        let legacyJSON = #"{"generated_at":"2026-10-23T02:00:00Z","currency":"USD","days":[]}"#
        let legacy = try JSONDecoder().decode(WidgetSnapshot.self, from: Data(legacyJSON.utf8))
        XCTAssertNil(legacy.planLabels)
        XCTAssertNil(legacy.providerBalances)
    }

    func testUsageQuotaBoardHandlesFreshUnusedWindowAndCopilotChatCompletions() {
        let now = Date(timeIntervalSince1970: 1_796_000_000)
        let copilot = QuotaWindow(
            weeklyResetsAt: iso(now.addingTimeInterval(15 * 86400)),
            weeklyWindowHours: 720,
            weeklyUsedPercent: 0,
            weeklyUsed: 0,
            weeklyLimit: 200,
            weeklyUnit: "chat",
            fiveHourResetsAt: nil,
            fiveHourWindowHours: nil,
            fiveHourUsedPercent: nil,
            source: "live",
            extraWindows: [
                ExtraQuotaWindow(
                    id: "copilot-completions",
                    title: "Completions",
                    usedPercent: 25,
                    resetsAt: iso(now.addingTimeInterval(15 * 86400)),
                    windowHours: 720,
                    used: 500,
                    limit: 2000,
                    unit: "completions"
                )
            ]
        )
        let claude = QuotaWindow(
            weeklyResetsAt: iso(now.addingTimeInterval(2 * 86400)),
            weeklyWindowHours: 168,
            weeklyUsedPercent: 40,
            fiveHourResetsAt: nil,
            fiveHourWindowHours: 5,
            fiveHourUsedPercent: 0,
            source: "cache"
        )
        let board = UsageQuotaBoard.build(
            quotaWindows: ["copilot": copilot, "claude": claude],
            planLabels: ["copilot": "GitHub Copilot Free", "claude": "Claude Max 5x"],
            providerBalances: nil,
            now: now,
            language: "en"
        )
        XCTAssertEqual(board.cards.map(\.agent), ["claude", "copilot"])
        let claude5h = board.cards[0].rows.first { $0.id == "five_hour" }
        XCTAssertEqual(claude5h?.remainingPercent, 100)
        XCTAssertEqual(claude5h?.isEnded, false)
        XCTAssertNil(claude5h?.countdownText)

        let copilotCard = board.cards[1]
        XCTAssertEqual(copilotCard.rows.map(\.label), ["Chat", "Completions"])
        XCTAssertEqual(copilotCard.rows[0].countText, "Left 200/200")
        XCTAssertEqual(copilotCard.rows[1].countText, "Left 1.5k/2k")
        XCTAssertEqual(copilotCard.rows[1].remainingPercent, 75)
    }

    /// 倒计时文字在画条目时就定了，时间线要隔一会儿给一个新条目，否则「2h 15m」会停到下次刷新。
    func testClockTicksMoveTheCountdownBetweenRefreshes() {
        let now = Date(timeIntervalSince1970: 1_790_000_000)
        let ticks = WidgetSnapshot.clockTicks(after: now)
        XCTAssertEqual(ticks, ticks.sorted())
        XCTAssertEqual(ticks.first, now.addingTimeInterval(600))
        XCTAssertEqual(ticks.last, now.addingTimeInterval(6 * 3600))
        let steps = zip([now] + ticks, ticks).map { $1.timeIntervalSince($0) }
        XCTAssertTrue(steps.prefix(6).allSatisfy { $0 == 600 })
        XCTAssertTrue(steps.allSatisfy { $0 > 0 && $0 <= 1800 })

        let formatter = ISO8601DateFormatter()
        let window = QuotaWindow(
            weeklyResetsAt: formatter.string(from: now.addingTimeInterval(3 * 86400)), weeklyWindowHours: 168,
            weeklyUsedPercent: 40, fiveHourResetsAt: formatter.string(from: now.addingTimeInterval(8100)),
            fiveHourWindowHours: 5, fiveHourUsedPercent: 30, source: "cache"
        )
        func countdown(_ date: Date) -> String? {
            UsageQuotaBoard.build(quotaWindows: ["claude": window], planLabels: [:], providerBalances: nil,
                                  now: date, language: "en")
                .cards.first?.rows.first { $0.id == "five_hour" }?.countdownText
        }
        XCTAssertEqual(countdown(now), "2h 15m")
        XCTAssertEqual(countdown(ticks[0]), "2h 5m")
    }
}
