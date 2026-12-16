import Foundation
import KanjoCore
import Observation
import StoreKit
import os
#if canImport(WidgetKit)
import WidgetKit
#endif

/// 被 Kanjo Pro 锁住的功能。
enum ProFeature: Equatable {
    /// 主屏 / 锁屏小组件本身（小组件进程自己读 `ProEntitlement`，这里只给主 App 的入口用）。
    case widgets
    /// 「小组件排列」页。
    case widgetOrder
    /// 总览页的用量分享卡片。
    case shareCard
    /// 除 All / Today 以外的时间范围。
    case timeRange(TimeRange)

    /// 免费的时间范围。其余全部要 Pro。
    static let freeRanges: Set<TimeRange> = [.all, .today]

    /// 这个功能在未解锁时是不是锁着的。
    func isLocked(isPro: Bool) -> Bool {
        if isPro { return false }
        switch self {
        case .widgets, .widgetOrder, .shareCard:
            return true
        case .timeRange(let range):
            return !Self.freeRanges.contains(range)
        }
    }
}

/// `AppTransaction` 的验证结果，抽成值类型方便测试。
enum AppTransactionOutcome: Equatable, Sendable {
    /// 已通过验证。`isProduction` 为 false 表示沙盒 / Xcode / TestFlight 环境。
    case verified(originalAppVersion: String, isProduction: Bool)
    /// 拿到了但签名验证失败。
    case unverified
    /// 拿不到（离线、App Store 不可达……）。
    case unavailable
}

/// 扫描 `Transaction.currentEntitlements` 的结果。
struct EntitlementScan: Equatable {
    var purchased = false
    /// 有 Pro 商品的交易但验证失败。不能当作「没买」。
    var sawUnverified = false
}

enum ProDecision: Equatable {
    case unlock(ProEntitlement.Source)
    /// 明确没有资格（已退款、或新装用户从没买过）：收回缓存的解锁。
    case lock
    /// 证据不足（离线、验证失败）：保持缓存里的值不动。
    case keep
}

/// 把「内购交易 + 首次安装构建号」翻译成结论。纯函数，不碰 StoreKit。
///
/// 规则：
/// 1. 买过（验证通过、未退款）→ 解锁。
/// 2. 首次安装的构建号 < `firstPaywallBuild`（且是正式环境、签名验证通过）→ 永久免费解锁。
/// 3. 其余情况里，只要证据不完整（验证失败、读不到）就保持缓存，**绝不因为离线收回已有的解锁**。
/// 4. 证据完整且没有资格 → 收回（比如退款）。
func decideEntitlement(
    scan: EntitlementScan,
    appTransaction: AppTransactionOutcome,
    firstPaywallBuild: Int = ProEntitlement.firstPaywallBuild
) -> ProDecision {
    if scan.purchased { return .unlock(.purchase) }
    switch appTransaction {
    case .verified(let originalAppVersion, let isProduction):
        if isProduction,
           ProEntitlement.isGrandfathered(originalAppVersion: originalAppVersion, firstPaywallBuild: firstPaywallBuild) {
            return .unlock(.grandfathered)
        }
        return scan.sawUnverified ? .keep : .lock
    case .unverified, .unavailable:
        return .keep
    }
}

/// Kanjo Pro 的 StoreKit 2 入口：商品、购买、恢复、老用户判定，以及写进 App Group 的结果。
/// 只在主 App 里使用；小组件扩展从不碰 StoreKit。
@MainActor
@Observable
final class ProStore {
    static let shared = ProStore()

    enum PurchaseState: Equatable {
        case idle
        case purchasing
        /// 「请求购买」（家长审批）等，批准后经 `Transaction.updates` 到达。
        case pending
        case failed(String)
    }

    enum ProductState {
        case loading
        case ready(Product)
        case unavailable
    }

    /// 当前是否解锁（已计入示例模式和 DEBUG 强制值），SwiftUI 观察它。
    private(set) var isPro: Bool
    private(set) var source: ProEntitlement.Source?
    private(set) var productState: ProductState = .loading
    private(set) var purchaseState: PurchaseState = .idle
    private(set) var isRestoring = false
    /// 恢复购买之后给用户看的结果（没找到之前的购买时）。
    private(set) var restoreMessage: String?
    /// 付费墙是否显示。RootView 绑定它。
    var showsPaywall = false

