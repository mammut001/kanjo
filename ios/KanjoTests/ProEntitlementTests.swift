import KanjoCore
import StoreKit
import StoreKitTest
import XCTest
@testable import Kanjo

// MARK: - 纯逻辑（不碰 StoreKit）

final class ProEntitlementLogicTests: XCTestCase {
    private func makeDefaults() -> UserDefaults {
        let name = "pro.tests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: name)!
        addTeardownBlock { defaults.removePersistentDomain(forName: name) }
        return defaults
    }

    func testFirstPaywallBuildIsSix() {
        XCTAssertEqual(ProEntitlement.firstPaywallBuild, 6)
    }

    func testGrandfatheredBelowEqualAboveAndUnparsable() {
        let first = ProEntitlement.firstPaywallBuild
        XCTAssertTrue(ProEntitlement.isGrandfathered(originalAppVersion: "\(first - 1)", firstPaywallBuild: first))
        XCTAssertTrue(ProEntitlement.isGrandfathered(originalAppVersion: "1", firstPaywallBuild: first))
        XCTAssertFalse(ProEntitlement.isGrandfathered(originalAppVersion: "\(first)", firstPaywallBuild: first))
        XCTAssertFalse(ProEntitlement.isGrandfathered(originalAppVersion: "\(first + 1)", firstPaywallBuild: first))
        XCTAssertFalse(ProEntitlement.isGrandfathered(originalAppVersion: "100", firstPaywallBuild: first))
        // 沙盒 / TestFlight 返回 "1.0"，必须当作不是老用户。
        XCTAssertFalse(ProEntitlement.isGrandfathered(originalAppVersion: "1.0", firstPaywallBuild: first))
        XCTAssertFalse(ProEntitlement.isGrandfathered(originalAppVersion: "", firstPaywallBuild: first))
        XCTAssertFalse(ProEntitlement.isGrandfathered(originalAppVersion: "abc", firstPaywallBuild: first))
        XCTAssertFalse(ProEntitlement.isGrandfathered(originalAppVersion: "-3", firstPaywallBuild: first))
    }

    func testDecisionPurchaseWins() {
        let decision = decideEntitlement(
            scan: EntitlementScan(purchased: true),
            appTransaction: .unavailable
        )
        XCTAssertEqual(decision, .unlock(.purchase))
    }

    func testDecisionGrandfatheredNeedsVerifiedProductionTransaction() {
        XCTAssertEqual(
            decideEntitlement(scan: EntitlementScan(), appTransaction: .verified(originalAppVersion: "5", isProduction: true)),
            .unlock(.grandfathered)
        )
        XCTAssertEqual(
            decideEntitlement(scan: EntitlementScan(), appTransaction: .verified(originalAppVersion: "6", isProduction: true)),
            .lock
        )
        XCTAssertEqual(
            decideEntitlement(scan: EntitlementScan(), appTransaction: .verified(originalAppVersion: "abc", isProduction: true)),
            .lock
        )
        // 沙盒 / Xcode 环境的构建号不可信，即使很小也不送 Pro。
        XCTAssertEqual(
            decideEntitlement(scan: EntitlementScan(), appTransaction: .verified(originalAppVersion: "1", isProduction: false)),
            .lock
        )
    }

    func testDecisionKeepsCacheWhenEvidenceIsMissing() {
        XCTAssertEqual(decideEntitlement(scan: EntitlementScan(), appTransaction: .unverified), .keep)
        XCTAssertEqual(decideEntitlement(scan: EntitlementScan(), appTransaction: .unavailable), .keep)
        XCTAssertEqual(
            decideEntitlement(
                scan: EntitlementScan(purchased: false, sawUnverified: true),
                appTransaction: .verified(originalAppVersion: "9", isProduction: true)
            ),
            .keep
        )
    }

    // MARK: 闸门

