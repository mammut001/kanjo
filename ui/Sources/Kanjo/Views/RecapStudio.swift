import AppKit
import KanjoCore
import SwiftUI
import UniformTypeIdentifiers

/// 做年度账单的窗口：左边选，右边就是导出的那张图。
struct RecapStudio: View {
    static let size = CGSize(width: 860, height: 720)

    @EnvironmentObject private var store: ReportStore
    @AppStorage(SettingsKeys.appLanguage, store: AppDefaults.store) private var appLanguage = AppLanguage.system.rawValue
    @AppStorage(SettingsKeys.appAppearance, store: AppDefaults.store) private var appAppearance = AppAppearance.defaultValue.rawValue
    @AppStorage(SettingsKeys.hiddenProjects, store: AppDefaults.store) private var hiddenRaw = ""
    @AppStorage(SettingsKeys.recapStyle, store: AppDefaults.store) private var styleRaw = RecapStyle.dark.rawValue
    @AppStorage(SettingsKeys.recapTopCount, store: AppDefaults.store) private var topCount = RecapOptions.defaultTopCount
    @AppStorage(SettingsKeys.recapMaskNames, store: AppDefaults.store) private var maskNames = false
    @AppStorage(SettingsKeys.recapExcluded, store: AppDefaults.store) private var excludedRaw = ""
    @AppStorage(SettingsKeys.recapIncludedHidden, store: AppDefaults.store) private var includedHiddenRaw = ""
    @AppStorage(SettingsKeys.recapExcludeUnassigned, store: AppDefaults.store) private var excludeUnassigned = false
    @AppStorage(SettingsKeys.lastCustomRange, store: AppDefaults.store) private var lastCustomRaw = ""

    /// 选中的年份；nil = 自选日期。
    @State private var year: Int?
    @State private var custom: CustomRange?
    @State private var result = Output()
    @State private var copied = false

    private struct Output {
        var image: NSImage?
        var candidates: [RecapCandidate] = []
        var unassigned = 0
        var isReady = false
    }

    private struct Request: Equatable {
        var generatedAt: String
        var options: RecapOptions
        var style: RecapStyle
        var language: String
    }

    private var style: RecapStyle { RecapStyle(rawValue: styleRaw) ?? .dark }
    private var hidden: Set<String> { ProjectPrefs.parse(hiddenRaw) }
    private var selection: RecapSelection {
        RecapSelection(excluded: ProjectPrefs.parse(excludedRaw), includedHidden: ProjectPrefs.parse(includedHiddenRaw))
    }

    var body: some View {
        Group {
            if let report = store.report {
                content(report)
            } else {
                ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        .frame(width: Self.size.width, height: Self.size.height)
        .preferredColorScheme(AppearanceController.colorScheme(for: AppAppearance.resolve(appAppearance)))
    }

    private func content(_ report: UsageReport) -> some View {
        let options = self.options(report)
        let request = Request(generatedAt: report.generatedAt, options: options, style: style,
                              language: L10n.effectiveLanguage(for: appLanguage))
        return HStack(spacing: 0) {
            controls(report, options: options)
                .padding(18)
                .frame(width: 330)
                .frame(maxHeight: .infinity, alignment: .top)
            Divider()
            preview
        }
        .task(id: request) { await refresh(report, request: request) }
    }

    private func options(_ report: UsageReport) -> RecapOptions {
        let excluded = selection.effectiveExcluded(hidden: hidden)
        if let custom {
            return RecapOptions(range: custom, excluded: excluded, includeUnassigned: !excludeUnassigned,
                                topCount: topCount, maskNames: maskNames)
        }
        return RecapOptions(year: year ?? UsageRecap.defaultYear(report: report), excluded: excluded,
                            includeUnassigned: !excludeUnassigned, topCount: topCount, maskNames: maskNames)
    }

    private func refresh(_ report: UsageReport, request: Request) async {
        let computed = await Task.detached(priority: .userInitiated) {
            (UsageRecap.build(report: report, options: request.options),
             UsageRecap.candidates(report: report, range: request.options.range),
             UsageRecap.unassignedTokens(report: report, range: request.options.range))
        }.value
        guard !Task.isCancelled else { return }
        result = Output(image: computed.0.flatMap { RecapImage.render(recap: $0, style: request.style) },
                        candidates: computed.1, unassigned: computed.2, isReady: true)
        copied = false
    }

    // MARK: - 左边

    private func controls(_ report: UsageReport, options: RecapOptions) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            section(L10n.tr("recap.style")) {
                Picker("", selection: $styleRaw) {
                    ForEach(RecapStyle.allCases) { Text($0.label).tag($0.rawValue) }
                }
                .pickerStyle(.segmented).labelsHidden()
            }
            section(L10n.tr("recap.period")) {
                Picker("", selection: periodBinding(report)) {
                    ForEach(UsageRecap.years(report: report), id: \.self) { Text(verbatim: String($0)).tag(Int?.some($0)) }
                    Text(L10n.tr("timerange.custom")).tag(Int?.none)
                }
                .labelsHidden()
                if let custom {
                    CustomRangeFields(range: custom, timezone: RangeEngine.timezone(of: report)) { new in
                        self.custom = new
                        lastCustomRaw = new.raw
                    }
                }
            }
            section(L10n.tr("recap.projects")) {
                Text(L10n.tr("recap.projects_help"))
                    .font(.system(size: 11)).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                projectList(options)
            }
            Stepper(L10n.tr("recap.top_count", options.topCount), value: $topCount, in: RecapOptions.topCountRange)
            Toggle(L10n.tr("recap.mask"), isOn: $maskNames)
            HStack {
                Button(copied ? L10n.tr("recap.copied") : L10n.tr("recap.copy")) {
                    guard let image = result.image else { return }
                    ShareImageExporter.copyToPasteboard(image: image)
                    copied = true
                }
                .buttonStyle(.borderedProminent)
                Button(L10n.tr("recap.save")) { save(options) }
            }
            .disabled(result.image == nil)
        }
        .font(.system(size: 12))
    }

