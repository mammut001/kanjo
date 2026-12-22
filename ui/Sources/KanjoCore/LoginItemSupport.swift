import Foundation

/// 「登录时打开」的状态与纯控制逻辑（通过协议注入系统服务，方便单元测试）。
public enum LoginItemStatus: Equatable, Sendable {
    case enabled
    case disabled
    case requiresApproval
    case unavailable

    public var isOn: Bool {
        switch self {
        case .enabled, .requiresApproval:
            return true
        case .disabled, .unavailable:
            return false
        }
    }
}

public protocol LoginItemServicing {
    func status() -> LoginItemStatus
    func register() throws
    func unregister() throws
    func openSystemSettings()
}

public struct LoginItemState: Equatable, Sendable {
    public var status: LoginItemStatus
    public var errorMessage: String?

    public init(status: LoginItemStatus = .unavailable, errorMessage: String? = nil) {
        self.status = status
        self.errorMessage = errorMessage
    }

    public var isOn: Bool { status.isOn }
    public var isAvailable: Bool { status != .unavailable }
}

public final class LoginItemController {
    public private(set) var state: LoginItemState
    private let service: LoginItemServicing
    private let isReadOnly: Bool

    public init(service: LoginItemServicing, isReadOnly: Bool = false) {
        self.service = service
        self.isReadOnly = isReadOnly
        self.state = LoginItemState(status: service.status())
    }

    public func refresh() {
        let updated = service.status()
        if updated != state.status || updated == .enabled {
            state.errorMessage = nil
        }
        state.status = updated
    }

    public func setEnabled(_ enabled: Bool) {
        let current = service.status()
        guard current != .unavailable else {
            state = LoginItemState(status: .unavailable, errorMessage: nil)
            return
        }
        guard !isReadOnly else {
            // 预览模式（--welcome）仅展示，不向系统注册或注销。
            state = LoginItemState(status: current, errorMessage: nil)
            return
        }
        state.errorMessage = nil
        do {
            if enabled {
                try service.register()
            } else {
                try service.unregister()
            }
            state.status = service.status()
        } catch {
            // 失败时回读系统状态，让开关回到真实值并展示错误信息。
            let updated = service.status()
            state.status = updated
            if enabled && updated == .requiresApproval {
                state.errorMessage = nil
            } else {
                state.errorMessage = (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
            }
        }
    }

    public func openSystemSettings() {
        guard !isReadOnly else { return }
        service.openSystemSettings()
    }
}
