import Foundation
import XCTest
@testable import KanjoCore

final class WelcomeGateTests: XCTestCase {
    func testShouldShowOnlyForNewUserInNormalMode() {
        XCTAssertTrue(WelcomeGate.shouldShow(alreadyShown: false, hasPriorUse: false, isPreviewOrTest: false))
        XCTAssertFalse(WelcomeGate.shouldShow(alreadyShown: true, hasPriorUse: false, isPreviewOrTest: false))
        XCTAssertFalse(WelcomeGate.shouldShow(alreadyShown: false, hasPriorUse: true, isPreviewOrTest: false))
        XCTAssertFalse(WelcomeGate.shouldShow(alreadyShown: true, hasPriorUse: true, isPreviewOrTest: false))
        XCTAssertFalse(WelcomeGate.shouldShow(alreadyShown: false, hasPriorUse: false, isPreviewOrTest: true))
    }

    func testIsPreviewOrTestDetectsLaunchFlagsAndSuites() {
        XCTAssertFalse(WelcomeGate.isPreviewOrTest(arguments: [], environment: [:]))
        XCTAssertTrue(WelcomeGate.isPreviewOrTest(arguments: ["--window"], environment: [:]))
        XCTAssertTrue(WelcomeGate.isPreviewOrTest(arguments: ["--welcome"], environment: [:]))
        XCTAssertTrue(WelcomeGate.isPreviewOrTest(arguments: ["--snapshot", "out.png"], environment: [:]))
        XCTAssertTrue(WelcomeGate.isPreviewOrTest(arguments: ["--snapshot=out.png"], environment: [:]))
        XCTAssertTrue(WelcomeGate.isPreviewOrTest(arguments: ["--share-image", "out.png"], environment: [:]))
        XCTAssertTrue(WelcomeGate.isPreviewOrTest(arguments: ["--defaults-suite", "custom"], environment: [:]))
        XCTAssertTrue(WelcomeGate.isPreviewOrTest(arguments: [], environment: ["KANJO_DEFAULTS_SUITE": "custom"]))
    }

    func testHasPriorUseChecksCacheFileAndPersistentDomainOnly() throws {
        let suite = "kanjo-welcome-test-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        let tempDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("kanjo-welcome-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: tempDir, withIntermediateDirectories: true)
        let cacheURL = tempDir.appendingPathComponent(LastExportCache.fileName)
        defer {
            defaults.removePersistentDomain(forName: suite)
            try? FileManager.default.removeItem(at: tempDir)
            let plist = ("~/Library/Preferences/\(suite).plist" as NSString).expandingTildeInPath
            try? FileManager.default.removeItem(atPath: plist)
        }

        // 注册默认值不算历史使用痕迹。
        defaults.register(defaults: [
            SettingsKeys.sourceKind: SourceKind.cli.rawValue,
            SettingsKeys.refreshMinutes: 30,
        ])
        XCTAssertFalse(WelcomeGate.hasPriorUse(cacheFileURL: cacheURL, defaults: defaults, domainName: suite))

        // 无关键和 welcomeShown 本身都不算历史使用痕迹。
        defaults.set(true, forKey: "unrelatedKey")
        defaults.set(false, forKey: SettingsKeys.welcomeShown)
        XCTAssertFalse(WelcomeGate.hasPriorUse(cacheFileURL: cacheURL, defaults: defaults, domainName: suite))

        // 显式保存过已知设置键 -> 视为老用户。
        defaults.set("dark", forKey: SettingsKeys.appAppearance)
        XCTAssertTrue(WelcomeGate.hasPriorUse(cacheFileURL: cacheURL, defaults: defaults, domainName: suite))

        // 清除持久化域后，缓存文件存在 -> 也视为老用户。
        defaults.removePersistentDomain(forName: suite)
        XCTAssertFalse(WelcomeGate.hasPriorUse(cacheFileURL: cacheURL, defaults: defaults, domainName: suite))
        try Data("{}".utf8).write(to: cacheURL)
        XCTAssertTrue(WelcomeGate.hasPriorUse(cacheFileURL: cacheURL, defaults: defaults, domainName: suite))
    }

    func testKnownSettingsKeysMatchKnownAppPreferences() {
        XCTAssertFalse(WelcomeGate.knownSettingsKeys.contains(SettingsKeys.welcomeShown))
        XCTAssertTrue(WelcomeGate.knownSettingsKeys.contains(SettingsKeys.appLanguage))
        XCTAssertTrue(WelcomeGate.knownSettingsKeys.contains(SettingsKeys.cloudSyncEnabled))
        XCTAssertTrue(WelcomeGate.knownSettingsKeys.contains(SettingsKeys.familyReportMigrationDone))
    }
}