    func testEveryProFeatureIsClosedWhenLockedAndOpenWhenPro() {
        let features: [ProFeature] = [.widgets, .widgetOrder, .shareCard]
            + [TimeRange.days7, .days30, .lastWeek, .sinceReset, .billingCycle].map(ProFeature.timeRange)
        for feature in features {
            XCTAssertTrue(feature.isLocked(isPro: false), "\(feature) should be locked")
            XCTAssertFalse(feature.isLocked(isPro: true), "\(feature) should be open for Pro")
        }
    }

    func testFreeRangesStayOpenWhenLocked() {
        XCTAssertFalse(ProFeature.timeRange(.all).isLocked(isPro: false))
        XCTAssertFalse(ProFeature.timeRange(.today).isLocked(isPro: false))
    }

    // MARK: 缓存与示例模式

    func testSampleModeLocksGrandfatheredButNotAPurchase() {
        let defaults = makeDefaults()
        defaults.set(true, forKey: WidgetSnapshotCache.sampleModeKey)
        XCTAssertFalse(ProEntitlement.isUnlocked(defaults: defaults, hasLegacyCache: { true }))
        ProEntitlement.store(unlocked: true, source: .purchase, defaults: defaults)
        XCTAssertTrue(ProEntitlement.isUnlocked(defaults: defaults))
        defaults.removeObject(forKey: WidgetSnapshotCache.sampleModeKey)
        ProEntitlement.store(unlocked: true, source: .grandfathered, defaults: defaults)
        XCTAssertTrue(ProEntitlement.isUnlocked(defaults: defaults))
        defaults.set(true, forKey: WidgetSnapshotCache.sampleModeKey)
        XCTAssertFalse(ProEntitlement.isUnlocked(defaults: defaults))
        // 缓存本身不动：退出示例模式后立刻恢复。
        XCTAssertTrue(ProEntitlement.cachedUnlocked(defaults: defaults))
        defaults.removeObject(forKey: WidgetSnapshotCache.sampleModeKey)
        XCTAssertTrue(ProEntitlement.isUnlocked(defaults: defaults))
    }

    func testUpgradedInstallKeepsWidgetsUntilTheFirstCheck() {
        let defaults = makeDefaults()
        // 全新安装：没有旧版留下的缓存，锁着。
        XCTAssertFalse(ProEntitlement.isUnlocked(defaults: defaults, hasLegacyCache: { false }))
        // 从免费版升级、新版 App 还没打开过：照常显示。
        XCTAssertTrue(ProEntitlement.isUnlocked(defaults: defaults, hasLegacyCache: { true }))
        // App 核对过一次之后，只认核对的结果。
        ProEntitlement.markChecked(defaults: defaults)
        XCTAssertFalse(ProEntitlement.isUnlocked(defaults: defaults, hasLegacyCache: { true }))
    }

    func testStoreReportsChangeOnlyWhenVisibleStateChanges() {
        let defaults = makeDefaults()
        XCTAssertTrue(ProEntitlement.store(unlocked: true, source: .purchase, defaults: defaults))
        XCTAssertFalse(ProEntitlement.store(unlocked: true, source: .purchase, defaults: defaults))
        XCTAssertTrue(ProEntitlement.store(unlocked: false, source: nil, defaults: defaults))
        XCTAssertNil(ProEntitlement.cachedSource(defaults: defaults))
    }

    #if DEBUG
    func testDebugLaunchArgumentsForceTheEntitlement() {
        let defaults = makeDefaults()
        ProEntitlement.applyDebugForce(arguments: ["-unlockPro"], defaults: defaults)
        XCTAssertTrue(ProEntitlement.isUnlocked(defaults: defaults))
        // 即使在示例模式里，强制值也优先（截图用）。
        defaults.set(true, forKey: WidgetSnapshotCache.sampleModeKey)
        XCTAssertTrue(ProEntitlement.isUnlocked(defaults: defaults))
        ProEntitlement.applyDebugForce(arguments: ["-lockPro"], defaults: defaults)
        XCTAssertFalse(ProEntitlement.isUnlocked(defaults: defaults))
        ProEntitlement.applyDebugForce(arguments: [], defaults: defaults)
        XCTAssertNil(defaults.string(forKey: ProEntitlement.debugForceKey))
    }
    #endif
}

// MARK: - StoreKit（SKTestSession + Configuration.storekit）