    typealias AppTransactionProvider = @Sendable () async -> AppTransactionOutcome

    private let defaults: UserDefaults?
    private let productID: String
    private let appTransactionProvider: AppTransactionProvider
    private let reloadWidgets: @MainActor () -> Void
    private var updatesTask: Task<Void, Never>?
    private var started = false
    private let hasLegacyCache: () -> Bool
    /// 每次购买成功加一。核对资格期间如果发生了购买，这次核对得出的「收回」就作废。
    private var purchaseGeneration = 0

    init(
        defaults: UserDefaults? = ProEntitlement.sharedDefaults,
        productID: String = ProEntitlement.productID,
        appTransactionProvider: @escaping AppTransactionProvider = ProStore.liveAppTransaction,
        reloadWidgets: @escaping @MainActor () -> Void = ProStore.reloadAllWidgets,
        hasLegacyCache: @escaping () -> Bool = { WidgetSnapshotCache.read() != nil }
    ) {
        self.hasLegacyCache = hasLegacyCache
        self.defaults = defaults
        self.productID = productID
        self.appTransactionProvider = appTransactionProvider
        self.reloadWidgets = reloadWidgets
        self.isPro = ProEntitlement.isUnlocked(defaults: defaults, hasLegacyCache: hasLegacyCache)
        self.source = ProEntitlement.cachedSource(defaults: defaults)
    }

    var product: Product? {
        if case .ready(let product) = productState { return product }
        return nil
    }

    // MARK: - 启动与监听

    /// 单元测试里宿主 App 也会启动。StoreKit 必须先交给 `SKTestSession`，宿主不能抢先连真实环境。
    static var isRunningUnitTests: Bool {
        ProcessInfo.processInfo.environment["XCTestConfigurationFilePath"] != nil
    }

    /// App 启动时调用一次：读商品、核对资格、监听 `Transaction.updates`。
    func start() {
        guard !started, !Self.isRunningUnitTests else { return }
        started = true
        #if DEBUG
        ProEntitlement.applyDebugForce(defaults: defaults)
        syncFromDefaults(reloadIfChanged: true)
        if ProEntitlement.debugForcedState() != nil {
            // 强制值下不核对资格、不监听交易：截图和画廊要的就是确定的状态。商品照常读取，付费墙才有价格。
            Task { [weak self] in await self?.loadProduct() }
            return
        }
        #endif
        updatesTask = Task { [weak self] in
            for await result in Transaction.updates {
                await self?.handle(update: result)
            }
        }
        Task { [weak self] in
            await self?.loadProduct()
            await self?.refreshEntitlement()
        }
    }

    private func handle(update result: VerificationResult<Transaction>) async {
        guard case .verified(let transaction) = result else { return }
        await transaction.finish()
        await refreshEntitlement()
    }

    // MARK: - 闸门

    /// 功能是否可用。锁着时弹出付费墙并返回 false。
    @discardableResult
    func gate(_ feature: ProFeature) -> Bool {
        if feature.isLocked(isPro: isPro) {
            showsPaywall = true
            return false
        }
        return true
    }

    func isLocked(_ feature: ProFeature) -> Bool {
        feature.isLocked(isPro: isPro)
    }

    // MARK: - 商品

    func loadProduct() async {
        productState = .loading
        do {
            let products = try await Product.products(for: [productID])
            if let product = products.first(where: { $0.id == productID }) {
                productState = .ready(product)
            } else {
                productState = .unavailable
            }
        } catch {
            SyncLog.sync.error("pro product load failed: \(error.localizedDescription, privacy: .public)")
            productState = .unavailable
        }
    }

    // MARK: - 资格核对

    /// 启动、`Transaction.updates`、回到前台时调用。离线或验证失败时不会收回已有的解锁。
    func refreshEntitlement() async {
        #if DEBUG
        if ProEntitlement.debugForcedState() != nil { return }
        #endif
        let generation = purchaseGeneration
        let scan = await Self.scanEntitlements(productID: productID)
        // 买过就不用再问 AppTransaction（它可能要联网）。
        let outcome: AppTransactionOutcome = scan.purchased ? .unavailable : await appTransactionProvider()
        var decision = decideEntitlement(scan: scan, appTransaction: outcome)
        // 付款面板关闭会触发一次「回到前台」核对，它可能在交易落地前就扫完了。
        if decision == .lock, generation != purchaseGeneration { decision = .keep }
        apply(decision)
    }

