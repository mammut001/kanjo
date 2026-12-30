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
                .listRowBackground(Tide.card)
            }
            .scrollContentBackground(.hidden)
            .background(Tide.canvas)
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
        Section {
            VStack(alignment: .leading, spacing: 14) {
                VStack(alignment: .leading, spacing: 4) {
                    Text(L10n.tr("ios.pro.title"))
                        .font(.title2.weight(.bold))
                    Text(L10n.tr("ios.pro.subtitle"))
                        .font(.subheadline)
                        .foregroundStyle(Tide.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                if pro.isPro {
                    Label(L10n.tr("ios.pro.menu.unlocked"), systemImage: "checkmark.seal.fill")
                        .font(.subheadline.weight(.semibold))
                        .accessibilityIdentifier("settings.pro")
                } else {
                    Button {
                        pro.showsPaywall = true
                    } label: {
                        Text(L10n.tr("ios.pro.menu.unlock"))
                            .font(.subheadline.weight(.semibold))
                            .tideButton()
                    }
                    .accessibilityIdentifier("settings.pro")
                }
                Button {
                    // 打开付费墙再恢复，结果（包括「没找到购买」）显示在付费墙里。
                    pro.showsPaywall = true
                    Task { await pro.restore() }
                } label: {
                    Text(L10n.tr("ios.pro.restore"))
                        .font(.subheadline.weight(.semibold))
                        .tideButton(isPrimary: false)
                }
                .accessibilityIdentifier("settings.restore")
            }
            // 一行里有两个按钮：不用默认样式，否则点哪里都会同时触发。
            .buttonStyle(.plain)
            .tideHero(level: 0.5)
            .listRowInsets(EdgeInsets())
            .listRowBackground(Color.clear)
        }
    }

    private func rowLabel(_ title: String, symbol: String, tint: Color) -> some View {
        HStack(spacing: 12) {
            SymbolTile(symbol: symbol, tint: tint, size: 34)
            Text(title)
                .foregroundStyle(Tide.primary)
        }
    }

    private func linkRow(_ title: String, symbol: String, tint: Color, destination: URL) -> some View {
        Link(destination: destination) {
            rowLabel(title, symbol: symbol, tint: tint)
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
                    rowLabel(L10n.tr("ios.widget_layout.menu"), symbol: "widget.small", tint: TideTone.spend.accent)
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
                LabeledContent {
                    Text(deviceName)
                } label: {
                    rowLabel(L10n.tr("ios.settings.device"), symbol: "laptopcomputer", tint: TideTone.quota.accent)
                }
            }
            if let report = loadedReport {
                LabeledContent {
                    Text(Fmt.timestamp(report.generatedAt))
                        .monospacedDigit()
                } label: {
                    rowLabel(L10n.tr("ios.settings.last_updated"), symbol: "clock.fill", tint: TideTone.quota.accent)
                }
            }
            if !store.isSampleMode, let code = store.accountCode, !code.isEmpty {
                LabeledContent {
                    Text(code)
                        .font(.body.monospaced())
                        .foregroundStyle(.secondary)
                } label: {
                    rowLabel(L10n.tr("ios.settings.icloud_account"), symbol: "icloud.fill", tint: TideTone.quota.accent)
                }
            }
            SendToMacShareLink {
                rowLabel(L10n.tr("ios.empty.send_to_mac"), symbol: "square.and.arrow.up", tint: TideTone.quota.accent)
            }
            if store.isSampleMode {
                Button(role: .destructive) {
                    dismiss()
                    Task { await store.exitSampleMode() }
                } label: {
                    rowLabel(L10n.tr("ios.settings.exit_sample"), symbol: "arrow.uturn.backward",
                             tint: TideTone.critical.accent)
                }
            }
        }
    }

    private var languageSection: some View {
        Section(L10n.tr("settings.section.language")) {
            Picker(selection: $language) {
                ForEach(AppLanguage.allCases) { item in
                    Text(item.displayName).tag(item.rawValue)
                }
            } label: {
                rowLabel(L10n.tr("settings.language"), symbol: "globe", tint: TideTone.plan.accent)
            }
            .pickerStyle(.navigationLink)
            .accessibilityIdentifier("settings.language")
        }
    }

    private var projectsSection: some View {
        Section(L10n.tr("settings.section.projects")) {
            rowLabel(L10n.tr("settings.hidden_projects_count", hiddenCount), symbol: "eye.slash.fill",
                     tint: TideTone.warning.accent)
                .monospacedDigit()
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
            linkRow(L10n.tr("ios.pro.privacy"), symbol: "lock.fill", tint: TideTone.plan.accent,
                    destination: ProEntitlement.privacyPolicyURL)
            linkRow(L10n.tr("ios.pro.terms"), symbol: "doc.text.fill", tint: TideTone.plan.accent,
                    destination: ProEntitlement.termsURL)
            linkRow(L10n.tr("ios.support.review"), symbol: "heart.fill", tint: TideTone.critical.accent,
                    destination: SupportLinks.review)
            linkRow(L10n.tr("ios.support.star"), symbol: "star.fill", tint: TideTone.warning.accent,
                    destination: KanjoLinks.sourceCode)
            linkRow(L10n.tr("ios.settings.support"), symbol: "bubble.left.fill", tint: TideTone.quota.accent,
                    destination: KanjoLinks.support)
            linkRow(L10n.tr("ios.settings.source_code"), symbol: "shippingbox.fill", tint: TideTone.spend.accent,
                    destination: KanjoLinks.sourceCode)
        }
    }
}
