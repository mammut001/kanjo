import AppKit
import KanjoCore
import ServiceManagement
import SwiftUI

struct SystemLoginItemService: LoginItemServicing {
    let isPackaged: Bool

    init(bundleURL: URL? = Bundle.main.bundleURL) {
        self.isPackaged = UpdateGate.isPackagedApp(bundleURL: bundleURL)
    }

    func status() -> LoginItemStatus {
        guard isPackaged else { return .unavailable }
        switch SMAppService.mainApp.status {
        case .enabled:
            return .enabled
        case .notRegistered, .notFound:
            return .disabled
        case .requiresApproval:
            return .requiresApproval
        @unknown default:
            return .disabled
        }
    }

    func register() throws {
        guard isPackaged else { return }
        try SMAppService.mainApp.register()
    }

    func unregister() throws {
        guard isPackaged else { return }
        try SMAppService.mainApp.unregister()
    }

    func openSystemSettings() {
        SMAppService.openSystemSettingsLoginItems()
    }
}

/// 包装 SMAppService.mainApp：状态始终从系统读取（不写入 UserDefaults），
/// 在视图出现和应用重新激活时刷新。
@MainActor
final class LoginItem: ObservableObject {
    static let shared = LoginItem()

    @Published private(set) var status: LoginItemStatus
    @Published private(set) var errorMessage: String?

    let isReadOnly: Bool
    private let controller: LoginItemController
    private var activeObserver: NSObjectProtocol?

    var isAvailable: Bool { status != .unavailable }
    var isOn: Bool { status.isOn }

    init(
        service: LoginItemServicing = SystemLoginItemService(),
        isReadOnly: Bool = WelcomeGate.isPreviewOrTest()
    ) {
        self.isReadOnly = isReadOnly
        self.controller = LoginItemController(service: service, isReadOnly: isReadOnly)
        self.status = controller.state.status
        self.errorMessage = controller.state.errorMessage

        activeObserver = NotificationCenter.default.addObserver(
            forName: NSApplication.didBecomeActiveNotification,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            Task { @MainActor [weak self] in
                self?.refresh()
            }
        }
    }

    deinit {
        if let activeObserver {
            NotificationCenter.default.removeObserver(activeObserver)
        }
    }

    func refresh() {
        controller.refresh()
        status = controller.state.status
        errorMessage = controller.state.errorMessage
    }

    func setEnabled(_ enabled: Bool) {
        controller.setEnabled(enabled)
        status = controller.state.status
        errorMessage = controller.state.errorMessage
    }

    func openSystemSettings() {
        controller.openSystemSettings()
    }
}

/// 设置页与欢迎窗口共用的「登录时打开」开关行。
struct LoginItemToggleRow: View {
    @ObservedObject private var loginItem = LoginItem.shared
    var useSwitchStyle = false

    var body: some View {
        Group {
            if loginItem.isAvailable {
                VStack(alignment: .leading, spacing: 6) {
                    toggle
                        .font(.system(size: 12))
                        .disabled(loginItem.isReadOnly)

                    if loginItem.status == .requiresApproval {
                        VStack(alignment: .leading, spacing: 4) {
                            Text(L10n.tr("settings.login.requires_approval"))
                                .font(.system(size: 10.5))
                                .foregroundStyle(.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                            Button(L10n.tr("settings.login.open_settings")) {
                                loginItem.openSystemSettings()
                            }
                            .font(.system(size: 11))
                            .disabled(loginItem.isReadOnly)
                        }
                    }

                    if let error = loginItem.errorMessage {
                        Text(L10n.tr("settings.login.error", error))
                            .font(.system(size: 10.5))
                            .foregroundStyle(AgentPalette.bad)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
            }
        }
        .onAppear {
            loginItem.refresh()
        }
    }

    @ViewBuilder
    private var toggle: some View {
        let base = Toggle(
            L10n.tr("settings.login.toggle"),
            isOn: Binding(
                get: { loginItem.isOn },
                set: { loginItem.setEnabled($0) }
            )
        )
        if useSwitchStyle {
            base.toggleStyle(.switch).controlSize(.small)
        } else {
            base
        }
    }
}
