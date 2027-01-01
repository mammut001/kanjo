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
        let calendar = RangeEngine.calendar(timezone: RangeEngine.timezone(of: report))
        func day(_ offset: Int) throws -> String {
            SubscriptionLedger.dayString(try XCTUnwrap(calendar.date(byAdding: .day, value: offset, to: Date())),
                                         calendar: calendar)
        }
        let netflix = CustomSubscription(name: "Netflix", price: 17.99, period: .monthly, billingDay: try day(1),
                                         category: .video, currency: "USD", reminder: true, reminderDays: 7)
        book.save(netflix)
        book.save(CustomSubscription(name: "iCloud+ 200GB", price: 21, period: .monthly, billingDay: try day(3),
                                     category: .cloud, currency: "CNY"))
        book.save(CustomSubscription(name: "QQ 音乐", price: 45, period: .quarterly, billingDay: try day(20),
                                     category: .music, currency: "CNY"))
        book.save(CustomSubscription(name: "Disney+", price: 13.99, period: .monthly, billingDay: try day(12),
                                     category: .video, currency: "USD", excluded: true))
        book.setOverride(SubscriptionOverride(renewalDay: 8), for: "codex")
        AppDefaults.store.set(book.serialized(), forKey: SubscriptionBookStorage.sampleKey)
        let claude = try XCTUnwrap(report.subscriptions?["claude"])

        for scheme in [ColorScheme.light, .dark] {
            let suffix = scheme == .dark ? "dark" : "light"
            try await snapshot(NavigationStack { SubscriptionsView(report: report, isSample: true) }.tideSkin(),
                     name: "subscriptions-\(suffix)", scheme: scheme, height: 1700)
            try await snapshot(NavigationStack { OverviewView(report: report) }, name: "overview-\(suffix)", scheme: scheme)
        }
        for scheme in [ColorScheme.light, .dark] {
            try await snapshot(editor(netflix).tideSkin(), name: "edit-\(scheme == .dark ? "dark" : "light")", scheme: scheme)
        }
        try await snapshot(editor(nil).tideSkin(), name: "add", scheme: .light)
        try await snapshot(MacSubscriptionEditor(agent: "claude", sub: claude, current: SubscriptionOverride(reminder: true, reminderDays: 3),
                                                 currency: "USD", timezone: .current, onSave: { _ in })
            .tideSkin(),
                     name: "edit-mac", scheme: .light)
        try await snapshot(NavigationStack { SubscriptionsView(report: report, isSample: true) }.tideSkin()
            .environment(\.dynamicTypeSize, .accessibility5), name: "subscriptions-ax5", scheme: .light)

        let language = AppDefaults.store.string(forKey: SettingsKeys.appLanguage)
        defer { AppDefaults.store.set(language, forKey: SettingsKeys.appLanguage) }
        AppDefaults.store.set(AppLanguage.zhHans.rawValue, forKey: SettingsKeys.appLanguage)
        try await snapshot(NavigationStack { SubscriptionsView(report: report, isSample: true) }.tideSkin(),
                     name: "subscriptions-zh", scheme: .light)
        try await snapshot(editor(nil).tideSkin(), name: "add-zh", scheme: .light)
    }

    private func editor(_ item: CustomSubscription?) -> CustomSubscriptionEditor {
        CustomSubscriptionEditor(item: item, reportCurrency: "USD", timezone: .current, onSave: { _ in })
    }

    /// 其余页面各画一张；中文和最大字号各抽一页，检查截断。
    func testPagesRender() async throws {
        let store = SnapshotStore(source: BundledSampleSnapshotSource(bundle: Bundle(for: SnapshotStore.self)))
        await store.load()
        let report = try await sampleReport()
        let project = try XCTUnwrap(report.projects.first)

        func pages(_ suffix: String, scheme: ColorScheme) async throws {
            try await snapshot(RootView(store: store), name: "root-\(suffix)", scheme: scheme)
            try await snapshot(NavigationStack { UsageQuotasView(report: report, store: store) }.tideSkin(),
                         name: "quotas-\(suffix)", scheme: scheme)
            try await snapshot(NavigationStack { AgentsView(report: report, range: .all) }.tideSkin(),
                         name: "agents-\(suffix)", scheme: scheme)
            try await snapshot(NavigationStack { ProjectDetailView(project: project, report: report, range: .all) }.tideSkin(),
                         name: "project-\(suffix)", scheme: scheme)
            try await snapshot(NavigationStack { RecapView(report: report) }.tideSkin(),
                         name: "recap-\(suffix)", scheme: scheme)
            try await snapshot(SettingsView(store: store, language: .constant("system")).tideSkin(),
                         name: "settings-\(suffix)", scheme: scheme)
            try await snapshot(ProPaywallView(pro: .shared).tideSkin(), name: "paywall-\(suffix)", scheme: scheme)
            #if DEBUG
            try await snapshot(WidgetGalleryView().tideSkin(), name: "widgets-\(suffix)", scheme: scheme)
            #endif
        }
        try await pages("light", scheme: .light)
        try await pages("dark", scheme: .dark)

        try await snapshot(NavigationStack { UsageQuotasView(report: report, store: store) }.tideSkin()
            .environment(\.dynamicTypeSize, .accessibility5), name: "quotas-ax5", scheme: .light)

        let language = AppDefaults.store.string(forKey: SettingsKeys.appLanguage)
        defer { AppDefaults.store.set(language, forKey: SettingsKeys.appLanguage) }
        AppDefaults.store.set(AppLanguage.zhHans.rawValue, forKey: SettingsKeys.appLanguage)
        try await pages("zh", scheme: .light)
    }

    func testRendersWithoutSyncedPlans() async throws {
        var report = try await sampleReport()
        report.subscriptions = nil
        try await snapshot(NavigationStack { SubscriptionsView(report: report, isSample: true) }.tideSkin(),
                     name: "subscriptions-empty", scheme: .light)
    }

    private func snapshot<V: View>(_ view: V, name: String, scheme: ColorScheme, height: CGFloat = 1100) async throws {
        let size = CGSize(width: 390, height: height)
        // 不挂到 scene 上的窗口画出来是空白的。
        let scene = try XCTUnwrap(UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.first)
        let window = UIWindow(windowScene: scene)
        window.frame = CGRect(origin: .zero, size: size)
        window.overrideUserInterfaceStyle = scheme == .dark ? .dark : .light
        window.rootViewController = UIHostingController(rootView: view)
        window.isHidden = false
        window.layoutIfNeeded()
        // 让出主线程：RootView 出现时会重新载入数据，同步等的话载入没有机会完成，拍到的是「正在载入」。
        try await Task.sleep(for: .milliseconds(500))
        let image = UIGraphicsImageRenderer(size: size).image { _ in
            window.drawHierarchy(in: window.bounds, afterScreenUpdates: true)
        }
        window.isHidden = true
        let coverage = try inkCoverage(image)
        print("snapshot \(name): \(Int(coverage * 100))% differs from the background")
        XCTAssertGreaterThan(coverage, 0.1, "\(name) rendered blank")
        let attachment = XCTAttachment(image: image)
        attachment.name = name
        attachment.lifetime = .keepAlways
        add(attachment)
    }

    /// 和左边缘中点（桌面底色）颜色不同的像素占比。
    private func inkCoverage(_ image: UIImage) throws -> Double {
        let source = try XCTUnwrap(image.cgImage)
        let width = 195, height = 550
        var pixels = [UInt8](repeating: 0, count: width * height * 4)
        let context = try XCTUnwrap(CGContext(
            data: &pixels, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
            space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
        context.draw(source, in: CGRect(x: 0, y: 0, width: width, height: height))
        let base = (height / 2 * width + 2) * 4
        let different = stride(from: 0, to: pixels.count, by: 4).filter { i in
            (0..<3).contains { abs(Int(pixels[i + $0]) - Int(pixels[base + $0])) > 6 }
        }.count
        return Double(different) / Double(width * height)
    }
}