    private func section<Content: View>(_ title: String, @ViewBuilder content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title).font(.system(size: 12, weight: .semibold))
            content()
        }
    }

    private func projectList(_ options: RecapOptions) -> some View {
        ScrollView {
            LazyVStack(spacing: 0) {
                ForEach(result.candidates) { p in
                    row(p.name, tokens: p.tokens, isOn: Binding(
                        get: { !options.excluded.contains(p.id) },
                        set: { setIncluded(p.id, $0) }))
                }
                if result.unassigned > 0 {
                    row(L10n.tr("recap.unassigned"), tokens: result.unassigned,
                        isOn: Binding(get: { !excludeUnassigned }, set: { excludeUnassigned = !$0 }))
                }
            }
            .padding(.vertical, 4)
        }
        .frame(maxHeight: .infinity)
        .background(RoundedRectangle(cornerRadius: 8).fill(AgentPalette.groupFill))
    }

    private func row(_ name: String, tokens: Int, isOn: Binding<Bool>) -> some View {
        Toggle(isOn: isOn) {
            HStack(spacing: 8) {
                Text(name).lineLimit(1).truncationMode(.middle)
                Spacer(minLength: 4)
                Text(Fmt.tokens(tokens)).foregroundStyle(.secondary).monospacedDigit().fixedSize()
            }
        }
        .toggleStyle(.checkbox)
        .padding(.horizontal, 10).padding(.vertical, 4)
    }

    private func periodBinding(_ report: UsageReport) -> Binding<Int?> {
        Binding(
            get: { custom == nil ? (year ?? UsageRecap.defaultYear(report: report)) : nil },
            set: { newValue in
                year = newValue
                custom = newValue == nil ? CustomRange(raw: lastCustomRaw) ?? CustomRange.recentMonth(of: report) : nil
            })
    }

    private func setIncluded(_ id: String, _ included: Bool) {
        var s = selection
        s.set(id, included: included, hidden: hidden)
        excludedRaw = ProjectPrefs.serialize(s.excluded)
        includedHiddenRaw = ProjectPrefs.serialize(s.includedHidden)
    }

    private func save(_ options: RecapOptions) {
        guard let image = result.image, let png = ShareImageExporter.pngData(image) else { return }
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.png]
        panel.nameFieldStringValue = "kanjo-\(options.year.map(String.init) ?? "\(options.range.first)-\(options.range.last)").png"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            try png.write(to: url, options: .atomic)
        } catch {
            NSAlert(error: error).runModal()
        }
    }

    // MARK: - 右边

    private var preview: some View {
        ScrollView {
            if let image = result.image {
                Image(nsImage: image)
                    .resizable().scaledToFit()
                    .clipShape(RoundedRectangle(cornerRadius: 10))
                    .shadow(color: .black.opacity(0.25), radius: 8, y: 2)
                    .padding(22)
            } else if result.isReady {
                Text(L10n.tr("recap.empty")).foregroundStyle(.secondary).padding(.top, 260)
            } else {
                ProgressView().padding(.top, 260)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color.primary.opacity(0.04))
    }
}

@MainActor
final class RecapWindowController {
    static let shared = RecapWindowController()

    private var window: NSWindow?

    private init() {}

    func show(store: ReportStore = .shared) {
        let w = window ?? Self.makeWindow(store: store)
        window = w
        w.title = L10n.tr("recap.window_title")
        w.makeKeyAndOrderFront(nil)
        AppearanceController.applyStored()
        NSApp.activate(ignoringOtherApps: true)
    }

    static func makeWindow(store: ReportStore) -> NSWindow {
        let w = NSWindow(contentViewController: NSHostingController(rootView: RecapStudio().environmentObject(store)))
        w.styleMask = [.titled, .closable, .miniaturizable]
        w.isReleasedWhenClosed = false
        w.setContentSize(NSSize(width: RecapStudio.size.width, height: RecapStudio.size.height))
        w.center()
        return w
    }
}
