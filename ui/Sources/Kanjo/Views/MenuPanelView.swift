import AppKit
import SwiftUI
import KanjoCore

enum Route: Equatable {
    case overview
    case agents
    case project(String)
    case bucket(BucketKind)
    case disk
    case settings
    case loading(TimeInterval)
}

enum BucketKind: String {
    case unattributed, excluded
}

/// 开发开关 `--route <value>`：启动后直接打开某一页，便于截图。
/// 取值：`overview`、`overview-bottom`（总览滚到底部）、`project:<index>`（按 cost 降序的第 index 个，从 0 开始）、
/// `project:<index>:bottom`（详情页滚到底部）、`project:<index>:locations`（滚到底部并展开 Locations）、
/// `bucket:unattributed` / `bucket:excluded`、`disk`、`disk:expanded`（磁盘页展开每个 agent，仅供截图）、
/// `settings`、`settings-bottom`（设置页滚到最底部，含 Subscriptions）、`settings:subscriptions:<agent>`、
/// `settings:subscriptions:<agent>:edit`（滚到该 agent 的订阅行并直接进入编辑态，加载 plan picker）。
enum DevRoute {
    static func requestedRoute(from args: [String] = CommandLine.arguments) -> String? {
        if let i = args.firstIndex(of: "--route"), i + 1 < args.count {
            return args[i + 1]
        }
        if let arg = args.first(where: { $0.hasPrefix("--route=") }) {
            return String(arg.dropFirst("--route=".count))
        }
        return nil
    }

    static let requested: String? = requestedRoute()

    /// 需要数据才能解析的取值在 report 为 nil 时返回 nil（等数据到了再解析）。
    static func resolve(_ raw: String, report: UsageReport?) -> (route: Route, anchor: String?, editingAgent: String?)? {
        switch raw {
        case "settings": return (.settings, nil, nil)
        case "settings-bottom": return (.settings, SettingsView.bottomAnchor, nil)
        case "settings:general": return (.settings, SettingsTab.general.anchor, nil)
        case "settings:subscriptions": return (.settings, SettingsTab.subscriptions.anchor, nil)
        case "settings:sync": return (.settings, SettingsTab.sync.anchor, nil)
        case "settings:data": return (.settings, SettingsTab.data.anchor, nil)
        case "overview": return (.overview, nil, nil)
        case "overview-bottom": return report == nil ? nil : (.overview, OverviewView.bottomAnchor, nil)
        case "agents": return (.agents, nil, nil)
        case "disk": return (.disk, nil, nil)
        case "disk:expanded": return (.disk, DiskView.expandedAnchor, nil)
        case "loading": return (.loading(1.0), nil, nil)
        default: break
        }
        if raw.hasPrefix(AgentsRoute.expandedPrefix) {
            return report == nil ? nil : (.agents, raw, nil)
        }
        if raw.hasPrefix("loading:") {
            let sec = Double(raw.dropFirst("loading:".count)) ?? 12.0
            return (.loading(sec), nil, nil)
        }
        if QuotaCardRoute.agent(in: raw) != nil || MosaicCardRoute.index(in: raw) != nil || raw.hasPrefix("overview:hover:") {
            return report == nil ? nil : (.overview, raw, nil)
        }
        if let (agent, isEdit) = SubscriptionSettingsRoute.parse(raw) {
            return (.settings, SubscriptionSettingsRoute.anchor(for: agent), isEdit ? agent : nil)
        }
        guard let r = report else { return nil }
        if raw.hasPrefix("project:") {
            let parts = raw.dropFirst("project:".count).split(separator: ":", maxSplits: 1)
            guard let first = parts.first, let i = Int(first) else { return (.overview, nil, nil) }
            let sorted = r.projects.sorted { $0.cost > $1.cost }
            guard sorted.indices.contains(i) else { return (.overview, nil, nil) }
            let anchor: String?
            if parts.count > 1 {
                let rest = String(parts[1])
                switch rest {
                case "bottom": anchor = ProjectDetailView.bottomAnchor
                case "locations": anchor = ProjectDetailView.locationsOpenAnchor
                default:
                    if rest.hasPrefix("hover:") {
                        anchor = raw
                    } else {
                        anchor = nil
                    }
                }
            } else {
                anchor = nil
            }
            return (.project(sorted[i].id), anchor, nil)
        }
        if raw.hasPrefix("bucket:"), let k = BucketKind(rawValue: String(raw.dropFirst("bucket:".count))) {
            return (.bucket(k), nil, nil)
        }
        return (.overview, nil, nil)
    }
}

