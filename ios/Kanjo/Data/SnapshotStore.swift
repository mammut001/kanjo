import CloudKit
import Foundation
import KanjoCore
import Observation
import os
#if canImport(WidgetKit)
import WidgetKit
#endif

@MainActor
@Observable
final class SnapshotStore {
    enum State {
        case loading
        case empty
        case failed(String)
        case loaded(UsageReport)
    }

    enum CheckOutcome: Equatable, Sendable {
        case updated
        case noSnapshot
        case failed(String)
        case rateLimited
    }

    private(set) var state: State = .loading
    private(set) var deviceName: String?
    private(set) var accountCode: String?
    private(set) var isSampleMode: Bool = false
    /// 没有快照的原因是这台 iPhone 没登录 iCloud，空状态据此给出专门提示。
    private(set) var iCloudSignedOut = false
    private(set) var refreshFailed = false
    /// 示例模式下检测到 Mac 的真实快照已到达。
    private(set) var realDataAvailable = false
    /// 静默检查首次把 `.empty` 换成真实快照时递增，供视图触发触觉反馈。
    private(set) var silentArrivalCount = 0
    private let source: SnapshotSource
    private let silentSource: SnapshotSource
    private let now: () -> Date
    private var activeCheckTask: Task<CheckOutcome, Never>?
    private var pendingForcedCheck = false
    private var lastCheckAttemptAt: Date?
    private var retryAfterDate: Date?
    private var generation = 0

    private static let sampleMaxAge: TimeInterval = 3600

    init(
        source: SnapshotSource? = nil,
        silentSource: SnapshotSource? = nil,
        now: @escaping () -> Date = Date.init
    ) {
        let resolvedSource = source ?? Self.defaultSource(now: now)
        self.source = resolvedSource
        self.silentSource = silentSource ?? (source == nil ? Self.defaultSource(now: now) : resolvedSource)
        self.now = now
    }

    static func defaultSource(
        arguments: [String] = CommandLine.arguments,
        now: @escaping () -> Date = Date.init
    ) -> SnapshotSource {
        if arguments.contains("-useSampleSnapshot") {
            SyncLog.sync.info("fallback to sample: -useSampleSnapshot argument")
            return BundledSampleSnapshotSource(now: now)
        }
        return CloudKitSnapshotSource()
    }

    func loadSample() async {
        generation &+= 1
        if !isSampleMode {
            realDataAvailable = false
        }
        isSampleMode = true
        if WidgetSnapshotCache.setSampleMode(true) {
            Self.reloadWidgets()
        }
        // 示例模式下只有买过才算解锁（评审员可以在付费墙里购买）。
        ProStore.shared.syncFromDefaults(reloadIfChanged: false)
        refreshFailed = false
        state = .loading
        do {
            let sampleSource = resolvedSampleSource()
            if let report = try await sampleSource.load() {
                deviceName = L10n.tr("ios.sample.device_name")
                accountCode = nil
                iCloudSignedOut = false
                state = .loaded(report)
                SyncLog.sync.info("sample snapshot loaded")
            } else {
                state = .failed(L10n.tr("ios.sample.not_found"))
            }
        } catch {
            state = .failed(error.localizedDescription)
        }
        await runPendingForcedCheck()
    }

    func exitSampleMode() async {
        generation &+= 1
        realDataAvailable = false
        isSampleMode = false
        await load()
    }

    func load() async {
        let usingBundledSample = (source is BundledSampleSnapshotSource)
        isSampleMode = usingBundledSample
        realDataAvailable = false
        if WidgetSnapshotCache.setSampleMode(usingBundledSample) {
            Self.reloadWidgets()
        }
        ProStore.shared.syncFromDefaults(reloadIfChanged: false)
        SyncLog.sync.info("load started: source \(String(describing: type(of: self.source)), privacy: .public)")
        await load(preserveState: false)
    }

    func refresh() async {
        await load(preserveState: true)
    }

