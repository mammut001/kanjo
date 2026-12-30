import CloudKit
import Combine
import KanjoCore
import SwiftUI
import UIKit
#if canImport(WidgetKit)
import WidgetKit
#endif

enum KanjoLinks {
    static let desktopDownload = URL(string: "https://cv.paytonpei.top/kanjo")!
    static let desktopDownloadDisplay = (desktopDownload.host ?? "") + desktopDownload.path
    static let support = URL(string: "https://github.com/mammut001/kanjo/issues")!
    static let sourceCode = URL(string: "https://github.com/mammut001/kanjo")!
}

enum MainTab: String, CaseIterable, Identifiable {
    case overview
    case quotas

    var id: String { rawValue }

    var label: String {
        switch self {
        case .quotas: return L10n.tr("ios.tab.quotas")
        case .overview: return L10n.tr("ios.tab.overview")
        }
    }

    var symbol: String {
        switch self {
        case .quotas: return "drop.fill"
        case .overview: return "house.fill"
        }
    }
}

struct RootView: View {
    var store: SnapshotStore
    @AppStorage(SettingsKeys.appLanguage, store: AppDefaults.store) private var language = AppLanguage.system.rawValue
    @AppStorage("ios.mainTab", store: AppDefaults.store) private var mainTabRaw = MainTab.quotas.rawValue
    @State private var navigationResetID = UUID()
    @State private var showsSettings = false
    @State private var showsWidgetLayout = false
    @State private var pro = ProStore.shared
    @State private var onboardingFlow: OnboardingFlow
    @State private var onboardingStep: OnboardingStep
    #if DEBUG
    @State private var debugLaunch: OnboardingDebugLaunch?
    @State private var debugConnectedReport: UsageReport?
    #endif
    @Environment(\.scenePhase) private var scenePhase
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    init(store: SnapshotStore) {
        self.store = store
        let loadedFlow = OnboardingFlow.load()
        _onboardingFlow = State(initialValue: loadedFlow)
        #if DEBUG
        let launch = OnboardingDebugLaunch.parse()
        _debugLaunch = State(initialValue: launch)
        _onboardingStep = State(initialValue: launch?.step ?? loadedFlow.emptyStep())
        if launch?.showsConnected == true {
            _debugConnectedReport = State(initialValue: BundledSampleSnapshotSource().loadSync())
        } else {
            _debugConnectedReport = State(initialValue: nil)
        }
        #else
        _onboardingStep = State(initialValue: loadedFlow.emptyStep())
        #endif
    }

    private var activeTab: MainTab {
        MainTab(rawValue: mainTabRaw) ?? .quotas
    }

    private var onboardingDecision: (screen: OnboardingScreen, updated: OnboardingFlow) {
        #if DEBUG
        if let debugLaunch {
            if debugConnectedReport != nil {
                return (.connected, onboardingFlow)
            }
            if debugLaunch.step != nil, !store.isSampleMode {
                return (.step(onboardingStep), onboardingFlow)
            }
        }
        #endif
        return onboardingFlow.resolving(
            state: store.state,
            isSampleMode: store.isSampleMode,
            isSignedOut: store.iCloudSignedOut
        )
    }

    private var isDebugOnboardingPreview: Bool {
        #if DEBUG
        if debugConnectedReport != nil {
            return true
        }
        if let debugLaunch, debugLaunch.step != nil, !store.isSampleMode {
            return true
        }
        #endif
        return false
    }

    private var effectiveSignedOut: Bool {
        #if DEBUG
        if let debugLaunch, debugLaunch.step != nil, !store.isSampleMode {
            return debugLaunch.signedOut
        }
        #endif
        return store.iCloudSignedOut
    }

    private var showsMainToolbar: Bool {
        guard case .loaded = store.state else { return false }
        return onboardingDecision.screen == .main
    }

