import SwiftUI
import KanjoCore

/// Shared Antigravity account switcher used by both `QuotaCard` and `AgentDetailCard`.
@MainActor
final class AgyAccountSwitcher: ObservableObject {
    static let shared = AgyAccountSwitcher()

    @Published private(set) var state = AgySwitchState()

    var activeEmail: String? { state.activeEmail }
    var pendingConfirmation: AgyPendingSwitch? { state.pendingConfirmation }
    var statusMessage: String? { state.statusMessage }
    var isSuccess: Bool { state.isSuccess }
    var isBusy: Bool { state.isBusy }
    var keepsCardOpen: Bool { state.keepsCardOpen }

    private init() {}

    /// Number of running `agy` processes (nil when pgrep fails).
    nonisolated private static func runningAgyCount() -> Int? {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/bin/pgrep")
        p.arguments = ["-x", "agy"]
        let pipe = Pipe()
        p.standardOutput = pipe
        p.standardError = FileHandle.nullDevice
        do { try p.run() } catch { return nil }
        let data = pipe.fileHandleForReading.readDataToEndOfFile()
        p.waitUntilExit()
        guard p.terminationStatus == 0 || p.terminationStatus == 1 else { return nil }
        return String(decoding: data, as: UTF8.self)
            .split(separator: "\n").filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }.count
    }

    private static func shellWord(_ raw: String) -> String {
        let ok = CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_:./")
        if !raw.isEmpty && raw.unicodeScalars.allSatisfy({ ok.contains($0) }) { return raw }
        return "'" + raw.replacingOccurrences(of: "'", with: "'\\''") + "'"
    }

    /// Running agy sessions would write their old login back; confirm inline before quitting them.
    func requestSwitch(_ email: String) {
        guard state.beginRequest(email: email) else { return }
        Task { @MainActor in
            let running = await Task.detached(priority: .userInitiated) {
                Self.runningAgyCount() ?? 0
            }.value
            if state.resolveRunningCount(running) {
                switchAccount(email, quitRunning: false)
            }
        }
    }

    func confirm(quitRunning: Bool) {
        guard let email = state.confirmPending() else { return }
        switchAccount(email, quitRunning: quitRunning)
    }

    func cancelPending() {
        state.cancelPending()
    }

    /// Side card closed: drop a pending confirmation and a finished status message,
    /// leaving an in-flight check or switch alone so its result still shows on reopen.
    func cardClosed() {
        var next = state
        guard next.cardClosed() else { return }
        state = next
    }

    private func switchAccount(_ email: String, quitRunning: Bool) {
        Task { @MainActor in
            let defaults = AppDefaults.store
            let baseCli = CLILaunch.command(defaults: defaults)
            let workingDir = CLILaunch.workingDirectory(defaults: defaults)
            do {
                let command: String
                if let derived = try? AgyAccountCommand.switchCommand(from: baseCli, email: email, quitRunning: quitRunning) {
                    command = derived
                } else {
                    let cleanEmail = email.trimmingCharacters(in: .whitespacesAndNewlines)
                    command = "python3 -m kanjo agy-account switch \(Self.shellWord(cleanEmail)) --json" + (quitRunning ? " --quit-running" : "")
                }
                let (status, outData, errData, timedOut) = try await Task.detached(priority: .userInitiated) {
                    try CLIDataSource.run(
                        command: command,
                        cwd: workingDir,
                        timeout: 40,
                        qualityOfService: .userInitiated
                    )
                }.value

                if timedOut {
                    state.finish(success: false, message: "Command timed out after 40s")
                    return
                }

                let outStr = String(decoding: outData, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
                let errStr = String(decoding: errData, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)

                var parsedJson: [String: Any]? = nil
                if let d = outStr.data(using: .utf8), let j = try? JSONSerialization.jsonObject(with: d) as? [String: Any] {
                    parsedJson = j
                } else if let d = errStr.data(using: .utf8), let j = try? JSONSerialization.jsonObject(with: d) as? [String: Any] {
                    parsedJson = j
                }

                if status == 0 && parsedJson?["status"] as? String == "ok" {
                    let message: String
                    if let running = parsedJson?["running_agy"] as? Int, running > 0 {
                        message = L10n.tr("overview.agy.running_note", running)
                    } else {
                        message = L10n.tr("overview.agy.switched_note")
                    }
                    state.finish(success: true, message: message)
                    ReportStore.shared.refresh()
                } else {
                    let errCode = parsedJson?["error"] as? String
                    let rawMsg = (parsedJson?["message"] as? String) ?? (!errStr.isEmpty ? errStr : outStr)
                    let message: String
                    if errCode == "no_saved_login" {
                        message = L10n.tr("overview.agy.no_saved_login")
                    } else if errCode == "agy_still_running" {
                        message = L10n.tr("overview.agy.still_running")
                    } else if errCode == "unsaved_login" || rawMsg.contains("current login is not saved yet") {
                        message = L10n.tr("overview.agy.unsaved_login")
                    } else {
                        message = rawMsg.isEmpty ? L10n.tr("overview.agy.switch_failed") : rawMsg
                    }
                    state.finish(success: false, message: message)
                }
            } catch {
                state.finish(success: false, message: error.localizedDescription)
            }
        }
    }
}

