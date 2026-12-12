import AppKit
import SwiftUI
import KanjoCore

struct SettingsView: View {
    static let bottomAnchor = "settings-bottom"

    @EnvironmentObject var store: ReportStore
    @Environment(\.isSnapshotMode) private var isSnapshotMode
    var scrollTo: String? = nil     // 支持底部或具体订阅行
    var initiallyEditingAgent: String? = nil
    let onBack: () -> Void

    @AppStorage(SettingsKeys.appLanguage, store: AppDefaults.store) private var appLanguage = AppLanguage.system.rawValue
    @AppStorage(SettingsKeys.appAppearance, store: AppDefaults.store) private var appAppearance = AppAppearance.defaultValue.rawValue
    @AppStorage(SettingsKeys.panelViewMode, store: AppDefaults.store) private var panelViewMode = PanelViewMode.projects.rawValue
    @AppStorage(SettingsKeys.sourceKind, store: AppDefaults.store) private var sourceKind =
        (DefaultPaths.cliDirectoryExists ? SourceKind.cli : SourceKind.file).rawValue
    @AppStorage(SettingsKeys.filePath, store: AppDefaults.store) private var filePath = ""
    @AppStorage(SettingsKeys.cliCommand, store: AppDefaults.store) private var cliCommand = CLIDataSource.defaultCommand
    @AppStorage(SettingsKeys.cliWorkingDirectory, store: AppDefaults.store) private var cliWorkingDirectory = ""
    @AppStorage(SettingsKeys.refreshMinutes, store: AppDefaults.store) private var refreshMinutes = 30
    @AppStorage(SettingsKeys.backgroundRefreshSeconds, store: AppDefaults.store) private var backgroundRefreshSeconds = BackgroundRefreshInterval.defaultValue.rawValue
    @AppStorage(SettingsKeys.showAmountInMenuBar, store: AppDefaults.store) private var showAmount = true
    @AppStorage(SettingsKeys.menuBarMode, store: AppDefaults.store) private var menuBarMode = MenuBarMode.cost.rawValue
    @AppStorage(SettingsKeys.hiddenProjects, store: AppDefaults.store) private var hiddenRaw = ""
    @AppStorage(SettingsKeys.cloudSyncEnabled, store: AppDefaults.store) private var cloudSyncEnabled = false
    @AppStorage(SettingsKeys.cloudSyncHideProjectNames, store: AppDefaults.store) private var cloudSyncHideNames = false
    @StateObject private var cloudSync = CloudSyncStore.shared
    @AppStorage(SettingsKeys.publishEnabled, store: AppDefaults.store) private var publishEnabled = false
    @AppStorage(SettingsKeys.publishFrequency, store: AppDefaults.store) private var publishFrequency = PublishFrequency.weekly.rawValue
    @AppStorage(SettingsKeys.publishRepoPath, store: AppDefaults.store) private var publishRepoPath = ""
    @AppStorage(SettingsKeys.publishFilePath, store: AppDefaults.store) private var publishFilePath = "src/data/token-usage.json"
    @AppStorage(SettingsKeys.publishBranch, store: AppDefaults.store) private var publishBranch = "main"
    @StateObject private var publishStore = PublishStore.shared
    @State private var gitMissingError = false
    @AppStorage(SettingsKeys.familyReportEnabled, store: AppDefaults.store) private var familyReportEnabled = false
    @AppStorage(SettingsKeys.familyReportMode, store: AppDefaults.store) private var familyReportMode = "join"
    @AppStorage(SettingsKeys.familyReportURL, store: AppDefaults.store) private var familyReportURL = ""
    @AppStorage(SettingsKeys.familyReportMemberLabel, store: AppDefaults.store) private var familyReportMemberLabel = ""
    @StateObject private var familyReportStore = FamilyReportStore.shared
    @StateObject private var updates = UpdateController.shared
    @State private var showingTokenPopover = false
    @State private var tokenInput = ""
    @State private var editingCustomFamilyAgents = false
    @State private var selectedCustomFamilyAgents: Set<String> = []
    @State private var showAllCustomAgents = false
    @State private var pendingFamilyScopeChoice: FamilyScopeChoice?
    @State private var pendingCustomFamilyAgents: [String]? = nil
    @State private var pendingFamilyAgentsWrite: String?? = nil
    @State private var isWritingFamilyAgents = false
    @State private var pendingFamilySince: String?? = nil
    @State private var isWritingFamilySince = false
    @State private var defaultScopeSinceDate: Date = Calendar.current.startOfDay(for: Date())
    @State private var familyScopeError: String? = nil

    private let intervals = [0, 15, 30, 60]

    private static let familyCoreAgents = [
        "claude", "codex", "antigravity", "grok", "opencode", "copilot", "qwen", "minimax",
    ]

    private static let allKnownFamilyAgents: [String] = AgentColors.defaultLabels
        .sorted { lhs, rhs in
            let cmp = lhs.value.localizedCaseInsensitiveCompare(rhs.value)
            if cmp != .orderedSame { return cmp == .orderedAscending }
            return lhs.key < rhs.key
        }
        .map(\.key)

    private static let scopeDateFormatter: DateFormatter = {
        let df = DateFormatter()
        df.locale = Locale(identifier: "en_US_POSIX")
        df.dateFormat = "yyyy-MM-dd"
        df.timeZone = TimeZone.current
        return df
    }()

    private enum FamilyScopeChoice: Hashable {
        case all
        case allExceptAntigravity
        case antigravity
        case custom
    }

    private static func familyScopeChoice(for agents: [String]?) -> FamilyScopeChoice {
        let list = agents ?? ["antigravity"]
        if list.isEmpty || list == ["antigravity"] {
            return .antigravity
        }
        if list == ["all"] {
            return .all
        }
        if list.count == 2 && list.contains("all") && list.contains("-antigravity") {
            return .allExceptAntigravity
        }
        return .custom
    }

    private static func familyDetectedAgents(report: UsageReport?) -> [String] {
        guard let report else { return [] }
        return RangeContext(report: report, raw: TimeRange.all.rawValue).agentOrder
    }

    private static func familySelectableAgents(
        detectedAgents: [String],
        configuredAgents: [String]?,
        includeAll: Bool = false
    ) -> [String] {
        var result: [String] = []
        var seen = Set<String>()
        for agent in detectedAgents where seen.insert(agent).inserted {
            result.append(agent)
        }
        for raw in configuredAgents ?? [] {
            let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
            if trimmed.isEmpty || trimmed.lowercased() == "all" || trimmed.hasPrefix("-") {
                continue
            }
            if seen.insert(trimmed).inserted {
                result.append(trimmed)
            }
        }
        for agent in familyCoreAgents where seen.insert(agent).inserted {
            result.append(agent)
        }
        if includeAll {
            for agent in allKnownFamilyAgents where seen.insert(agent).inserted {
                result.append(agent)
            }
        }
        return result
    }