    private var stateTransitionKey: String {
        let phase: String
        switch store.state {
        case .loading: phase = "loading"
        case .empty: phase = "empty"
        case .failed: phase = "failed"
        case .loaded: phase = "loaded"
        }
        return "\(phase)-\(store.isSampleMode)-\(store.iCloudSignedOut)"
    }

    private var shouldPollForSnapshot: Bool {
        guard scenePhase == .active, !isDebugOnboardingPreview else { return false }
        if store.isSampleMode {
            return !store.realDataAvailable
        }
        if case .empty = store.state {
            return true
        }
        return false
    }

    var body: some View {
        NavigationStack {
            content
                .safeAreaInset(edge: .bottom, spacing: 0) {
                    if showsMainToolbar { tabBar }
                }
                .navigationTitle(showsMainToolbar ? activeTab.label : "Kanjo")
                .toolbarTitleDisplayMode(showsMainToolbar ? .inlineLarge : .inline)
                .toolbarBackground(Tide.canvas, for: .navigationBar)
                .toolbar {
                    if !showsMainToolbar {
                        ToolbarItem(placement: .topBarLeading) {
                            KanjoAvatarIcon(size: 24)
                        }
                    }
                    ToolbarItem(placement: .topBarTrailing) {
                        Button {
                            showsSettings = true
                        } label: {
                            Image(systemName: "gearshape")
                        }
                        .accessibilityLabel(L10n.tr("settings.title"))
                        .accessibilityIdentifier("toolbar.settings")
                    }
                }
        }
        .id("\(language)-\(navigationResetID)")
        // 设置 sheet 和付费墙挂在 id 子树之外，切换语言重建 NavigationStack 时不会关闭 sheet。
        .sheet(isPresented: $showsSettings, onDismiss: {
            if pro.showsPaywall { pro.showsPaywall = false }
        }) {
            SettingsView(store: store, language: $language, pro: pro)
        }
        .sheet(isPresented: $showsWidgetLayout) {
            if case .loaded(let report) = store.state {
                WidgetLayoutView(report: report, isSampleMode: store.isSampleMode)
            }
        }
        .sheet(isPresented: Binding(
            get: { pro.showsPaywall && !showsSettings },
            set: { if !$0 && !showsSettings { pro.showsPaywall = false } }
        )) {
            ProPaywallView(pro: pro)
        }
        // 放在 sheet 之后，弹出的页面也继承同一套外观。
        .tideSkin()
        .task {
            pro.start()
            if CommandLine.arguments.contains("-startTabQuotas") {
                mainTabRaw = MainTab.quotas.rawValue
            } else if CommandLine.arguments.contains("-startTabOverview") {
                mainTabRaw = MainTab.overview.rawValue
            }
            #if DEBUG
            if debugLaunch != nil {
                return
            }
            #endif
            await store.load()
            syncOnboardingWithStore()
            #if DEBUG
            if CommandLine.arguments.contains("-startSettings") {
                showsSettings = true
                return
            }
            #endif
            if CommandLine.arguments.contains("-startWidgetLayout") {
                showsWidgetLayout = true
            }
        }
        .onChange(of: stateTransitionKey) { _, _ in
            syncOnboardingWithStore()
        }
        .onChange(of: language) { _, newValue in
            WidgetSnapshotCache.syncLanguagePreference(newValue)
            #if canImport(WidgetKit)
            WidgetCenter.shared.reloadAllTimelines()
            #endif
        }
        .onOpenURL { url in
            handleOpenURL(url)
        }
        .onReceive(
            NotificationCenter.default.publisher(for: NSUbiquitousKeyValueStore.didChangeExternallyNotification)
                .receive(on: RunLoop.main)
        ) { _ in
            guard !isDebugOnboardingPreview else { return }
            Task { await store.checkForUpdates(force: true) }
        }
        .onReceive(
            NotificationCenter.default.publisher(for: Notification.Name.CKAccountChanged)
                .receive(on: RunLoop.main)
        ) { _ in
            guard !isDebugOnboardingPreview else { return }
            Task { await store.checkForUpdates(force: true) }
        }
        .task(id: shouldPollForSnapshot) {
            guard shouldPollForSnapshot else { return }
            let startedAt = ContinuousClock.now
            while !Task.isCancelled {
                let elapsed = startedAt.duration(to: .now)
                let delay: Duration = elapsed < .seconds(5 * 60) ? .seconds(15) : .seconds(60)
                do {
                    try await Task.sleep(for: delay)
                } catch {
                    return
                }
                guard !Task.isCancelled else { return }
                await store.checkForUpdates()
            }
        }
        .sensoryFeedback(.success, trigger: store.silentArrivalCount)
    }

