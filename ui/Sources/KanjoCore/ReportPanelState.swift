import Foundation

public enum PanelDefaultsAction: Equatable, Sendable {
    case ignore
    case prepare(rangeRaw: String, clearCache: Bool)
}

public struct PendingReportPayload {
    public let report: UsageReport
    public let isStale: Bool
    public let staleAt: String?

    public init(report: UsageReport, isStale: Bool, staleAt: String?) {
        self.report = report
        self.isStale = isStale
        self.staleAt = staleAt
    }
}

/// Tracks panel range/language defaults changes and pending-report commits with
/// Antigravity pending account-plan reconciliation.
public struct ReportPanelState {
    public var panelLanguage: String?
    public var inFlightRangeRaw: String?
    public var pendingReport: PendingReportPayload?

    public init(panelLanguage: String? = nil) {
        self.panelLanguage = panelLanguage
    }

    public mutating func actionForDefaultsChange(
        newRangeRaw: String,
        newLanguage: String?,
        currentPanelData: PanelData?
    ) -> PanelDefaultsAction {
        if newLanguage != panelLanguage {
            panelLanguage = newLanguage
            return .prepare(rangeRaw: newRangeRaw, clearCache: true)
        }
        if pendingReport != nil, inFlightRangeRaw == newRangeRaw {
            return .ignore
        }
        if let currentPanelData, currentPanelData.matchesRequestedRange(newRangeRaw) {
            return .ignore
        }
        return .prepare(rangeRaw: newRangeRaw, clearCache: false)
    }

    /// Commits a pending/new report and reconciles pending Antigravity account plans against it.
    public mutating func commitReport(
        _ report: UsageReport,
        pendingAccountPlans: inout [String: String],
        busyEmails: Set<String>
    ) {
        pendingReport = nil
        inFlightRangeRaw = nil
        guard !pendingAccountPlans.isEmpty,
              let accounts = report.antigravityAccounts?.accounts else { return }
        let remaining = AntigravityAggregation.remainingPending(
            pendingAccountPlans,
            report: accounts,
            busy: busyEmails
        )
        if remaining != pendingAccountPlans {
            pendingAccountPlans = remaining
        }
    }
}
