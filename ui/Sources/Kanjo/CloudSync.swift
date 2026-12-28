import Foundation
import KanjoCore
import SwiftUI
import os

#if canImport(CloudKit)
import CloudKit

@MainActor
final class CloudSyncStore: ObservableObject {
    static let shared = CloudSyncStore()
    static let logger = Logger(subsystem: "com.lanshuagent.kanjo", category: "sync")

    enum Status: Equatable {
        case off
        case waitingForICloud
        case uploaded(Date)
        case failed(String)
    }

    @Published private(set) var status: Status
    /// 当前 iCloud 账户识别码（ICloudAccountCode），设置页显示，方便和手机核对。
    @Published private(set) var accountCode: String?

    private let defaults: UserDefaults
    private var inFlight = false
    private var pendingReport: UsageReport?
    private var forceNextUpload = false

    init(defaults: UserDefaults = AppDefaults.store) {
        self.defaults = defaults
        if defaults.bool(forKey: SettingsKeys.cloudSyncEnabled) {
            if AppDefaults.suiteName() == nil && !CloudKitEntitlement.hasContainer() {
                status = .failed(L10n.tr("settings.sync.status.not_configured"))
            } else {
                status = Self.storedUploadDate(defaults: defaults).map(Status.uploaded) ?? .waitingForICloud
            }
        } else {
            status = .off
        }
    }

    var isEnabled: Bool {
        defaults.bool(forKey: SettingsKeys.cloudSyncEnabled)
    }

    var hideProjectNames: Bool {
        defaults.bool(forKey: SettingsKeys.cloudSyncHideProjectNames)
    }

    func setEnabled(_ enabled: Bool) {
        guard enabled else {
            status = .off
            return
        }
        if AppDefaults.suiteName() == nil && !CloudKitEntitlement.hasContainer() {
            status = .failed(L10n.tr("settings.sync.status.not_configured"))
            return
        }
        status = Self.storedUploadDate(defaults: defaults).map(Status.uploaded) ?? .waitingForICloud
    }

    func loadAccountCode() async {
        guard isEnabled, AppDefaults.suiteName() == nil, CloudKitEntitlement.hasContainer() else {
            accountCode = nil
            return
        }
        accountCode = await ICloudAccountCode.fetch()
    }

    func resetUploadState() {
        defaults.removeObject(forKey: SettingsKeys.cloudSyncLastUploadHash)
        defaults.removeObject(forKey: SettingsKeys.cloudSyncLastFingerprint)
        forceNextUpload = true
    }

    /// 由开关统一触发副作用，避免欢迎窗口与设置页同时打开时重复执行。
    func setUserEnabled(_ enabled: Bool, reportStore: ReportStore? = nil) {
        let wasEnabled = defaults.bool(forKey: SettingsKeys.cloudSyncEnabled)
        guard wasEnabled != enabled else { return }
        defaults.set(enabled, forKey: SettingsKeys.cloudSyncEnabled)
        setEnabled(enabled)
        Task { await loadAccountCode() }
        if enabled {
            resetUploadState()
            let store = reportStore ?? ReportStore.shared
            if !store.isLoading {
                store.refresh()
            }
        }
    }

    var statusText: String {
        switch status {
        case .off:
            return L10n.tr("settings.sync.status.off")
        case .waitingForICloud:
            return L10n.tr("settings.sync.status.waiting")
        case .uploaded(let date):
            return L10n.tr("settings.sync.status.uploaded", SettingsView.clock(date))
        case .failed(let message):
            return L10n.tr("settings.sync.status.failed", message)
        }
    }

    var statusColor: Color {
        switch status {
        case .off, .waitingForICloud, .uploaded:
            return .secondary
        case .failed:
            return .red
        }
    }

    func reportDidRefresh(_ report: UsageReport) {
        guard isEnabled else {
            status = .off
            Self.logger.info("sync skipped: toggle off")
            return
        }
        guard !SnapshotConfig.isSnapshotMode else {
            Self.logger.info("sync skipped: snapshot mode")
            return
        }
        guard AppDefaults.suiteName() == nil else {
            Self.logger.info("sync skipped: test defaults suite")
            return
        }
        Task { await performSync(report) }
    }