    /// 浮在底部的标签栏。只在两个主页面上，点进详情页后不显示。
    private var tabBar: some View {
        HStack(spacing: 4) {
            ForEach(MainTab.allCases) { tab in
                let isSelected = tab == activeTab
                Button {
                    withAnimation(reduceMotion ? nil : .snappy(duration: 0.2)) { mainTabRaw = tab.rawValue }
                } label: {
                    VStack(spacing: 2) {
                        Image(systemName: tab.symbol)
                            .font(.system(size: 19, weight: .semibold))
                        Text(tab.label)
                            .font(.caption2.weight(.semibold))
                            .lineLimit(1)
                            .minimumScaleFactor(0.8)
                    }
                    .foregroundStyle(isSelected ? Tide.primary : Tide.tertiary)
                    .frame(width: 104, height: 52)
                    .background(isSelected ? Tide.track : .clear, in: Capsule())
                    .contentShape(Capsule())
                }
                .buttonStyle(.plain)
                .accessibilityLabel(tab.label)
                .accessibilityAddTraits(isSelected ? .isSelected : [])
                .accessibilityIdentifier("tab.\(tab.rawValue)")
            }
        }
        // 标签栏和系统的一样不随辅助功能字号放大。
        .dynamicTypeSize(...DynamicTypeSize.xLarge)
        .padding(5)
        .background(.regularMaterial, in: Capsule())
        .shadow(color: .black.opacity(0.12), radius: 12, y: 4)
        .padding(.bottom, 6)
        .accessibilityElement(children: .contain)
        .accessibilityAddTraits(.isTabBar)
    }

    private func handleOpenURL(_ url: URL) {
        guard url.scheme?.lowercased() == "kanjo" else { return }
        if !isDebugOnboardingPreview {
            Task { await store.checkForUpdates() }
        }
        let host = url.host?.lowercased() ?? ""
        let path = url.path.lowercased()
        if host == "pro" || path == "/pro" {
            // 未解锁的小组件点进来：直接打开付费墙，不重置导航。
            pro.showsPaywall = true
            return
        }
        if host == "usage" || host == "quotas" || path == "/usage" || path == "/quotas" {
            showsSettings = false
            showsWidgetLayout = false
            pro.showsPaywall = false
            mainTabRaw = MainTab.quotas.rawValue
            navigationResetID = UUID()
            return
        }
        guard host == "overview" || path == "/overview" || host.isEmpty else { return }
        showsSettings = false
        showsWidgetLayout = false
        pro.showsPaywall = false
        mainTabRaw = MainTab.overview.rawValue
        navigationResetID = UUID()
    }

    @ViewBuilder
    private var content: some View {
        #if DEBUG
        if let report = debugConnectedReport {
            ConnectedView(
                report: report,
                deviceName: L10n.tr("ios.sample.device_name"),
                onContinue: {
                    withAnimation(reduceMotion ? nil : .snappy(duration: 0.25)) {
                        debugConnectedReport = nil
                    }
                    Task { await store.loadSample() }
                }
            )
        } else if let launch = debugLaunch, launch.step != nil, !store.isSampleMode {
            onboardingView
        } else {
            storeContent
        }
        #else
        storeContent
        #endif
    }