    private static func initialCustomFamilyAgents(
        configuredAgents: [String]?,
        selectableAgents: [String],
        detectedAgents: [String]
    ) -> Set<String> {
        let base = detectedAgents.isEmpty ? selectableAgents : detectedAgents
        let list = configuredAgents ?? ["antigravity"]
        if list.isEmpty || list == ["antigravity"] {
            return ["antigravity"]
        }
        if list.contains(where: { $0.lowercased() == "all" }) {
            let excluded = Set(list.compactMap { entry -> String? in
                guard entry.hasPrefix("-") else { return nil }
                return String(entry.dropFirst()).trimmingCharacters(in: .whitespacesAndNewlines)
            })
            let fromBase = base.filter { !excluded.contains($0) }
            if !fromBase.isEmpty {
                return Set(fromBase)
            }
            let fromSelectable = selectableAgents.filter { !excluded.contains($0) }
            if !fromSelectable.isEmpty {
                return Set(fromSelectable)
            }
            return Set(selectableAgents.prefix(1))
        }
        let explicit = list
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty && $0.lowercased() != "all" && !$0.hasPrefix("-") }
        if !explicit.isEmpty {
            return Set(explicit)
        }
        return Set(base.isEmpty ? Array(selectableAgents.prefix(1)) : base)
    }

    private static func orderedCustomFamilyAgents(_ selected: Set<String>, selectableAgents: [String]) -> [String] {
        var ordered: [String] = []
        var seen = Set<String>()
        for agent in selectableAgents where selected.contains(agent) && seen.insert(agent).inserted {
            ordered.append(agent)
        }
        for agent in selected.sorted() where seen.insert(agent).inserted {
            ordered.append(agent)
        }
        return ordered
    }

    private static func familyScopeAgentsText(for agents: [String]?) -> String {
        switch familyScopeChoice(for: agents) {
        case .all:
            return L10n.tr("settings.family.scope.agents_all")
        case .allExceptAntigravity:
            return L10n.tr("settings.family.scope.agents_all_except_antigravity")
        case .antigravity:
            return L10n.tr("settings.family.scope.agents_antigravity")
        case .custom:
            let list = agents ?? []
            return L10n.tr("settings.family.scope.agents_custom", list.joined(separator: ", "))
        }
    }

    private var effectiveFamilySince: String? {
        let raw: String?
        if let pending = pendingFamilySince {
            raw = pending
        } else {
            raw = store.report?.config.family?.since
        }
        guard let raw, !raw.isEmpty else { return nil }
        return raw
    }

    private var currentFamilyScopeText: String {
        let familyCfg = store.report?.config.family
        let effectiveAgents: [String]?
        if let pendingCustom = pendingCustomFamilyAgents, !pendingCustom.isEmpty {
            effectiveAgents = pendingCustom
        } else if let pending = pendingFamilyScopeChoice {
            switch pending {
            case .all: effectiveAgents = ["all"]
            case .allExceptAntigravity: effectiveAgents = ["all", "-antigravity"]
            case .antigravity: effectiveAgents = ["antigravity"]
            case .custom: effectiveAgents = familyCfg?.agents
            }
        } else {
            effectiveAgents = familyCfg?.agents
        }
        let agentsStr = Self.familyScopeAgentsText(for: effectiveAgents)
        if let since = effectiveFamilySince {
            return "\(agentsStr) · \(L10n.tr("settings.family.scope.since_date", since))"
        }
        return agentsStr
    }

    private func reconcilePendingFamilyScope(with report: UsageReport?) {
        let familyCfg = report?.config.family
        if !isWritingFamilyAgents {
            if let pending = pendingFamilyScopeChoice,
               Self.familyScopeChoice(for: familyCfg?.agents) == pending {
                pendingFamilyScopeChoice = nil
            }
            if let pendingCustom = pendingCustomFamilyAgents,
               familyCfg?.agents == pendingCustom {
                pendingCustomFamilyAgents = nil
            }
        }
        if !isWritingFamilySince, let pendingSince = pendingFamilySince {
            let currentSince = familyCfg?.since
            let normalizedCurrent = (currentSince?.isEmpty == true) ? nil : currentSince
            let normalizedPending = (pendingSince?.isEmpty == true) ? nil : pendingSince
            if normalizedCurrent == normalizedPending {
                pendingFamilySince = nil
            }
        }
    }

    private func enqueueFamilyAgentsWrite(_ value: String?) {
        familyScopeError = nil
        pendingFamilyAgentsWrite = .some(value)
        guard !isWritingFamilyAgents else { return }
        isWritingFamilyAgents = true
        Task {
            var failed = false
            while let next = pendingFamilyAgentsWrite {
                pendingFamilyAgentsWrite = nil
                do {
                    try await store.setFamilyAgents(next)
                } catch {
                    familyScopeError = (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
                    pendingFamilyAgentsWrite = nil
                    pendingFamilyScopeChoice = nil
                    pendingCustomFamilyAgents = nil
                    if editingCustomFamilyAgents {
                        editingCustomFamilyAgents = false
                        selectedCustomFamilyAgents = []
                    }
                    failed = true
                    break
                }
            }
            isWritingFamilyAgents = false
            if !failed {
                reconcilePendingFamilyScope(with: store.report)
            }
        }
    }

    private func updateFamilySince(_ since: String?) {
        familyScopeError = nil
        pendingFamilySince = .some(since)
        isWritingFamilySince = true
        Task {
            do {
                try await store.setFamilySince(since)
                isWritingFamilySince = false
                reconcilePendingFamilyScope(with: store.report)
            } catch {
                familyScopeError = (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
                pendingFamilySince = nil
                isWritingFamilySince = false
            }
        }
    }

    private func toggleCustomFamilyAgent(
        _ agent: String,
        isSelected: Bool,
        selectableAgents: [String],
        currentSelected: Set<String>
    ) {
        guard store.canEditSubscriptions else { return }
        var next = currentSelected
        if isSelected {
            next.insert(agent)
        } else {
            guard next.count > 1 || !next.contains(agent) else { return }
            next.remove(agent)
        }
        guard !next.isEmpty else { return }
        editingCustomFamilyAgents = true
        selectedCustomFamilyAgents = next
        pendingFamilyScopeChoice = nil
        let ordered = Self.orderedCustomFamilyAgents(next, selectableAgents: selectableAgents)
        pendingCustomFamilyAgents = ordered
        enqueueFamilyAgentsWrite(ordered.joined(separator: ","))
    }

    /// 底部「Current source」：截图模式只露 `--data` 文件名，正常运行仍用完整描述。
    private var currentSourceDescription: String {
        if let path = store.dataOverride?.path {
            return DataOverrideDisplay.fileDataSourceDescription(path: path, snapshot: isSnapshotMode)
        }
        return store.sourceDescription
    }

    var body: some View {
        let detectedAgents = Self.familyDetectedAgents(report: store.report)
        let subscriptionAgents = store.report.map {
            subscriptionAgentList(report: $0, detectedAgents: detectedAgents)
        } ?? []
        ScrollViewReader { proxy in
        OptionalScrollView {
            VStack(alignment: .leading, spacing: Metrics.sectionSpacing) {
                VStack(alignment: .leading, spacing: 8) {
                    BackButton(title: L10n.tr("common.done"), action: onBack)
                        .padding(.leading, -4)
                    Text(L10n.tr("settings.title")).font(.system(size: 15, weight: .semibold))
                }
                .padding(.horizontal, Metrics.rowInset)

                if let o = store.dataOverride {
                    StatusBlock(kind: .warn, icon: "exclamationmark.triangle.fill") {
                        Text(L10n.tr("settings.data_override",
                                     DataOverrideDisplay.path(o.path, snapshot: isSnapshotMode)))
                            .fixedSize(horizontal: false, vertical: true)
                            .textSelection(.enabled)
                    }
                }

                PanelSection(L10n.tr("settings.section.language"), inset: true) {
                    Picker(L10n.tr("settings.language"), selection: $appLanguage) {
                        ForEach(AppLanguage.allCases) { lang in
                            Text(lang.displayName).tag(lang.rawValue)
                        }
                    }
                    .font(.system(size: 12))
                }

                PanelSection(L10n.tr("settings.section.general"), inset: true) {
                    Picker(L10n.tr("settings.panel_view"), selection: $panelViewMode) {
                        ForEach(PanelViewMode.allCases) { mode in
                            Text(mode.label).tag(mode.rawValue)
                        }
                    }
                    .font(.system(size: 12))
                    Picker(L10n.tr("settings.appearance"), selection: $appAppearance) {
                        ForEach(AppAppearance.allCases) { mode in
                            Text(mode.label).tag(mode.rawValue)
                        }
                    }
                    .font(.system(size: 12))
                }

                PanelSection(L10n.tr("settings.section.data_source"), inset: true) {
                    Picker("Source", selection: $sourceKind) {
                        ForEach(SourceKind.allCases) { Text($0.label).tag($0.rawValue) }
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()

                    if sourceKind == SourceKind.cli.rawValue {
                        note(DefaultPaths.cliDescription(customDirectory: cliWorkingDirectory, customCommand: cliCommand))
                        field(L10n.tr("settings.command"), text: $cliCommand, placeholder: CLIDataSource.defaultCommand)
                        HStack(alignment: .bottom) {
                            field(L10n.tr("settings.working_directory"), text: $cliWorkingDirectory,
                                  placeholder: DefaultPaths.resolvedCLIDirectory()?.path ?? L10n.tr("settings.inherit"))
                            Button(L10n.tr("settings.choose")) { if let p = chooseFolder() { cliWorkingDirectory = p } }
                        }
                        note(L10n.tr("settings.cli_note"))
                        Text(L10n.tr("settings.disk_command", derivedDiskCommand))
                            .font(.system(size: 10.5, design: .monospaced))
                            .foregroundStyle(.secondary)
                            .textSelection(.enabled)
                            .fixedSize(horizontal: false, vertical: true)
                            .hoverTip(L10n.tr("settings.disk_command_help"))
                    } else {
                        HStack(alignment: .bottom) {
                            field(L10n.tr("settings.json_file"), text: $filePath, placeholder: DefaultPaths.sampleFixture.path)
                            Button(L10n.tr("settings.choose")) { if let p = chooseFile() { filePath = p } }
                        }
                        note(L10n.tr("settings.file_note"))
                    }
                }

                PanelSection(L10n.tr("settings.section.refresh"), inset: true) {
                    Picker(L10n.tr("settings.background_refresh"), selection: $backgroundRefreshSeconds) {
                        ForEach(BackgroundRefreshInterval.allCases) { interval in
                            Text(L10n.tr(interval.labelKey)).tag(interval.rawValue)
                        }
                    }
                    .font(.system(size: 12))
                    .onChange(of: backgroundRefreshSeconds) { newValue in
                        store.applyBackgroundInterval(newValue)
                    }
                    note(L10n.tr("settings.background_refresh_note"))
                    Picker(L10n.tr("settings.auto_refresh"), selection: $refreshMinutes) {
                        ForEach(intervals, id: \.self) { m in
                            Text(m == 0 ? L10n.tr("settings.refresh_off") : L10n.tr("settings.refresh_minutes", m)).tag(m)
                        }
                    }
                    .font(.system(size: 12))
                    note(L10n.tr("settings.refresh_note"))
                    Picker(L10n.tr("settings.menu_bar_shows"), selection: $menuBarMode) {
                        ForEach(MenuBarMode.allCases) { mode in
                            Text(mode.label).tag(mode.rawValue)
                        }
                    }
                    .font(.system(size: 12))
                    Toggle(L10n.tr("settings.show_menu_bar_cost"), isOn: $showAmount)
                        .font(.system(size: 12))
                }

                PanelSection(L10n.tr("settings.section.icloud"), inset: true) {
                    Toggle(L10n.tr("settings.sync.enable"), isOn: $cloudSyncEnabled)
                        .font(.system(size: 12))
                    if cloudSyncEnabled {
                        Toggle(L10n.tr("settings.sync.hide_names"), isOn: $cloudSyncHideNames)
                            .font(.system(size: 12))
                    }
                    Text(syncStatusText)
                        .font(.system(size: 10.5))
                        .foregroundStyle(syncStatusColor)
                        .fixedSize(horizontal: false, vertical: true)
                    if cloudSyncEnabled, let code = cloudSync.accountCode {
                        Text(L10n.tr("sync.account_code", code))
                            .font(.system(size: 10.5).monospacedDigit())
                            .foregroundStyle(.secondary)
                            .help(L10n.tr("settings.sync.account_help"))
                    }
                    note(L10n.tr("settings.sync.note"))
                }

                PanelSection(L10n.tr("settings.section.publish"), inset: true) {
                    Toggle(L10n.tr("settings.publish.enable"), isOn: $publishEnabled)
                        .font(.system(size: 12))
                    if publishEnabled {
                        Picker(L10n.tr("settings.publish.frequency"), selection: $publishFrequency) {
                            ForEach(PublishFrequency.allCases) { freq in
                                Text(freq.label).tag(freq.rawValue)
                            }
                        }
                        .font(.system(size: 12))

                        VStack(alignment: .leading, spacing: 4) {
                            Text(L10n.tr("settings.publish.repo_path"))
                                .font(.system(size: 11))
                                .foregroundStyle(.secondary)
                            HStack {
                                Text(publishRepoPath.isEmpty ? "—" : publishRepoPath)
                                    .font(.system(size: 11))
                                    .lineLimit(1)
                                    .truncationMode(.middle)
                                    .foregroundStyle(publishRepoPath.isEmpty ? .secondary : .primary)
                                    .frame(maxWidth: .infinity, alignment: .leading)
                                Button(L10n.tr("settings.publish.choose_repo")) {
                                    chooseRepoDirectory()
                                }
                                .font(.system(size: 11))
                            }
                            if gitMissingError {
                                Text(L10n.tr("settings.publish.git_missing"))
                                    .font(.system(size: 10.5))
                                    .foregroundStyle(.red)
                            }
                        }

                        VStack(alignment: .leading, spacing: 4) {
                            Text(L10n.tr("settings.publish.file_path"))
                                .font(.system(size: 11))
                                .foregroundStyle(.secondary)
                            TextField("src/data/token-usage.json", text: $publishFilePath)
                                .textFieldStyle(.roundedBorder)
                                .font(.system(size: 11))
                        }

                        VStack(alignment: .leading, spacing: 4) {
                            Text(L10n.tr("settings.publish.branch"))
                                .font(.system(size: 11))
                                .foregroundStyle(.secondary)
                            TextField("main", text: $publishBranch)
                                .textFieldStyle(.roundedBorder)
                                .font(.system(size: 11))
                        }

                        HStack {
                            Text(publishStatusText)
                                .font(.system(size: 10.5))
                                .foregroundStyle(publishStatusColor)
                                .fixedSize(horizontal: false, vertical: true)
                            Spacer()
                            Button(L10n.tr("settings.publish.now")) {
                                Task {
                                    await publishStore.publishNow()
                                }
                            }
                            .font(.system(size: 11))
                            .disabled(publishRepoPath.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty || publishStore.isPublishing)
                        }
                    }
                    note(L10n.tr("settings.publish.note"))
                }

                PanelSection(L10n.tr("settings.section.family"), inset: true) {
                    Toggle(L10n.tr("settings.family.enable"), isOn: $familyReportEnabled)
                        .font(.system(size: 12))
                        .onChange(of: familyReportEnabled) { newValue in
                            guard newValue,
                                  store.canEditSubscriptions,
                                  let report = store.report,
                                  report.config.family?.agents == nil
                            else { return }
                            editingCustomFamilyAgents = false
                            selectedCustomFamilyAgents = []
                            showAllCustomAgents = false
                            pendingFamilyScopeChoice = .all
                            enqueueFamilyAgentsWrite("all")
                        }
                    if familyReportEnabled {
                        Picker("", selection: $familyReportMode) {
                            Text(L10n.tr("settings.family.mode.join")).tag("join")
                            Text(L10n.tr("settings.family.mode.manager")).tag("manager")
                        }
                        .pickerStyle(.segmented)
                        .labelsHidden()

                        if familyReportMode == "manager" {
                            VStack(alignment: .leading, spacing: 8) {
                                Text(L10n.tr("settings.family.manager.desc"))
                                    .font(.system(size: 11))
                                    .foregroundStyle(.secondary)
                                Button(L10n.tr("settings.family.manager.view_guide")) {
                                    if let url = URL(string: "https://github.com/mammut001/kanjo/blob/main/family-server/DEPLOY.md") {
                                        NSWorkspace.shared.open(url)
                                    }
                                }
                                .font(.system(size: 11))
                            }
                            .padding(.vertical, 4)
                        } else {
                            VStack(alignment: .leading, spacing: 4) {
                                Text(L10n.tr("settings.family.url"))
                                    .font(.system(size: 11))
                                    .foregroundStyle(.secondary)
                                TextField(L10n.tr("settings.family.url_placeholder"), text: $familyReportURL)
                                    .textFieldStyle(.roundedBorder)
                                    .font(.system(size: 11))
                                let trimmedFamilyURL = familyReportURL.trimmingCharacters(in: .whitespacesAndNewlines)
                                if !trimmedFamilyURL.isEmpty {
                                    if !FamilyReportSchedule.isAllowedFamilyServerURL(trimmedFamilyURL) {
                                        Text(L10n.tr("settings.family.url_invalid_hint"))
                                            .font(.system(size: 10.5))
                                            .foregroundStyle(.red)
                                            .fixedSize(horizontal: false, vertical: true)
                                    } else if FamilyReportSchedule.isPlaintextLanHTTPURL(trimmedFamilyURL) {
                                        Text(L10n.tr("settings.family.url_lan_http_hint"))
                                            .font(.system(size: 10.5))
                                            .foregroundStyle(.orange)
                                            .fixedSize(horizontal: false, vertical: true)
                                    }
                                }
                            }

                            VStack(alignment: .leading, spacing: 4) {
                                Text(L10n.tr("settings.family.token"))
                                    .font(.system(size: 11))
                                    .foregroundStyle(.secondary)
                                HStack(spacing: 8) {
                                    Text(familyReportStore.hasToken ? L10n.tr("settings.family.token.configured") : L10n.tr("settings.family.token.not_configured"))
                                        .font(.system(size: 11))
                                        .foregroundStyle(familyReportStore.hasToken ? .primary : .secondary)
                                    if familyReportStore.hasToken {
                                        Button(L10n.tr("settings.family.token.change")) {
                                            tokenInput = ""
                                            showingTokenPopover = true
                                        }
                                        .font(.system(size: 11))
                                        Button(L10n.tr("settings.family.token.clear")) {
                                            _ = familyReportStore.clearToken()
                                        }
                                        .font(.system(size: 11))
                                    } else {
                                        Button(L10n.tr("settings.family.token.set")) {
                                            tokenInput = ""
                                            showingTokenPopover = true
                                        }
                                        .font(.system(size: 11))
                                    }
                                }
                                .popover(isPresented: $showingTokenPopover) {
                                    VStack(alignment: .leading, spacing: 8) {
                                        Text(L10n.tr("settings.family.token.prompt_title"))
                                            .font(.system(size: 12, weight: .semibold))
                                        Text(L10n.tr("settings.family.token.prompt_message"))
                                            .font(.system(size: 10.5))
                                            .foregroundStyle(.secondary)
                                        SecureField(L10n.tr("settings.family.token.placeholder"), text: $tokenInput)
                                            .textFieldStyle(.roundedBorder)
                                            .font(.system(size: 11))
                                            .frame(minWidth: 260)
                                        HStack {
                                            Spacer()
                                            Button(L10n.tr("settings.family.token.cancel")) {
                                                tokenInput = ""
                                                showingTokenPopover = false
                                            }
                                            .font(.system(size: 11))
                                            Button(L10n.tr("settings.family.token.save")) {
                                                let trimmed = tokenInput.trimmingCharacters(in: .whitespacesAndNewlines)
                                                if !trimmed.isEmpty {
                                                    _ = familyReportStore.setToken(trimmed)
                                                }
                                                tokenInput = ""
                                                showingTokenPopover = false
                                            }
                                            .font(.system(size: 11))
                                            .keyboardShortcut(.defaultAction)
                                            .disabled(tokenInput.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                                        }
                                    }
                                    .padding(12)
                                }
                            }

                            VStack(alignment: .leading, spacing: 4) {
                                Text(L10n.tr("settings.family.member_label"))
                                    .font(.system(size: 11))
                                    .foregroundStyle(.secondary)
                                TextField(L10n.tr("settings.family.member_label_placeholder"), text: $familyReportMemberLabel)
                                    .textFieldStyle(.roundedBorder)
                                    .font(.system(size: 11))
                            }

                            VStack(alignment: .leading, spacing: 6) {
                                Text(L10n.tr("settings.family.scope.label", currentFamilyScopeText))
                                    .font(.system(size: 11))
                                    .foregroundStyle(.secondary)

                                let currentAgents = store.report?.config.family?.agents
                                let explicitForChecklist = (currentAgents ?? [])
                                    + (editingCustomFamilyAgents ? selectedCustomFamilyAgents.sorted() : [])
                                let compactSelectableAgents = Self.familySelectableAgents(
                                    detectedAgents: detectedAgents,
                                    configuredAgents: explicitForChecklist,
                                    includeAll: false
                                )
                                let allSelectableAgents = Self.familySelectableAgents(
                                    detectedAgents: detectedAgents,
                                    configuredAgents: explicitForChecklist,
                                    includeAll: true
                                )
                                let displayedSelectableAgents = showAllCustomAgents ? allSelectableAgents : compactSelectableAgents
                                let configChoice = Self.familyScopeChoice(for: currentAgents)
                                let effectiveChoice: FamilyScopeChoice = editingCustomFamilyAgents
                                    ? .custom
                                    : (pendingFamilyScopeChoice ?? (pendingCustomFamilyAgents != nil ? .custom : configChoice))
                                let activeCustomSelection: Set<String> = editingCustomFamilyAgents && !selectedCustomFamilyAgents.isEmpty
                                    ? selectedCustomFamilyAgents
                                    : Self.initialCustomFamilyAgents(
                                        configuredAgents: pendingCustomFamilyAgents ?? currentAgents,
                                        selectableAgents: compactSelectableAgents,
                                        detectedAgents: detectedAgents
                                    )
                                Picker(
                                    L10n.tr("settings.family.scope.agents_choice"),
                                    selection: Binding(
                                        get: { effectiveChoice },
                                        set: { choice in
                                            guard choice != effectiveChoice else { return }
                                            switch choice {
                                            case .all:
                                                editingCustomFamilyAgents = false
                                                selectedCustomFamilyAgents = []
                                                pendingCustomFamilyAgents = nil
                                                showAllCustomAgents = false
                                                pendingFamilyScopeChoice = .all
                                                enqueueFamilyAgentsWrite("all")
                                            case .allExceptAntigravity:
                                                editingCustomFamilyAgents = false
                                                selectedCustomFamilyAgents = []
                                                pendingCustomFamilyAgents = nil
                                                showAllCustomAgents = false
                                                pendingFamilyScopeChoice = .allExceptAntigravity
                                                enqueueFamilyAgentsWrite("all,-antigravity")
                                            case .antigravity:
                                                editingCustomFamilyAgents = false
                                                selectedCustomFamilyAgents = []
                                                pendingCustomFamilyAgents = nil
                                                showAllCustomAgents = false
                                                pendingFamilyScopeChoice = .antigravity
                                                enqueueFamilyAgentsWrite(nil)
                                            case .custom:
                                                familyScopeError = nil
                                                pendingFamilyScopeChoice = nil
                                                selectedCustomFamilyAgents = Self.initialCustomFamilyAgents(
                                                    configuredAgents: pendingCustomFamilyAgents ?? currentAgents,
                                                    selectableAgents: compactSelectableAgents,
                                                    detectedAgents: detectedAgents
                                                )
                                                editingCustomFamilyAgents = true
                                            }
                                        }
                                    )
                                ) {
                                    Text(L10n.tr("settings.family.scope.agents_all")).tag(FamilyScopeChoice.all)
                                    Text(L10n.tr("settings.family.scope.agents_all_except_antigravity")).tag(FamilyScopeChoice.allExceptAntigravity)
                                    Text(L10n.tr("settings.family.scope.agents_antigravity")).tag(FamilyScopeChoice.antigravity)
                                    Text(L10n.tr("settings.family.scope.agents_custom_picker")).tag(FamilyScopeChoice.custom)
                                }
                                .font(.system(size: 11))
                                .disabled(!store.canEditSubscriptions)

                                if effectiveChoice == .custom {
                                    VStack(alignment: .leading, spacing: 6) {
                                        LazyVGrid(
                                            columns: [
                                                GridItem(.flexible(), spacing: 8, alignment: .leading),
                                                GridItem(.flexible(), spacing: 8, alignment: .leading),
                                            ],
                                            alignment: .leading,
                                            spacing: 6
                                        ) {
                                            ForEach(displayedSelectableAgents, id: \.self) { agent in
                                                let isChecked = activeCustomSelection.contains(agent)
                                                let label = store.report?.agentLabels[agent] ?? AgentColors.defaultLabels[agent] ?? agent
                                                Toggle(
                                                    isOn: Binding(
                                                        get: { isChecked },
                                                        set: { newValue in
                                                            toggleCustomFamilyAgent(
                                                                agent,
                                                                isSelected: newValue,
                                                                selectableAgents: allSelectableAgents,
                                                                currentSelected: activeCustomSelection
                                                            )
                                                        }
                                                    )
                                                ) {
                                                    HStack(spacing: 5) {
                                                        AgentDot(agent: agent, size: 6)
                                                        Text(label)
                                                            .font(.system(size: 11))
                                                            .lineLimit(1)
                                                            .truncationMode(.tail)
                                                    }
                                                }
                                                .toggleStyle(.checkbox)
                                                .controlSize(.small)
                                                .disabled(!store.canEditSubscriptions || (isChecked && activeCustomSelection.count <= 1))
                                            }
                                        }
                                        .padding(8)
                                        .background(
                                            RoundedRectangle(cornerRadius: 6, style: .continuous)
                                                .fill(Color.primary.opacity(0.035))
                                        )
                                        .overlay(
                                            RoundedRectangle(cornerRadius: 6, style: .continuous)
                                                .stroke(Color.primary.opacity(0.08), lineWidth: 1)
                                        )
                                        if allSelectableAgents.count > compactSelectableAgents.count {
                                            Button {
                                                showAllCustomAgents.toggle()
                                            } label: {
                                                HStack(spacing: 4) {
                                                    Image(systemName: showAllCustomAgents ? "chevron.up" : "chevron.down")
                                                        .font(.system(size: 9, weight: .semibold))
                                                    Text(showAllCustomAgents
                                                        ? L10n.tr("settings.family.scope.show_fewer_agents")
                                                        : L10n.tr("settings.family.scope.show_all_agents", allSelectableAgents.count))
                                                        .font(.system(size: 11))
                                                }
                                                .foregroundStyle(Color.accentColor)
                                            }
                                            .buttonStyle(.plain)
                                        }
                                        note(L10n.tr("settings.family.scope.custom_hint"))
                                    }
                                }

                                DisclosureGroup(L10n.tr("settings.family.scope.advanced")) {
                                    let currentSince = effectiveFamilySince
                                    VStack(alignment: .leading, spacing: 6) {
                                        HStack {
                                            DatePicker(
                                                L10n.tr("settings.family.scope.start_date"),
                                                selection: Binding(
                                                    get: {
                                                        if let s = currentSince,
                                                           let d = Self.scopeDateFormatter.date(from: String(s.prefix(10))) {
                                                            return d
                                                        }
                                                        return defaultScopeSinceDate
                                                    },
                                                    set: { newDate in
                                                        let dateStr = Self.scopeDateFormatter.string(from: newDate)
                                                        guard dateStr != currentSince else { return }
                                                        updateFamilySince(dateStr)
                                                    }
                                                ),
                                                displayedComponents: [.date]
                                            )
                                            .font(.system(size: 11))
                                            .disabled(!store.canEditSubscriptions)

                                            if currentSince != nil {
                                                Button(L10n.tr("settings.family.scope.clear_date")) {
                                                    updateFamilySince(nil)
                                                }
                                                .font(.system(size: 11))
                                                .disabled(!store.canEditSubscriptions)
                                            }
                                        }
                                        note(L10n.tr("settings.family.scope.advanced_note"))
                                    }
                                    .padding(.top, 4)
                                }
                                .font(.system(size: 11))

                                if let familyScopeError {
                                    Text(familyScopeError)
                                        .font(.system(size: 10.5))
                                        .foregroundStyle(AgentPalette.bad)
                                        .fixedSize(horizontal: false, vertical: true)
                                }
                            }

                            HStack {
                                Text(familyReportStatusText)
                                    .font(.system(size: 10.5))
                                    .foregroundStyle(familyReportStatusColor)
                                    .fixedSize(horizontal: false, vertical: true)
                                Spacer()
                                Button(L10n.tr("settings.family.now")) {
                                    Task {
                                        await familyReportStore.reportNow()
                                    }
                                }
                                .font(.system(size: 11))
                                .disabled(!familyReportStore.hasToken || familyReportStore.isReporting || !FamilyReportSchedule.isValidURL(familyReportURL.trimmingCharacters(in: .whitespacesAndNewlines)))
                            }
                        }
                        note(L10n.tr("settings.family.note"))
                    } else {
                        note(L10n.tr("settings.family.off_note"))
                    }
                }

                PanelSection(L10n.tr("settings.section.projects"), inset: true) {
                    let hidden = ProjectPrefs.parse(hiddenRaw).count
                    HStack {
                        Text(L10n.tr("settings.hidden_projects_count", hidden)).font(.system(size: 12)).monospacedDigit()
                        Spacer()
                        Button(L10n.tr("settings.unhide_all")) { hiddenRaw = "" }
                            .disabled(hidden == 0)
                    }
                    note(L10n.tr("settings.projects_note"))
                }

                if updates.isActive {
                    PanelSection(L10n.tr("settings.section.updates"), inset: true) {
                        Text(L10n.tr("settings.updates.version", updates.formattedCurrentVersion))
                            .font(.system(size: 12).monospacedDigit())
                        Toggle(L10n.tr("settings.updates.automatic"), isOn: $updates.automaticallyChecksForUpdates)
                            .font(.system(size: 12))
                        HStack(spacing: 8) {
                            Button(L10n.tr("settings.updates.check_now")) { updates.checkForUpdates() }
                                .font(.system(size: 11))
                                .disabled(!updates.canCheckForUpdates)
                            if updates.isChecking {
                                ProgressView().controlSize(.small)
                            }
                            Spacer(minLength: 0)
                        }
                        note(L10n.tr("settings.updates.last_check", updates.formattedLastCheckDate))
                        note(L10n.tr("settings.updates.note"))
                    }
                }

                quotaSection(subscriptionAgents: subscriptionAgents)
                subscriptionsSection(proxy: proxy, subscriptionAgents: subscriptionAgents)

                VStack(alignment: .trailing, spacing: 8) {
                    Button(L10n.tr("settings.apply_refresh")) { store.applySettings() }
                        .keyboardShortcut(.defaultAction)
                        .buttonStyle(.borderedProminent)
                    Text(L10n.tr("settings.current_source", currentSourceDescription))
                        .font(.system(size: 10.5)).foregroundStyle(.secondary)
                        .textSelection(.enabled)
                        .fixedSize(horizontal: false, vertical: true)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                .padding(.horizontal, Metrics.rowInset)
                .id(Self.bottomAnchor)
            }
            .padding(.horizontal, Metrics.pagePadding)
            .padding(.top, 12).padding(.bottom, 10)
        }
        .task(id: store.report?.generatedAt ?? (store.report == nil ? "" : "loaded")) {
            guard store.report != nil, let a = scrollTo else { return }
            scroll(to: a, with: proxy)
        }
        .onChange(of: store.report) { report in
            reconcilePendingFamilyScope(with: report)
            guard report != nil, let a = scrollTo else { return }
            scroll(to: a, with: proxy)
        }
        .onAppear {
            if let a = scrollTo {
                scroll(to: a, with: proxy)
            }
        }
        }
        .onChange(of: refreshMinutes) { _ in store.restartTimer() }
        .onChange(of: sourceKind) { _ in store.applySettings() }
        .task { await cloudSync.loadAccountCode() }
        .onChange(of: cloudSyncEnabled) { enabled in
            cloudSync.setEnabled(enabled)
            Task { await cloudSync.loadAccountCode() }
            if enabled {
                cloudSync.resetUploadState()
                store.refresh()
            }
        }
        .onChange(of: cloudSyncHideNames) { _ in
            cloudSync.resetUploadState()
            if cloudSyncEnabled { store.refresh() }
        }
    }

    private var syncStatusText: String {
        switch cloudSync.status {
        case .off:
            return L10n.tr("settings.sync.status.off")
        case .waitingForICloud:
            return L10n.tr("settings.sync.status.waiting")
        case .uploaded(let date):
            return L10n.tr("settings.sync.status.uploaded", Self.clock(date))
        case .failed(let message):
            return L10n.tr("settings.sync.status.failed", message)
        }
    }

    private var syncStatusColor: Color {
        switch cloudSync.status {
        case .off:
            return .secondary
        case .waitingForICloud, .uploaded:
            return .secondary
        case .failed:
            return .red
        }
    }

    private var publishStatusText: String {
        if ProcessInfo.processInfo.environment["KANJO_NO_NETWORK"] == "1" || store.report?.config.noNetwork == true {
            return L10n.tr("settings.publish.status.no_network")
        }
        if publishStore.isPublishing {
            return L10n.tr("settings.publish.status.in_progress")
        }
        if let err = publishStore.lastError {
            return L10n.tr("settings.publish.status.failed", err)
        }
        if let success = publishStore.lastSuccessAt {
            let formatter = RelativeDateTimeFormatter()
            formatter.unitsStyle = .full
            let relative = formatter.localizedString(for: success, relativeTo: Date())
            return L10n.tr("settings.publish.status.last_published", relative)
        }
        return L10n.tr("settings.publish.status.never")
    }

    private var publishStatusColor: Color {
        if ProcessInfo.processInfo.environment["KANJO_NO_NETWORK"] == "1" || store.report?.config.noNetwork == true {
            return .orange
        }
        if publishStore.lastError != nil {
            return .red
        }
        return .secondary
    }

    private var familyReportStatusText: String {
        FamilyReportStatus.text(
            url: familyReportURL,
            hasToken: familyReportStore.hasToken,
            isReporting: familyReportStore.isReporting,
            lastError: familyReportStore.lastError,
            lastSuccessAt: familyReportStore.lastSuccessAt,
            noNetwork: ProcessInfo.processInfo.environment["KANJO_NO_NETWORK"] == "1" || store.report?.config.noNetwork == true
        )
    }

    private var familyReportStatusColor: Color {
        let state = FamilyReportStatus.state(
            url: familyReportURL,
            hasToken: familyReportStore.hasToken,
            isReporting: familyReportStore.isReporting,
            lastError: familyReportStore.lastError,
            lastSuccessAt: familyReportStore.lastSuccessAt,
            noNetwork: ProcessInfo.processInfo.environment["KANJO_NO_NETWORK"] == "1" || store.report?.config.noNetwork == true
        )
        switch state {
        case .noNetwork:
            return .orange
        case .failed:
            return .red
        default:
            return .secondary
        }
    }

    private func chooseRepoDirectory() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        NSApp.activate(ignoringOtherApps: true)
        if panel.runModal() == .OK, let url = panel.url {
            let gitDir = url.appendingPathComponent(".git")
            var isDir: ObjCBool = false
            let exists = FileManager.default.fileExists(atPath: gitDir.path, isDirectory: &isDir)
            if exists {
                publishRepoPath = url.path
                gitMissingError = false
            } else {
                gitMissingError = true
            }
        }
    }

    static func clock(_ date: Date, now: Date = Date(), calendar: Calendar = .current) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: L10n.currentLanguage)
        formatter.timeZone = calendar.timeZone
        let template = calendar.isDate(date, inSameDayAs: now) ? "HHmm" : "MMMdHHmm"
        formatter.setLocalizedDateFormatFromTemplate(template)
        return formatter.string(from: date)
    }

    /// 各 agent 的额度重置时间和来源（quota_windows），供总览的「Since reset」范围用。
    private func quotaSection(subscriptionAgents: [String]) -> some View {
        PanelSection(L10n.tr("settings.section.quota_reset"), inset: true) {
            if let r = store.report {
                let agents = quotaAgentList(report: r, subscriptionAgents: subscriptionAgents)
                let quota = r.quotaWindows ?? [:]
                let cal = RangeEngine.calendar(timezone: RangeEngine.timezone(of: r))
                if agents.isEmpty {
                    Text(L10n.tr("settings.no_reset_info"))
                        .font(.system(size: 11)).foregroundStyle(.tertiary)
                } else {
                    VStack(alignment: .leading, spacing: 10) {
                        ForEach(agents, id: \.self) { agent in
                            QuotaResetSettingsRow(agent: agent, quota: quota[agent],
                                                  label: r.agentLabels[agent] ?? AgentColors.defaultLabels[agent] ?? agent,
                                                  calendar: cal)
                        }
                    }
                }
            } else {
                note(L10n.tr("settings.no_data_loaded"))
            }
            note(L10n.tr("settings.quota_note"))
        }
    }

    private func quotaAgentList(report r: UsageReport, subscriptionAgents: [String]) -> [String] {
        let subs = r.subscriptions ?? [:]
        let quota = r.quotaWindows ?? [:]
        return subscriptionAgents.filter { subs[$0] != nil || quota[$0] != nil }
    }

    private func subscriptionAgentList(report r: UsageReport, detectedAgents: [String]) -> [String] {
        let subs = r.subscriptions ?? [:]
        var agentList: [String] = []
        var seen = Set<String>()
        for a in detectedAgents where subs[a] != nil {
            agentList.append(a)
            seen.insert(a)
        }
        for a in subs.keys.sorted() where !seen.contains(a) {
            agentList.append(a)
            seen.insert(a)
        }
        for a in detectedAgents where !seen.contains(a) {
            agentList.append(a)
            seen.insert(a)
        }
        let knownOrder = [
            "claude", "codex", "antigravity", "grok", "copilot", "minimax", "qwen", "commandcode", "opencode", "pi",
            "workbuddy", "workbuddy_ai", "grok_bot", "qoderwork", "qodercli", "qodercli_cn", "zcode", "kimicode", "musecode",
            "codebuddy", "qoder_ide", "hermes", "openclaw", "devin", "mimocode", "prime_agent", "omp", "deepseek_harness", "qwenwork",
            "trae", "trae_cn",
        ]
        for a in knownOrder where !seen.contains(a) {
            agentList.append(a)
            seen.insert(a)
        }
        if let editing = initiallyEditingAgent, !seen.contains(editing) {
            agentList.append(editing)
            seen.insert(editing)
        }
        return agentList
    }

    private func scroll(to anchor: String, with proxy: ScrollViewProxy) {
        let align: UnitPoint = anchor == Self.bottomAnchor ? .bottom : .top
        DispatchQueue.main.async {
            proxy.scrollTo(anchor, anchor: align)
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) {
            proxy.scrollTo(anchor, anchor: align)
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.25) {
            proxy.scrollTo(anchor, anchor: align)
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) {
            proxy.scrollTo(anchor, anchor: align)
        }
    }

    /// 各 agent 的订阅档位（subscriptions），供总览的 Subscription value 卡和 Billing cycle 范围用。
    private func subscriptionsSection(proxy: ScrollViewProxy, subscriptionAgents: [String]) -> some View {
        PanelSection(L10n.tr("settings.section.subscriptions"), inset: true) {
            if let r = store.report {
                let subs = r.subscriptions ?? [:]
                VStack(alignment: .leading, spacing: 8) {
                    ForEach(subscriptionAgents.map { (agent: $0, anchor: SubscriptionSettingsRoute.anchor(for: $0)) },
                            id: \.anchor) { item in
                        let agent = item.agent
                        SubscriptionSettingsRow(agent: agent, sub: subs[agent],
                                                label: r.agentLabels[agent] ?? AgentColors.defaultLabels[agent] ?? agent,
                                                currency: r.currency,
                                                initiallyEditing: agent == initiallyEditingAgent,
                                                antigravityAccounts: agent == "antigravity" ? r.antigravityAccounts : nil)
                            .id(item.anchor)
                            .onAppear {
                                if item.anchor == scrollTo {
                                    scroll(to: item.anchor, with: proxy)
                                }
                            }
                    }
                }
            } else {
                note(L10n.tr("settings.no_data_loaded"))
            }
            note(L10n.tr("settings.subscriptions_note"))
        }
    }

    static func stamp(_ d: Date, _ cal: Calendar) -> String {
        let f = DateFormatter()
        f.locale = Locale(identifier: L10n.currentLanguage)
        f.timeZone = cal.timeZone
        f.setLocalizedDateFormatFromTemplate("EEEMMMdHHmm")
        return f.string(from: d)
    }

    /// 磁盘页用的命令：导出命令里最后一个 `export` 换成 `disk --json`。
    private var derivedDiskCommand: String {
        let trimmed = cliCommand.trimmingCharacters(in: .whitespaces)
        let base = trimmed.isEmpty ? CLIDataSource.defaultCommand : trimmed
        return DiskCommand.report(from: base)
    }

    private func field(_ label: String, text: Binding<String>, placeholder: String) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(label).font(.system(size: 10.5)).foregroundStyle(.secondary)
            TextField(placeholder, text: text)
                .textFieldStyle(.roundedBorder)
                .font(.system(size: 11, design: .monospaced))
                .onSubmit { store.applySettings() }
        }
    }

    private func note(_ s: String) -> some View {
        Text(s).font(.system(size: 10.5)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }

    private func chooseFile() -> String? {
        let p = NSOpenPanel()
        p.allowedContentTypes = [.json]
        p.canChooseDirectories = false
        p.allowsMultipleSelection = false
        NSApp.activate(ignoringOtherApps: true)
        return p.runModal() == .OK ? p.url?.path : nil
    }

    private func chooseFolder() -> String? {
        let p = NSOpenPanel()
        p.canChooseFiles = false
        p.canChooseDirectories = true
        p.allowsMultipleSelection = false
        NSApp.activate(ignoringOtherApps: true)
        return p.runModal() == .OK ? p.url?.path : nil
    }
}