    private func performSync(_ report: UsageReport) async {
        if inFlight {
            Self.logger.info("sync deferred: another sync is in flight")
            pendingReport = report
            return
        }
        inFlight = true
        defer {
            inFlight = false
            if let next = pendingReport {
                pendingReport = nil
                Task { await performSync(next) }
            }
        }

        do {
            guard isEnabled else {
                status = .off
                Self.logger.info("sync skipped: toggle off")
                return
            }

            guard CloudKitEntitlement.hasContainer() else {
                Self.logger.error("sync skipped: no CloudKit entitlement")
                status = .failed(L10n.tr("settings.sync.status.not_configured"))
                return
            }

            let fingerprint = SyncFingerprint.make(for: report)
            let force = forceNextUpload
            if force {
                forceNextUpload = false
            }
            if !force,
               let lastUploaded = Self.storedUploadDate(defaults: defaults),
               Date().timeIntervalSince(lastUploaded) < 15 * 60,
               defaults.string(forKey: SettingsKeys.cloudSyncLastFingerprint) == fingerprint {
                let minutes = Int(Date().timeIntervalSince(lastUploaded) / 60)
                Self.logger.info("sync skipped: fingerprint unchanged, last upload \(minutes, privacy: .public) min ago")
                status = .uploaded(lastUploaded)
                return
            }
            if force {
                Self.logger.info("sync forced: upload state was reset")
            }

            let account = try await accountStatus()
            guard account == .available else {
                Self.logger.info("sync skipped: iCloud account status \(Self.accountCode(account), privacy: .public)")
                status = .waitingForICloud
                return
            }
            Self.logger.info("sync started: iCloud account available")
            if accountCode == nil {
                accountCode = await ICloudAccountCode.fetch()
            }

            let source = CLIDataSource(
                command: CLILaunch.command(defaults: defaults),
                workingDirectory: CLILaunch.workingDirectory(defaults: defaults)
            )
            let hideNames = hideProjectNames
            Self.logger.info("export started: hide project names \(hideNames, privacy: .public)")
            let exportStart = Date()
            let payload = try await source.loadMobileSnapshot(hideProjectNames: hideNames)
            let exportMs = Int(Date().timeIntervalSince(exportStart) * 1000)
            Self.logger.info("export finished: bytes \(payload.count, privacy: .public), ms \(exportMs, privacy: .public)")

            guard stillWanted(report, hidNames: hideNames) else { return }

            let lastUploadHash = defaults.string(forKey: SettingsKeys.cloudSyncLastUploadHash)
            let deviceID = SnapshotDevice.deviceID(defaults: defaults)

            enum PreparedPayload: Sendable {
                case unchanged
                case ready(hash: String, snapshot: SnapshotRecord, assetURL: URL)
            }

            let prepared = try await Task.detached(priority: .utility) { () throws -> PreparedPayload in
                let decompressed = try? Gzip.decompress(payload)
                let hash = decompressed.map { SnapshotPayload.contentHash(fromJSON: $0, fallback: payload) }
                    ?? SnapshotPayload.contentHash(fromGzip: payload)
                if hash == lastUploadHash {
                    return .unchanged
                }

                let jsonData = try decompressed ?? Gzip.decompress(payload)
                let mobileReport = try ReportDecoder.decode(jsonData)
                let generatedAt = ReportDates.parseTimestamp(mobileReport.generatedAt) ?? Date()
                let snapshot = SnapshotRecord(
                    deviceID: deviceID,
                    deviceName: SnapshotDevice.deviceName,
                    generatedAt: generatedAt,
                    schemaVersion: mobileReport.schemaVersion,
                    payload: payload
                )

                let fileManager = FileManager.default
                let caches = try fileManager.url(for: .cachesDirectory, in: .userDomainMask,
                                                 appropriateFor: nil, create: true)
                let directory = caches.appendingPathComponent("CloudKitSync", isDirectory: true)
                try fileManager.createDirectory(at: directory, withIntermediateDirectories: true)
                let assetURL = directory.appendingPathComponent("\(deviceID)-\(UUID().uuidString).json.gz")
                try payload.write(to: assetURL, options: .atomic)
                return .ready(hash: hash, snapshot: snapshot, assetURL: assetURL)
            }.value

            guard case .ready(let hash, let snapshot, let assetURL) = prepared else {
                Self.logger.info("hash unchanged: skipping upload")
                defaults.set(fingerprint, forKey: SettingsKeys.cloudSyncLastFingerprint)
                if !isEnabled {
                    status = .off
                } else if let uploaded = Self.storedUploadDate(defaults: defaults) {
                    status = .uploaded(uploaded)
                }
                return
            }
            defer {
                Task.detached(priority: .utility) {
                    try? FileManager.default.removeItem(at: assetURL)
                }
            }

            // 解压、解码、写文件期间设置也可能变：两处上传之前各再看一次。
            guard stillWanted(report, hidNames: hideNames) else { return }
            let kvsSaved = await Task.detached(priority: .utility) { UbiquitousSnapshotStore.save(snapshot) }.value
            guard stillWanted(report, hidNames: hideNames) else { return }

            Self.logger.info("upload started: record \(snapshot.deviceID, privacy: .private), device \(snapshot.deviceName, privacy: .public), bytes \(payload.count, privacy: .public)")
            Self.logger.info("kvs save: \(kvsSaved, privacy: .public), bytes \(payload.count, privacy: .public)")

            let uploadStart = Date()
            do {
                try await save(snapshot, payloadURL: assetURL, database: database())
                let uploadMs = Int(Date().timeIntervalSince(uploadStart) * 1000)
                Self.logger.info("upload succeeded: record \(snapshot.deviceID, privacy: .private), bytes \(payload.count, privacy: .public), ms \(uploadMs, privacy: .public)")
            } catch {
                Self.logFailure(error)
                if kvsSaved {
                    Self.logger.info("CloudKit save failed but iCloud KVS succeeded; continuing")
                } else {
                    throw error
                }
            }

            let uploaded = Date()
            defaults.set(hash, forKey: SettingsKeys.cloudSyncLastUploadHash)
            defaults.set(fingerprint, forKey: SettingsKeys.cloudSyncLastFingerprint)
            defaults.set(uploaded.timeIntervalSince1970, forKey: SettingsKeys.cloudSyncLastUploadedAt)
            // 上传途中关掉了同步：状态留在「关」。
            status = isEnabled ? .uploaded(uploaded) : .off
        } catch {
            Self.logFailure(error)
            if !isEnabled {
                status = .off
            } else if Self.isQuotaExceeded(error) {
                status = .failed(L10n.tr("settings.sync.status.quota_exceeded"))
            } else {
                let message = (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
                status = .failed(message)
            }
        }
    }

    /// 按现在的设置再定一次这份导出还要不要。不要时已经安排好后续，调用方直接返回。
    private func stillWanted(_ report: UsageReport, hidNames: Bool) -> Bool {
        switch SyncExportDecision.make(enabledNow: isEnabled, hidNames: hidNames, hideNamesNow: hideProjectNames) {
        case .upload:
            return true
        case .stop:
            Self.logger.info("sync stopped: turned off meanwhile")
            status = .off
            return false
        case .exportAgain:
            Self.logger.info("sync restarted: hide project names changed meanwhile")
            forceNextUpload = true
            if pendingReport == nil { pendingReport = report }
            return false
        }
    }

    /// iCloud 空间已满：CloudKit 可能直接报 quotaExceeded，也可能包在 partialFailure 里。
    private static func isQuotaExceeded(_ error: Error) -> Bool {
        guard let ckError = error as? CKError else { return false }
        if ckError.code == .quotaExceeded { return true }
        if ckError.code == .partialFailure, let items = ckError.partialErrorsByItemID {
            return items.values.contains { ($0 as? CKError)?.code == .quotaExceeded }
        }
        return false
    }

    private static func accountCode(_ status: CKAccountStatus) -> String {
        switch status {
        case .available: return "available"
        case .noAccount: return "noAccount"
        case .restricted: return "restricted"
        case .couldNotDetermine: return "couldNotDetermine"
        case .temporarilyUnavailable: return "temporarilyUnavailable"
        @unknown default: return "unknown"
        }
    }

    private static func logFailure(_ error: Error) {
        if let ckError = error as? CKError {
            logger.error("sync failed: CKError code \(ckError.code.rawValue, privacy: .public), description \(ckError.localizedDescription, privacy: .private)")
        } else {
            logger.error("sync failed: \(String(describing: type(of: error)), privacy: .public), description \(error.localizedDescription, privacy: .private)")
        }
    }

    private func database() -> CKDatabase {
        CKContainer(identifier: SnapshotRecord.containerIdentifier).privateCloudDatabase
    }

    private func accountStatus() async throws -> CKAccountStatus {
        let container = CKContainer(identifier: SnapshotRecord.containerIdentifier)
        return try await withCheckedThrowingContinuation { continuation in
            container.accountStatus { status, error in
                if let error {
                    continuation.resume(throwing: error)
                } else {
                    continuation.resume(returning: status)
                }
            }
        }
    }

    private func save(_ snapshot: SnapshotRecord, payloadURL: URL, database: CKDatabase) async throws {
        try await saveRecord(recordName: snapshot.deviceID, snapshot: snapshot, payloadURL: payloadURL, database: database)
        try await saveRecord(recordName: SnapshotRecord.latestRecordName, snapshot: snapshot, payloadURL: payloadURL, database: database)
    }

    private func saveRecord(recordName: String, snapshot: SnapshotRecord, payloadURL: URL, database: CKDatabase) async throws {
        let recordID = CKRecord.ID(recordName: recordName)
        var existing: CKRecord?
        do {
            existing = try await fetch(recordID, in: database)
        } catch let error as CKError where error.code == .unknownItem {
            Self.logger.info("no existing record for \(recordName, privacy: .private); creating new one")
            existing = nil
        }

        let record = snapshot.makeRecord(payloadURL: payloadURL, existing: existing, recordName: recordName)
        let operation = CKModifyRecordsOperation(recordsToSave: [record], recordIDsToDelete: nil)
        operation.savePolicy = .changedKeys
        operation.isAtomic = true
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            let lock = NSLock()
            var recordError: Error?

            operation.perRecordSaveBlock = { _, result in
                if case .failure(let error) = result {
                    lock.lock()
                    recordError = error
                    lock.unlock()
                }
            }

            operation.modifyRecordsResultBlock = { result in
                lock.lock()
                let perRecordErr = recordError
                lock.unlock()

                switch result {
                case .success:
                    if let perRecordErr {
                        continuation.resume(throwing: perRecordErr)
                    } else {
                        continuation.resume()
                    }
                case .failure(let error):
                    continuation.resume(throwing: perRecordErr ?? error)
                }
            }
            database.add(operation)
        }
    }

