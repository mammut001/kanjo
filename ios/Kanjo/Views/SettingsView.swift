import KanjoCore
import SwiftUI

struct SettingsView: View {
    var store: SnapshotStore
    @Binding var language: String
    @Bindable var pro: ProStore = .shared

    @Environment(\.dismiss) private var dismiss
    @AppStorage(SettingsKeys.hiddenProjects, store: AppDefaults.store) private var hiddenRaw = ""
    @State private var showsWidgetLayout = false

    private var loadedReport: UsageReport? {
        if case .loaded(let report) = store.state {
            return report
        }
        return nil
    }

    private var hiddenCount: Int {
        ProjectPrefs.parse(hiddenRaw).count
    }

    private var versionText: String {
        let info = Bundle.main.infoDictionary
        let short = info?["CFBundleShortVersionString"] as? String
        let build = info?["CFBundleVersion"] as? String
        switch (short, build) {
        case let (s?, b?) where !s.isEmpty && !b.isEmpty:
            return "\(s) (\(b))"
        case let (s?, _) where !s.isEmpty:
            return s
        case let (_, b?) where !b.isEmpty:
            return b
        default:
            return "—"
        }
    }

    var body: some View {
        NavigationStack {
            List {
                Group {
                proSection
                if let report = loadedReport {
                    widgetsSection(report: report)
                }
                macSection
                languageSection
                projectsSection
                aboutSection
                }
                .listRowBackground(ReceiptPalette.paper)
            }
            .scrollContentBackground(.hidden)
            .background(ReceiptPalette.desk)
            .listStyle(.insetGrouped)
            .navigationTitle(L10n.tr("settings.title"))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .topBarTrailing) {
                    Button(L10n.tr("common.done")) { dismiss() }
                        .fontWeight(.semibold)
                }
            }
            .navigationDestination(isPresented: $showsWidgetLayout) {
                if let report = loadedReport {
                    WidgetLayoutView(
                        report: report,
                        isSampleMode: store.isSampleMode,
                        embedded: true,
                        onDone: { dismiss() }
                    )
                }
            }
        }
        // 切换语言时立刻重建设置页导航内容；外层 sheet 挂在 RootView 的 id 之外，不会被关闭。
        .id(language)
        // 付费墙从设置 sheet 内部弹出，避免与外层同时弹出两个 sheet 导致不显示。
        .sheet(isPresented: $pro.showsPaywall) {
            ProPaywallView(pro: pro)
        }
    }

    // MARK: - Sections

    private var proSection: some View {
        Section(L10n.tr("ios.pro.title")) {
            if pro.isPro {
                Label {
                    Text(L10n.tr("ios.pro.menu.unlocked"))
                        .foregroundStyle(.primary)
                } icon: {
                    Image(systemName: "checkmark.seal.fill")
                        .foregroundStyle(IOSPalette.good)
                }
                .accessibilityIdentifier("settings.pro")
            } else {
                Button {
                    pro.showsPaywall = true
                } label: {
                    HStack {
                        Label(L10n.tr("ios.pro.menu.unlock"), systemImage: "lock")
                        Spacer(minLength: 8)
                        Image(systemName: "chevron.right")
                            .font(.caption.weight(.semibold))
                            .foregroundStyle(.tertiary)
                            .accessibilityHidden(true)
                    }
                    .foregroundStyle(.primary)
                }
                .accessibilityIdentifier("settings.pro")
            }

            Button {
                // 打开付费墙再恢复，结果（包括「没找到购买」）显示在付费墙里。
                pro.showsPaywall = true
                Task { await pro.restore() }
            } label: {
                Label(L10n.tr("ios.pro.restore"), systemImage: "arrow.clockwise")
                    .foregroundStyle(.primary)
            }
            .accessibilityIdentifier("settings.restore")
        }
    }

    private func widgetsSection(report: UsageReport) -> some View {
        Section(L10n.tr("ios.settings.section.widgets")) {
            Button {
                // 「小组件排列」是 Pro 功能：未解锁时从当前 sheet 内弹付费墙。
                if pro.gate(.widgetOrder) {
                    showsWidgetLayout = true
                }
            } label: {
                HStack {
                    Label(L10n.tr("ios.widget_layout.menu"), systemImage: "widget.small")
                    Spacer(minLength: 8)
                    if pro.isLocked(.widgetOrder) {
                        Image(systemName: "lock.fill")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .accessibilityHidden(true)
                    }
                    Image(systemName: "chevron.right")
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(.tertiary)
                        .accessibilityHidden(true)
                }
                .foregroundStyle(.primary)
            }
            .accessibilityIdentifier("settings.widgetLayout")
        }
    }

    private var macSection: some View {
        Section(L10n.tr("ios.settings.section.mac")) {
            if let deviceName = store.deviceName, !deviceName.isEmpty {
                LabeledContent(L10n.tr("ios.settings.device"), value: deviceName)
            }
            if let report = loadedReport {
                LabeledContent(L10n.tr("ios.settings.last_updated"), value: Fmt.timestamp(report.generatedAt))
                    .monospacedDigit()
            }
            if !store.isSampleMode, let code = store.accountCode, !code.isEmpty {
                LabeledContent {
                    Text(code)
                        .font(.body.monospaced())
                        .foregroundStyle(.secondary)
                } label: {
                    Text(L10n.tr("ios.settings.icloud_account"))
                }
            }
            SendToMacShareLink {
                Label(L10n.tr("ios.empty.send_to_mac"), systemImage: "square.and.arrow.up")
            }
            if store.isSampleMode {
                Button(role: .destructive) {
                    dismiss()
                    Task { await store.exitSampleMode() }
                } label: {
                    Label(L10n.tr("ios.settings.exit_sample"), systemImage: "arrow.uturn.backward")
                }
            }
        }
    }

    private var languageSection: some View {
        Section(L10n.tr("settings.section.language")) {
            Picker(L10n.tr("settings.language"), selection: $language) {
                ForEach(AppLanguage.allCases) { item in
                    Text(item.displayName).tag(item.rawValue)
                }
            }
            .pickerStyle(.navigationLink)
            .accessibilityIdentifier("settings.language")
        }
    }

    private var projectsSection: some View {
        Section(L10n.tr("settings.section.projects")) {
            Text(L10n.tr("settings.hidden_projects_count", hiddenCount))
                .monospacedDigit()
                .foregroundStyle(.secondary)
            Button(L10n.tr("settings.unhide_all")) {
                hiddenRaw = ""
            }
            .disabled(hiddenCount == 0)
        }
    }

    private var aboutSection: some View {
        Section(L10n.tr("ios.settings.section.about")) {
            LabeledContent(L10n.tr("ios.settings.version"), value: versionText)
                .monospacedDigit()
            Link(L10n.tr("ios.pro.privacy"), destination: ProEntitlement.privacyPolicyURL)
            Link(L10n.tr("ios.pro.terms"), destination: ProEntitlement.termsURL)
            Link(L10n.tr("ios.support.review"), destination: SupportLinks.review)
            Link(L10n.tr("ios.support.star"), destination: KanjoLinks.sourceCode)
            Link(L10n.tr("ios.settings.support"), destination: KanjoLinks.support)
            Link(L10n.tr("ios.settings.source_code"), destination: KanjoLinks.sourceCode)
        }
    }
}
