import CloudKit
import XCTest
import KanjoCore
@testable import Kanjo

@MainActor
final class SnapshotStoreTests: XCTestCase {
    final class Source: SnapshotSource {
        var result: Result<UsageReport?, Error>
        var queuedResults: [Result<UsageReport?, Error>] = []
        var lastDeviceName: String? = "Mac"
        var lastAccountCode: String?
        var lastICloudSignedOut = false
        var loadCalls = 0
        var shouldSuspend = false
        var onEnterLoad: (() -> Void)?
        private var suspended: CheckedContinuation<Void, Never>?

        init(_ result: Result<UsageReport?, Error>) { self.result = result }

        func resumeLoad() {
            let continuation = suspended
            suspended = nil
            continuation?.resume()
        }

        func load() async throws -> UsageReport? {
            loadCalls += 1
            if shouldSuspend {
                await withCheckedContinuation { continuation in
                    suspended = continuation
                    onEnterLoad?()
                }
            }
            if !queuedResults.isEmpty {
                return try queuedResults.removeFirst().get()
            }
            return try result.get()
        }
    }

    private var savedWidgetCacheData: Data?
    private var widgetCacheURL: URL?

    override func setUp() async throws {
        try await super.setUp()
        widgetCacheURL = WidgetSnapshotCache.cacheFileURL()
        if let url = widgetCacheURL, FileManager.default.fileExists(atPath: url.path) {
            savedWidgetCacheData = try Data(contentsOf: url)
        } else {
            savedWidgetCacheData = nil
        }
    }

    override func tearDown() async throws {
        if let url = widgetCacheURL {
            if let data = savedWidgetCacheData {
                try? FileManager.default.createDirectory(
                    at: url.deletingLastPathComponent(),
                    withIntermediateDirectories: true
                )
                try? data.write(to: url, options: [.atomic])
            } else {
                try? FileManager.default.removeItem(at: url)
            }
        }
        savedWidgetCacheData = nil
        widgetCacheURL = nil
        try await super.tearDown()
    }

    private func sample() throws -> UsageReport {
        let url = try XCTUnwrap(Bundle(for: SnapshotStore.self).url(forResource: "sample-snapshot", withExtension: "json"))
        return try ReportDecoder.decode(Data(contentsOf: url))
    }

    func testSignedOutICloudIsReportedOnlyWhenThereIsNoSnapshot() async throws {
        let source = Source(.success(nil))
        source.lastICloudSignedOut = true
        let store = SnapshotStore(source: source)
        await store.load()
        guard case .empty = store.state else { return XCTFail("Expected empty state") }
        XCTAssertTrue(store.iCloudSignedOut)

        source.result = .success(try sample())
        await store.load()
        XCTAssertFalse(store.iCloudSignedOut)

        source.result = .success(nil)
        source.lastICloudSignedOut = false
        await store.load()
        XCTAssertFalse(store.iCloudSignedOut)
    }

    func testSampleModeClearsSignedOutNotice() async throws {
        let source = Source(.success(nil))
        source.lastICloudSignedOut = true
        let store = SnapshotStore(source: source)
        await store.load()
        XCTAssertTrue(store.iCloudSignedOut)
        await store.loadSample()
        XCTAssertFalse(store.iCloudSignedOut)
    }

    func testRefreshFailureKeepsReportAndShowsWarning() async throws {
        let report = try sample()
        let source = Source(.success(report))
        let store = SnapshotStore(source: source)
        await store.load()
        source.result = .failure(NSError(domain: "offline", code: 1))
        await store.refresh()
        guard case .loaded(let retained) = store.state else { return XCTFail("Refresh lost the report") }
        XCTAssertEqual(retained, report)
        XCTAssertTrue(store.refreshFailed)
    }

    func testRefreshDoesNotReplaceReportWithEmptySnapshot() async throws {
        let report = try sample()
        let source = Source(.success(report))
        let store = SnapshotStore(source: source)
        await store.load()
        source.result = .success(nil)
        await store.refresh()
        guard case .loaded(let retained) = store.state else { return XCTFail("Empty refresh lost the report") }
        XCTAssertEqual(retained, report)
        XCTAssertTrue(store.refreshFailed)
    }

    func testRefreshDoesNotReplaceReportWithOlderSnapshot() async throws {
        let report = try sample()
        let source = Source(.success(report))
        let store = SnapshotStore(source: source)
        await store.load()
        var older = report
        older.generatedAt = "2020-01-01T00:00:00Z"
        source.result = .success(older)
        await store.refresh()
        guard case .loaded(let newest) = store.state else { return XCTFail("Missing report") }
        XCTAssertEqual(newest.generatedAt, report.generatedAt)
        XCTAssertTrue(store.refreshFailed)
        source.result = .success(report)
        await store.refresh()
        XCTAssertFalse(store.refreshFailed)
    }
    func testHeatStripUsesSnapshotTimezoneAtWeekBoundary() throws {
        let previous = NSTimeZone.default
        NSTimeZone.default = TimeZone(identifier: "America/Los_Angeles")!
        defer { NSTimeZone.default = previous }
        var report = try sample()
        report.timezone = "Asia/Tokyo"
        report.generatedAt = "2026-10-25T16:00:00Z" // Monday in Tokyo, Sunday in Los Angeles.
        let project = try XCTUnwrap(report.projects.first)
        let last = try XCTUnwrap(project.heatWeeks(endingOn: report.heatEndDate, timezone: RangeEngine.timezone(of: report)).last)
        let calendar = RangeEngine.calendar(timezone: TimeZone(identifier: "Asia/Tokyo")!)
        XCTAssertEqual(RangeEngine.dayString(last.start, calendar: calendar), "2026-10-26")
    }

