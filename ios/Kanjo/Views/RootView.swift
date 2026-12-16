import KanjoCore
import SwiftUI
#if canImport(WidgetKit)
import WidgetKit
#endif

enum MainTab: String, CaseIterable, Identifiable {
    case quotas
    case overview

    var id: String { rawValue }

    var label: String {
        switch self {
        case .quotas: return L10n.tr("ios.tab.quotas")
        case .overview: return L10n.tr("ios.tab.overview")
        }
    }
}

struct RootView: View {
    var store: SnapshotStore
    @AppStorage(SettingsKeys.appLanguage, store: AppDefaults.store) private var language = AppLanguage.system.rawValue
    @AppStorage("ios.mainTab", store: AppDefaults.store) private var mainTabRaw = MainTab.quotas.rawValue
    @State private var navigationResetID = UUID()
    @State private var showsWidgetLayout = false
    @State private var pro = ProStore.shared

    private var activeTab: MainTab {
        MainTab(rawValue: mainTabRaw) ?? .quotas
    }

    var body: some View {
        NavigationStack {
            content
                .navigationTitle("Kanjo")
                .navigationBarTitleDisplayMode(.inline)
                .toolbar {
                    ToolbarItem(placement: .topBarLeading) {
                        KanjoAvatarIcon(size: 24)
                    }
                    if case .loaded = store.state {
                        ToolbarItem(placement: .principal) {
                            Picker("", selection: Binding(
                                get: { activeTab },
                                set: { newValue in
                                    withAnimation(.snappy(duration: 0.2)) {
                                        mainTabRaw = newValue.rawValue
                                    }
                                }
                            )) {
                                ForEach(MainTab.allCases) { tab in
                                    Text(tab.label).tag(tab)
                                }
                            }
                            .pickerStyle(.segmented)
                            .labelsHidden()
                            .frame(width: 176)
                        }
                    }
                    ToolbarItem(placement: .topBarTrailing) {
                        HStack(spacing: 4) {
                            if case .loaded = store.state {
                                Button {
                                    // 「小组件排列」是 Pro 功能：未解锁时弹付费墙。
                                    if pro.gate(.widgetOrder) { showsWidgetLayout = true }
                                } label: {
                                    Image(systemName: "widget.small")
                                }
                                .accessibilityLabel(L10n.tr("ios.widget_layout.menu"))
                                .accessibilityIdentifier("toolbar.widgetLayout")
                            }
                            LanguageMenu(language: $language, pro: pro)
                        }
                    }
                }
                .sheet(isPresented: $showsWidgetLayout) {
                    if case .loaded(let report) = store.state {
                        WidgetLayoutView(report: report, isSampleMode: store.isSampleMode)
                    }
                }
                .sheet(isPresented: $pro.showsPaywall) {
                    ProPaywallView(pro: pro)
                }
        }
        .id("\(language)-\(navigationResetID)")
        .task {
            pro.start()
            if CommandLine.arguments.contains("-startTabQuotas") {
                mainTabRaw = MainTab.quotas.rawValue
            } else if CommandLine.arguments.contains("-startTabOverview") {
                mainTabRaw = MainTab.overview.rawValue
            }
            await store.load()
            if CommandLine.arguments.contains("-startWidgetLayout") {
                showsWidgetLayout = true
            }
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
    }

    private func handleOpenURL(_ url: URL) {
        guard url.scheme?.lowercased() == "kanjo" else { return }
        let host = url.host?.lowercased() ?? ""
        let path = url.path.lowercased()
        if host == "pro" || path == "/pro" {
            // 未解锁的小组件点进来：直接打开付费墙，不重置导航。
            pro.showsPaywall = true
            return
        }
        if host == "usage" || host == "quotas" || path == "/usage" || path == "/quotas" {
            mainTabRaw = MainTab.quotas.rawValue
            navigationResetID = UUID()
            return
        }
        guard host == "overview" || path == "/overview" || host.isEmpty else { return }
        mainTabRaw = MainTab.overview.rawValue
        navigationResetID = UUID()
    }

    @ViewBuilder
    private var content: some View {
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
            ScrollView {
                VStack(spacing: 20) {
                    KanjoAvatarIcon(size: 72)
                        .padding(.top, 24)

                    VStack(spacing: 8) {
                        Text(L10n.tr(store.iCloudSignedOut ? "ios.empty.signed_out.title" : "ios.empty.title"))
                            .font(.title2.weight(.bold))
                        Text(L10n.tr(store.iCloudSignedOut ? "ios.empty.signed_out.body" : "ios.empty.body"))
                            .font(.subheadline)
                            .foregroundStyle(.secondary)
                            .multilineTextAlignment(.center)
                            .padding(.horizontal, 24)
                    }

                    VStack(alignment: .leading, spacing: 14) {
                        Text(L10n.tr("ios.empty.steps.title"))
                            .font(.headline)
                            .foregroundStyle(.primary)

                        setupStepRow(number: "1", text: L10n.tr("ios.empty.step1"))
                        setupStepRow(number: "2", text: L10n.tr("ios.empty.step2"))
                        setupStepRow(number: "3", text: L10n.tr("ios.empty.step3"))

                        if let code = store.accountCode {
                            Divider()
                            Text(L10n.tr("ios.empty.account", code))
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                    }
                    .padding(16)
                    .background(
                        RoundedRectangle(cornerRadius: 16, style: .continuous)
                            .fill(Color(uiColor: .secondarySystemGroupedBackground))
                    )
                    .padding(.horizontal, 20)

                    VStack(spacing: 12) {
                        if store.iCloudSignedOut, let settingsURL = URL(string: UIApplication.openSettingsURLString) {
                            Link(destination: settingsURL) {
                                Text(L10n.tr("ios.empty.signed_out.open_settings"))
                                    .font(.body.weight(.semibold))
                                    .frame(maxWidth: .infinity)
                                    .padding(.vertical, 14)
                                    .background(Color.accentColor, in: RoundedRectangle(cornerRadius: 12, style: .continuous))
                                    .foregroundStyle(.white)
                            }
                        }

                        Button {
                            Task { await store.load() }
                        } label: {
                            Text(L10n.tr("common.retry"))
                                .font(.body.weight(.semibold))
                                .frame(maxWidth: .infinity)
                                .padding(.vertical, 14)
                                .background(Color.accentColor, in: RoundedRectangle(cornerRadius: 12, style: .continuous))
                                .foregroundStyle(.white)
                        }

                        Button {
                            Task { await store.loadSample() }
                        } label: {
                            Text(L10n.tr("ios.empty.try_sample"))
                                .font(.body.weight(.medium))
                                .frame(maxWidth: .infinity)
                                .padding(.vertical, 14)
                                .background(Color(uiColor: .tertiarySystemFill), in: RoundedRectangle(cornerRadius: 12, style: .continuous))
                                .foregroundStyle(.primary)
                        }
                    }
                    .padding(.horizontal, 20)
                    .padding(.top, 8)
                }
                .padding(.bottom, 32)
            }
            .background(Color(uiColor: .systemGroupedBackground))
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
                            .background(Color.accentColor, in: RoundedRectangle(cornerRadius: 12, style: .continuous))
                            .foregroundStyle(.white)
                    }

                    Button {
                        Task { await store.loadSample() }
                    } label: {
                        Text(L10n.tr("ios.empty.try_sample"))
                            .font(.body.weight(.medium))
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 14)
                            .background(Color(uiColor: .tertiarySystemFill), in: RoundedRectangle(cornerRadius: 12, style: .continuous))
                            .foregroundStyle(.primary)
                    }
                }
                .padding(.horizontal, 24)
                .padding(.top, 8)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(Color(uiColor: .systemGroupedBackground))
        case .loaded(let report):
            if activeTab == .quotas {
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
                    store: store,
                    onOpenUsage: {
                        withAnimation(.snappy(duration: 0.2)) {
                            mainTabRaw = MainTab.quotas.rawValue
                        }
                    }
                )
                .refreshable { await store.refresh() }
            }
        }
    }

    private func setupStepRow(number: String, text: String) -> some View {
        HStack(alignment: .top, spacing: 12) {
            Text(number)
                .font(.caption.weight(.bold))
                .foregroundStyle(.white)
                .frame(width: 20, height: 20)
                .background(Circle().fill(Color.accentColor))
            Text(text)
                .font(.subheadline)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }
}
