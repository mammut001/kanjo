import AppKit
import SwiftUI
import KanjoCore

struct SettingsSyncTab: View {
    @EnvironmentObject var store: ReportStore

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

    var body: some View {
        let detectedAgents = Self.familyDetectedAgents(report: store.report)
        VStack(alignment: .leading, spacing: Metrics.sectionSpacing) {
            iCloudSection
            familySection(detectedAgents: detectedAgents)
            publishSection
        }
        .onChange(of: store.report) { report in
            reconcilePendingFamilyScope(with: report)
        }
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

    private var iCloudSection: some View {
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
            SettingsNote(L10n.tr("settings.sync.note"))
        }
    }

    private func familySection(detectedAgents: [String]) -> some View {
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
                    familyJoinFields(detectedAgents: detectedAgents)
                }
                SettingsNote(L10n.tr("settings.family.note"))
            } else {
                SettingsNote(L10n.tr("settings.family.off_note"))
            }
        }
    }

    @ViewBuilder
    private func familyJoinFields(detectedAgents: [String]) -> some View {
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

        familyScopeControls(detectedAgents: detectedAgents)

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

    @ViewBuilder
    private func familyScopeControls(detectedAgents: [String]) -> some View {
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
                    SettingsNote(L10n.tr("settings.family.scope.custom_hint"))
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
                    SettingsNote(L10n.tr("settings.family.scope.advanced_note"))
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
    }

    private var publishSection: some View {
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
            SettingsNote(L10n.tr("settings.publish.note"))
        }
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

    private var syncStatusText: String {
        switch cloudSync.status {
        case .off:
            return L10n.tr("settings.sync.status.off")
        case .waitingForICloud:
            return L10n.tr("settings.sync.status.waiting")
        case .uploaded(let date):
            return L10n.tr("settings.sync.status.uploaded", SettingsView.clock(date))
        case .failed(let message):
            return L10n.tr("settings.sync.status.failed", message)
        }
    }

    private var syncStatusColor: Color {
        switch cloudSync.status {
        case .off, .waitingForICloud, .uploaded:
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
}