    func testSwitchingToSampleClearsRefreshWarning() async throws {
        let source = Source(.success(try sample()))
        let store = SnapshotStore(source: source)
        await store.load()
        source.result = .failure(NSError(domain: "offline", code: 1))
        await store.refresh()
        XCTAssertTrue(store.refreshFailed)
        await store.loadSample()
        XCTAssertFalse(store.refreshFailed)
    }

    func testMobileSnapshotDecodesWithoutOmittedFields() throws {
        let url = try XCTUnwrap(Bundle(for: SnapshotStore.self).url(forResource: "sample-snapshot", withExtension: "json"))
        var json = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
        for key in ["config", "quota_windows", "subscriptions", "generated_by", "timezone", "perf_by_day"] {
            json.removeValue(forKey: key)
        }
        var projects = try XCTUnwrap(json["projects"] as? [[String: Any]])
        for index in projects.indices {
            for key in ["config", "paths", "remote", "path_missing", "by_branch"] {
                projects[index].removeValue(forKey: key)
            }
            if var sessions = projects[index]["sessions_detail"] as? [[String: Any]] {
                for sessionIndex in sessions.indices {
                    for key in ["id", "title", "cwd", "branch", "label", "share", "attribution", "subagents", "by_day"] {
                        sessions[sessionIndex].removeValue(forKey: key)
                    }
                }
                projects[index]["sessions_detail"] = sessions
            }
        }
        json["projects"] = projects
        let report = try ReportDecoder.decode(JSONSerialization.data(withJSONObject: json))
        XCTAssertFalse(report.projects.isEmpty)
        let session = try XCTUnwrap(report.projects.flatMap(\.sessionsDetail).first)
        XCTAssertEqual(session.id, "\(session.agent)@\(session.started)")
        XCTAssertNil(report.timezone)
    }

    func testSilentCheckTransitionsEmptyToLoaded() async throws {
        let report = try sample()
        let source = Source(.success(nil))
        source.lastAccountCode = "abc123"
        let store = SnapshotStore(source: source)
        await store.load()
        guard case .empty = store.state else { return XCTFail("Expected empty state") }
        XCTAssertEqual(store.silentArrivalCount, 0)

        source.result = .success(report)
        source.lastDeviceName = "MacBook Pro"
        source.lastAccountCode = "def456"
        await store.checkForUpdates()

        guard case .loaded(let loaded) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(loaded, report)
        XCTAssertEqual(store.deviceName, "MacBook Pro")
        XCTAssertEqual(store.accountCode, "def456")
        XCTAssertFalse(store.refreshFailed)
        XCTAssertFalse(store.iCloudSignedOut)
        XCTAssertEqual(store.silentArrivalCount, 1)
    }

    func testFailingSilentCheckLeavesEmptyFailedAndLoadedUnchanged() async throws {
        let error = NSError(domain: "offline", code: 1)

        // empty stays empty
        let emptySource = Source(.success(nil))
        let emptyStore = SnapshotStore(source: emptySource)
        await emptyStore.load()
        emptySource.result = .failure(error)
        await emptyStore.checkForUpdates()
        guard case .empty = emptyStore.state else { return XCTFail("Expected empty state to stay empty") }
        XCTAssertFalse(emptyStore.refreshFailed)

        // failed stays failed
        let failedSource = Source(.failure(NSError(domain: "initial", code: 2)))
        let failedStore = SnapshotStore(source: failedSource)
        await failedStore.load()
        guard case .failed(let originalMessage) = failedStore.state else {
            return XCTFail("Expected failed state")
        }
        failedSource.result = .failure(error)
        await failedStore.checkForUpdates()
        guard case .failed(let retainedMessage) = failedStore.state else {
            return XCTFail("Expected failed state to stay failed")
        }
        XCTAssertEqual(retainedMessage, originalMessage)
        XCTAssertFalse(failedStore.refreshFailed)

        // loaded keeps its report and does not raise refreshFailed
        let report = try sample()
        let loadedSource = Source(.success(report))
        let loadedStore = SnapshotStore(source: loadedSource)
        await loadedStore.load()
        loadedSource.result = .failure(error)
        await loadedStore.checkForUpdates()
        guard case .loaded(let retained) = loadedStore.state else {
            return XCTFail("Expected loaded state to stay loaded")
        }
        XCTAssertEqual(retained, report)
        XCTAssertFalse(loadedStore.refreshFailed)
    }

    func testSilentCheckDoesNotReplaceWithOlderOrEqualReport() async throws {
        let report = try sample()
        let source = Source(.success(report))
        source.lastDeviceName = "Primary Mac"
        var clock = Date(timeIntervalSince1970: 1_000)
        let store = SnapshotStore(source: source, now: { clock })
        await store.load()

        // older report
        var older = report
        older.generatedAt = "2020-01-01T00:00:00Z"
        source.result = .success(older)
        source.lastDeviceName = "Old Mac"
        await store.checkForUpdates()
        guard case .loaded(let afterOlder) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(afterOlder.generatedAt, report.generatedAt)
        XCTAssertEqual(store.deviceName, "Primary Mac")
        XCTAssertFalse(store.refreshFailed)

        // equal report
        clock = clock.addingTimeInterval(61)
        var equal = report
        equal.currency = "EUR"
        source.result = .success(equal)
        source.lastDeviceName = "Same Mac"
        await store.checkForUpdates()
        guard case .loaded(let afterEqual) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(afterEqual.currency, report.currency)
        XCTAssertEqual(store.deviceName, "Primary Mac")
        XCTAssertFalse(store.refreshFailed)

        // newer report replaces
        clock = clock.addingTimeInterval(61)
        var newer = report
        newer.generatedAt = "2026-10-24T00:00:00Z"
        source.result = .success(newer)
        source.lastDeviceName = "New Mac"
        await store.checkForUpdates()
        guard case .loaded(let afterNewer) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(afterNewer.generatedAt, newer.generatedAt)
        XCTAssertEqual(store.deviceName, "New Mac")
        XCTAssertEqual(store.silentArrivalCount, 0)
    }