private struct PanelPreparationKey: Equatable {
    let reportGeneratedAt: String
    let rangeRaw: String
    let spec: RangeSpec

    init(report: UsageReport, rangeRaw: String, now: Date) {
        reportGeneratedAt = report.generatedAt
        self.rangeRaw = rangeRaw
        var resolved = RangeEngine.resolve(raw: rangeRaw, report: report, now: now).spec
        // Most ranges end at now; that moving endpoint does not invalidate PanelData.
        if resolved.range != .lastWeek && resolved.range != .custom { resolved.end = nil }
        spec = resolved
    }
}

struct MenuPanelView: View {
    static let size = CGSize(width: 360, height: 620)

    @EnvironmentObject var store: ReportStore
    @EnvironmentObject var disk: DiskStore
    @Environment(\.isSnapshotMode) private var isSnapshotMode
    @AppStorage(SettingsKeys.appLanguage, store: AppDefaults.store) private var appLanguage = AppLanguage.system.rawValue
    @AppStorage(SettingsKeys.timeRange, store: AppDefaults.store) private var rangeRaw = TimeRange.all.rawValue
    @AppStorage(SettingsKeys.appAppearance, store: AppDefaults.store) private var appAppearance = AppAppearance.defaultValue.rawValue
    @AppStorage(SettingsKeys.panelViewMode, store: AppDefaults.store) private var panelViewMode = PanelViewMode.projects.rawValue
    @State private var panelVisible = false
    @State private var route: Route = .overview
    @State private var pendingDevRoute = DevRoute.requested
    @State private var overviewAnchor: String?
    @State private var editingSubscriptionAgent: String?
    @State private var copied: Bool = false
    @State private var footerHeight: CGFloat = 0
    @StateObject private var updates = UpdateController.shared
    var initialRoute: Route? = nil
    var initialAnchor: String? = nil
    var initialEditingAgent: String? = nil
    var isTall: Bool = false

    private var activeRoute: Route { initialRoute ?? route }
    private var activeAnchor: String? { initialAnchor ?? overviewAnchor }
    private var activeEditingAgent: String? { initialEditingAgent ?? editingSubscriptionAgent }

    init(
        route: Route = .overview,
        anchor: String? = nil,
        editingAgent: String? = nil,
        pendingDevRoute: String? = DevRoute.requested,
        isTall: Bool = false
    ) {
        self.initialRoute = (route != .overview || anchor != nil || editingAgent != nil) ? route : nil
        self.initialAnchor = anchor
        self.initialEditingAgent = editingAgent
        _route = State(initialValue: route)
        _overviewAnchor = State(initialValue: anchor)
        _editingSubscriptionAgent = State(initialValue: editingAgent)
        _pendingDevRoute = State(initialValue: pendingDevRoute)
        self.isTall = isTall
    }

    var body: some View {
        VStack(spacing: 0) {
            if panelVisible {
            banners
            updateReminder
            content
                .scrollDisabled(isTall)
                .frame(maxWidth: .infinity, maxHeight: isTall ? nil : .infinity, alignment: .top)
                .clipped()
            footer
                .background(
                    GeometryReader { geo in
                        Color.clear
                            .onAppear { footerHeight = geo.size.height }
                            .onChange(of: geo.size.height) { footerHeight = $0 }
                    }
                )
            }
        }
        .frame(width: Self.size.width)
        .frame(minHeight: isTall ? Self.size.height : nil)
        .frame(height: isTall ? nil : Self.size.height)
        .panelBackground()
        .modifier(PanelAppearanceModifier(appAppearanceRaw: appAppearance, isSnapshotMode: isSnapshotMode))
        .environment(\.pinnedHoverId, activeAnchor)
        .environment(
            \.hoverCardRevision,
            "\(store.report?.generatedAt ?? "")|\(rangeRaw)|\(appLanguage)|\(store.report?.currency ?? "")"
        )
        .overlayPreferenceValue(HoverCardPreferenceKey.self) { payload in
            GeometryReader { rootGeo in
                HoverCardOverlayHost(
                    payload: payload,
                    containerSize: rootGeo.size,
                    footerHeight: footerHeight
                )
            }
        }
        .overlayPreferenceValue(SideCardPreferenceKey.self) { sidePayload in
            if !isSnapshotMode {
                SideCardHostBridge(
                    payload: sidePayload,
                    appearance: AppAppearance.resolve(appAppearance)
                )
                .frame(width: 0, height: 0)
                .allowsHitTesting(false)
            }
        }
        .onAppear {
            panelVisible = true
            store.onPanelOpened()
            applyDevRoute(report: store.report)
        }
        .onDisappear {
            panelVisible = false
            store.onPanelClosed()
            if !isSnapshotMode {
                SideCardController.shared.closeAndDismiss(reason: "panel onDisappear")
            }
        }
        .onReceive(store.$report) { applyDevRoute(report: $0) }
    }