    private func fetch(_ recordID: CKRecord.ID, in database: CKDatabase) async throws -> CKRecord? {
        let operation = CKFetchRecordsOperation(recordIDs: [recordID])
        operation.desiredKeys = [SnapshotRecord.fieldGeneratedAt]
        return try await withCheckedThrowingContinuation { continuation in
            let lock = NSLock()
            var record: CKRecord?
            var recordError: Error?

            operation.perRecordResultBlock = { _, result in
                lock.lock()
                defer { lock.unlock() }
                switch result {
                case .success(let fetched):
                    record = fetched
                case .failure(let error):
                    recordError = error
                }
            }

            operation.fetchRecordsResultBlock = { result in
                lock.lock()
                let fetchedRecord = record
                let err = recordError
                lock.unlock()

                switch result {
                case .success:
                    if let fetchedRecord {
                        continuation.resume(returning: fetchedRecord)
                    } else if let error = err as? CKError, error.code == .unknownItem {
                        continuation.resume(returning: nil)
                    } else if let err {
                        continuation.resume(throwing: err)
                    } else {
                        continuation.resume(returning: nil)
                    }
                case .failure(let error):
                    if let ckError = error as? CKError {
                        if ckError.code == .unknownItem {
                            continuation.resume(returning: nil)
                            return
                        }
                        if ckError.code == .partialFailure,
                           let itemError = ckError.partialErrorsByItemID?[recordID] as? CKError,
                           itemError.code == .unknownItem {
                            continuation.resume(returning: nil)
                            return
                        }
                    }
                    if let ckRecordError = err as? CKError, ckRecordError.code == .unknownItem {
                        continuation.resume(returning: nil)
                        return
                    }
                    continuation.resume(throwing: error)
                }
            }
            database.add(operation)
        }
    }

    private static func storedUploadDate(defaults: UserDefaults) -> Date? {
        let value = defaults.double(forKey: SettingsKeys.cloudSyncLastUploadedAt)
        return value > 0 ? Date(timeIntervalSince1970: value) : nil
    }
}

#else

@MainActor
final class CloudSyncStore: ObservableObject {
    static let shared = CloudSyncStore()

    enum Status: Equatable {
        case off
        case waitingForICloud
        case uploaded(Date)
        case failed(String)
    }

    @Published private(set) var status: Status = .off
    @Published private(set) var accountCode: String?

    var isEnabled: Bool { false }
    var hideProjectNames: Bool { false }

    func setEnabled(_ enabled: Bool) {}
    func loadAccountCode() async {}
    func resetUploadState() {}
    func setUserEnabled(_ enabled: Bool, reportStore: ReportStore? = nil) {}
    func reportDidRefresh(_ report: UsageReport) {}

    var statusText: String { L10n.tr("settings.sync.status.off") }
    var statusColor: Color { .secondary }
}

#endif
