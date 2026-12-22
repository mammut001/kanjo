import Foundation
import KanjoCore

enum OnboardingStep: Int, CaseIterable, Identifiable, Sendable {
    case intro = 0
    case sendToMac = 1
    case waiting = 2

    var id: Int { rawValue }

    /// 1-based 步骤序号，用于无障碍标签和进度指示。
    var stepNumber: Int { rawValue + 1 }

    var next: OnboardingStep? {
        OnboardingStep(rawValue: rawValue + 1)
    }

    var previous: OnboardingStep? {
        OnboardingStep(rawValue: rawValue - 1)
    }

    static func parseDebugArgument(_ value: String) -> OnboardingStep? {
        switch value {
        case "intro": return .intro
        case "sendToMac": return .sendToMac
        case "waiting": return .waiting
        default: return nil
        }
    }
}

enum OnboardingScreen: Equatable, Sendable {
    case step(OnboardingStep)
    case connected
    case main
}

/// 纯值类型：描述 iPhone 四屏引导的持久化状态与状态机规则。
/// 所有读写都通过注入的 `UserDefaults`（默认 `AppDefaults.store`）完成，便于单测使用临时 suite。
struct OnboardingFlow: Equatable, Sendable {
    /// 已持久化的步骤；`nil` 表示引导从未真正展示过。
    var savedStep: OnboardingStep?
    var hasCompleted: Bool

    init(savedStep: OnboardingStep? = nil, hasCompleted: Bool = false) {
        self.savedStep = savedStep
        self.hasCompleted = hasCompleted
    }

    static func load(from defaults: UserDefaults = AppDefaults.store) -> OnboardingFlow {
        let completed = defaults.bool(forKey: SettingsKeys.iosOnboardingCompleted)
        let savedStep: OnboardingStep?
        if let rawObject = defaults.object(forKey: SettingsKeys.iosOnboardingStep) {
            if let number = rawObject as? NSNumber,
               CFGetTypeID(number) != CFBooleanGetTypeID(),
               number.doubleValue.isFinite,
               number.doubleValue.rounded() == number.doubleValue,
               let raw = Int(exactly: number.doubleValue),
               let step = OnboardingStep(rawValue: raw) {
                savedStep = step
            } else {
                // 非法 raw 值回退到 .intro，但仍保留「引导曾展示过」的语义。
                savedStep = .intro
            }
        } else {
            savedStep = nil
        }
        return OnboardingFlow(savedStep: savedStep, hasCompleted: completed)
    }

    func save(to defaults: UserDefaults = AppDefaults.store) {
        if let savedStep {
            defaults.set(savedStep.rawValue, forKey: SettingsKeys.iosOnboardingStep)
        } else {
            defaults.removeObject(forKey: SettingsKeys.iosOnboardingStep)
        }
        defaults.set(hasCompleted, forKey: SettingsKeys.iosOnboardingCompleted)
    }

    /// 规则 a / b：快照为空时应展示的步骤。
    func emptyStep() -> OnboardingStep {
        if hasCompleted {
            return .waiting
        }
        return savedStep ?? .intro
    }

    /// 引导真正出现在屏幕上时记录（fresh install 先经过 .loading，不能过早标记）。
    /// 未登录 iCloud 时界面被强制停在 `.waiting`；仅在尚未记录步骤时记为 `.intro`，
    /// 避免新用户登录后被误判为老用户升级，同时不覆盖已保存的步骤。
    mutating func markShown(step: OnboardingStep? = nil, isSignedOut: Bool = false) {
        guard !hasCompleted else { return }
        if isSignedOut {
            if savedStep == nil {
                markShown(step: .intro)
            }
            return
        }
        savedStep = step ?? savedStep ?? .intro
    }

    /// 用户在引导步骤间切换时更新持久化步骤。
    mutating func go(to step: OnboardingStep) {
        guard !hasCompleted else { return }
        savedStep = step
    }

    /// 用户在 Connected 页点击「See my usage」后标记完成。
    mutating func complete() {
        hasCompleted = true
    }

    /// 决策纯函数：
    /// - a: 快照为空且未完成 → `savedStep`（默认 `.intro`）
    /// - b: 快照为空且已完成（以前有过数据）→ 直接 `.waiting`，不再回 `.intro`
    /// - c: 真实数据到达（非示例）且未完成且曾展示过引导 → 展示一次 `.connected`
    /// - d: 真实数据到达（非示例）且未完成且从未展示过引导 → 老用户升级，静默完成并直接进 `.main`
    /// - e: 示例模式 → 永远不标记完成、不展示 `.connected`
    func resolving(
        isEmpty: Bool,
        isLoaded: Bool,
        isSampleMode: Bool,
        isSignedOut: Bool = false
    ) -> (screen: OnboardingScreen, updated: OnboardingFlow) {
        var next = self
        if isEmpty {
            if isSignedOut {
                return (.step(.waiting), next)
            }
            return (.step(next.emptyStep()), next)
        }
        guard isLoaded else {
            return (.main, next)
        }
        if isSampleMode || next.hasCompleted {
            return (.main, next)
        }
        if next.savedStep != nil {
            return (.connected, next)
        }
        next.hasCompleted = true
        return (.main, next)
    }

    func resolving(
        state: SnapshotStore.State,
        isSampleMode: Bool,
        isSignedOut: Bool = false
    ) -> (screen: OnboardingScreen, updated: OnboardingFlow) {
        switch state {
        case .empty:
            return resolving(isEmpty: true, isLoaded: false, isSampleMode: isSampleMode, isSignedOut: isSignedOut)
        case .loaded:
            return resolving(isEmpty: false, isLoaded: true, isSampleMode: isSampleMode, isSignedOut: isSignedOut)
        case .loading, .failed:
            return (.main, self)
        }
    }
}

#if DEBUG
/// Debug 启动参数：用于直接预览引导各屏与 Connected 屏，不访问 iCloud 也不写持久化。
struct OnboardingDebugLaunch: Equatable, Sendable {
    var step: OnboardingStep?
    var showsConnected: Bool
    var signedOut: Bool

    static func parse(arguments: [String] = CommandLine.arguments) -> OnboardingDebugLaunch? {
        var parsedStep: OnboardingStep?
        if let idx = arguments.firstIndex(of: "-onboardingStep"), idx + 1 < arguments.count {
            parsedStep = OnboardingStep.parseDebugArgument(arguments[idx + 1])
        } else if let arg = arguments.first(where: { $0.hasPrefix("-onboardingStep=") }) {
            let value = String(arg.dropFirst("-onboardingStep=".count))
            parsedStep = OnboardingStep.parseDebugArgument(value)
        }
        let connected = arguments.contains("-onboardingConnected")
        let signedOut = arguments.contains("-onboardingSignedOut")
        guard parsedStep != nil || connected else { return nil }
        return OnboardingDebugLaunch(
            step: parsedStep,
            showsConnected: connected,
            signedOut: signedOut
        )
    }
}
#endif