    private func apply(_ decision: ProDecision) {
        switch decision {
        case .unlock(let source):
            ProEntitlement.store(unlocked: true, source: source, defaults: defaults)
        case .lock:
            ProEntitlement.store(unlocked: false, source: nil, defaults: defaults)
        case .keep:
            break
        }
        ProEntitlement.markChecked(defaults: defaults)
        syncFromDefaults(reloadIfChanged: true)
    }

    /// 已经有 Pro（老用户），只是正在看示例数据所以锁着。付费墙据此不显示购买按钮。
    var ownsProOutsideSampleMode: Bool {
        !isPro && ProEntitlement.cachedUnlocked(defaults: defaults)
    }

    /// 从 App Group 重新读一次（示例模式切换后也要调用，因为示例模式会改变结果）。
    func syncFromDefaults(reloadIfChanged: Bool = true) {
        let newValue = ProEntitlement.isUnlocked(defaults: defaults, hasLegacyCache: hasLegacyCache)
        let newSource = ProEntitlement.cachedSource(defaults: defaults)
        let changed = newValue != isPro
        isPro = newValue
        source = newSource
        if changed {
            if newValue { restoreMessage = nil }
            if reloadIfChanged { reloadWidgets() }
        }
    }

    // MARK: - 购买与恢复

    func purchase() async {
        guard let product, purchaseState != .purchasing else { return }
        purchaseState = .purchasing
        do {
            let result = try await product.purchase()
            switch result {
            case .success(let verification):
                switch verification {
                case .verified(let transaction):
                    purchaseGeneration += 1
                    await transaction.finish()
                    ProEntitlement.store(unlocked: true, source: .purchase, defaults: defaults)
                    syncFromDefaults(reloadIfChanged: true)
                    purchaseState = .idle
                case .unverified:
                    purchaseState = .failed(L10n.tr("ios.pro.error.unverified"))
                }
            case .pending:
                purchaseState = .pending
            case .userCancelled:
                purchaseState = .idle
            @unknown default:
                purchaseState = .idle
            }
        } catch {
            SyncLog.sync.error("pro purchase failed: \(error.localizedDescription, privacy: .public)")
            purchaseState = .failed(L10n.tr("ios.pro.error.failed", error.localizedDescription))
        }
    }

    /// 「Restore Purchases」：向 App Store 同步一次，再核对资格。
    func restore() async {
        guard !isRestoring else { return }
        isRestoring = true
        restoreMessage = nil
        defer { isRestoring = false }
        do {
            try await AppStore.sync()
        } catch {
            // 用户在登录框点了取消不算错误。
            if let storeError = error as? StoreKitError, case .userCancelled = storeError { return }
            SyncLog.sync.error("pro restore sync failed: \(error.localizedDescription, privacy: .public)")
            restoreMessage = L10n.tr("ios.pro.error.failed", error.localizedDescription)
            return
        }
        await refreshEntitlement()
        if !isPro {
            restoreMessage = L10n.tr("ios.pro.restore_none")
        }
    }

    func clearPurchaseError() {
        if case .failed = purchaseState { purchaseState = .idle }
    }

    // MARK: - StoreKit 适配

    /// 遍历当前有效的交易。验证失败的 Pro 交易单独标出来，不当作「没买」。
    nonisolated static func scanEntitlements(productID: String) async -> EntitlementScan {
        var scan = EntitlementScan()
        for await result in Transaction.currentEntitlements {
            switch result {
            case .verified(let transaction):
                if transaction.productID == productID, transaction.revocationDate == nil {
                    scan.purchased = true
                }
            case .unverified(let transaction, _):
                if transaction.productID == productID { scan.sawUnverified = true }
            }
        }
        return scan
    }

    nonisolated static func liveAppTransaction() async -> AppTransactionOutcome {
        do {
            switch try await AppTransaction.shared {
            case .verified(let appTransaction):
                return .verified(
                    originalAppVersion: appTransaction.originalAppVersion,
                    isProduction: appTransaction.environment == .production
                )
            case .unverified:
                return .unverified
            }
        } catch {
            return .unavailable
        }
    }

    static func reloadAllWidgets() {
        #if canImport(WidgetKit)
        WidgetCenter.shared.reloadAllTimelines()
        #endif
    }
}