    func testSilentCheckMinimumGapAndForce() async throws {
        var clock = Date(timeIntervalSince1970: 1_000)
        let source = Source(.success(nil))
        let store = SnapshotStore(source: source, now: { clock })
        await store.load()
        source.loadCalls = 0

        // Empty state: 5 s minimum gap
        await store.checkForUpdates()
        XCTAssertEqual(source.loadCalls, 1)

        clock = clock.addingTimeInterval(4)
        await store.checkForUpdates()
        XCTAssertEqual(source.loadCalls, 1)

        await store.checkForUpdates(force: true)
        XCTAssertEqual(source.loadCalls, 2)

        clock = clock.addingTimeInterval(5)
        await store.checkForUpdates()
        XCTAssertEqual(source.loadCalls, 3)

        // Loaded state: 60 s minimum gap
        source.result = .success(try sample())
        clock = clock.addingTimeInterval(5)
        await store.checkForUpdates()
        XCTAssertEqual(source.loadCalls, 4)
        guard case .loaded = store.state else { return XCTFail("Expected loaded state") }

        clock = clock.addingTimeInterval(59)
        await store.checkForUpdates()
        XCTAssertEqual(source.loadCalls, 4)

        await store.checkForUpdates(force: true)
        XCTAssertEqual(source.loadCalls, 5)

        clock = clock.addingTimeInterval(60)
        await store.checkForUpdates()
        XCTAssertEqual(source.loadCalls, 6)
    }

    func testSilentCheckRespectsCloudKitRetryAfter() async throws {
        var clock = Date(timeIntervalSince1970: 1_000)
        let source = Source(.success(nil))
        let store = SnapshotStore(source: source, now: { clock })
        await store.load()
        source.loadCalls = 0

        let ckError = CKError(.requestRateLimited, userInfo: [CKErrorRetryAfterKey: NSNumber(value: 120.0)])
        source.result = .failure(SnapshotSourceError.cloudKit(ckError))
        await store.checkForUpdates()
        XCTAssertEqual(source.loadCalls, 1)

        clock = clock.addingTimeInterval(60)
        await store.checkForUpdates(force: true)
        XCTAssertEqual(source.loadCalls, 1)

        source.result = .success(try sample())
        clock = clock.addingTimeInterval(60)
        await store.checkForUpdates()
        XCTAssertEqual(source.loadCalls, 2)
        guard case .loaded = store.state else { return XCTFail("Expected loaded state") }
    }

    func testSilentCheckInSampleModeSetsRealDataAvailableAndKeepsSample() async throws {
        let source = Source(.success(nil))
        let store = SnapshotStore(source: source)
        await store.load()
        await store.loadSample()
        XCTAssertTrue(store.isSampleMode)
        XCTAssertFalse(store.realDataAvailable)
        XCTAssertEqual(store.deviceName, L10n.tr("ios.sample.device_name"))

        var realReport = try sample()
        realReport.generatedAt = "2026-10-24T00:00:00Z"
        source.result = .success(realReport)
        source.lastDeviceName = "Real Mac"
        await store.checkForUpdates()

        XCTAssertTrue(store.isSampleMode)
        XCTAssertTrue(store.realDataAvailable)
        XCTAssertEqual(store.deviceName, L10n.tr("ios.sample.device_name"))
        guard case .loaded(let retained) = store.state else { return XCTFail("Expected sample report") }
        XCTAssertNotEqual(retained.generatedAt, realReport.generatedAt)

        await store.exitSampleMode()
        XCTAssertFalse(store.isSampleMode)
        XCTAssertFalse(store.realDataAvailable)
        XCTAssertEqual(store.deviceName, "Real Mac")
        guard case .loaded(let realLoaded) = store.state else { return XCTFail("Expected real report") }
        XCTAssertEqual(realLoaded.generatedAt, realReport.generatedAt)
    }

    func testSilentCheckInFlightGuardSkipsForcedCheck() async throws {
        let initial = try sample()
        var newer = initial
        newer.generatedAt = "2026-10-24T00:00:00Z"
        let source = Source(.success(initial))
        let store = SnapshotStore(source: source)
        await store.load()
        source.loadCalls = 0
        source.queuedResults = [.success(initial), .success(newer)]

        let entered = expectation(description: "entered silent check")
        source.shouldSuspend = true
        source.onEnterLoad = { entered.fulfill() }

        let task = Task { await store.checkForUpdates() }
        await fulfillment(of: [entered], timeout: 2)

        let forcedTask = Task { await store.checkForUpdates(force: true) }
        for _ in 0..<3 { await Task.yield() }
        XCTAssertEqual(source.loadCalls, 1)

        source.shouldSuspend = false
        source.onEnterLoad = nil
        source.resumeLoad()
        _ = await task.value
        let forcedOutcome = await forcedTask.value

        XCTAssertEqual(forcedOutcome, .updated)
        XCTAssertEqual(source.loadCalls, 2)
        XCTAssertTrue(source.queuedResults.isEmpty)
        guard case .loaded(let loaded) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(loaded.generatedAt, newer.generatedAt)
    }