private struct SubscriptionSettingsRow: View {
    @EnvironmentObject var store: ReportStore
    @Environment(\.isSnapshotMode) private var isSnapshotMode
    let agent: String
    let sub: Subscription?
    let label: String
    let currency: String
    let initiallyEditing: Bool
    let antigravityAccounts: AntigravityAccounts?

    @State private var day: Int
    @State private var isEditingOverride: Bool? = nil
    private var isEditing: Bool {
        get { isEditingOverride ?? initiallyEditing }
        nonmutating set { isEditingOverride = newValue }
    }
    @State private var selectedPlanKey: String = ""
    @State private var customPlanText: String = ""
    @State private var inputPrice: String = ""
    @State private var saving = false
    @State private var actionError: String?

    private let otherPlanTag = "__custom_other__"

    init(agent: String, sub: Subscription?, label: String, currency: String,
         initiallyEditing: Bool = false, antigravityAccounts: AntigravityAccounts? = nil) {
        self.agent = agent
        self.sub = sub
        self.label = label
        self.currency = currency
        self.initiallyEditing = initiallyEditing
        self.antigravityAccounts = antigravityAccounts
        _isEditingOverride = State(initialValue: initiallyEditing ? true : nil)
        _day = State(initialValue: SubscriptionRenewalDay.stepperValue(anchorDay: sub?.anchorDay))

        let plans = KnownPlan.fallbackPlans[agent] ?? []
        if let currentPlan = sub?.plan, !currentPlan.isEmpty {
            if let matching = plans.first(where: { $0.key == currentPlan }) ?? plans.first(where: { $0.label == sub?.planLabel }) {
                _selectedPlanKey = State(initialValue: matching.key)
                _customPlanText = State(initialValue: "")
            } else {
                _selectedPlanKey = State(initialValue: otherPlanTag)
                _customPlanText = State(initialValue: currentPlan)
            }
        } else if initiallyEditing, let first = plans.first {
            _selectedPlanKey = State(initialValue: first.key)
            _customPlanText = State(initialValue: "")
        } else {
            _selectedPlanKey = State(initialValue: sub?.plan ?? "")
            _customPlanText = State(initialValue: sub?.plan ?? sub?.planLabel ?? "")
        }

        if let price = sub?.monthlyPriceUsd {
            let s = price.truncatingRemainder(dividingBy: 1) == 0 ? String(format: "%.0f", price) : String(price)
            _inputPrice = State(initialValue: s)
        } else if initiallyEditing, let first = plans.first, let listPrice = first.monthlyPriceUsd {
            let s = listPrice.truncatingRemainder(dividingBy: 1) == 0 ? String(format: "%.0f", listPrice) : String(listPrice)
            _inputPrice = State(initialValue: s)
        } else {
            _inputPrice = State(initialValue: "")
        }
    }

