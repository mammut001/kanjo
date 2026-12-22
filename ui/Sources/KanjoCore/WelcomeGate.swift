import Foundation

/// 欢迎窗口展示逻辑：纯函数 + 启动前历史使用痕迹检测，方便单元测试。
public enum WelcomeGate {
    public static let iPhoneAppStoreURL = URL(string: "https://apps.apple.com/app/id6845208563")!

    /// 已知的应用设置键（不含 welcomeShown）。
    /// 启动采样时必须在 FamilyReportMigration.migrate() 与 ReportStore.shared 创建之前读取，
    /// 避免迁移写入 familyReportMigrationDone 或首次刷新创建缓存误判为老用户。
    public static let knownSettingsKeys: Set<String> = [
        SettingsKeys.appLanguage,
        SettingsKeys.appAppearance,
        SettingsKeys.sourceKind,
        SettingsKeys.filePath,
        SettingsKeys.cliCommand,
        SettingsKeys.cliWorkingDirectory,
        SettingsKeys.refreshMinutes,
        SettingsKeys.backgroundRefreshSeconds,
        SettingsKeys.showAmountInMenuBar,
        SettingsKeys.showRangeInMenuBar,
        SettingsKeys.menuBarMode,
        SettingsKeys.hiddenProjects,
        SettingsKeys.pinnedProjects,
        SettingsKeys.panelViewMode,
        SettingsKeys.timeRange,
        SettingsKeys.renewalNudgeDismissed,
        SettingsKeys.subscriptionOrder,
        SettingsKeys.cloudSyncEnabled,
        SettingsKeys.cloudSyncHideProjectNames,
        SettingsKeys.cloudSyncDeviceID,
        SettingsKeys.cloudSyncLastUploadHash,
        SettingsKeys.cloudSyncLastFingerprint,
        SettingsKeys.cloudSyncLastUploadedAt,
        SettingsKeys.publishEnabled,
        SettingsKeys.publishFrequency,
        SettingsKeys.publishRepoPath,
        SettingsKeys.publishFilePath,
        SettingsKeys.publishBranch,
        SettingsKeys.publishLastAttemptAt,
        SettingsKeys.publishLastSuccessAt,
        SettingsKeys.publishLastResult,
        SettingsKeys.familyReportEnabled,
        SettingsKeys.familyReportMode,
        SettingsKeys.familyReportURL,
        SettingsKeys.familyReportMemberLabel,
        SettingsKeys.familyReportLastAttemptAt,
        SettingsKeys.familyReportLastSuccessAt,
        SettingsKeys.familyReportLastResult,
        SettingsKeys.familyReportMigrationDone,
        SettingsKeys.diskAutoCleanMergedWorktrees,
    ]

    /// 纯函数：仅在非预览/测试、未展示过、且无历史使用痕迹时返回 true。
    public static func shouldShow(
        alreadyShown: Bool,
        hasPriorUse: Bool,
        isPreviewOrTest: Bool
    ) -> Bool {
        !isPreviewOrTest && !alreadyShown && !hasPriorUse
    }

    /// 预览、截图、分享图或任意自定义 defaults suite 下不自动弹出欢迎窗口。
    public static func isPreviewOrTest(
        arguments: [String] = CommandLine.arguments,
        environment: [String: String] = ProcessInfo.processInfo.environment
    ) -> Bool {
        if AppDefaults.suiteName(arguments: arguments, environment: environment) != nil {
            return true
        }
        return arguments.contains(AppDefaults.windowArgument)
            || arguments.contains(AppDefaults.welcomeArgument)
            || arguments.contains(where: { $0 == AppDefaults.snapshotArgument || $0.hasPrefix("\(AppDefaults.snapshotArgument)=") })
            || arguments.contains(where: { $0 == AppDefaults.shareImageArgument || $0.hasPrefix("\(AppDefaults.shareImageArgument)=") })
    }

    /// 判断是否存在历史使用痕迹：
    /// 1. CLI 的导出缓存文件（export-last.json）已存在；或
    /// 2. 应用持久化域（不含 register(defaults:) 注册的默认值）中已保存过任意已知设置键。
    public static func hasPriorUse(
        cacheFileURL: URL = LastExportCache.cacheDirectory().appendingPathComponent(LastExportCache.fileName),
        defaults: UserDefaults = AppDefaults.store,
        domainName: String? = Bundle.main.bundleIdentifier,
        fileManager: FileManager = .default
    ) -> Bool {
        if fileManager.fileExists(atPath: cacheFileURL.path) {
            return true
        }
        if let domainName, !domainName.isEmpty,
           let domain = defaults.persistentDomain(forName: domainName) {
            return hasSavedKnownSetting(in: domain)
        }
        return false
    }

    public static func hasSavedKnownSetting(in persistentDomain: [String: Any]) -> Bool {
        persistentDomain.keys.contains(where: knownSettingsKeys.contains)
    }
}