@MainActor
final class ProStoreStoreKitTests: XCTestCase {
    private var session: SKTestSession!

    private static var configurationURL: URL {
        // ios/KanjoTests/ProEntitlementTests.swift -> ios/Configuration.storekit
        URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .appendingPathComponent("Configuration.storekit")
    }

    override func setUp() async throws {
        try await super.setUp()
        session = try SKTestSession(contentsOf: Self.configurationURL)
        session.resetToDefaultState()
        session.disableDialogs = true
        session.askToBuyEnabled = false
        session.clearTransactions()
    }

    override func tearDown() async throws {
        session?.clearTransactions()
        session = nil
        try await super.tearDown()
    }

    private func makeDefaults() -> UserDefaults {
        let name = "pro.tests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: name)!
        addTeardownBlock { defaults.removePersistentDomain(forName: name) }
        return defaults
    }

    private func makeStore(
        defaults: UserDefaults,
        appTransaction: AppTransactionOutcome = .verified(originalAppVersion: "6", isProduction: true)
    ) -> ProStore {
        ProStore(
            defaults: defaults,
            appTransactionProvider: { appTransaction },
            reloadWidgets: {},
            hasLegacyCache: { false }
        )
    }

    func testProductComesFromStoreKitWithLocalizedPrice() async throws {
        let store = makeStore(defaults: makeDefaults())
        await store.loadProduct()
        let product = try XCTUnwrap(store.product)
        XCTAssertEqual(product.id, ProEntitlement.productID)
        XCTAssertEqual(product.type, .nonConsumable)
        XCTAssertFalse(product.displayPrice.isEmpty)
    }

    func testPurchaseUnlocksAndWritesSharedEntitlement() async throws {
        let defaults = makeDefaults()
        let store = makeStore(defaults: defaults)
        XCTAssertFalse(store.isPro)
        await store.loadProduct()
        await store.purchase()
        XCTAssertTrue(store.isPro)
        XCTAssertEqual(store.source, .purchase)
        XCTAssertEqual(store.purchaseState, .idle)
        XCTAssertTrue(ProEntitlement.isUnlocked(defaults: defaults))
        XCTAssertEqual(ProEntitlement.cachedSource(defaults: defaults), .purchase)
    }

    func testAskToBuyLeavesThePurchasePending() async throws {
        session.askToBuyEnabled = true
        let store = makeStore(defaults: makeDefaults())
        await store.loadProduct()
        await store.purchase()
        XCTAssertFalse(store.isPro)
        XCTAssertEqual(store.purchaseState, .pending)
    }

    func testRestoreFindsAnEarlierPurchaseOnAFreshInstall() async throws {
        try await session.buyProduct(identifier: ProEntitlement.productID)
        // 全新安装：缓存是空的，老用户判定也不成立（新构建号）。
        let defaults = makeDefaults()
        let store = makeStore(defaults: defaults)
        XCTAssertFalse(store.isPro)
        await store.restore()
        XCTAssertTrue(store.isPro)
        XCTAssertEqual(store.source, .purchase)
        XCTAssertTrue(ProEntitlement.isUnlocked(defaults: defaults))
        XCTAssertNil(store.restoreMessage)
    }

    func testRestoreWithNothingToRestoreSaysSo() async throws {
        let store = makeStore(defaults: makeDefaults())
        await store.restore()
        XCTAssertFalse(store.isPro)
        XCTAssertNotNil(store.restoreMessage)
    }

    func testGrandfatheredInstallUnlocksWithoutPurchase() async throws {
        let defaults = makeDefaults()
        let store = makeStore(defaults: defaults, appTransaction: .verified(originalAppVersion: "5", isProduction: true))
        await store.refreshEntitlement()
        XCTAssertTrue(store.isPro)
        XCTAssertEqual(store.source, .grandfathered)
    }

    func testFirstPaywallBuildInstallIsNotGrandfathered() async throws {
        let store = makeStore(defaults: makeDefaults(), appTransaction: .verified(originalAppVersion: "6", isProduction: true))
        await store.refreshEntitlement()
        XCTAssertFalse(store.isPro)
    }