    /// `disk` 不依赖用量报告，出现时就能打开；项目页要等报告到了再解析。
    private func applyDevRoute(report: UsageReport?) {
        guard initialRoute == nil, let raw = pendingDevRoute, let resolved = DevRoute.resolve(raw, report: report) else { return }
        pendingDevRoute = nil
        route = resolved.route
        overviewAnchor = resolved.anchor
        editingSubscriptionAgent = resolved.editingAgent
    }

    // 只在出问题时出现：schema 版本过新（警告）、刷新失败但还有旧数据（错误）。
    @ViewBuilder private var banners: some View {
        let schemaWarning = store.report?.isNewerSchema == true
        let refreshFailed = store.report != nil && store.error != nil
        if schemaWarning || refreshFailed || store.needsCommandLineTools {
            VStack(spacing: 6) {
                if store.needsCommandLineTools {
                    StatusBlock(kind: .bad, icon: "xmark.octagon.fill") {
                        Text(L10n.tr("menu.python_needed"))
                            .fixedSize(horizontal: false, vertical: true)
                        HStack {
                            Button(L10n.tr("menu.install_clt")) { store.installCommandLineTools() }
                            Button(L10n.tr("common.retry")) {
                                Task { await store.checkPython(); store.refresh() }
                            }
                        }
                    }
                }
                if let r = store.report, r.isNewerSchema {
                    StatusBlock(kind: .warn, icon: "exclamationmark.triangle.fill") {
                        Text(L10n.tr("menu.schema_warning", r.schemaVersion, supportedSchemaVersion))
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                if store.report != nil, let err = store.error {
                    StatusBlock(kind: .bad, icon: "xmark.octagon.fill") {
                        Text(L10n.tr("menu.refresh_failed_banner")).fontWeight(.semibold)
                        Text(err)
                            .fixedSize(horizontal: false, vertical: true)
                            .textSelection(.enabled)
                    }
                }
            }
            .padding(.horizontal, 10).padding(.top, 10).padding(.bottom, 2)
        }
    }

    /// 定时检查发现的更新：Sparkle 的窗口在菜单栏应用里会被压到别的 app 后面，
    /// 所以先在这里显示一行，点它再把 Sparkle 的窗口带到前台（Install → 重启）。
    @ViewBuilder private var updateReminder: some View {
        if let version = updates.pendingUpdateVersion {
            Button {
                updates.showPendingUpdate()
            } label: {
                HStack(spacing: 6) {
                    Image(systemName: "arrow.down.circle.fill")
                    Text(UpdateFormatting.pendingUpdateTitle(version: version, appName: "Kanjo"))
                        .fontWeight(.semibold)
                    Spacer(minLength: 6)
                    Text(L10n.tr("menu.update.action"))
                }
                .font(.system(size: 10.5, weight: .medium))
                .foregroundStyle(AgentPalette.good)
                .padding(.horizontal, 10).padding(.vertical, 8)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(AgentPalette.goodFill))
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .hoverTip(L10n.tr("menu.update.help"))
            .padding(.horizontal, 10).padding(.top, 10)
        }
    }

    @ViewBuilder private var content: some View {
        switch activeRoute {
        case .settings:
            SettingsView(scrollTo: activeAnchor, initiallyEditingAgent: activeEditingAgent, onBack: {
                route = .overview
                overviewAnchor = nil
                editingSubscriptionAgent = nil
                store.applySettings()
            })
        case .disk:
            DiskView(expandAll: activeAnchor == DiskView.expandedAnchor, onBack: {
                route = .overview
                overviewAnchor = nil
            }, onSettings: { route = .settings })
        case .loading(let elapsed):
            InitialLoadingView(simulatedElapsed: elapsed, simulatedHasReport: false)
        default:
            if let r = store.report {
                switch activeRoute {
                case .project(let id):
                    if let p = r.projects.first(where: { $0.id == id }) {
                        ProjectDetailView(project: p, report: r, devAnchor: activeAnchor,
                                          onBack: { route = .overview; overviewAnchor = nil })
                    } else {
                        missing(L10n.tr("menu.project_missing"))
                    }
                case .bucket(let kind):
                    BucketDetailView(kind: kind, report: r, onBack: { route = .overview })
                default:
                    let isExplicitOverviewAnchor = activeAnchor == OverviewView.bottomAnchor
                        || (activeAnchor.map {
                            QuotaCardRoute.agent(in: $0) != nil
                                || MosaicCardRoute.index(in: $0) != nil
                                || $0.hasPrefix("overview:hover:")
                        } ?? false)
                    let showAgents = activeRoute == .agents || (activeRoute == .overview && !isExplicitOverviewAnchor && panelViewMode == PanelViewMode.agents.rawValue)
                    TimelineView(.periodic(from: .now, by: 60)) { timeline in
                        let key = PanelPreparationKey(report: r, rangeRaw: rangeRaw, now: timeline.date)
                        let data = store.panelData.flatMap { $0.matches(report: r, spec: key.spec) ? $0 : nil }
                        VStack(spacing: 0) {
                            panelModeHeader(selected: showAgents ? .agents : .projects)
                            if showAgents {
                                AgentsView(report: r, panelData: data, scrollAnchor: activeAnchor, onSelectProject: { route = .project($0) })
                            } else {
                                OverviewView(report: r, panelData: data, scrollAnchor: activeAnchor, onSelect: { route = $0 },
                                             onSetRenewalDay: { agent in
                                    overviewAnchor = SubscriptionSettingsRoute.anchor(for: agent)
                                    route = .settings
                                })
                            }
                        }
                        .task(id: key) { store.prepareIfNeeded(rangeRaw: rangeRaw) }
                    }
                }
            } else if let err = store.error {
                ErrorStateView(message: err, source: store.sourceDescription,
                               onRetry: { store.refresh() }, onSettings: { route = .settings })
            } else {
                InitialLoadingView()
            }
        }
    }

    private func panelModeHeader(selected: PanelViewMode) -> some View {
        HStack(spacing: 8) {
            Spacer(minLength: 0)
            HStack(spacing: 0) {
                ForEach(PanelViewMode.allCases) { mode in
                    let active = mode == selected
                    Button {
                        withAnimation(.easeOut(duration: 0.15)) {
                            panelViewMode = mode.rawValue
                            if route == .agents && mode == .projects {
                                route = .overview
                                overviewAnchor = nil
                            }
                        }
                    } label: {
                        Text(mode.label)
                            .font(.system(size: 11, weight: active ? .semibold : .regular))
                            .foregroundStyle(active ? AnyShapeStyle(Tide.onInk) : AnyShapeStyle(.secondary))
                            .padding(.horizontal, 10)
                            .padding(.vertical, 3.5)
                            .background(Capsule().fill(active ? Tide.ink : Color.clear))
                            .contentShape(Capsule())
                    }
                    .buttonStyle(.plain)
                }
            }
            .padding(2)
            .background(Capsule().fill(Tide.card))
            .hoverTip(L10n.tr("view_mode.toggle_help"))
            Spacer(minLength: 0)
        }
        .padding(.horizontal, Metrics.listInset)
        .padding(.top, 10)
        .padding(.bottom, 2)
    }

    private func missing(_ text: String) -> some View {
        VStack(spacing: 8) {
            Text(text).font(.system(size: 12)).foregroundStyle(.secondary)
            BackButton(title: L10n.tr("menu.back_to_overview")) { route = .overview }
        }
    }

    // 底栏：一条白卡片，里面是无底的图标按钮。
    private var footer: some View {
        HStack(spacing: 2) {
            Button {
                if route == .disk {
                    disk.refresh(rescan: true)
                } else {
                    store.refresh()
                }
            } label: {
                Image(systemName: "arrow.clockwise")
            }
            .buttonStyle(IconButtonStyle())
            .accessibilityLabel(L10n.tr("menu.refresh_now"))
            .hoverTip(L10n.tr("menu.refresh_now"))
            .disabled(route == .disk ? disk.isLoading : store.isLoading)

            if route == .overview || route == .agents {
                Button {
                    let hiddenRaw = AppDefaults.store.string(forKey: SettingsKeys.hiddenProjects) ?? ""
                    let hiddenProjects = ProjectPrefs.parse(hiddenRaw)
                    
                    guard let report = store.report else { return }
                    
                    if ShareImage.copy(report: report, rangeRaw: rangeRaw, agentId: nil, hiddenProjects: hiddenProjects) {
                        copied = true
                        DispatchQueue.main.asyncAfter(deadline: .now() + 1.6) { copied = false }
                    }
                } label: {
                    Image(systemName: copied ? "checkmark" : "photo.on.rectangle")
                }
                .buttonStyle(IconButtonStyle())
                .accessibilityLabel(L10n.tr("menu.copy_usage_image"))
                .hoverTip(L10n.tr("menu.copy_usage_image"))

                Button {
                    RecapWindowController.shared.show(store: store)
                } label: {
                    Image(systemName: "chart.bar.doc.horizontal")
                }
                .buttonStyle(IconButtonStyle())
                .accessibilityLabel(L10n.tr("menu.recap"))
                .hoverTip(L10n.tr("menu.recap"))
                .disabled(store.report == nil)
            }

            Group {
                if route == .disk {
                    if disk.isLoading {
                        Text(L10n.tr("menu.refreshing"))
                    } else if let t = disk.lastRefresh {
                        Text(L10n.tr("menu.updated_at", ShortDate.clock(t)))
                    } else {
                        Text(L10n.tr("menu.not_refreshed_yet"))
                    }
                } else if store.isStaleReport {
                    Text(StaleReportText.footerStatus(
                        generatedAt: store.staleReportGeneratedAt,
                        timezoneIdentifier: store.report?.timezone,
                        isLoading: store.isLoading
                    ))
                } else if store.isLoading {
                    Text(L10n.tr("menu.refreshing"))
                } else if let t = store.lastRefresh {
                    Text(L10n.tr("menu.updated_at", ShortDate.clock(t)))
                } else {
                    Text(L10n.tr("menu.not_refreshed_yet"))
                }
            }
            .font(.system(size: 11).monospacedDigit())
            .foregroundStyle(.secondary)
            .lineLimit(1)
            .truncationMode(.tail)
            .hoverTip(route == .disk ? disk.sourceDescription : store.sourceDescription)

            Spacer()

            Button {
                let wasSettings = route == .settings
                route = route == .disk ? .overview : .disk
                overviewAnchor = nil
                editingSubscriptionAgent = nil
                if wasSettings { store.applySettings() }
            } label: {
                Image(systemName: "internaldrive")
            }
            .buttonStyle(IconButtonStyle(active: route == .disk))
            .accessibilityLabel(L10n.tr("menu.disk"))
            .hoverTip(L10n.tr("menu.disk"))

            Button {
                overviewAnchor = nil
                editingSubscriptionAgent = nil
                route = route == .settings ? .overview : .settings
                if route == .overview { store.applySettings() }
            } label: {
                Image(systemName: "gearshape")
            }
            .buttonStyle(IconButtonStyle(active: route == .settings))
            .accessibilityLabel(L10n.tr("menu.settings"))
            .hoverTip(L10n.tr("menu.settings"))

            Button {
                NSApp.terminate(nil)
            } label: {
                Image(systemName: "power")
            }
            .buttonStyle(IconButtonStyle())
            .accessibilityLabel(L10n.tr("menu.quit"))
            .hoverTip(L10n.tr("menu.quit"))
        }
        .padding(.horizontal, 5).padding(.vertical, 3)
        .cardSurface(cornerRadius: 14)
        .padding(.horizontal, Metrics.flatPagePadding).padding(.bottom, 10).padding(.top, 4)
    }
}

struct ErrorStateView: View {
    let message: String
    let source: String
    let onRetry: () -> Void
    let onSettings: () -> Void

    var body: some View {
        OptionalScrollView {
            VStack(alignment: .leading, spacing: 12) {
                Label(L10n.tr("menu.error_title"), systemImage: "xmark.octagon.fill")
                    .font(.system(size: 14, weight: .semibold))
                    .foregroundStyle(AgentPalette.bad)
                Text(message)
                    .font(.system(size: 11, design: .monospaced))
                    .foregroundStyle(.primary)
                    .textSelection(.enabled)
                    .fixedSize(horizontal: false, vertical: true)
                    .padding(10)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(AgentPalette.badFill))
                Text(L10n.tr("settings.current_source", source))
                    .font(.system(size: 10.5)).foregroundStyle(.secondary)
                    .textSelection(.enabled)
                    .fixedSize(horizontal: false, vertical: true)
                HStack {
                    Button(L10n.tr("common.retry"), action: onRetry).buttonStyle(InkButtonStyle())
                    Button(L10n.tr("menu.open_settings"), action: onSettings).buttonStyle(.bordered)
                }
                .controlSize(.regular)
                Text(L10n.tr("menu.expected_export_json"))
                    .font(.system(size: 10.5)).foregroundStyle(.secondary)
            }
            .padding(Metrics.pagePadding)
        }
    }
}

struct InitialLoadingView: View {
    @EnvironmentObject var store: ReportStore
    var simulatedElapsed: TimeInterval? = nil
    var simulatedHasReport: Bool? = nil