    func testMultipleForcedChecksDuringOneCheckRunOnlyOneFollowUp() async throws {
        let source = Source(.success(nil))
        let store = SnapshotStore(source: source)
        await store.load()
        source.loadCalls = 0

        let entered = expectation(description: "entered silent check")
        source.shouldSuspend = true
        source.onEnterLoad = { entered.fulfill() }

        let task = Task { await store.checkForUpdates() }
        await fulfillment(of: [entered], timeout: 2)

        let forced1 = Task { await store.checkForUpdates(force: true) }
        let forced2 = Task { await store.checkForUpdates(force: true) }
        for _ in 0..<3 { await Task.yield() }
        XCTAssertEqual(source.loadCalls, 1)

        source.shouldSuspend = false
        source.onEnterLoad = nil
        source.resumeLoad()
        _ = await task.value
        let outcome1 = await forced1.value
        let outcome2 = await forced2.value

        XCTAssertEqual(outcome1, .noSnapshot)
        XCTAssertEqual(outcome2, .noSnapshot)
        XCTAssertEqual(source.loadCalls, 2)
    }

    func testUnforcedCheckDuringRunningCheckRunsNoFollowUp() async throws {
        let source = Source(.success(nil))
        let store = SnapshotStore(source: source)
        await store.load()
        source.loadCalls = 0

        let entered = expectation(description: "entered silent check")
        source.shouldSuspend = true
        source.onEnterLoad = { entered.fulfill() }

        let task = Task { await store.checkForUpdates() }
        await fulfillment(of: [entered], timeout: 2)

        await store.checkForUpdates()
        XCTAssertEqual(source.loadCalls, 1)

        source.shouldSuspend = false
        source.onEnterLoad = nil
        source.resumeLoad()
        await task.value

        XCTAssertEqual(source.loadCalls, 1)
    }

    func testForcedCheckDuringFollowUpCheckRunsAnotherFollowUp() async throws {
        let source = Source(.success(nil))
        let store = SnapshotStore(source: source)
        await store.load()
        source.loadCalls = 0

        let enteredFirst = expectation(description: "entered first check")
        source.shouldSuspend = true
        source.onEnterLoad = { enteredFirst.fulfill() }

        let task = Task { await store.checkForUpdates() }
        await fulfillment(of: [enteredFirst], timeout: 2)

        let forced1 = Task { await store.checkForUpdates(force: true) }
        for _ in 0..<3 { await Task.yield() }
        XCTAssertEqual(source.loadCalls, 1)

        let enteredSecond = expectation(description: "entered follow-up check")
        source.shouldSuspend = true
        source.onEnterLoad = { enteredSecond.fulfill() }
        source.resumeLoad()
        await fulfillment(of: [enteredSecond], timeout: 2)
        XCTAssertEqual(source.loadCalls, 2)

        let forced2 = Task { await store.checkForUpdates(force: true) }
        for _ in 0..<3 { await Task.yield() }
        XCTAssertEqual(source.loadCalls, 2)

        source.shouldSuspend = false
        source.onEnterLoad = nil
        source.resumeLoad()
        _ = await task.value
        _ = await forced1.value
        _ = await forced2.value

        XCTAssertEqual(source.loadCalls, 3)
    }

    func testForcedCheckDuringInitialLoadRunsOneFollowUp() async throws {
        let newer = try sample()
        let source = Source(.success(nil))
        source.queuedResults = [.success(nil), .success(newer)]
        let store = SnapshotStore(source: source)

        let entered = expectation(description: "entered initial load")
        source.shouldSuspend = true
        source.onEnterLoad = { entered.fulfill() }

        let loadTask = Task { await store.load() }
        await fulfillment(of: [entered], timeout: 2)
        guard case .loading = store.state else { return XCTFail("Expected loading state") }

        await store.checkForUpdates(force: true)
        await store.checkForUpdates(force: true)
        XCTAssertEqual(source.loadCalls, 1)

        source.shouldSuspend = false
        source.onEnterLoad = nil
        source.resumeLoad()
        await loadTask.value

        XCTAssertEqual(source.loadCalls, 2)
        XCTAssertTrue(source.queuedResults.isEmpty)
        guard case .loaded(let loaded) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(loaded.generatedAt, newer.generatedAt)
    }

    func testForcedCheckDuringThrowingLoadRunsFollowUp() async throws {
        let source = Source(.success(nil))
        source.queuedResults = [.failure(NSError(domain: "offline", code: 1)), .success(nil)]
        let store = SnapshotStore(source: source)

        let entered = expectation(description: "entered failing load")
        source.shouldSuspend = true
        source.onEnterLoad = { entered.fulfill() }

        let loadTask = Task { await store.load() }
        await fulfillment(of: [entered], timeout: 2)

        await store.checkForUpdates(force: true)
        XCTAssertEqual(source.loadCalls, 1)

        source.shouldSuspend = false
        source.onEnterLoad = nil
        source.resumeLoad()
        await loadTask.value

        XCTAssertEqual(source.loadCalls, 2)
        guard case .empty = store.state else { return XCTFail("Expected empty state after follow-up check") }
    }

