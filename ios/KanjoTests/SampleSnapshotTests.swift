import XCTest
import KanjoCore
@testable import Kanjo

@MainActor
final class SampleSnapshotTests: XCTestCase {
    private final class StubSource: SnapshotSource {
        var result: Result<UsageReport?, Error>
        var lastDeviceName: String? = "Real Mac"
        var lastAccountCode: String?
        var lastICloudSignedOut = false

        init(_ result: Result<UsageReport?, Error>) {
            self.result = result
        }

        func load() async throws -> UsageReport? {
            try result.get()
        }
    }

    private func rawSampleData() throws -> Data {
        let url = try XCTUnwrap(Bundle(for: SnapshotStore.self).url(forResource: "sample-snapshot", withExtension: "json"))
        return try Data(contentsOf: url)
    }

    private func parse(_ stamp: String) throws -> Date {
        try XCTUnwrap(ReportDates.parseTimestamp(stamp), "invalid timestamp: \(stamp)")
    }

    private func format(_ date: Date) -> String {
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime]
        return formatter.string(from: date)
    }

    func testBundledSampleLoadsForTimeZonesAndMoments() async throws {
        let bundle = Bundle(for: SnapshotStore.self)
        let rawReport = try ReportDecoder.decode(rawSampleData())
        let cases: [(stamp: String, timeZoneID: String)] = [
            ("2026-12-22T17:05:00Z", "America/Los_Angeles"),
            ("2026-12-22T16:30:00Z", "Asia/Shanghai"),
            ("2026-12-22T08:20:00Z", "America/New_York"),
            ("2026-12-22T23:30:00Z", "Europe/Berlin"),
            ("2027-03-14T16:00:00Z", "America/New_York"),
        ]

        for entry in cases {
            let label = "\(entry.stamp) @ \(entry.timeZoneID)"
            let now = try parse(entry.stamp)
            let tz = try XCTUnwrap(TimeZone(identifier: entry.timeZoneID), label)
            let source = BundledSampleSnapshotSource(
                bundle: bundle,
                now: { now },
                timeZone: { tz }
            )
            let loaded = try await source.load()
            let report = try XCTUnwrap(loaded, label)

            XCTAssertEqual(report.timezone, tz.identifier, label)
            XCTAssertEqual(report.generatedAt, entry.stamp, label)

            let reportTZ = RangeEngine.timezone(of: report)
            let reportCal = RangeEngine.calendar(timezone: reportTZ)
            let todayKey = RangeEngine.dayString(now, calendar: reportCal)
            let newestDay = try XCTUnwrap(report.projects.flatMap(\.byDay).map(\.day).max(), label)
            XCTAssertEqual(newestDay, todayKey, label)

            XCTAssertTrue(
                WidgetSnapshot.isTodayKnown(generatedAt: report.generatedAt, timezone: reportTZ, now: now),
                "isTodayKnown should be true for \(label)"
            )

            let todaySpec = RangeEngine.spec(.today, report: report, now: now)
            let todayFiltered = RangeEngine.filtered(report, range: todaySpec, fallbackAgentFor: OverviewView.fallbackAgent)
            XCTAssertGreaterThan(todayFiltered.cost, 0, "today cost for \(label)")
            for project in todayFiltered.projects where project.cost > 0 {
                XCTAssertFalse(
                    project.sessionsDetail.isEmpty,
                    "project \(project.id) has cost today but no Today sessions for \(label)"
                )
            }

            for range in [TimeRange.days7, .days30] {
                let spec = RangeEngine.spec(range, report: report, now: now)
                let filtered = RangeEngine.filtered(report, range: spec, fallbackAgentFor: OverviewView.fallbackAgent)
                XCTAssertGreaterThan(filtered.cost, 0, "\(range.rawValue) cost for \(label)")
            }

            let allSessions = report.projects.flatMap(\.sessionsDetail)
                + report.buckets.unattributed.sessionsDetail
                + report.buckets.excluded.sessionsDetail
            for session in allSessions {
                let started = try XCTUnwrap(session.startedDate, "missing started on \(session.id) (\(label))")
                let ended = try XCTUnwrap(session.endedDate, "missing ended on \(session.id) (\(label))")
                XCTAssertLessThanOrEqual(ended, now, "session \(session.id) ends after now (\(label))")
                XCTAssertLessThanOrEqual(started, ended, "session \(session.id) starts after it ends (\(label))")
            }

            let windows = try XCTUnwrap(report.quotaWindows, label)
            XCTAssertFalse(windows.isEmpty, label)
            for (agent, window) in windows {
                let weeklyReset = try parse(window.weeklyResetsAt)
                XCTAssertGreaterThan(weeklyReset, now, "\(agent) weekly reset for \(label)")
                if let hours = window.fiveHourWindowHours, hours > 0 {
                    let fiveReset = try XCTUnwrap(window.fiveHourResetsAt.flatMap(ReportDates.parseTimestamp), "\(agent) 5h reset (\(label))")
                    XCTAssertGreaterThan(fiveReset, now, "\(agent) 5h reset for \(label)")
                }
                for extra in window.extraWindows ?? [] {
                    let extraReset = try XCTUnwrap(extra.resetsAt.flatMap(ReportDates.parseTimestamp), "\(agent) \(extra.id) reset (\(label))")
                    XCTAssertGreaterThan(extraReset, now, "\(agent) \(extra.id) reset for \(label)")
                }
            }

            XCTAssertEqual(report.totals.cost, rawReport.totals.cost, accuracy: 0.0001, label)
        }
    }

    func testSampleSnapshotShifterUpdatesDatesQuotasAndPreservesAllTimeCost() throws {
        let rawData = try rawSampleData()
        let rawReport = try ReportDecoder.decode(rawData)
        let now = try parse("2026-12-22T07:14:05Z")
        let timeZone = try XCTUnwrap(TimeZone(identifier: "Asia/Shanghai"))

        let shiftedData = try SampleSnapshotShifter.shift(rawData, now: now, timeZone: timeZone)
        let shifted = try ReportDecoder.decode(shiftedData)

        XCTAssertEqual(shifted.generatedAt, "2026-12-22T07:14:05Z")
        XCTAssertEqual(shifted.timezone, "Asia/Shanghai")

        let reportTZ = RangeEngine.timezone(of: shifted)
        let reportCal = RangeEngine.calendar(timezone: reportTZ)
        let todayKey = RangeEngine.dayString(now, calendar: reportCal)
        let newestDay = try XCTUnwrap(shifted.projects.flatMap(\.byDay).map(\.day).max())
        XCTAssertEqual(newestDay, todayKey)

        let windows = try XCTUnwrap(shifted.quotaWindows)
        XCTAssertFalse(windows.isEmpty)
        for (agent, window) in windows {
            let weeklyReset = try parse(window.weeklyResetsAt)
            XCTAssertGreaterThan(weeklyReset, now, "\(agent) weekly reset should be in the future")
            if let hours = window.fiveHourWindowHours, hours > 0 {
                let fiveReset = try XCTUnwrap(window.fiveHourResetsAt.flatMap(ReportDates.parseTimestamp), "\(agent) 5h reset")
                XCTAssertGreaterThan(fiveReset, now, "\(agent) 5h reset should be in the future")
            }
            for extra in window.extraWindows ?? [] {
                let extraReset = try XCTUnwrap(extra.resetsAt.flatMap(ReportDates.parseTimestamp), "\(agent) \(extra.id) reset")
                XCTAssertGreaterThan(extraReset, now, "\(agent) \(extra.id) reset should be in the future")
            }
        }

        XCTAssertEqual(shifted.totals.cost, rawReport.totals.cost, accuracy: 0.0001)

        // Idempotent: shifting twice equals shifting once.
        let shiftedTwiceData = try SampleSnapshotShifter.shift(shiftedData, now: now, timeZone: timeZone)
        XCTAssertEqual(shiftedTwiceData, shiftedData)
        XCTAssertEqual(try ReportDecoder.decode(shiftedTwiceData), shifted)

        // Today, 7d, and 30d of the shifted sample are all above zero.
        for range in [TimeRange.today, .days7, .days30] {
            let spec = RangeEngine.spec(range, report: shifted, now: now)
            let filtered = RangeEngine.filtered(shifted, range: spec, fallbackAgentFor: OverviewView.fallbackAgent)
            XCTAssertGreaterThan(filtered.cost, 0, "\(range.rawValue) cost should be above zero")
        }
    }

    func testSamplePlansAllHaveARenewalDay() throws {
        let now = try parse("2026-12-30T07:14:05Z")
        let timeZone = try XCTUnwrap(TimeZone(identifier: "Asia/Shanghai"))
        let report = try ReportDecoder.decode(SampleSnapshotShifter.shift(rawSampleData(), now: now, timeZone: timeZone))
        let calendar = RangeEngine.calendar(timezone: timeZone)

        let lines = SubscriptionLedger.lines(report: report, book: SubscriptionBook(), now: now)
        XCTAssertEqual(lines.count, 5)
        XCTAssertEqual(Set(lines.compactMap(\.nextRenewal)).count, 5)
        for (agent, sub) in try XCTUnwrap(report.subscriptions) {
            let line = try XCTUnwrap(lines.first { $0.agent == agent })
            XCTAssertEqual(line.nextRenewal, calendar.startOfDay(for: try parse(sub.cycleEnd)), agent)
        }
        XCTAssertEqual(SubscriptionLedger.totals(lines, report: report, now: now).missingDate, 0)
    }

    func testSampleWidgetsResetWhenTheAppSays() throws {
        let now = try parse("2026-12-30T07:14:05Z")
        let bundle = Bundle(for: SnapshotStore.self)
        let report = try ReportDecoder.decode(SampleSnapshotShifter.shift(rawSampleData(), now: now, timeZone: .current))
        let widget = try XCTUnwrap(BundledSampleSnapshotSource(bundle: bundle).loadWidgetSnapshot(now: now))
        for (agent, window) in try XCTUnwrap(widget.quotaWindows) {
            let app = try XCTUnwrap(report.quotaWindows?[agent])
            XCTAssertEqual(try parse(window.weeklyResetsAt), try parse(app.weeklyResetsAt), agent)
        }
    }

    func testSampleSnapshotShifterIsIdempotentAcrossTimeZoneAndClamp() throws {
        let rawData = try rawSampleData()
        let now = try parse("2026-12-22T08:20:00Z")
        let ny = try XCTUnwrap(TimeZone(identifier: "America/New_York"))

        let once = try SampleSnapshotShifter.shift(rawData, now: now, timeZone: ny)
        let twice = try SampleSnapshotShifter.shift(once, now: now, timeZone: ny)
        XCTAssertEqual(twice, once)
    }

    func testSampleSnapshotShifterPreservesLocalWallClockAcrossDST() throws {
        let nyTZ = try XCTUnwrap(TimeZone(identifier: "America/New_York"))
        var nyCal = Calendar(identifier: .gregorian)
        nyCal.timeZone = nyTZ

        var json = try XCTUnwrap(JSONSerialization.jsonObject(with: rawSampleData()) as? [String: Any])
        json["timezone"] = "America/New_York"
        let generatedAt = try XCTUnwrap(json["generated_at"] as? String)
        let generatedDate = try parse(generatedAt)
        let newestDay = nyCal.startOfDay(for: generatedDate)
        var projects = try XCTUnwrap(json["projects"] as? [[String: Any]])
        var firstProject = try XCTUnwrap(projects.first)
        var sessions = try XCTUnwrap(firstProject["sessions_detail"] as? [[String: Any]])
        // Pick a session strictly before the newest day so the future-session clamp does not apply,
        // and tag it with an explicit id because sample sessions omit id (which otherwise embeds started).
        let targetID = "dst-wall-clock-check"
        let targetIndex = try XCTUnwrap(sessions.firstIndex { session in
            guard let ended = (session["ended"] as? String).flatMap(ReportDates.parseTimestamp) else {
                return false
            }
            return nyCal.startOfDay(for: ended) < newestDay
        })
        sessions[targetIndex]["id"] = targetID
        firstProject["sessions_detail"] = sessions
        projects[0] = firstProject
        json["projects"] = projects

        let nyData = try JSONSerialization.data(withJSONObject: json)
        let originalReport = try ReportDecoder.decode(nyData)
        let originalSession = try XCTUnwrap(originalReport.projects.first?.sessionsDetail.first { $0.id == targetID })
        let originalStarted = try XCTUnwrap(originalSession.startedDate)

        let origWall = nyCal.dateComponents([.hour, .minute, .second], from: originalStarted)

        // Fall-back: Oct 2026 (EDT) -> Dec 2026 (EST)
        let winterNow = try parse("2026-12-22T15:00:00Z")
        let winterData = try SampleSnapshotShifter.shift(nyData, now: winterNow, timeZone: nyTZ)
        let winterReport = try ReportDecoder.decode(winterData)
        let winterStarted = try XCTUnwrap(winterReport.projects.first?.sessionsDetail.first { $0.id == targetID }?.startedDate)
        let winterWall = nyCal.dateComponents([.hour, .minute, .second], from: winterStarted)
        XCTAssertEqual(winterWall.hour, origWall.hour)
        XCTAssertEqual(winterWall.minute, origWall.minute)
        XCTAssertEqual(winterWall.second, origWall.second)

        // Spring-forward: Dec 2026 (EST) -> Apr 2027 (EDT)
        let springNow = try parse("2027-04-15T15:00:00Z")
        let springData = try SampleSnapshotShifter.shift(winterData, now: springNow, timeZone: nyTZ)
        let springReport = try ReportDecoder.decode(springData)
        let springStarted = try XCTUnwrap(springReport.projects.first?.sessionsDetail.first { $0.id == targetID }?.startedDate)
        let springWall = nyCal.dateComponents([.hour, .minute, .second], from: springStarted)
        XCTAssertEqual(springWall.hour, origWall.hour)
        XCTAssertEqual(springWall.minute, origWall.minute)
        XCTAssertEqual(springWall.second, origWall.second)
    }

    func testSampleSnapshotShifterClampsFutureSessionsAndDSTGap() throws {
        // 1. Keep length when there is room before local midnight (03:20 EST in New York).
        let rawData = try rawSampleData()
        let nyTZ = try XCTUnwrap(TimeZone(identifier: "America/New_York"))
        let nyNow = try parse("2026-12-22T08:20:00Z") // 03:20 EST
        let nyReport = try ReportDecoder.decode(SampleSnapshotShifter.shift(rawData, now: nyNow, timeZone: nyTZ))
        let pocketTimer = try XCTUnwrap(nyReport.projects.first { $0.id == "github.com/alice/pocket-timer" })
        let nySession = try XCTUnwrap(pocketTimer.sessionsDetail.first)
        XCTAssertEqual(nySession.startedDate, try parse("2026-12-22T07:35:00Z")) // 02:35 EST
        XCTAssertEqual(nySession.endedDate, nyNow) // 03:20 EST (45 min preserved)

        // 2. Clamp at local midnight when shifting back by full duration would cross midnight (00:30 CST in Shanghai).
        let shTZ = try XCTUnwrap(TimeZone(identifier: "Asia/Shanghai"))
        let shNow = try parse("2026-12-22T16:30:00Z") // 2026-12-23 00:30 CST
        let shReport = try ReportDecoder.decode(SampleSnapshotShifter.shift(rawData, now: shNow, timeZone: shTZ))
        let shMidnight = try parse("2026-12-22T16:00:00Z") // 2026-12-23 00:00 CST
        for projectID in ["github.com/alice/pocket-timer", "github.com/alice/weather-cli"] {
            let project = try XCTUnwrap(shReport.projects.first { $0.id == projectID })
            let latest = try XCTUnwrap(project.sessionsDetail.first)
            XCTAssertEqual(latest.startedDate, shMidnight, projectID)
            XCTAssertEqual(latest.endedDate, shNow, projectID)
        }

        // 3. Synthetic payload with a spring-forward gap timestamp and a future bucket session.
        let payload: [String: Any] = [
            "schema_version": 1,
            "generated_at": "2027-03-14T10:00:00Z",
            "timezone": "Asia/Shanghai",
            "currency": "USD",
            "cost_note": "",
            "totals": [
                "cost": 1.0,
                "tokens": ["input": 10, "output": 10, "cache_read": 0, "cache_write": 0, "thinking": 0, "total": 20],
                "sessions": 2,
                "first_active": "2027-03-14",
                "last_active": "2027-03-14",
            ],
            "projects": [
                [
                    "id": "p",
                    "name": "p",
                    "cost": 1.0,
                    "tokens": ["input": 10, "output": 10, "cache_read": 0, "cache_write": 0, "thinking": 0, "total": 20],
                    "sessions": 1,
                    "first_active": "2027-03-14",
                    "last_active": "2027-03-14",
                    "by_agent": [["agent": "claude", "label": "Claude", "cost": 1.0, "tokens": ["total": 20], "sessions": 1]],
                    "by_model": [],
                    "by_day": [["day": "2027-03-14", "cost": 1.0, "tokens": 20]],
                    "sessions_detail": [
                        [
                            "id": "gap",
                            "agent": "claude",
                            "started": "2027-03-13T18:30:00Z", // 2027-03-14 02:30 in Shanghai (does not exist in NY)
                            "ended": "2027-03-13T19:15:00Z",   // 2027-03-14 03:15 in Shanghai
                            "cost": 1.0,
                            "tokens": ["total": 20],
                        ]
                    ],
                ]
            ],
            "buckets": [
                "unattributed": [
                    "cost": 0.5,
                    "tokens": ["total": 10],
                    "sessions": 1,
                    "sessions_detail": [
                        [
                            "id": "bucket-future",
                            "agent": "claude",
                            "started": "2027-03-14T08:00:00Z", // 16:00 in Shanghai
                            "ended": "2027-03-14T08:40:00Z",   // 16:40 in Shanghai
                            "cost": 0.5,
                            "tokens": ["total": 10],
                        ]
                    ],
                ],
                "excluded": ["cost": 0.0, "tokens": ["total": 0], "sessions": 0, "sessions_detail": []],
                "parse_failed": ["sessions": 0],
            ],
        ]
        let syntheticData = try JSONSerialization.data(withJSONObject: payload)
        let dstNow = try parse("2027-03-14T16:00:00Z") // 2027-03-14 12:00 EDT
        let dstReport = try ReportDecoder.decode(SampleSnapshotShifter.shift(syntheticData, now: dstNow, timeZone: nyTZ))
        let gapSession = try XCTUnwrap(dstReport.projects.first?.sessionsDetail.first)
        // 02:30 on 2027-03-14 does not exist in America/New_York; next valid time is 03:00 EDT (07:00Z).
        XCTAssertEqual(gapSession.startedDate, try parse("2027-03-14T07:00:00Z"))
        XCTAssertEqual(gapSession.endedDate, try parse("2027-03-14T07:15:00Z"))
        // Bucket session 16:00 -> 16:40 EDT is after 12:00 EDT, so moved back to 11:20 -> 12:00 EDT.
        let bucketSession = try XCTUnwrap(dstReport.buckets.unattributed.sessionsDetail.first)
        XCTAssertEqual(bucketSession.startedDate, try parse("2027-03-14T15:20:00Z"))
        XCTAssertEqual(bucketSession.endedDate, dstNow)
    }

    func testStoreSilentlyRefreshesStaleSampleWithCloudKitSource() async throws {
        var localCalendar = Calendar(identifier: .gregorian)
        localCalendar.timeZone = TimeZone.current
        var clock = try XCTUnwrap(localCalendar.date(from: DateComponents(year: 2026, month: 12, day: 22, hour: 9)))
        var realReport = try ReportDecoder.decode(rawSampleData())
        realReport.generatedAt = "2099-01-01T00:00:00Z"
        let source = StubSource(.success(realReport))
        let store = SnapshotStore(source: source, now: { clock })

        await store.loadSample()
        guard case .loaded(let initialReport) = store.state else {
            return XCTFail("Expected sample report to be loaded")
        }
        let initialDeviceName = store.deviceName
        XCTAssertTrue(store.isSampleMode)
        XCTAssertEqual(initialReport.generatedAt, format(clock))

        // Detect real data so realDataAvailable becomes true; verify it stays true across refresh.
        await store.checkForUpdates()
        XCTAssertTrue(store.realDataAvailable)

        // Move 10 minutes: sample is still fresh and must be kept.
        clock = clock.addingTimeInterval(10 * 60)
        await store.checkForUpdates()
        guard case .loaded(let afterTenMinutes) = store.state else {
            return XCTFail("Expected sample report to stay loaded")
        }
        XCTAssertEqual(afterTenMinutes, initialReport)
        XCTAssertTrue(store.isSampleMode)
        XCTAssertTrue(store.realDataAvailable)
        XCTAssertEqual(store.silentArrivalCount, 0)
        XCTAssertEqual(store.deviceName, initialDeviceName)

        // Move 5 hours: sample is stale and must be replaced silently.
        clock = clock.addingTimeInterval(5 * 3600)
        await store.checkForUpdates()
        guard case .loaded(let afterFiveHours) = store.state else {
            return XCTFail("Expected sample report to remain loaded")
        }
        XCTAssertNotEqual(afterFiveHours.generatedAt, initialReport.generatedAt)
        XCTAssertEqual(afterFiveHours.generatedAt, format(clock))
        XCTAssertTrue(store.isSampleMode)
        XCTAssertTrue(store.realDataAvailable)
        XCTAssertEqual(store.silentArrivalCount, 0)
        XCTAssertEqual(store.deviceName, initialDeviceName)
    }

    func testStoreSilentlyRefreshesStaleSampleInsideMinimumGapOnNewDay() async throws {
        var localCalendar = Calendar(identifier: .gregorian)
        localCalendar.timeZone = TimeZone.current
        let midnight = try XCTUnwrap(localCalendar.date(from: DateComponents(year: 2026, month: 12, day: 23)))
        var clock = midnight.addingTimeInterval(-10)
        let source = StubSource(.success(nil))
        let store = SnapshotStore(source: source, now: { clock })

        await store.loadSample()
        await store.checkForUpdates() // sets lastCheckAttemptAt 10s before local midnight

        // 20 seconds later is inside the 60s minimum gap, but it is a new calendar day in TimeZone.current.
        clock = clock.addingTimeInterval(20)
        await store.checkForUpdates()
        guard case .loaded(let refreshed) = store.state else {
            return XCTFail("Expected sample report to remain loaded")
        }
        XCTAssertEqual(refreshed.generatedAt, format(clock))
        XCTAssertTrue(store.isSampleMode)
        XCTAssertFalse(store.realDataAvailable)
        XCTAssertEqual(store.silentArrivalCount, 0)
    }

    func testStoreSilentlyRefreshesStaleSampleWithBundledSampleSource() async throws {
        let bundle = Bundle(for: SnapshotStore.self)
        var clock = try parse("2026-12-22T15:00:00Z")
        var tz = try XCTUnwrap(TimeZone(identifier: "America/Los_Angeles"))
        let sampleSource = BundledSampleSnapshotSource(
            bundle: bundle,
            now: { clock },
            timeZone: { tz }
        )
        let store = SnapshotStore(source: sampleSource, now: { clock })

        await store.load()
        guard case .loaded(let initialReport) = store.state else {
            return XCTFail("Expected bundled sample to be loaded")
        }
        let initialDeviceName = store.deviceName
        XCTAssertTrue(store.isSampleMode)
        XCTAssertFalse(store.realDataAvailable)
        XCTAssertEqual(initialReport.generatedAt, format(clock))
        XCTAssertEqual(initialReport.timezone, "America/Los_Angeles")

        // Move 10 minutes: keep report.
        clock = clock.addingTimeInterval(10 * 60)
        await store.checkForUpdates()
        guard case .loaded(let afterTenMinutes) = store.state else {
            return XCTFail("Expected bundled sample to stay loaded")
        }
        XCTAssertEqual(afterTenMinutes, initialReport)
        XCTAssertTrue(store.isSampleMode)
        XCTAssertFalse(store.realDataAvailable)
        XCTAssertEqual(store.silentArrivalCount, 0)
        XCTAssertEqual(store.deviceName, initialDeviceName)

        // Move 5 hours: replace report silently.
        clock = clock.addingTimeInterval(5 * 3600)
        await store.checkForUpdates()
        guard case .loaded(let afterFiveHours) = store.state else {
            return XCTFail("Expected bundled sample to stay loaded")
        }
        XCTAssertNotEqual(afterFiveHours.generatedAt, initialReport.generatedAt)
        XCTAssertEqual(afterFiveHours.generatedAt, format(clock))
        XCTAssertTrue(store.isSampleMode)
        XCTAssertFalse(store.realDataAvailable)
        XCTAssertEqual(store.silentArrivalCount, 0)
        XCTAssertEqual(store.deviceName, initialDeviceName)

        // Switch time zone without advancing clock: replace report silently.
        tz = try XCTUnwrap(TimeZone(identifier: "Europe/Berlin"))
        await store.checkForUpdates()
        guard case .loaded(let afterTZChange) = store.state else {
            return XCTFail("Expected bundled sample to stay loaded")
        }
        XCTAssertEqual(afterTZChange.timezone, "Europe/Berlin")
        XCTAssertEqual(afterTZChange.generatedAt, format(clock))
        XCTAssertTrue(store.isSampleMode)
        XCTAssertFalse(store.realDataAvailable)
        XCTAssertEqual(store.silentArrivalCount, 0)
        XCTAssertEqual(store.deviceName, initialDeviceName)
    }
}