    @discardableResult
    func checkForUpdates(force: Bool = false) async -> CheckOutcome {
        await refreshSampleIfStale()

        guard !(source is BundledSampleSnapshotSource), !(silentSource is BundledSampleSnapshotSource) else {
            pendingForcedCheck = false
            return .noSnapshot
        }

        if let running = activeCheckTask {
            if force {
                pendingForcedCheck = true
                return await running.value
            }
            return .rateLimited
        }

        if case .loading = state {
            if force { pendingForcedCheck = true }
            return .rateLimited
        }

        let currentTime = now()
        if let retryAfterDate, currentTime < retryAfterDate {
            return .rateLimited
        }
        if !force, let lastCheckAttemptAt {
            let minGap: TimeInterval
            if case .loaded = state, !isSampleMode {
                minGap = 60
            } else {
                minGap = 5
            }
            if currentTime.timeIntervalSince(lastCheckAttemptAt) < minGap {
                return .rateLimited
            }
        }

        let task = Task<CheckOutcome, Never> { @MainActor in
            defer { self.activeCheckTask = nil }
            var currentForce = force
            var lastOutcome: CheckOutcome = .noSnapshot
            while true {
                guard !(self.source is BundledSampleSnapshotSource), !(self.silentSource is BundledSampleSnapshotSource) else {
                    self.pendingForcedCheck = false
                    return .noSnapshot
                }
                if case .loading = self.state {
                    if currentForce { self.pendingForcedCheck = true }
                    return .rateLimited
                }

                let attemptTime = self.now()
                if let retryAfterDate = self.retryAfterDate, attemptTime < retryAfterDate {
                    self.pendingForcedCheck = false
                    return .rateLimited
                }
                if !currentForce, let lastCheckAttemptAt = self.lastCheckAttemptAt {
                    let minGap: TimeInterval
                    if case .loaded = self.state, !self.isSampleMode {
                        minGap = 60
                    } else {
                        minGap = 5
                    }
                    if attemptTime.timeIntervalSince(lastCheckAttemptAt) < minGap {
                        return .rateLimited
                    }
                }

                self.lastCheckAttemptAt = attemptTime
                lastOutcome = await self.performSilentCheck()

                guard self.pendingForcedCheck else {
                    return lastOutcome
                }
                self.pendingForcedCheck = false
                currentForce = true
            }
        }
        activeCheckTask = task
        return await task.value
    }

    private func performSilentCheck() async -> CheckOutcome {
        let checkGeneration = generation
        let startedInSampleMode = isSampleMode
        let startedEmpty: Bool
        if case .empty = state {
            startedEmpty = true
        } else {
            startedEmpty = false
        }

        do {
            let report = try await silentSource.load()
            guard generation == checkGeneration else { return .noSnapshot }

            if startedInSampleMode {
                if report != nil {
                    realDataAvailable = true
                    SyncLog.sync.info("silent check finished: real snapshot available in sample mode")
                    return .updated
                }
                return .noSnapshot
            }

            guard let report else {
                if case .loaded = state { return .noSnapshot }
                accountCode = silentSource.lastAccountCode
                iCloudSignedOut = silentSource.lastICloudSignedOut
                if case .failed = state {
                    state = .empty
                }
                SyncLog.sync.info("silent check finished: no snapshot")
                return .noSnapshot
            }

            let accountChanged = Self.isDifferentAccount(
                current: accountCode,
                incoming: silentSource.lastAccountCode
            )
            if !accountChanged, case .loaded(let previous) = state {
                guard let comparison = Self.compareTimestamps(report, to: previous) else {
                    SyncLog.sync.info("silent check finished: snapshot timestamp unavailable")
                    return .noSnapshot
                }
                switch comparison {
                case .orderedAscending:
                    SyncLog.sync.info("silent check finished: snapshot older than current")
                    return .noSnapshot
                case .orderedSame:
                    refreshFailed = false
                    accountCode = silentSource.lastAccountCode
                    iCloudSignedOut = false
                    SyncLog.sync.info("silent check finished: snapshot unchanged")
                    return .noSnapshot
                case .orderedDescending:
                    break
                }
            }

            applyReport(report, from: silentSource, forceCacheWrite: accountChanged)
            if startedEmpty {
                silentArrivalCount &+= 1
            }
            SyncLog.sync.info("silent check finished: snapshot updated")
            return .updated
        } catch {
            guard generation == checkGeneration else { return .noSnapshot }
            let delay = Self.retryAfterSeconds(from: error)
            if let delay {
                retryAfterDate = now().addingTimeInterval(delay)
                SyncLog.sync.info("silent check deferred for \(delay, privacy: .public)s due to CKError retryAfter")
            }
            if let ckError = error as? CKError {
                SyncLog.sync.error("silent check failed: CKError code \(ckError.code.rawValue, privacy: .public), description \(ckError.localizedDescription, privacy: .private)")
            } else {
                SyncLog.sync.error("silent check failed: \(String(describing: type(of: error)), privacy: .public), description \(error.localizedDescription, privacy: .private)")
            }
            if delay != nil {
                return .rateLimited
            }
            return .failed(error.localizedDescription)
        }
    }

    private func runPendingForcedCheck() async {
        guard pendingForcedCheck else { return }
        guard activeCheckTask == nil else { return }
        if case .loading = state { return }
        pendingForcedCheck = false
        await checkForUpdates(force: true)
    }