    func testForcedCheckDuringCheckWithGenerationChangeStillRunsFollowUp() async throws {
        let initial = try sample()
        var newer = initial
        newer.generatedAt = "2026-10-25T00:00:00Z"
        let mainSource = Source(.success(initial))
        mainSource.lastDeviceName = "Main Mac"
        let silentSource = Source(.success(initial))
        silentSource.lastDeviceName = "Silent Mac"
        silentSource.queuedResults = [.success(initial), .success(newer)]
        let store = SnapshotStore(source: mainSource, silentSource: silentSource)
        await store.load()

        let entered = expectation(description: "entered silent check")
        silentSource.shouldSuspend = true
        silentSource.onEnterLoad = { entered.fulfill() }

        let silentTask = Task { await store.checkForUpdates(force: true) }
        await fulfillment(of: [entered], timeout: 2)

        let forcedTask = Task { await store.checkForUpdates(force: true) }
        for _ in 0..<3 { await Task.yield() }
        XCTAssertEqual(silentSource.loadCalls, 1)

        var refreshed = initial
        refreshed.generatedAt = "2026-10-24T00:00:00Z"
        mainSource.result = .success(refreshed)
        mainSource.lastDeviceName = "Refreshed Mac"
        await store.refresh()

        silentSource.shouldSuspend = false
        silentSource.onEnterLoad = nil
        silentSource.resumeLoad()
        _ = await silentTask.value
        let forcedOutcome = await forcedTask.value

        XCTAssertEqual(forcedOutcome, .updated)
        XCTAssertEqual(silentSource.loadCalls, 2)
        XCTAssertEqual(store.deviceName, "Silent Mac")
        guard case .loaded(let loaded) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(loaded.generatedAt, newer.generatedAt)
    }

    func testRefreshInSampleModeKeepsRealDataAvailable() async throws {
        let source = Source(.success(nil))
        let store = SnapshotStore(source: source)
        await store.load()
        await store.loadSample()
        XCTAssertTrue(store.isSampleMode)
        XCTAssertFalse(store.realDataAvailable)

        var realReport = try sample()
        realReport.generatedAt = "2026-10-24T00:00:00Z"
        source.result = .success(realReport)
        await store.checkForUpdates(force: true)
        XCTAssertTrue(store.realDataAvailable)

        await store.refresh()
        XCTAssertTrue(store.isSampleMode)
        XCTAssertTrue(store.realDataAvailable)
    }

    func testOlderReportFromAnotherAccountReplacesInSilentCheckAndRefresh() async throws {
        var newer = try sample()
        newer.generatedAt = "2026-10-24T00:00:00Z"
        var older = newer
        older.generatedAt = "2020-01-01T00:00:00Z"

        // Silent check path: different account replaces older report and writes widget cache
        let source = Source(.success(newer))
        source.lastDeviceName = "Mac A"
        source.lastAccountCode = "aaa111"
        let store = SnapshotStore(source: source)
        await store.load()

        source.result = .success(older)
        source.lastDeviceName = "Mac B"
        source.lastAccountCode = "bbb222"
        await store.checkForUpdates(force: true)
        guard case .loaded(let afterSilent) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(afterSilent.generatedAt, older.generatedAt)
        XCTAssertEqual(store.deviceName, "Mac B")
        XCTAssertEqual(store.accountCode, "bbb222")
        XCTAssertFalse(store.refreshFailed)
        if WidgetSnapshotCache.cacheFileURL() != nil {
            let cached = WidgetSnapshotCache.read()
            XCTAssertEqual(cached?.generatedAt, older.generatedAt)
            XCTAssertEqual(cached?.deviceName, "Mac B")
        }

        // Refresh path: different account replaces older report, refreshFailed stays false, writes widget cache
        source.result = .success(newer)
        source.lastDeviceName = "Mac A"
        source.lastAccountCode = "aaa111"
        await store.load()

        source.result = .success(older)
        source.lastDeviceName = "Mac B"
        source.lastAccountCode = "bbb222"
        await store.refresh()
        guard case .loaded(let afterRefresh) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(afterRefresh.generatedAt, older.generatedAt)
        XCTAssertEqual(store.deviceName, "Mac B")
        XCTAssertEqual(store.accountCode, "bbb222")
        XCTAssertFalse(store.refreshFailed)
        if WidgetSnapshotCache.cacheFileURL() != nil {
            let cached = WidgetSnapshotCache.read()
            XCTAssertEqual(cached?.generatedAt, older.generatedAt)
            XCTAssertEqual(cached?.deviceName, "Mac B")
        }

        // Same account and older: kept as today
        source.result = .success(newer)
        source.lastDeviceName = "Mac A"
        source.lastAccountCode = "aaa111"
        await store.load()

        source.result = .success(older)
        source.lastDeviceName = "Old Mac A"
        source.lastAccountCode = "aaa111"
        await store.checkForUpdates(force: true)
        guard case .loaded(let afterSameSilent) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(afterSameSilent.generatedAt, newer.generatedAt)
        XCTAssertEqual(store.deviceName, "Mac A")
        XCTAssertFalse(store.refreshFailed)

        await store.refresh()
        guard case .loaded(let afterSameRefresh) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(afterSameRefresh.generatedAt, newer.generatedAt)
        XCTAssertEqual(store.deviceName, "Mac A")
        XCTAssertTrue(store.refreshFailed)

        // Unknown incoming account and older: kept as today
        source.lastAccountCode = nil
        await store.checkForUpdates(force: true)
        guard case .loaded(let afterUnknownSilent) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(afterUnknownSilent.generatedAt, newer.generatedAt)
        XCTAssertEqual(store.deviceName, "Mac A")

        await store.refresh()
        guard case .loaded(let afterUnknownRefresh) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(afterUnknownRefresh.generatedAt, newer.generatedAt)
        XCTAssertEqual(store.deviceName, "Mac A")
        XCTAssertTrue(store.refreshFailed)
    }