    private var agentKnownPlans: [KnownPlan]? {
        store.knownPlans?[agent] ?? KnownPlan.fallbackPlans[agent]
    }

    private var hasKnownPlans: Bool {
        !(agentKnownPlans?.isEmpty ?? true)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 5) {
                AgentDot(agent: agent, size: 6)
                Text(label).font(.system(size: 11.5)).lineLimit(1)
                Spacer(minLength: 8)
            }
            if isEditing {
                editingForm
            } else if let sub {
                displaySub(sub)
            } else {
                displayEmpty
            }
            if let actionError {
                StatusBlock(kind: .bad, icon: "xmark.octagon.fill") {
                    Text(actionError).fixedSize(horizontal: false, vertical: true).textSelection(.enabled)
                }
            }
            if agent == "antigravity", let accountPlanError = store.accountPlanError {
                StatusBlock(kind: .bad, icon: "xmark.octagon.fill") {
                    Text(L10n.tr("settings.error.account_plan_failed", accountPlanError))
                        .fixedSize(horizontal: false, vertical: true).textSelection(.enabled)
                }
            }
        }
        .onAppear {
            if initiallyEditing {
                isEditingOverride = true
            }
            syncInputs()
            if !isSnapshotMode {
                Task { await store.loadKnownPlans() }
            }
        }
        .onChange(of: initiallyEditing) { editing in
            if editing {
                isEditingOverride = true
                syncInputs()
            }
        }
        .onChange(of: sub?.anchorDay) { value in
            day = SubscriptionRenewalDay.stepperValue(anchorDay: value)
        }
        .onChange(of: sub) { _ in
            if !isEditing {
                syncInputs()
            }
        }
        .onChange(of: store.knownPlans) { _ in
            if !isEditing || initiallyEditing {
                syncInputs()
            }
        }
        .onChange(of: selectedPlanKey) { newKey in
            onPlanSelectionChanged(newKey: newKey)
        }
    }

    private func onPlanSelectionChanged(newKey: String) {
        guard isEditing else { return }
        if newKey == otherPlanTag {
            if let price = sub?.monthlyPriceUsd {
                inputPrice = formatPrice(price)
            } else {
                inputPrice = ""
            }
        } else if let matching = agentKnownPlans?.first(where: { $0.key == newKey }) {
            customPlanText = ""
            if let listPrice = matching.monthlyPriceUsd {
                inputPrice = formatPrice(listPrice)
            } else {
                inputPrice = ""
            }
        }
    }

    private enum AntigravityPendingSummary {
        case plans(AntigravityAccountAggregation)
        case noPlans
    }

    /// 有还没体现在报告里的账号套餐选择时，按选择重算的合计；没有选择时为 nil，直接用报告。
    private var antigravityPendingSummary: AntigravityPendingSummary? {
        guard agent == "antigravity", let accounts = antigravityAccounts?.accounts,
              accounts.contains(where: { store.pendingAntigravityAccountPlans[$0.email.lowercased()] != nil }) else { return nil }
        let known = store.knownPlans?["antigravity"] ?? KnownPlan.fallbackPlans["antigravity"] ?? []
        let applied = AntigravityAggregation.applyPending(accounts: accounts,
                                                          pending: store.pendingAntigravityAccountPlans,
                                                          knownPlans: known)
        return AntigravityAggregation.aggregate(accounts: applied).map { .plans($0) } ?? .noPlans
    }

    @ViewBuilder
    private func subscriptionSummary(label: String, price: Double?, accounts: Int?) -> some View {
        Text("\(label) · \(Fmt.perMonth(price, currency: currency))")
            .font(.system(size: 10)).foregroundStyle(.secondary)
            .padding(.leading, 11)
        if let n = accounts, n > 1 {
            Text(L10n.tr("overview.accounts_count", n))
                .font(.system(size: 10)).foregroundStyle(.tertiary)
                .padding(.leading, 11)
        }
    }

    @ViewBuilder
    private func displaySub(_ sub: Subscription) -> some View {
        switch antigravityPendingSummary {
        case .plans(let agg)?:
            subscriptionSummary(label: agg.planLabel, price: agg.monthlyPriceUsd, accounts: agg.accountsPriced)
        case .noPlans? where sub.accountsPriced != nil:
            // 报告里的订阅来自账号合计，全选成无套餐后就没有合计了。
            Text(L10n.tr("settings.plan_none"))
                .font(.system(size: 10)).foregroundStyle(.secondary)
                .padding(.leading, 11)
        default:
            subscriptionSummary(label: sub.planLabel, price: sub.monthlyPriceUsd, accounts: sub.accountsPriced)
        }
        if agent == "antigravity", let accounts = antigravityAccounts?.accounts, !accounts.isEmpty {
            antigravityAccountPickers(accounts)
        }
        if SubscriptionRenewalDay.allowsManualStepper(sub) {
            Stepper(L10n.tr("settings.renews_on_day", day), value: $day, in: 1...28)
                .font(.system(size: 11)).monospacedDigit()
                .lineLimit(1)
                .disabled(!store.canEditSubscriptions || saving || store.isLoading)
                .hoverTip(store.canEditSubscriptions ? L10n.tr("settings.renews_day_help") : L10n.tr("settings.renews_day_disabled_help"))
                .padding(.leading, 11)
            HStack(spacing: 6) {
                Spacer()
                Button(L10n.tr("common.apply")) { saveAnchor(day) }
                Button(L10n.tr("common.reset")) { resetAll() }
                Button(L10n.tr("settings.edit")) {
                    syncInputs()
                    isEditingOverride = true
                }
            }
            .buttonStyle(.bordered)
            .controlSize(.small)
            .disabled(!store.canEditSubscriptions || saving || store.isLoading)
            .padding(.leading, 11)
        } else if let detected = sub.anchorDay {
            let tz = store.report.map { RangeEngine.timezone(of: $0) } ?? .current
            Text(L10n.tr("settings.renews_on_detected_day", detected))
                .font(.system(size: 11)).monospacedDigit()
                .padding(.leading, 11)
            Text(Fmt.cycleCaption(sub, timezone: tz))
                .font(.system(size: 10)).foregroundStyle(.secondary)
                .padding(.leading, 11)
            HStack(spacing: 6) {
                Spacer()
                Button(L10n.tr("settings.set_manual_renewal_day")) {
                    syncInputs()
                    isEditingOverride = true
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
                .disabled(!store.canEditSubscriptions || saving || store.isLoading)
            }
            .padding(.leading, 11)
        }
        Text(saving ? L10n.tr("settings.saving") : SubscriptionValue.anchorSource(sub))
            .font(.system(size: 10)).foregroundStyle(.secondary)
            .padding(.leading, 11)
        if let url = SubscriptionValue.billingPage(for: agent) {
            Button(L10n.tr("settings.open_billing_page")) { NSWorkspace.shared.open(url) }
                .buttonStyle(.link)
                .font(.system(size: 11))
                .padding(.leading, 11)
            Text(L10n.tr("settings.billing_page_hint"))
                .font(.system(size: 10)).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.leading, 11)
        }
    }

    @ViewBuilder
    private var displayEmpty: some View {
        if case .plans(let agg)? = antigravityPendingSummary {
            subscriptionSummary(label: agg.planLabel, price: agg.monthlyPriceUsd, accounts: agg.accountsPriced)
        }
        HStack(spacing: 8) {
            Text(L10n.tr("settings.no_subscription_info"))
                .font(.system(size: 10)).foregroundStyle(.tertiary)
            Button(L10n.tr("settings.add_subscription")) {
                syncInputs()
                isEditingOverride = true
            }
            .buttonStyle(.bordered)
            .controlSize(.small)
            .disabled(!store.canEditSubscriptions || saving || store.isLoading)
        }
        .padding(.leading, 11)
        if agent == "antigravity", let accounts = antigravityAccounts?.accounts, !accounts.isEmpty {
            antigravityAccountPickers(accounts)
        }
        if let url = SubscriptionValue.billingPage(for: agent) {
            Button(L10n.tr("settings.open_billing_page")) { NSWorkspace.shared.open(url) }
                .buttonStyle(.link)
                .font(.system(size: 11))
                .padding(.leading, 11)
        }
    }

    @ViewBuilder
    private var editingForm: some View {
        VStack(alignment: .leading, spacing: 6) {
            // Row 1: Plan Picker (or free text)
            if let plans = agentKnownPlans, !plans.isEmpty {
                Picker("", selection: $selectedPlanKey) {
                    ForEach(plans) { plan in
                        Text(planMenuLabel(plan)).tag(plan.key)
                    }
                    Text(L10n.tr("settings.plan_other")).tag(otherPlanTag)
                }
                .labelsHidden()
                .pickerStyle(.menu)

                if selectedPlanKey == otherPlanTag {
                    TextField(L10n.tr("settings.plan"), text: $customPlanText)
                        .textFieldStyle(.roundedBorder)
                        .font(.system(size: 11))
                }
            } else {
                TextField(L10n.tr("settings.plan"), text: $customPlanText)
                    .textFieldStyle(.roundedBorder)
                    .font(.system(size: 11))
            }

            // Row 2: Monthly price field & Stepper
            HStack(spacing: 8) {
                TextField(L10n.tr("settings.monthly_price_usd"), text: $inputPrice)
                    .textFieldStyle(.roundedBorder)
                    .font(.system(size: 11, design: .monospaced))
                    .frame(width: 85)
                Stepper(L10n.tr("settings.renews_on_day", day), value: $day, in: 1...28)
                    .font(.system(size: 11)).monospacedDigit()
                Spacer(minLength: 0)
            }

            // Row 3: Actions right-aligned
            HStack(spacing: 6) {
                Spacer()
                Button(L10n.tr("common.apply")) { applyManual() }
                    .buttonStyle(.borderedProminent)
                    .controlSize(.small)
                Button(L10n.tr("common.cancel")) {
                    isEditingOverride = false
                    syncInputs()
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
                if sub != nil {
                    Button(L10n.tr("settings.remove_subscription")) { removeManual() }
                        .buttonStyle(.bordered)
                        .controlSize(.small)
                }
            }
        }
        .disabled(saving || store.isLoading)
        .padding(.leading, 11)
    }

    @ViewBuilder
    private func antigravityAccountPickers(_ accounts: [AntigravityAccount]) -> some View {
        let plans = agentKnownPlans ?? []
        VStack(alignment: .leading, spacing: 5) {
            ForEach(accounts) { acc in
                let emailKey = acc.email.lowercased()
                let currentSelection = store.pendingAntigravityAccountPlans[emailKey]
                    ?? AntigravityAggregation.normalizedPlanKey(acc.plan?.plan)
                let selection = Binding<String>(
                    get: { currentSelection },
                    set: { newValue in
                        saveAntigravityAccountPlan(email: emailKey, planKey: newValue)
                    }
                )
                HStack(spacing: 6) {
                    Text(AntigravityAccountLogic.displayName(for: acc, among: accounts))
                        .font(.system(size: 10.5))
                        .foregroundStyle(.primary)
                        .lineLimit(1)
                        .truncationMode(.middle)
                        .hoverTip(acc.email)
                    Spacer(minLength: 6)
                    Picker("", selection: selection) {
                        Text(L10n.tr("settings.plan_none")).tag("")
                        ForEach(plans) { plan in
                            Text(planMenuLabel(plan)).tag(plan.key)
                        }
                        if let custom = acc.plan,
                           !AntigravityAggregation.normalizedPlanKey(custom.plan).isEmpty,
                           !plans.contains(where: { $0.key == custom.plan }) {
                            let customLabel = custom.monthlyPriceUsd.map {
                                "\(custom.planLabel) · \(Fmt.perMonth($0, currency: currency))"
                            } ?? custom.planLabel
                            Text(customLabel).tag(custom.plan)
                        }
                        // 选中的 key 不在菜单里（套餐列表刚变过）时也要有对应的项，否则选择器是空的。
                        if !currentSelection.isEmpty,
                           currentSelection != acc.plan?.plan,
                           !plans.contains(where: { $0.key == currentSelection }) {
                            Text(currentSelection).tag(currentSelection)
                        }
                    }
                    .labelsHidden()
                    .pickerStyle(.menu)
                    .controlSize(.small)
                    .fixedSize()
                    .disabled(!store.canEditSubscriptions)
                }
            }
        }
        .padding(.leading, 11)
        .padding(.vertical, 2)
    }

    private func saveAntigravityAccountPlan(email: String, planKey: String) {
        let emailKey = email.lowercased()
        let acc = antigravityAccounts?.accounts.first(where: { $0.email.lowercased() == emailKey })
        let current = store.pendingAntigravityAccountPlans[emailKey]
            ?? AntigravityAggregation.normalizedPlanKey(acc?.plan?.plan)
        let new = AntigravityAggregation.normalizedPlanKey(planKey)
        guard new != current else { return }
        store.setAntigravityAccountPlan(email: emailKey, plan: new.isEmpty ? nil : new)
    }

    private func planMenuLabel(_ plan: KnownPlan) -> String {
        if let price = plan.monthlyPriceUsd {
            return "\(plan.label) · \(Fmt.perMonth(price, currency: currency))"
        }
        return plan.label
    }

    private func syncInputs() {
        day = SubscriptionRenewalDay.stepperValue(anchorDay: sub?.anchorDay)
        let plans = agentKnownPlans ?? []
        if let currentPlan = sub?.plan, !currentPlan.isEmpty {
            if let matching = plans.first(where: { $0.key == currentPlan }) ?? plans.first(where: { $0.label == sub?.planLabel }) {
                selectedPlanKey = matching.key
                customPlanText = ""
            } else {
                selectedPlanKey = otherPlanTag
                customPlanText = currentPlan
            }
        } else if let first = plans.first {
            selectedPlanKey = first.key
            customPlanText = ""
        } else {
            selectedPlanKey = otherPlanTag
            customPlanText = sub?.planLabel ?? ""
        }

        if let price = sub?.monthlyPriceUsd {
            inputPrice = formatPrice(price)
        } else if let matching = plans.first(where: { $0.key == selectedPlanKey }), let listPrice = matching.monthlyPriceUsd {
            inputPrice = formatPrice(listPrice)
        } else {
            inputPrice = ""
        }
    }

    private func formatPrice(_ price: Double) -> String {
        price.truncatingRemainder(dividingBy: 1) == 0 ? String(format: "%.0f", price) : String(price)
    }

    private func saveAnchor(_ value: Int?) {
        saving = true
        actionError = nil
        Task {
            do {
                try await store.setAnchorDay(agent: agent, day: value)
                if value == nil { day = SubscriptionRenewalDay.stepperValue(anchorDay: sub?.anchorDay) }
            } catch {
                actionError = (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
            }
            saving = false
        }
    }

    private func applyManual() {
        let isCustom = !hasKnownPlans || selectedPlanKey == otherPlanTag
        let plan = isCustom ? customPlanText.trimmingCharacters(in: .whitespacesAndNewlines) : selectedPlanKey
        guard !plan.isEmpty else {
            actionError = L10n.tr("settings.error.plan_required")
            return
        }

        let matchingPlan = hasKnownPlans ? agentKnownPlans?.first(where: { $0.key == selectedPlanKey }) : nil
        let listPrice = isCustom ? nil : matchingPlan?.monthlyPriceUsd
        let priceStr = inputPrice.trimmingCharacters(in: .whitespacesAndNewlines)

        var enteredPrice: Double? = nil
        if !priceStr.isEmpty {
            guard let p = Double(priceStr), p >= 0, p.isFinite else {
                actionError = L10n.tr("settings.error.invalid_price")
                return
            }
            enteredPrice = p
        } else if listPrice == nil {
            actionError = L10n.tr("settings.error.price_required")
            return
        } else {
            enteredPrice = listPrice
        }

        let fields = SubscriptionPlanHelper.fieldsToSave(
            plan: plan,
            isCustom: isCustom,
            enteredPrice: enteredPrice,
            listPrice: listPrice,
            anchorDay: day
        )

        saving = true
        actionError = nil
        Task {
            do {
                try await store.setSubscription(
                    agent: agent,
                    plan: fields.plan,
                    monthlyPriceUsd: fields.monthlyPriceUsd,
                    anchorDay: fields.anchorDay
                )
                isEditing = false
            } catch {
                actionError = (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
            }
            saving = false
        }
    }

    private func removeManual() {
        saving = true
        actionError = nil
        Task {
            do {
                try await store.removeSubscription(agent: agent)
                isEditing = false
            } catch {
                actionError = (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
            }
            saving = false
        }
    }

    private func resetAll() {
        if sub?.source == "manual" {
            removeManual()
        } else {
            saveAnchor(nil)
        }
    }
}

private struct QuotaResetSettingsRow: View {
    @EnvironmentObject var store: ReportStore
    let agent: String
    let quota: QuotaWindow?
    let label: String
    let calendar: Calendar

    @State private var weekday: String
    @State private var time: String
    @State private var saving = false
    @State private var actionError: String?

    private static var weekdays: [(key: String, label: String)] {
        [
            ("mon", L10n.tr("weekday.mon")),
            ("tue", L10n.tr("weekday.tue")),
            ("wed", L10n.tr("weekday.wed")),
            ("thu", L10n.tr("weekday.thu")),
            ("fri", L10n.tr("weekday.fri")),
            ("sat", L10n.tr("weekday.sat")),
            ("sun", L10n.tr("weekday.sun")),
        ]
    }

    private static let standardTimes: [String] = {
        var res: [String] = []
        for h in 0..<24 {
            res.append(String(format: "%02d:00", h))
            res.append(String(format: "%02d:30", h))
        }
        return res
    }()

    private var availableTimes: [String] {
        var set = Set(Self.standardTimes)
        set.insert(time)
        return set.sorted()
    }

    init(agent: String, quota: QuotaWindow?, label: String, calendar: Calendar) {
        self.agent = agent
        self.quota = quota
        self.label = label
        self.calendar = calendar

        let (initWeekday, initTime) = Self.parseWeekdayAndTime(quota: quota, calendar: calendar)
        _weekday = State(initialValue: initWeekday)
        _time = State(initialValue: initTime)
    }

    private static func parseWeekdayAndTime(quota: QuotaWindow?, calendar: Calendar) -> (String, String) {
        if let quota, let date = ReportDates.parseTimestamp(quota.weeklyResetsAt) {
            let weekdayKeys = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"]
            let wIdx = calendar.component(.weekday, from: date)
            let wKey = (1...7).contains(wIdx) ? weekdayKeys[wIdx - 1] : "tue"
            let h = calendar.component(.hour, from: date)
            let m = calendar.component(.minute, from: date)
            return (wKey, String(format: "%02d:%02d", h, m))
        }
        return ("tue", "05:00")
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 5) {
                AgentDot(agent: agent, size: 6)
                Text(label).font(.system(size: 11.5)).lineLimit(1)
                Spacer(minLength: 4)
                Text(quota?.source ?? "none")
                    .font(.system(size: 10, design: .monospaced))
                    .foregroundStyle(quota == nil ? .tertiary : .secondary)
            }

            if let quota, let reset = ReportDates.parseTimestamp(quota.weeklyResetsAt) {
                let start = RangeEngine.windowStart(quota, now: Date(), calendar: calendar)
                HStack(spacing: 4) {
                    Text(SettingsView.stamp(reset, calendar))
                        .font(.system(size: 10.5)).monospacedDigit()
                    if let start {
                        Text("· " + L10n.tr("settings.quota_window_since", SettingsView.stamp(start, calendar), quota.weeklyWindowHours))
                            .font(.system(size: 10)).foregroundStyle(.secondary).monospacedDigit()
                    }
                }
                .padding(.leading, 11)
            } else {
                Text(L10n.tr("settings.no_reset_info"))
                    .font(.system(size: 10.5)).foregroundStyle(.tertiary)
                    .padding(.leading, 11)
            }

            HStack(spacing: 6) {
                Picker("", selection: $weekday) {
                    ForEach(Self.weekdays, id: \.key) { w in
                        Text(w.label).tag(w.key)
                    }
                }
                .labelsHidden()
                .controlSize(.small)
                .frame(width: 68)

                Picker("", selection: $time) {
                    ForEach(availableTimes, id: \.self) { t in
                        Text(t).tag(t)
                    }
                }
                .labelsHidden()
                .controlSize(.small)
                .frame(width: 64)

                Button(L10n.tr("common.apply")) {
                    saveReset("\(weekday) \(time)")
                }
                .buttonStyle(.bordered)
                .controlSize(.small)

                Button(L10n.tr("common.reset")) {
                    clearReset()
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
                .disabled(quota?.source != "manual")
            }
            .disabled(!store.canEditSubscriptions || saving || store.isLoading)
            .hoverTip(store.canEditSubscriptions ? "" : L10n.tr("settings.renews_day_disabled_help"))
            .padding(.leading, 11)

            if saving {
                Text(L10n.tr("settings.saving"))
                    .font(.system(size: 10)).foregroundStyle(.secondary)
                    .padding(.leading, 11)
            }

            if let actionError {
                StatusBlock(kind: .bad, icon: "xmark.octagon.fill") {
                    Text(actionError).fixedSize(horizontal: false, vertical: true).textSelection(.enabled)
                }
                .padding(.leading, 11)
            }
        }
        .onChange(of: quota) { newQuota in
            let (w, t) = Self.parseWeekdayAndTime(quota: newQuota, calendar: calendar)
            weekday = w
            time = t
        }
    }

    private func saveReset(_ val: String) {
        saving = true
        actionError = nil
        Task {
            do {
                try await store.setWeeklyReset(agent: agent, reset: val)
                saving = false
            } catch {
                saving = false
                actionError = (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
            }
        }
    }

    private func clearReset() {
        saving = true
        actionError = nil
        Task {
            do {
                try await store.setWeeklyReset(agent: agent, reset: nil)
                saving = false
            } catch {
                saving = false
                actionError = (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
            }
        }
    }
}