    private func load(preserveState: Bool) async {
        generation &+= 1
        if isSampleMode {
            if preserveState {
                await loadSample()
                return
            }
            if !(source is BundledSampleSnapshotSource) {
                isSampleMode = false
                realDataAvailable = false
            }
        }
        if !preserveState {
            state = .loading
            refreshFailed = false
        }
        let startedGeneratedAt: String?
        if preserveState, case .loaded(let startedReport) = state {
            startedGeneratedAt = startedReport.generatedAt
        } else {
            startedGeneratedAt = nil
        }
        do {
            let report = try await source.load()
            let accountChanged = Self.isDifferentAccount(
                current: accountCode,
                incoming: source.lastAccountCode
            )
            if preserveState, case .loaded(let previous) = state {
                if let report {
                    if !accountChanged,
                       let previousDate = ReportDates.parseTimestamp(previous.generatedAt),
                       let newDate = ReportDates.parseTimestamp(report.generatedAt),
                       newDate < previousDate {
                        if previous.generatedAt == startedGeneratedAt {
                            refreshFailed = true
                        } else {
                            SyncLog.sync.info("load finished: older snapshot arrived after newer update")
                        }
                    } else {
                        applyReport(report, from: source, forceCacheWrite: accountChanged)
                        SyncLog.sync.info("load finished: snapshot decoded")
                    }
                } else {
                    refreshFailed = true
                }
            } else if let report {
                applyReport(report, from: source, forceCacheWrite: accountChanged)
                SyncLog.sync.info("load finished: snapshot decoded")
            } else {
                refreshFailed = false
                deviceName = source.lastDeviceName
                accountCode = source.lastAccountCode
                iCloudSignedOut = source.lastICloudSignedOut
                state = .empty
                SyncLog.sync.info("load finished: no snapshot, showing empty state")
            }
        } catch {
            if let ckError = error as? CKError {
                SyncLog.sync.error("load failed: CKError code \(ckError.code.rawValue, privacy: .public), description \(ckError.localizedDescription, privacy: .private)")
            } else {
                SyncLog.sync.error("load failed: \(String(describing: type(of: error)), privacy: .public), description \(error.localizedDescription, privacy: .private)")
            }
            if preserveState, case .loaded = state {
                refreshFailed = true
            } else {
                state = .failed(error.localizedDescription)
            }
        }
        await runPendingForcedCheck()
    }

    private func applyReport(
        _ report: UsageReport,
        from loadedSource: SnapshotSource,
        forceCacheWrite: Bool = false
    ) {
        refreshFailed = false
        realDataAvailable = false
        deviceName = loadedSource.lastDeviceName
        accountCode = loadedSource.lastAccountCode
        iCloudSignedOut = false
        state = .loaded(report)
        if !isSampleMode && !(loadedSource is BundledSampleSnapshotSource) {
            let changed = try? WidgetSnapshotCache.writeIfChanged(
                report: report,
                deviceName: deviceName,
                allowOlder: forceCacheWrite
            )
            if changed == true {
                Self.reloadWidgets()
            }
        }
    }

    private func resolvedSampleSource() -> BundledSampleSnapshotSource {
        if let bundled = source as? BundledSampleSnapshotSource {
            return bundled
        }
        return BundledSampleSnapshotSource(now: now)
    }

    private func refreshSampleIfStale() async {
        guard isSampleMode, case .loaded(let currentReport) = state else { return }
        let sampleSource = resolvedSampleSource()
        let currentTime = now()
        let currentTimeZone = sampleSource.timeZone()
        guard Self.isSampleStale(currentReport, now: currentTime, timeZone: currentTimeZone) else { return }

        let refreshGeneration = generation
        do {
            guard let refreshed = try await sampleSource.load() else { return }
            guard generation == refreshGeneration, isSampleMode, case .loaded = state else { return }
            state = .loaded(refreshed)
            SyncLog.sync.info("sample snapshot silently refreshed")
        } catch {
            SyncLog.sync.error("sample snapshot silent refresh failed: \(error.localizedDescription, privacy: .private)")
        }
    }

    private static func isSampleStale(_ report: UsageReport, now currentTime: Date, timeZone: TimeZone) -> Bool {
        guard report.timezone == timeZone.identifier else { return true }
        guard let generatedAt = ReportDates.parseTimestamp(report.generatedAt) else { return true }
        if currentTime.timeIntervalSince(generatedAt) > sampleMaxAge {
            return true
        }
        let calendar = RangeEngine.calendar(timezone: timeZone)
        return RangeEngine.dayString(generatedAt, calendar: calendar) != RangeEngine.dayString(currentTime, calendar: calendar)
    }

    private static func isDifferentAccount(current: String?, incoming: String?) -> Bool {
        guard let current, !current.isEmpty,
              let incoming, !incoming.isEmpty else {
            return false
        }
        return current != incoming
    }

    private static func compareTimestamps(_ candidate: UsageReport, to previous: UsageReport) -> ComparisonResult? {
        guard let previousDate = ReportDates.parseTimestamp(previous.generatedAt),
              let candidateDate = ReportDates.parseTimestamp(candidate.generatedAt) else {
            return nil
        }
        return candidateDate.compare(previousDate)
    }

    private static func retryAfterSeconds(from error: Error) -> TimeInterval? {
        let underlying: Error
        if case SnapshotSourceError.cloudKit(let inner) = error {
            underlying = inner
        } else {
            underlying = error
        }
        if let ckError = underlying as? CKError, let delay = ckError.retryAfterSeconds, delay > 0 {
            return delay
        }
        return nil
    }

    private static func reloadWidgets() {
        #if canImport(WidgetKit)
        WidgetCenter.shared.reloadAllTimelines()
        #endif
    }
}