    func testSilentResultArrivingAfterLoadSampleIsDiscarded() async throws {
        var realReport = try sample()
        realReport.generatedAt = "2026-10-24T00:00:00Z"
        let source = Source(.success(nil))
        let store = SnapshotStore(source: source)
        await store.load()

        let entered = expectation(description: "entered silent check")
        source.result = .success(realReport)
        source.lastDeviceName = "Real Mac"
        source.shouldSuspend = true
        source.onEnterLoad = { entered.fulfill() }

        let silentTask = Task { await store.checkForUpdates() }
        await fulfillment(of: [entered], timeout: 2)

        source.shouldSuspend = false
        source.onEnterLoad = nil
        await store.loadSample()

        source.resumeLoad()
        await silentTask.value

        XCTAssertTrue(store.isSampleMode)
        XCTAssertFalse(store.realDataAvailable)
        XCTAssertEqual(store.deviceName, L10n.tr("ios.sample.device_name"))
        XCTAssertEqual(store.silentArrivalCount, 0)
        guard case .loaded(let current) = store.state else { return XCTFail("Expected sample report") }
        XCTAssertNotEqual(current.generatedAt, realReport.generatedAt)
    }

    func testSilentCheckEmptyWithSignedOutMovesFailedToEmpty() async throws {
        let source = Source(.failure(NSError(domain: "net", code: 1)))
        let store = SnapshotStore(source: source)
        await store.load()
        guard case .failed = store.state else { return XCTFail("Expected failed state") }

        source.result = .success(nil)
        source.lastAccountCode = nil
        source.lastICloudSignedOut = true
        await store.checkForUpdates()

        guard case .empty = store.state else { return XCTFail("Expected empty state when signed out") }
        XCTAssertTrue(store.iCloudSignedOut)
    }

    func testSilentCheckEmptyWhenAvailableMovesFailedToEmptyAndThrowKeepsFailed() async throws {
        let source = Source(.failure(NSError(domain: "net", code: 1)))
        let store = SnapshotStore(source: source)
        await store.load()
        guard case .failed(let originalMessage) = store.state else {
            return XCTFail("Expected failed state")
        }

        source.result = .failure(NSError(domain: "still-offline", code: 2))
        await store.checkForUpdates(force: true)
        guard case .failed(let retainedMessage) = store.state else {
            return XCTFail("Expected failed state to stay failed when silent check throws")
        }
        XCTAssertEqual(retainedMessage, originalMessage)
        XCTAssertFalse(store.refreshFailed)

        source.result = .success(nil)
        source.lastAccountCode = "abc123"
        source.lastICloudSignedOut = false
        await store.checkForUpdates(force: true)

        guard case .empty = store.state else {
            return XCTFail("Expected empty state after successful empty silent check")
        }
        XCTAssertFalse(store.iCloudSignedOut)
        XCTAssertEqual(store.accountCode, "abc123")
    }

    func testSilentCheckUsesSeparateSilentSource() async throws {
        let report = try sample()
        let mainSource = Source(.success(nil))
        mainSource.lastDeviceName = "Main Mac"
        let silentSource = Source(.success(report))
        silentSource.lastDeviceName = "Silent Mac"
        let store = SnapshotStore(source: mainSource, silentSource: silentSource)

        await store.load()
        XCTAssertEqual(mainSource.loadCalls, 1)
        XCTAssertEqual(silentSource.loadCalls, 0)
        XCTAssertEqual(store.deviceName, "Main Mac")
        guard case .empty = store.state else { return XCTFail("Expected empty state") }

        await store.checkForUpdates()
        XCTAssertEqual(mainSource.loadCalls, 1)
        XCTAssertEqual(silentSource.loadCalls, 1)
        XCTAssertEqual(store.deviceName, "Silent Mac")
        guard case .loaded(let loaded) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(loaded, report)

        var refreshed = report
        refreshed.generatedAt = "2026-10-24T00:00:00Z"
        mainSource.result = .success(refreshed)
        mainSource.lastDeviceName = "Refreshed Mac"
        await store.refresh()
        XCTAssertEqual(mainSource.loadCalls, 2)
        XCTAssertEqual(silentSource.loadCalls, 1)
        XCTAssertEqual(store.deviceName, "Refreshed Mac")
        guard case .loaded(let afterRefresh) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(afterRefresh.generatedAt, refreshed.generatedAt)
    }

    func testInFlightSilentCheckDiscardedAfterRefresh() async throws {
        let initial = try sample()
        let mainSource = Source(.success(initial))
        mainSource.lastDeviceName = "Main Mac"
        var silentReport = initial
        silentReport.generatedAt = "2026-10-25T00:00:00Z"
        let silentSource = Source(.success(silentReport))
        silentSource.lastDeviceName = "Silent Mac"
        let store = SnapshotStore(source: mainSource, silentSource: silentSource)
        await store.load()

        let entered = expectation(description: "entered silent check")
        silentSource.shouldSuspend = true
        silentSource.onEnterLoad = { entered.fulfill() }

        let silentTask = Task { await store.checkForUpdates(force: true) }
        await fulfillment(of: [entered], timeout: 2)

        var refreshed = initial
        refreshed.generatedAt = "2026-10-24T00:00:00Z"
        mainSource.result = .success(refreshed)
        mainSource.lastDeviceName = "Refreshed Mac"
        await store.refresh()

        silentSource.shouldSuspend = false
        silentSource.onEnterLoad = nil
        silentSource.resumeLoad()
        await silentTask.value

        XCTAssertEqual(store.deviceName, "Refreshed Mac")
        XCTAssertEqual(store.silentArrivalCount, 0)
        guard case .loaded(let current) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(current.generatedAt, refreshed.generatedAt)
    }

