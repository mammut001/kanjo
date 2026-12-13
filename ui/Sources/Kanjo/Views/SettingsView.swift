import SwiftUI
import KanjoCore

struct SettingsView: View {
    static let bottomAnchor = "settings-bottom"

    @EnvironmentObject var store: ReportStore
    @Environment(\.isSnapshotMode) private var isSnapshotMode
    let scrollTo: String?
    let initiallyEditingAgent: String?
    let onBack: () -> Void

    @State private var selectedTab: SettingsTab

    init(scrollTo: String? = nil, initiallyEditingAgent: String? = nil, onBack: @escaping () -> Void) {
        self.scrollTo = scrollTo
        self.initiallyEditingAgent = initiallyEditingAgent
        self.onBack = onBack
        _selectedTab = State(initialValue: SettingsTab.initialTab(scrollTo: scrollTo, initiallyEditingAgent: initiallyEditingAgent))
    }

    var body: some View {
        VStack(spacing: 0) {
            pinnedHeader
            Divider().opacity(0.45)

            ScrollViewReader { proxy in
                OptionalScrollView {
                    VStack(alignment: .leading, spacing: Metrics.sectionSpacing) {
                        if let o = store.dataOverride {
                            StatusBlock(kind: .warn, icon: "exclamationmark.triangle.fill") {
                                Text(L10n.tr("settings.data_override",
                                             DataOverrideDisplay.path(o.path, snapshot: isSnapshotMode)))
                                    .fixedSize(horizontal: false, vertical: true)
                                    .textSelection(.enabled)
                            }
                        }

                        switch selectedTab {
                        case .general:
                            SettingsGeneralTab()
                        case .subscriptions:
                            SettingsSubscriptionsTab(
                                scrollTo: scrollTo,
                                initiallyEditingAgent: initiallyEditingAgent,
                                proxy: proxy,
                                scroll: scroll(to:with:)
                            )
                        case .sync:
                            SettingsSyncTab()
                        case .data:
                            SettingsDataTab()
                        }
                    }
                    .padding(.horizontal, Metrics.pagePadding)
                    .padding(.top, 12)
                    .padding(.bottom, 12)
                }
                .task(id: store.report?.generatedAt ?? (store.report == nil ? "" : "loaded")) {
                    guard store.report != nil, let a = scrollTo, shouldScroll(anchor: a) else { return }
                    scroll(to: a, with: proxy)
                }
                .onChange(of: store.report) { report in
                    guard report != nil, let a = scrollTo, shouldScroll(anchor: a) else { return }
                    scroll(to: a, with: proxy)
                }
                .onAppear {
                    if let a = scrollTo, shouldScroll(anchor: a) {
                        scroll(to: a, with: proxy)
                    }
                }
                .onChange(of: scrollTo) { newAnchor in
                    let target = SettingsTab.initialTab(scrollTo: newAnchor, initiallyEditingAgent: initiallyEditingAgent)
                    if target != selectedTab {
                        selectedTab = target
                    }
                    if let newAnchor, shouldScroll(anchor: newAnchor) {
                        scroll(to: newAnchor, with: proxy)
                    }
                }
                .onChange(of: initiallyEditingAgent) { agent in
                    if agent != nil, selectedTab != .subscriptions {
                        selectedTab = .subscriptions
                    }
                }
            }
        }
    }

    private var pinnedHeader: some View {
        VStack(alignment: .leading, spacing: 10) {
            ZStack {
                HStack {
                    BackButton(title: L10n.tr("common.done"), action: onBack)
                        .padding(.leading, -4)
                    Spacer()
                }
                Text(L10n.tr("settings.title"))
                    .font(.system(size: 13.5, weight: .semibold))
            }
            .padding(.horizontal, Metrics.rowInset)

            SettingsTabBar(selection: $selectedTab)
        }
        .padding(.horizontal, Metrics.pagePadding)
        .padding(.top, 12)
        .padding(.bottom, 10)
    }

    private func shouldScroll(anchor: String) -> Bool {
        selectedTab == .subscriptions && (anchor == Self.bottomAnchor || SubscriptionSettingsRoute.parse(anchor) != nil)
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

    static func clock(_ date: Date, now: Date = Date(), calendar: Calendar = .current) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: L10n.currentLanguage)
        formatter.timeZone = calendar.timeZone
        let template = calendar.isDate(date, inSameDayAs: now) ? "HHmm" : "MMMdHHmm"
        formatter.setLocalizedDateFormatFromTemplate(template)
        return formatter.string(from: date)
    }

    static func stamp(_ d: Date, _ cal: Calendar) -> String {
        let f = DateFormatter()
        f.locale = Locale(identifier: L10n.currentLanguage)
        f.timeZone = cal.timeZone
        f.setLocalizedDateFormatFromTemplate("EEEMMMdHHmm")
        return f.string(from: d)
    }
}
