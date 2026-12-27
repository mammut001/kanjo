import KanjoCore
import SwiftUI
import UIKit
import XCTest
@testable import Kanjo

/// 订阅页和两个编辑页用示例数据画一遍，截图留在测试结果里。
@MainActor
final class SubscriptionsViewTests: XCTestCase {
    private func sampleReport() async throws -> UsageReport {
        let report = try await BundledSampleSnapshotSource(bundle: Bundle(for: SnapshotStore.self)).load()
        return try XCTUnwrap(report)
    }

    override func tearDown() {
        AppDefaults.store.removeObject(forKey: SubscriptionBookStorage.sampleKey)
        super.tearDown()
    }

    func testScreensRender() async throws {
        let report = try await sampleReport()
        var book = SubscriptionBook()
        let cursor = CustomSubscription(name: "Cursor Pro", agent: "cursor", price: 192, period: .yearly,
                                        billingDay: "2026-03-10")
        book.save(cursor)
        book.setOverride(SubscriptionOverride(renewalDay: 8), for: "codex")
        AppDefaults.store.set(book.serialized(), forKey: SubscriptionBookStorage.sampleKey)
        let claude = try XCTUnwrap(report.subscriptions?["claude"])

        for scheme in [ColorScheme.light, .dark] {
            let suffix = scheme == .dark ? "dark" : "light"
            snapshot(NavigationStack { SubscriptionsView(report: report, isSample: true) }.receiptSkin(),
                     name: "subscriptions-\(suffix)", scheme: scheme)
            snapshot(NavigationStack { OverviewView(report: report) }, name: "overview-\(suffix)", scheme: scheme)
        }
        snapshot(CustomSubscriptionEditor(item: nil, currency: "USD", timezone: .current, onSave: { _ in }),
                 name: "add", scheme: .light)
        snapshot(MacSubscriptionEditor(agent: "claude", sub: claude, current: nil, currency: "USD", onSave: { _ in }),
                 name: "edit-mac", scheme: .light)
        snapshot(NavigationStack { SubscriptionsView(report: report, isSample: true) }.receiptSkin()
            .environment(\.dynamicTypeSize, .accessibility5), name: "subscriptions-ax5", scheme: .light)
    }

    func testRendersWithoutSyncedPlans() async throws {
        var report = try await sampleReport()
        report.subscriptions = nil
        snapshot(NavigationStack { SubscriptionsView(report: report, isSample: true) }.receiptSkin(),
                 name: "subscriptions-empty", scheme: .light)
    }

    private func snapshot<V: View>(_ view: V, name: String, scheme: ColorScheme) {
        let size = CGSize(width: 390, height: 1100)
        let window = UIWindow(frame: CGRect(origin: .zero, size: size))
        window.overrideUserInterfaceStyle = scheme == .dark ? .dark : .light
        window.rootViewController = UIHostingController(rootView: view)
        window.isHidden = false
        window.layoutIfNeeded()
        RunLoop.main.run(until: Date().addingTimeInterval(0.5))
        let image = UIGraphicsImageRenderer(size: size).image { _ in
            window.drawHierarchy(in: window.bounds, afterScreenUpdates: true)
        }
        window.isHidden = true
        XCTAssertGreaterThan(image.size.width, 0)
        let attachment = XCTAttachment(image: image)
        attachment.name = name
        attachment.lifetime = .keepAlways
        add(attachment)
    }
}