    func testStaleRefreshAfterSilentCheckKeepsNewerReportWithoutFailure() async throws {
        let initial = try sample()
        var newer = initial
        newer.generatedAt = "2026-10-25T00:00:00Z"
        let mainSource = Source(.success(initial))
        mainSource.lastDeviceName = "Main Mac"
        let silentSource = Source(.success(newer))
        silentSource.lastDeviceName = "Silent Mac"
        let store = SnapshotStore(source: mainSource, silentSource: silentSource)
        await store.load()

        let entered = expectation(description: "entered refresh")
        mainSource.shouldSuspend = true
        mainSource.onEnterLoad = { entered.fulfill() }

        let refreshTask = Task { await store.refresh() }
        await fulfillment(of: [entered], timeout: 2)

        await store.checkForUpdates(force: true)
        guard case .loaded(let afterSilent) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(afterSilent.generatedAt, newer.generatedAt)
        XCTAssertEqual(store.deviceName, "Silent Mac")

        mainSource.shouldSuspend = false
        mainSource.onEnterLoad = nil
        mainSource.resumeLoad()
        await refreshTask.value

        XCTAssertFalse(store.refreshFailed)
        XCTAssertEqual(store.deviceName, "Silent Mac")
        guard case .loaded(let current) = store.state else { return XCTFail("Expected loaded state") }
        XCTAssertEqual(current.generatedAt, newer.generatedAt)
    }

    func testOnboardingWaitingStep1ContainsLocalizedSyncTabAndToggleNames() throws {
        for lang in L10n.supportedLanguages {
            let table = try XCTUnwrap(L10n.allStrings(for: lang), "no strings table for \(lang)")
            let step1 = try XCTUnwrap(table["ios.onboarding.waiting.step1"], "missing ios.onboarding.waiting.step1 in \(lang)")
            let syncTab = try XCTUnwrap(table["settings.tab.sync"], "missing settings.tab.sync in \(lang)")
            let syncEnable = try XCTUnwrap(table["settings.sync.enable"], "missing settings.sync.enable in \(lang)")
            XCTAssertTrue(step1.contains(syncTab), "\(lang) ios.onboarding.waiting.step1 should contain settings.tab.sync (\(syncTab)): \(step1)")
            XCTAssertTrue(step1.contains(syncEnable), "\(lang) ios.onboarding.waiting.step1 should contain settings.sync.enable (\(syncEnable)): \(step1)")
        }
    }

    func testRemainingPercentHelper() {
        XCTAssertEqual(QuotaStyle.remainingPercent(fromUsed: 13), 87)
        XCTAssertEqual(QuotaStyle.remainingPercent(fromUsed: -10), 100)
        XCTAssertEqual(QuotaStyle.remainingPercent(fromUsed: 120), 0)
        XCTAssertNil(QuotaStyle.remainingPercent(fromUsed: nil))
        XCTAssertNil(QuotaStyle.remainingPercent(fromUsed: .nan))
    }

    func testTodayStatusHelper() throws {
        var report = try sample()
        report.timezone = "Asia/Shanghai" // UTC+8
        report.generatedAt = "2026-12-22T15:00:00Z" // 2026-12-22 23:00 in Shanghai

        let sameDay = try XCTUnwrap(ReportDates.parseTimestamp("2026-12-22T15:59:00Z")) // 23:59 in Shanghai
        let afterMidnight = try XCTUnwrap(ReportDates.parseTimestamp("2026-12-22T16:01:00Z")) // 2026-12-23 00:01 in Shanghai

        XCTAssertFalse(TodayStatus.isUnknown(range: .today, report: report, now: sameDay))
        XCTAssertTrue(TodayStatus.isUnknown(range: .today, report: report, now: afterMidnight))
        XCTAssertFalse(TodayStatus.isUnknown(range: .all, report: report, now: afterMidnight))
        XCTAssertFalse(TodayStatus.isUnknown(range: .days7, report: report, now: afterMidnight))
    }

    func testCheckForUpdatesReturnsOutcomes() async throws {
        var clock = Date(timeIntervalSince1970: 2_000)
        let source = Source(.success(nil))
        let store = SnapshotStore(source: source, now: { clock })
        await store.load()

        // No snapshot
        let emptyOutcome = await store.checkForUpdates(force: true)
        XCTAssertEqual(emptyOutcome, .noSnapshot)

        // Failed (non-rate-limit error)
        source.result = .failure(NSError(domain: "offline", code: 1, userInfo: [NSLocalizedDescriptionKey: "no network"]))
        let failedOutcome = await store.checkForUpdates(force: true)
        XCTAssertEqual(failedOutcome, .failed("no network"))

        // Rate-limited error sets retryAfter; subsequent forced check returns .rateLimited
        let ckError = CKError(.requestRateLimited, userInfo: [CKErrorRetryAfterKey: NSNumber(value: 60.0)])
        source.result = .failure(SnapshotSourceError.cloudKit(ckError))
        let rateLimitedOutcome = await store.checkForUpdates(force: true)
        XCTAssertEqual(rateLimitedOutcome, .rateLimited)

        clock = clock.addingTimeInterval(30)
        let stillLimitedOutcome = await store.checkForUpdates(force: true)
        XCTAssertEqual(stillLimitedOutcome, .rateLimited)

        // After retryAfter expires, snapshot updates -> .updated
        clock = clock.addingTimeInterval(31)
        let report = try sample()
        source.result = .success(report)
        let updatedOutcome = await store.checkForUpdates(force: true)
        XCTAssertEqual(updatedOutcome, .updated)

        // Unforced within minGap -> .rateLimited
        let throttledOutcome = await store.checkForUpdates(force: false)
        XCTAssertEqual(throttledOutcome, .rateLimited)
    }