    @ViewBuilder
    private var storeContent: some View {
        switch store.state {
        case .loading:
            VStack(spacing: 10) {
                ProgressView()
                Text(L10n.tr("ios.loading"))
                    .font(.footnote)
                    .foregroundStyle(.secondary)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        case .empty:
            onboardingView
        case .failed(let message):
            VStack(spacing: 20) {
                KanjoAvatarIcon(size: 72)
                    .padding(.top, 32)

                VStack(spacing: 8) {
                    Text(L10n.tr("ios.error.title"))
                        .font(.title2.weight(.bold))
                    Text(message)
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                        .multilineTextAlignment(.center)
                        .padding(.horizontal, 24)
                }

                VStack(spacing: 12) {
                    Button {
                        Task { await store.load() }
                    } label: {
                        Text(L10n.tr("common.retry"))
                            .font(.body.weight(.semibold))
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 14)
                            .background(Tide.ink, in: RoundedRectangle(cornerRadius: Tide.controlRadius, style: .continuous))
                            .foregroundStyle(Tide.onInk)
                    }

                    Button {
                        Task { await store.loadSample() }
                    } label: {
                        Text(L10n.tr("ios.empty.try_sample"))
                            .font(.body.weight(.medium))
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 14)
                            .background(Tide.track, in: RoundedRectangle(cornerRadius: Tide.controlRadius, style: .continuous))
                            .foregroundStyle(.primary)
                    }
                }
                .padding(.horizontal, 24)
                .padding(.top, 8)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(Tide.canvas)
        case .loaded(let report):
            if onboardingDecision.screen == .connected {
                ConnectedView(
                    report: report,
                    deviceName: store.deviceName,
                    onContinue: completeOnboarding
                )
            } else if activeTab == .quotas {
                UsageQuotasView(
                    report: report,
                    deviceName: store.deviceName,
                    accountCode: store.accountCode,
                    store: store
                )
                .refreshable { await store.refresh() }
            } else {
                OverviewView(
                    report: report,
                    deviceName: store.deviceName,
                    accountCode: store.accountCode,
                    store: store
                )
                .refreshable { await store.refresh() }
            }
        }
    }

    private var onboardingView: some View {
        OnboardingView(
            store: store,
            step: $onboardingStep,
            isSignedOut: effectiveSignedOut,
            accountCode: store.accountCode,
            isReturningUser: onboardingFlow.hasCompleted && !isDebugOnboardingPreview,
            isDebugPreview: isDebugOnboardingPreview,
            onAppearStep: { shownStep in
                guard !isDebugOnboardingPreview else { return }
                var updated = onboardingFlow
                updated.markShown(step: shownStep, isSignedOut: store.iCloudSignedOut)
                if updated != onboardingFlow {
                    onboardingFlow = updated
                    onboardingFlow.save()
                }
            },
            onStepChange: { nextStep in
                guard !isDebugOnboardingPreview, !store.iCloudSignedOut else { return }
                var updated = onboardingFlow
                updated.go(to: nextStep)
                if updated != onboardingFlow {
                    onboardingFlow = updated
                    onboardingFlow.save()
                }
            }
        )
    }

    private func syncOnboardingWithStore() {
        #if DEBUG
        if debugLaunch != nil { return }
        #endif
        let decision = onboardingFlow.resolving(
            state: store.state,
            isSampleMode: store.isSampleMode,
            isSignedOut: store.iCloudSignedOut
        )
        if decision.updated != onboardingFlow {
            onboardingFlow = decision.updated
            onboardingFlow.save()
        }
        if case .step(let resolvedStep) = decision.screen, onboardingStep != resolvedStep {
            onboardingStep = resolvedStep
        }
    }

    private func completeOnboarding() {
        var updated = onboardingFlow
        updated.complete()
        withAnimation(reduceMotion ? nil : .snappy(duration: 0.25)) {
            onboardingFlow = updated
        }
        onboardingFlow.save()
    }
}