    func testUnparsableOriginalVersionIsNotGrandfathered() async throws {
        let store = makeStore(defaults: makeDefaults(), appTransaction: .verified(originalAppVersion: "1.0", isProduction: true))
        await store.refreshEntitlement()
        XCTAssertFalse(store.isPro)
    }

    func testCachedEntitlementSurvivesOfflineVerificationFailure() async throws {
        for failure in [AppTransactionOutcome.unavailable, .unverified] {
            let defaults = makeDefaults()
            ProEntitlement.store(unlocked: true, source: .grandfathered, defaults: defaults)
            let store = makeStore(defaults: defaults, appTransaction: failure)
            XCTAssertTrue(store.isPro)
            await store.refreshEntitlement()
            XCTAssertTrue(store.isPro, "cache must survive \(failure)")
            XCTAssertEqual(store.source, .grandfathered)
            XCTAssertTrue(ProEntitlement.cachedUnlocked(defaults: defaults))
        }
    }

    func testRevokedEntitlementIsRemovedWhenEvidenceIsComplete() async throws {
        // 缓存里是已解锁，但现在没有交易、也不是老用户（例如退款）：收回。
        let defaults = makeDefaults()
        ProEntitlement.store(unlocked: true, source: .purchase, defaults: defaults)
        let store = makeStore(defaults: defaults, appTransaction: .verified(originalAppVersion: "9", isProduction: true))
        await store.refreshEntitlement()
        XCTAssertFalse(store.isPro)
        XCTAssertFalse(ProEntitlement.cachedUnlocked(defaults: defaults))
    }

    func testStoreGateOpensPaywallWhenLockedAndPassesWhenPro() async throws {
        let defaults = makeDefaults()
        let store = makeStore(defaults: defaults)
        XCTAssertFalse(store.gate(.widgetOrder))
        XCTAssertTrue(store.showsPaywall)
        store.showsPaywall = false
        XCTAssertFalse(store.gate(.shareCard))
        XCTAssertTrue(store.showsPaywall)
        store.showsPaywall = false
        XCTAssertFalse(store.gate(.timeRange(.days7)))
        XCTAssertTrue(store.showsPaywall)
        store.showsPaywall = false
        XCTAssertTrue(store.gate(.timeRange(.today)))
        XCTAssertFalse(store.showsPaywall)

        ProEntitlement.store(unlocked: true, source: .purchase, defaults: defaults)
        store.syncFromDefaults(reloadIfChanged: false)
        XCTAssertTrue(store.gate(.widgetOrder))
        XCTAssertTrue(store.gate(.shareCard))
        XCTAssertTrue(store.gate(.timeRange(.billingCycle)))
        XCTAssertFalse(store.showsPaywall)
    }

    func testBuyingInSampleModeUnlocks() async throws {
        let defaults = makeDefaults()
        defaults.set(true, forKey: WidgetSnapshotCache.sampleModeKey)
        let store = makeStore(defaults: defaults)
        XCTAssertFalse(store.gate(.widgetOrder))
        await store.loadProduct()
        await store.purchase()
        XCTAssertTrue(store.isPro)
        XCTAssertTrue(store.gate(.widgetOrder))
    }

    func testEnteringSampleModeLocksAGrandfatheredInstallUntilItIsLeft() async throws {
        let defaults = makeDefaults()
        ProEntitlement.store(unlocked: true, source: .grandfathered, defaults: defaults)
        let store = makeStore(defaults: defaults)
        XCTAssertTrue(store.isPro)
        defaults.set(true, forKey: WidgetSnapshotCache.sampleModeKey)
        store.syncFromDefaults(reloadIfChanged: false)
        XCTAssertFalse(store.isPro)
        XCTAssertTrue(store.ownsProOutsideSampleMode)
        XCTAssertFalse(store.gate(.shareCard))
        defaults.removeObject(forKey: WidgetSnapshotCache.sampleModeKey)
        store.syncFromDefaults(reloadIfChanged: false)
        XCTAssertTrue(store.isPro)
    }
}
