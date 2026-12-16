import Foundation

/// Kanjo Pro 的解锁状态。主 App 和小组件扩展共用这份文件，**这里不能 import StoreKit**：
/// 小组件扩展不碰 StoreKit，只读主 App 写进 App Group 的结果。
///
/// 谁写：只有主 App 里的 `ProStore`（StoreKit 2）。谁读：主 App 的所有闸门、小组件的时间线。
enum ProEntitlement {
    /// App Store Connect 里的非消耗型内购商品 ID。
    static let productID = "com.lanshuagent.kanjo.ios.pro"

    /// 第一个带付费墙的构建号（`CFBundleVersion`）。
    /// 首次安装的构建号 **小于** 这个值的用户永久免费解锁（老用户）。
    /// 付费墙必须发在构建号 >= 这个值的包里，之前所有构建都保持免费。
    static let firstPaywallBuild = 6

    /// 支付后跳回 App 并弹出付费墙的深链，和 `kanjo://usage` / `kanjo://overview` 并列。
    static let proDeepLink = URL(string: "kanjo://pro")!

    // 隐私政策与条款。隐私政策网址和 ios/APP_STORE.md 里填给 App Store 的一致。
    // 没有自己的条款页，用 Apple 的标准最终用户许可协议（App Store 默认就适用它）。
    static let privacyPolicyURL = URL(string: "https://cv.paytonpei.top/kanjo/privacy")!
    static let termsURL = URL(string: "https://www.apple.com/legal/internet-services/itunes/dev/stdeula/")!

    // MARK: - 解锁来源

    /// 为什么解锁。用于「已解锁」状态里的文案。
    enum Source: String {
        case purchase
        case grandfathered
    }

    // MARK: - App Group 里的键

    static let unlockedKey = "proEntitlement.unlocked"
    static let sourceKey = "proEntitlement.source"
    /// 主 App 的付费墙版本至少完成过一次资格核对（无论结论）。
    static let checkedKey = "proEntitlement.checked"
    /// 仅 DEBUG：`-unlockPro` / `-lockPro` 写入，值为 "unlock" 或 "lock"。
    static let debugForceKey = "proEntitlement.debugForce"

    static var sharedDefaults: UserDefaults? { WidgetSnapshotCache.sharedDefaults }

    // MARK: - 读

    /// 当前是否解锁（已计入示例模式和 DEBUG 强制值）。小组件时间线和主 App 都读它。
    ///
    /// - DEBUG 强制值最优先（截图和小组件画廊用）。
    /// - 示例模式（App Review 用的示例数据）里也是锁着的，老用户的免费解锁在这里不算；
    ///   只有真的买了才解锁，这样评审员买完能看到功能打开。
    /// - 从免费版升级、而新版 App 还一次都没核对过资格时，已有的小组件先照常显示，
    ///   不然自动更新之后、用户打开 App 之前，老用户的小组件会全部变成锁。
    ///   判据是旧版留下的小组件缓存（`hasLegacyCache`）；第一次核对完成后这条就失效。
    static func isUnlocked(
        defaults: UserDefaults? = ProEntitlement.sharedDefaults,
        hasLegacyCache: () -> Bool = { WidgetSnapshotCache.read() != nil }
    ) -> Bool {
        guard let defaults else { return false }
        #if DEBUG
        switch defaults.string(forKey: debugForceKey) {
        case "unlock": return true
        case "lock": return false
        default: break
        }
        #endif
        let unlocked = defaults.bool(forKey: unlockedKey)
        if defaults.bool(forKey: WidgetSnapshotCache.sampleModeKey) {
            return unlocked && cachedSource(defaults: defaults) == .purchase
        }
        if unlocked { return true }
        return !defaults.bool(forKey: checkedKey) && hasLegacyCache()
    }

    static func markChecked(defaults: UserDefaults? = ProEntitlement.sharedDefaults) {
        defaults?.set(true, forKey: checkedKey)
    }

    /// 缓存里的原始值（不看示例模式和 DEBUG 强制值）。`ProStore` 用它决定「离线时保留」。
    static func cachedUnlocked(defaults: UserDefaults? = ProEntitlement.sharedDefaults) -> Bool {
        defaults?.bool(forKey: unlockedKey) ?? false
    }

    static func cachedSource(defaults: UserDefaults? = ProEntitlement.sharedDefaults) -> Source? {
        defaults?.string(forKey: sourceKey).flatMap(Source.init(rawValue:))
    }

    // MARK: - 写（只有主 App 调用）

    /// 写入缓存。返回值表示可见状态是否变了，调用方据此刷新小组件时间线。
    @discardableResult
    static func store(
        unlocked: Bool,
        source: Source?,
        defaults: UserDefaults? = ProEntitlement.sharedDefaults
    ) -> Bool {
        guard let defaults else { return false }
        let changed = defaults.bool(forKey: unlockedKey) != unlocked
            || defaults.string(forKey: sourceKey) != (unlocked ? source?.rawValue : nil)
        defaults.set(unlocked, forKey: unlockedKey)
        if unlocked, let source {
            defaults.set(source.rawValue, forKey: sourceKey)
        } else {
            defaults.removeObject(forKey: sourceKey)
        }
        return changed
    }

    #if DEBUG
    /// `-unlockPro` / `-lockPro`：直接强制解锁状态，不经过 StoreKit。
    static func debugForcedState(arguments: [String] = CommandLine.arguments) -> Bool? {
        if arguments.contains("-unlockPro") { return true }
        if arguments.contains("-lockPro") { return false }
        return nil
    }

    static func applyDebugForce(
        arguments: [String] = CommandLine.arguments,
        defaults: UserDefaults? = ProEntitlement.sharedDefaults
    ) {
        switch debugForcedState(arguments: arguments) {
        case .some(true): defaults?.set("unlock", forKey: debugForceKey)
        case .some(false): defaults?.set("lock", forKey: debugForceKey)
        case .none: defaults?.removeObject(forKey: debugForceKey)
        }
    }
    #endif

    // MARK: - 老用户判定

    /// `AppTransaction.originalAppVersion` 在 iOS 上就是用户**第一次安装**的构建号（字符串）。
    /// 只认纯数字：沙盒 / TestFlight 返回 "1.0"，解析不了就当作不是老用户（这是有意为之，
    /// 否则评审员和测试员会白拿 Pro）。
    static func isGrandfathered(
        originalAppVersion: String,
        firstPaywallBuild: Int = ProEntitlement.firstPaywallBuild
    ) -> Bool {
        let trimmed = originalAppVersion.trimmingCharacters(in: .whitespaces)
        guard !trimmed.isEmpty, trimmed.allSatisfy(\.isASCII), trimmed.allSatisfy(\.isNumber),
              let build = Int(trimmed) else {
            return false
        }
        return build < firstPaywallBuild
    }
}