    @State private var viewAppearedAt = Date()

    var body: some View {
        TimelineView(.periodic(from: .now, by: 1.0)) { timeline in
            let hasReport = simulatedHasReport ?? (store.report != nil)
            let elapsed: TimeInterval = {
                if let simulated = simulatedElapsed { return simulated }
                let start = store.loadingStartedAt ?? viewAppearedAt
                return max(0, timeline.date.timeIntervalSince(start))
            }()
            let showHint = FirstScanHint.shouldShow(hasReport: hasReport, elapsed: elapsed)
            let elapsedSeconds = max(0, Int(elapsed))

            VStack(spacing: 12) {
                Spacer()
                ProgressView().controlSize(.small)
                Text(L10n.tr("common.loading"))
                    .font(.system(size: 11, weight: .medium))
                    .foregroundStyle(.secondary)

                if showHint {
                    VStack(spacing: 6) {
                        Text(FirstScanHint.explanation())
                            .font(.system(size: 11))
                            .foregroundStyle(.secondary)
                            .multilineTextAlignment(.center)
                            .lineSpacing(2)
                            .fixedSize(horizontal: false, vertical: true)

                        Text(FirstScanHint.elapsedText(seconds: elapsedSeconds))
                            .font(.system(size: 10.5).monospacedDigit())
                            .foregroundStyle(.secondary)
                    }
                    .padding(.horizontal, 28)
                    .transition(.opacity)
                }
                Spacer()
            }
            .frame(maxWidth: .infinity)
            .frame(minHeight: 280, maxHeight: .infinity)
            .animation(.easeInOut(duration: 0.25), value: showHint)
        }
    }
}

private struct PanelAppearanceModifier: ViewModifier {
    let appAppearanceRaw: String
    let isSnapshotMode: Bool

    func body(content: Content) -> some View {
        if isSnapshotMode {
            content
        } else {
            let resolved = AppAppearance.resolve(appAppearanceRaw)
            content
                .preferredColorScheme(AppearanceController.colorScheme(for: resolved))
                .background(WindowAppearanceBridge(appearance: resolved).frame(width: 0, height: 0))
                .onAppear { AppearanceController.apply(resolved) }
                .onChange(of: appAppearanceRaw) { newValue in
                    AppearanceController.apply(AppAppearance.resolve(newValue))
                }
        }
    }
}