    func testForcedCheckDuringRunningCheckWaitsAndGetsFollowUpOutcome() async throws {
        let source = Source(.success(nil))
        let store = SnapshotStore(source: source)
        await store.load()
        source.queuedResults = [
            .success(nil),
            .failure(NSError(domain: "offline", code: 1, userInfo: [NSLocalizedDescriptionKey: "boom"])),
        ]

        let enteredFirst = expectation(description: "entered first check")
        source.shouldSuspend = true
        source.onEnterLoad = { enteredFirst.fulfill() }

        let firstTask = Task { await store.checkForUpdates() }
        await fulfillment(of: [enteredFirst], timeout: 2)

        var forcedFinished = false
        let forcedTask = Task { () -> SnapshotStore.CheckOutcome in
            let outcome = await store.checkForUpdates(force: true)
            forcedFinished = true
            return outcome
        }
        for _ in 0..<3 { await Task.yield() }
        XCTAssertFalse(forcedFinished, "Forced check must wait for the running check and follow-up")

        let enteredSecond = expectation(description: "entered follow-up check")
        source.onEnterLoad = { enteredSecond.fulfill() }
        source.resumeLoad()
        await fulfillment(of: [enteredSecond], timeout: 2)
        XCTAssertFalse(forcedFinished, "Forced check must still wait for the follow-up check")

        source.shouldSuspend = false
        source.onEnterLoad = nil
        source.resumeLoad()

        _ = await firstTask.value
        let outcome = await forcedTask.value
        XCTAssertTrue(forcedFinished)
        XCTAssertEqual(outcome, .failed("boom"))
    }

    func testWidgetCacheIsNotReplacedByAnOlderSnapshot() throws {
        let url = FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString)
            .appendingPathComponent("widget-snapshot.json")
        defer { try? FileManager.default.removeItem(at: url.deletingLastPathComponent()) }
        var older = try sample()
        older.generatedAt = "2026-10-01T00:00:00Z"
        var newer = older
        newer.generatedAt = "2026-10-02T00:00:00Z"

        // 后台刷新：旧的不写，一样的不算变化。
        XCTAssertTrue(try WidgetSnapshotCache.writeIfChanged(report: newer, deviceName: "Mac", to: url))
        XCTAssertFalse(try WidgetSnapshotCache.writeIfChanged(report: older, deviceName: "Mac", to: url))
        XCTAssertFalse(try WidgetSnapshotCache.writeIfChanged(report: newer, deviceName: "Mac", to: url))
        XCTAssertEqual(WidgetSnapshotCache.read(from: url)?.generatedAt, newer.generatedAt)

        // 小组件拉取：拉到旧的就用缓存，拉到新的才写。
        let old = WidgetSnapshot(report: older, deviceName: "Mac")
        let kept = WidgetSnapshotCache.newest(fetched: old, cached: WidgetSnapshotCache.read(from: url), fileURL: url)
        XCTAssertEqual(kept?.generatedAt, newer.generatedAt)
        XCTAssertEqual(WidgetSnapshotCache.read(from: url)?.generatedAt, newer.generatedAt)
        newer.generatedAt = "2026-10-03T00:00:00Z"
        let fresh = WidgetSnapshot(report: newer, deviceName: "Mac")
        let used = WidgetSnapshotCache.newest(fetched: fresh, cached: WidgetSnapshotCache.read(from: url), fileURL: url)
        XCTAssertEqual(used?.generatedAt, newer.generatedAt)
        XCTAssertEqual(WidgetSnapshotCache.read(from: url)?.generatedAt, newer.generatedAt)

        // Mac 的时钟曾经走快：缓存停在未来，之后正常的快照要能替换它。
        let formatter = ISO8601DateFormatter()
        newer.generatedAt = formatter.string(from: Date().addingTimeInterval(30 * 86400))
        XCTAssertTrue(try WidgetSnapshotCache.writeIfChanged(report: newer, deviceName: "Mac", to: url))
        newer.generatedAt = formatter.string(from: Date())
        XCTAssertTrue(try WidgetSnapshotCache.writeIfChanged(report: newer, deviceName: "Mac", to: url))
        XCTAssertEqual(WidgetSnapshotCache.read(from: url)?.generatedAt, newer.generatedAt)
    }
}

final class CloudKitMetadataTests: XCTestCase {
    func testFailedLatestFetchIsNotReportedAsNoSnapshot() async {
        do {
            let records = try await CloudKitSnapshotSource.combinedMetadata(
                fetchLatest: { throw CKError(.networkFailure) },
                fetchQuery: { throw CKError(.invalidArguments) }
            )
            XCTFail("Expected the latest-record error, got \(records.count) records")
        } catch let error as CKError {
            XCTAssertEqual(error.code, .networkFailure)
        } catch {
            XCTFail("Unexpected error \(error)")
        }
    }

    func testFailedLatestFetchWithEmptyQueryIsAnError() async {
        do {
            _ = try await CloudKitSnapshotSource.combinedMetadata(
                fetchLatest: { throw CKError(.serviceUnavailable) },
                fetchQuery: { [] }
            )
            XCTFail("Expected the latest-record error")
        } catch let error as CKError {
            XCTAssertEqual(error.code, .serviceUnavailable)
        } catch {
            XCTFail("Unexpected error \(error)")
        }
    }

    func testMissingLatestRecordWithUnqueryableTypeIsStillNoSnapshot() async throws {
        let records = try await CloudKitSnapshotSource.combinedMetadata(
            fetchLatest: { nil },
            fetchQuery: { throw CKError(.invalidArguments) }
        )
        XCTAssertTrue(records.isEmpty)
    }

    func testFailedLatestFetchFallsBackToQueryRecords() async throws {
        let record = CKRecord(recordType: "Snapshot", recordID: CKRecord.ID(recordName: "device-1"))
        let records = try await CloudKitSnapshotSource.combinedMetadata(
            fetchLatest: { throw CKError(.networkFailure) },
            fetchQuery: { [record] }
        )
        XCTAssertEqual(records.map(\.recordID.recordName), ["device-1"])
    }
}