/// Per-account action button: Switch, spinner, disabled "Sign in once with agy", or empty for the current account.
struct AgyAccountActionButton: View {
    let account: AntigravityAccount
    let currentEmail: String?

    @ObservedObject private var switcher = AgyAccountSwitcher.shared

    var body: some View {
        switch AntigravityAccountLogic.buttonState(for: account, currentEmail: currentEmail) {
        case .current:
            EmptyView()
        case .canSwitch:
            if switcher.activeEmail?.lowercased() == account.email.lowercased() {
                ProgressView()
                    .controlSize(.small)
                    .scaleEffect(0.65)
                    .frame(width: 38, height: 16)
            } else {
                Button(L10n.tr("overview.agy.switch")) {
                    switcher.requestSwitch(account.email)
                }
                .buttonStyle(.bordered)
                .font(.system(size: 9.5, weight: .medium))
                .controlSize(.mini)
                .disabled(switcher.isBusy)
            }
        case .needSignInOnce:
            Button(L10n.tr("overview.agy.sign_in_once")) {}
                .buttonStyle(.bordered)
                .font(.system(size: 9.5))
                .controlSize(.mini)
                .disabled(true)
                .hoverTip(L10n.tr("overview.agy.sign_in_once_tip"))
        }
    }
}

/// Inline confirmation prompt (when agy sessions are running) and last switch status message.
struct AgySwitchFeedbackBlock: View {
    let accounts: [AntigravityAccount]

    @ObservedObject private var switcher = AgyAccountSwitcher.shared

    var body: some View {
        if let pending = switcher.pendingConfirmation {
            confirmationBlock(pending)
        }
        if let statusMessage = switcher.statusMessage {
            HStack(alignment: .firstTextBaseline, spacing: 4) {
                Image(systemName: switcher.isSuccess ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                    .foregroundStyle(switcher.isSuccess ? AgentPalette.good : AgentPalette.bad)
                    .font(.system(size: 10))
                Text(statusMessage)
                    .font(.system(size: 10))
                    .foregroundStyle(switcher.isSuccess ? .secondary : AgentPalette.bad)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .padding(.top, 2)
        }
    }

    private func confirmationBlock(_ pending: AgyPendingSwitch) -> some View {
        let emails = accounts.map(\.email)
        let targetName = emails.contains(where: { $0.lowercased() == pending.email.lowercased() })
            ? AntigravityAccountLogic.displayName(forEmail: pending.email, amongEmails: emails)
            : pending.email

        return VStack(alignment: .leading, spacing: 6) {
            VStack(alignment: .leading, spacing: 2) {
                Text(L10n.tr("overview.agy.quit_confirm_title", pending.runningCount))
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundStyle(.primary)
                    .fixedSize(horizontal: false, vertical: true)
                Text(targetName)
                    .font(.system(size: 10))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .hoverTip(pending.email)
            }

            Text(L10n.tr("overview.agy.quit_confirm_body"))
                .font(.system(size: 10))
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)

            VStack(spacing: 4) {
                Button {
                    switcher.confirm(quitRunning: true)
                } label: {
                    Text(L10n.tr("overview.agy.quit_confirm_quit"))
                        .frame(maxWidth: .infinity)
                }
                .buttonStyle(.borderedProminent)
                .controlSize(.small)

                Button {
                    switcher.confirm(quitRunning: false)
                } label: {
                    Text(L10n.tr("overview.agy.quit_confirm_keep"))
                        .frame(maxWidth: .infinity)
                }
                .buttonStyle(.bordered)
                .controlSize(.small)

                Button {
                    switcher.cancelPending()
                } label: {
                    Text(L10n.tr("overview.agy.quit_confirm_cancel"))
                        .frame(maxWidth: .infinity)
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
            }
        }
        .padding(8)
        .background(
            RoundedRectangle(cornerRadius: 7, style: .continuous)
                .fill(Color.primary.opacity(0.05))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 7, style: .continuous)
                .strokeBorder(Color.primary.opacity(0.10), lineWidth: 0.5)
        )
        .padding(.top, 2)
    }
}
