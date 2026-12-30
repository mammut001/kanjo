import KanjoCore
import StoreKit
import SwiftUI
import UIKit

struct OverviewView: View {
    let report: UsageReport
    var deviceName: String? = nil
    var accountCode: String? = nil
    var store: SnapshotStore? = nil
    @State private var range: TimeRange = .all
    @State private var showsCostNote = false
    @State private var showsHidden = false
    @State private var shareItem: ShareItem?
    #if DEBUG
    @State private var showsRecap = false
    #endif
    @AppStorage(SettingsKeys.hiddenProjects, store: AppDefaults.store) private var hiddenRaw = ""
    @AppStorage(SettingsKeys.pinnedProjects, store: AppDefaults.store) private var pinnedRaw = ""
    @AppStorage(SubscriptionBookStorage.key, store: AppDefaults.store) private var subscriptionBookRaw = ""
    @AppStorage(SubscriptionBookStorage.sampleKey, store: AppDefaults.store) private var sampleSubscriptionBookRaw = ""

    private static let projectPreviewCount = 3

    private var currency: String { report.currency }

    private var resolved: (range: TimeRange, spec: RangeSpec) { resolvedRange(range, in: report) }

    private var spec: RangeSpec { resolved.spec }

    private var filtered: FilteredReport {
        RangeEngine.filtered(report, range: spec, fallbackAgentFor: Self.fallbackAgent)
    }

    static func fallbackAgent(_ project: Project) -> String {
        dominantAgent(project.byAgent)?.agent ?? project.byAgent.first?.agent ?? "unknown"
    }

    var body: some View {
        let result = filtered
        let todayUnknown = TodayStatus.isUnknown(range: resolved.range, report: report)
        let lists = ProjectPrefs.arrange(result.projects.filter(\.hasUsage), id: { $0.project.name },
                                         pinned: ProjectPrefs.parse(pinnedRaw),
                                         hidden: ProjectPrefs.parse(hiddenRaw))
        let projects = lists.visible
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 22) {
                if store?.isSampleMode == true {
                    SampleBanner(store: store)
                }
                if store?.refreshFailed == true {
                    Text(L10n.tr("menu.refresh_failed_banner"))
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                header(result, todayUnknown: todayUnknown)
                highlightsCard
                if !todayUnknown {
                    projectsSection(projects, hidden: lists.hidden)
                    modelsSection(result)
                }
                entriesCard
                if !todayUnknown {
                    bucketsSection(result)
                    if resolved.range == .all {
                        reconciliationSection
                    }
                }
                VStack(spacing: 4) {
                    SupportLinks()
                    RepositoryLink()
                }
                footer
            }
            .padding(.horizontal, 16)
            .padding(.top, 12)
            .padding(.bottom, 24)
        }
        .background(Tide.canvas)
        .sheet(item: $shareItem) { item in
            SharePreviewView(image: item.image)
        }
        .task(id: subscriptionBookRaw + report.generatedAt + L10n.currentLanguage) {
            // 每次打开都重新安排续费通知：日期往后滚，Mac 上的套餐也可能变了。
            guard store?.isSampleMode != true else { return }
            SubscriptionReminderScheduler.shared.sync(report: report, book: SubscriptionBook.parse(subscriptionBookRaw))
        }
        #if DEBUG
        .navigationDestination(isPresented: $showsRecap) {
            RecapView(report: report, isSample: store?.isSampleMode == true)
        }
        .onAppear {
            if CommandLine.arguments.contains("-startRecap") { showsRecap = true }
        }
        #endif
    }

    /// 总花费。水位是固定的：总花费没有上限，水只是装饰。
    private func header(_ result: FilteredReport, todayUnknown: Bool) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 8) {
                RangeSegmentedPicker(selection: $range, report: report)
                Spacer(minLength: 0)
                if let note = report.costNoteDisplayText {
                    headerButton("info.circle", label: note) { showsCostNote = true }
                        .alert(L10n.tr("overview.total_cost"), isPresented: $showsCostNote) {
                            Button(L10n.tr("common.done"), role: .cancel) {}
                        } message: {
                            Text(note)
                        }
                }
                if !todayUnknown {
                    headerButton("square.and.arrow.up", label: L10n.tr("menu.copy_usage_image")) {
                        // 分享卡片是 Pro 功能：未解锁时弹付费墙。
                        guard ProStore.shared.gate(.shareCard) else { return }
                        shareItem = renderShareImage().map(ShareItem.init)
                    }
                }
            }
            .padding(.bottom, 6)
            VStack(alignment: .leading, spacing: 2) {
                Text(L10n.tr("overview.total_cost"))
                    .font(.subheadline.weight(.medium))
                    .foregroundStyle(Tide.secondary)
                Text(todayUnknown ? "—" : Fmt.money(result.cost, currency: currency))
                    .font(.system(size: 46, weight: .bold, design: .rounded))
                    .monospacedDigit()
                    .lineLimit(1)
                    .minimumScaleFactor(0.5)
            }
            .accessibilityElement(children: .combine)
            if todayUnknown {
                Text(TodayStatus.noUpdateMessage(for: report))
                    .font(.footnote)
                    .foregroundStyle(Tide.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            } else if result.firstActive == nil {
                Text(L10n.tr("overview.no_usage"))
                    .font(.footnote)
                    .foregroundStyle(Tide.secondary)
            } else {
                AdaptiveStack(spacing: 20, stackedSpacing: 8) {
                    if result.sessions > 0 {
                        stat(L10n.tr("ios.receipt.sessions"), "\(result.sessions)")
                    }
                    stat(L10n.tr("ios.receipt.tokens"), Fmt.tokens(result.tokens))
                    if result.credits > 0 {
                        stat(L10n.tr("ios.receipt.credits"), Fmt.credits(result.credits))
                    }
                }
                .padding(.top, 8)
                Text(Self.dateRange(result.firstActive, result.lastActive))
                    .font(.caption)
                    .foregroundStyle(Tide.secondary)
                    .monospacedDigit()
            }
            RangeCaptionText(range: resolved.range, report: report)
        }
        .tideHero(level: 0.42)
    }

    private func stat(_ label: String, _ value: String) -> some View {
        VStack(alignment: .leading, spacing: 1) {
            Text(label)
                .font(.caption)
                .foregroundStyle(Tide.secondary)
            Text(value)
                .font(.body.weight(.semibold))
                .monospacedDigit()
        }
        .lineLimit(1)
        .accessibilityElement(children: .combine)
    }

    private func headerButton(_ symbol: String, label: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.body)
                .frame(minWidth: 40, minHeight: 40)
                .background(Tide.card.opacity(0.85),
                            in: RoundedRectangle(cornerRadius: Tide.controlRadius, style: .continuous))
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(label)
    }

    /// 总数下面的两张色块：年度账单、订阅。
    private var highlightsCard: some View {
        let isSample = store?.isSampleMode == true
        return HStack(spacing: 10) {
            NavigationLink {
                RecapView(report: report, isSample: isSample)
            } label: {
                entryTile(symbol: "gift", title: L10n.tr("ios.recap.title"), detail: L10n.tr("ios.recap.entry_detail"),
                          tone: .quota, level: 0.3)
            }
            .buttonStyle(.plain)
            .accessibilityIdentifier("overview.recap")
            // 没有同步到套餐也留着入口：可以在手机上自己添加。
            NavigationLink {
                SubscriptionsView(report: report, isSample: isSample)
            } label: {
                entryTile(symbol: "creditcard", title: L10n.tr("settings.section.subscriptions"),
                          detail: subscriptionsPerMonth(isSample: isSample), tone: .plan, level: 0.5)
            }
            .buttonStyle(.plain)
            .accessibilityIdentifier("overview.subscriptionValue")
        }
        .fixedSize(horizontal: false, vertical: true)
    }

    /// 几种币种就写几笔，不换算。
    private func subscriptionsPerMonth(isSample: Bool) -> String? {
        let book = SubscriptionBook.parse(isSample ? sampleSubscriptionBookRaw : subscriptionBookRaw)
        let lines = SubscriptionLedger.lines(report: report, book: book)
        let totals = SubscriptionLedger.totals(lines, report: report)
        guard !totals.currencies.isEmpty else { return nil }
        return totals.currencies.map { SubscriptionLedger.money($0.monthly, currency: $0.currency) }
            .joined(separator: " + ") + L10n.tr("fmt.per_month_suffix")
    }

    private func entryTile(symbol: String, title: String, detail: String?, tone: TideTone, level: Double) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Image(systemName: symbol)
                .font(.title3.weight(.semibold))
                .foregroundStyle(tone.accent)
                .padding(.bottom, 4)
                .accessibilityHidden(true)
            Text(title)
                .font(.body.weight(.semibold))
                .lineLimit(2)
                .multilineTextAlignment(.leading)
                .minimumScaleFactor(0.8)
            if let detail {
                Text(detail)
                    .font(.footnote.weight(.medium))
                    .foregroundStyle(Tide.secondary)
                    .monospacedDigit()
                    .lineLimit(2)
                    .multilineTextAlignment(.leading)
                    .minimumScaleFactor(0.7)
            }
        }
        .padding(16)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .background { TideWash(tone: tone, level: level) }
        .clipShape(RoundedRectangle(cornerRadius: Tide.cardRadius, style: .continuous))
        .contentShape(Rectangle())
    }

    /// 二级入口卡片：Agents。
    private var entriesCard: some View {
        VStack(spacing: 0) {
            NavigationLink {
                AgentsView(report: report, range: range)
            } label: {
                entryRow(symbol: "person.2", title: L10n.tr("ios.agents"), trailing: nil)
            }
            .buttonStyle(.plain)
            .accessibilityIdentifier("overview.agents")
        }
        .kanjoCard()
    }

    private func entryRow(symbol: String, title: String, trailing: AnyView?) -> some View {
        HStack(spacing: 12) {
            SymbolTile(symbol: symbol, tint: Tide.accent)
            Text(title)
                .font(.subheadline.weight(.semibold))
                .lineLimit(1)
                .minimumScaleFactor(0.8)
            Spacer(minLength: 8)
            if let trailing { trailing }
            Image(systemName: "chevron.right")
                .font(.caption.weight(.semibold))
                .foregroundStyle(.tertiary)
                .accessibilityHidden(true)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
        .contentShape(Rectangle())
    }

    static func dateRange(_ first: String?, _ last: String?) -> String {
        guard let first else { return "—" }
        guard let last, last != first else { return Fmt.day(first) }
        return "\(Fmt.day(first)) – \(Fmt.day(last))"
    }

    private func projectsSection(_ projects: [FilteredProject], hidden: [FilteredProject]) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                SectionHeader(title: L10n.tr("ios.projects"))
                if projects.count > Self.projectPreviewCount {
                    NavigationLink {
                        AllProjectsView(projects: projects, report: report, range: range)
                    } label: {
                        Text(L10n.tr("ios.all_projects"))
                            .font(.footnote)
                            .frame(minHeight: 44)
                            .contentShape(Rectangle())
                    }
                    .accessibilityIdentifier("overview.allProjects")
                }
            }
            if projects.contains(where: { $0.cost > 0 }) {
                ProjectMosaic(projects: projects, report: report, range: range, currency: currency)
            }
            VStack(spacing: 0) {
                if projects.isEmpty {
                    Text(L10n.tr("overview.projects.empty"))
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(14)
                }
                ForEach(Array(projects.prefix(Self.projectPreviewCount).enumerated()), id: \.element.id) { index, item in
                    if index > 0 {
                        Divider().padding(.leading, 14)
                    }
                    NavigationLink {
                        ProjectDetailView(project: item.project, report: report, range: range)
                    } label: {
                        ProjectRowView(project: item.projected, currency: currency,
                                       isPinned: ProjectPrefs.parse(pinnedRaw).contains(item.project.name))
                    }
                    .buttonStyle(.plain)
                    .contextMenu { projectMenu(item) }
                }
                if !hidden.isEmpty {
                    Divider().padding(.leading, 14)
                    hiddenFooter(hidden)
                }
            }
            .kanjoCard()
        }
    }

    /// 手机快照的 project id 是按导出顺序生成的（project-1…N），顺序一变就变，
    /// 所以置顶 / 隐藏按项目名记；开了「隐藏项目名」时名字同样是序号，一样不稳定。
    @ViewBuilder
    private func projectMenu(_ item: FilteredProject) -> some View {
        let name = item.project.name
        Button(ProjectPrefs.parse(pinnedRaw).contains(name)
               ? L10n.tr("overview.action.unpin")
               : L10n.tr("overview.action.pin")) {
            pinnedRaw = ProjectPrefs.toggle(name, in: pinnedRaw)
        }
        Button(L10n.tr("overview.action.hide"), role: .destructive) {
            hiddenRaw = ProjectPrefs.serialize(ProjectPrefs.parse(hiddenRaw).union([name]))
        }
    }

    @ViewBuilder
    private func hiddenFooter(_ hidden: [FilteredProject]) -> some View {
        let cost = hidden.reduce(0) { $0 + $1.cost }
        VStack(spacing: 0) {
            Button {
                withAnimation(.easeOut(duration: 0.15)) { showsHidden.toggle() }
            } label: {
                HStack(spacing: 6) {
                    Text(L10n.tr("overview.hidden_footer", hidden.count, Fmt.money(cost, currency: currency)))
                        .monospacedDigit()
                    Image(systemName: showsHidden ? "chevron.up" : "chevron.down")
                        .font(.caption2.weight(.semibold))
                    Spacer(minLength: 0)
                }
                .font(.footnote)
                .foregroundStyle(.secondary)
                .padding(.horizontal, 14)
                .padding(.vertical, 11)
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            if showsHidden {
                ForEach(hidden) { item in
                    Divider().padding(.leading, 14)
                    HStack(spacing: 8) {
                        Text(item.project.name)
                            .font(.subheadline)
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                        Spacer(minLength: 8)
                        Text(Fmt.money(item.cost, currency: currency))
                            .font(.subheadline)
                            .foregroundStyle(.secondary)
                            .monospacedDigit()
                        Button {
                            hiddenRaw = ProjectPrefs.serialize(ProjectPrefs.parse(hiddenRaw)
                                .subtracting([item.project.name]))
                        } label: {
                            Image(systemName: "eye")
                                .frame(minWidth: 44, minHeight: 44)
                        }
                        .buttonStyle(.plain)
                        .foregroundStyle(.secondary)
                        .accessibilityLabel(L10n.tr("overview.action.unhide"))
                    }
                    .padding(.leading, 14)
                    .padding(.trailing, 4)
                }
            }
        }
    }

    /// 「不在任何项目里」：只列真的有数据的桶，每行一行，不再带整段解释
    /// （解释在点进去的详情页顶部）。三个桶都是空的就整块不显示。
    @ViewBuilder
    private func bucketsSection(_ result: FilteredReport) -> some View {
        let parseFailed = report.buckets.parseFailed.sessions
        let showUnattributed = Self.hasData(result.unattributed)
        let showExcluded = Self.hasData(result.excluded)
        if showUnattributed || showExcluded || parseFailed > 0 {
            VStack(alignment: .leading, spacing: 8) {
                SectionHeader(title: L10n.tr("overview.section.not_in_project"))
                VStack(spacing: 0) {
                    if showUnattributed {
                        bucketRow(title: L10n.tr("overview.unattributed"),
                                  desc: L10n.tr("overview.unattributed_desc"),
                                  bucket: result.unattributed,
                                  kind: .unattributed)
                    }
                    if showExcluded {
                        if showUnattributed { Divider().padding(.leading, 14) }
                        bucketRow(title: L10n.tr("overview.excluded"),
                                  desc: L10n.tr("overview.excluded_desc"),
                                  bucket: result.excluded,
                                  kind: .excluded)
                    }
                    if parseFailed > 0 {
                        if showUnattributed || showExcluded { Divider().padding(.leading, 14) }
                        ValueRow(spacing: 8) {
                            Text(L10n.tr("overview.parse_failed"))
                                .font(.subheadline.weight(.medium))
                        } value: {
                            Text(L10n.tr("overview.count.session.plural", parseFailed))
                                .font(.subheadline)
                                .foregroundStyle(.secondary)
                                .monospacedDigit()
                        }
                        .padding(.horizontal, 14)
                        .padding(.vertical, 8)
                        .frame(minHeight: 48)
                        .accessibilityElement(children: .combine)
                        .accessibilityHint(L10n.tr("overview.parse_failed_desc"))
                    }
                }
                .kanjoCard()
            }
        }
    }

    private static func hasData(_ bucket: FilteredBucket) -> Bool {
        bucket.cost > 0 || bucket.tokens > 0 || !bucket.sessionsDetail.isEmpty
    }

    @ViewBuilder
    private func bucketRow(title: String, desc: String, bucket: FilteredBucket, kind: BucketKind) -> some View {
        let row = ValueRow(spacing: 8) {
            VStack(alignment: .leading, spacing: 4) {
                Text(title)
                    .font(.subheadline.weight(.medium))
                    .fixedSize(horizontal: false, vertical: true)
                Text(L10n.tr("overview.tokens_count", Fmt.tokens(bucket.tokens)))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }
        } value: {
            Text(Fmt.money(bucket.cost, currency: currency))
                .font(.subheadline.weight(.medium))
                .monospacedDigit()
            if !bucket.sessionsDetail.isEmpty {
                Image(systemName: "chevron.right")
                    .font(.caption2.weight(.semibold))
                    .foregroundStyle(.tertiary)
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
        .frame(minHeight: 48)
        .contentShape(Rectangle())
        .accessibilityElement(children: .combine)
        .accessibilityHint(desc)

        if bucket.sessionsDetail.isEmpty {
            row
        } else {
            NavigationLink {
                BucketDetailView(kind: kind, report: report, range: range)
            } label: {
                row
            }
            .buttonStyle(.plain)
        }
    }

    private var reconciliationSection: some View {
        let rec = Reconciliation(report: report)
        let cur = report.currency
        let diffCost = rec.cost.ok ? "" : L10n.tr("reconcile.diff", signedMoney(rec.cost.diff, cur))
        let diffTokens = rec.tokens.ok ? "" : L10n.tr("reconcile.diff", "\(Int(rec.tokens.diff))")
        let diffSessions = rec.sessions.ok ? "" : L10n.tr("reconcile.diff", "\(Int(rec.sessions.diff))")
        let lines = [
            (rec.cost.ok, L10n.tr("reconcile.cost_line", Fmt.money(rec.cost.reported, currency: cur),
                                  Fmt.money(rec.projectsCost, currency: cur),
                                  Fmt.money(rec.unattributedCost, currency: cur),
                                  Fmt.money(rec.excludedCost, currency: cur),
                                  Fmt.money(rec.cost.summed, currency: cur)) + diffCost),
            (rec.tokens.ok, L10n.tr("reconcile.tokens_line", Fmt.tokens(Int(rec.tokens.reported)),
                                    Fmt.tokens(Int(rec.tokens.summed))) + diffTokens),
            (rec.sessions.ok, L10n.tr("reconcile.sessions_line", "\(Int(rec.sessions.reported))",
                                      "\(Int(rec.sessions.summed))") + diffSessions),
        ]
        return Group {
            if rec.ok {
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    Image(systemName: "checkmark.circle.fill")
                    Text(L10n.tr("overview.reconciled", Fmt.money(rec.cost.reported, currency: cur)))
                        .fixedSize(horizontal: false, vertical: true)
                }
                .font(.caption)
                .foregroundStyle(IOSPalette.good)
                .monospacedDigit()
                .frame(maxWidth: .infinity, alignment: .leading)
            } else {
                VStack(alignment: .leading, spacing: 6) {
                    Label(L10n.tr("overview.reconcile_failed"),
                          systemImage: "exclamationmark.triangle.fill")
                        .font(.footnote.weight(.semibold))
                        .foregroundStyle(IOSPalette.bad)
                    ForEach(Array(lines.enumerated()), id: \.offset) { _, line in
                        Text(line.1)
                            .font(.caption)
                            .foregroundStyle(line.0 ? Color.secondary : IOSPalette.bad)
                            .monospacedDigit()
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                .padding(14)
                .kanjoCard()
            }
        }
    }

    private func signedMoney(_ v: Double, _ cur: String) -> String {
        (v > 0 ? "+" : "") + Fmt.money(v, currency: cur)
    }

    @MainActor
    private func renderShareImage() -> UIImage? {
        // ShareSummary 按 project id 过滤隐藏项，而手机快照的 id 是序号，这里换算成当前的 id。
        let hiddenNames = ProjectPrefs.parse(hiddenRaw)
        let hiddenIDs = Set(report.projects.filter { hiddenNames.contains($0.name) }.map(\.id))
        let summary = ShareSummary.build(report: report, rangeRaw: range.rawValue, hiddenProjects: hiddenIDs)
        let renderer = ImageRenderer(content: ShareCardView(summary: summary))
        renderer.scale = 3
        return renderer.uiImage
    }

    private func modelsSection(_ result: FilteredReport) -> some View {
        let models = ModelAggregation.aggregate(in: result)
        let shown = Array(models.prefix(3))
        let peak = shown.map(\.cost).max() ?? 0
        return VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .firstTextBaseline) {
                SectionHeader(title: L10n.tr("overview.section.by_model"))
                NavigationLink {
                    ByModelView(report: report, range: range)
                } label: {
                    Text(L10n.tr("ios.all_models"))
                        .font(.footnote)
                        .frame(minHeight: 44)
                        .contentShape(Rectangle())
                }
            }
            VStack(spacing: 0) {
                if shown.isEmpty {
                    Text(L10n.tr("overview.models.no_usage_range"))
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(14)
                }
                ForEach(Array(shown.enumerated()), id: \.element.id) { index, model in
                    if index > 0 {
                        Divider().padding(.leading, 14)
                    }
                    ModelRowView(model: model, currency: currency, share: peak > 0 ? model.cost / peak : nil)
                }
            }
            .kanjoCard()
        }
    }

    private var footer: some View {
        Text(footerText)
            .font(.caption2)
            .foregroundStyle(.tertiary)
            .frame(maxWidth: .infinity, alignment: .center)
            .padding(.top, 4)
    }

    private var footerText: String {
        let updated = Fmt.timestamp(report.generatedAt)
        var text = L10n.tr("ios.updated", updated)
        if let deviceName, !deviceName.isEmpty {
            text = L10n.tr("ios.updated_device", updated, deviceName)
        }
        if let accountCode {
            text += " · " + L10n.tr("sync.account_code", accountCode)
        }
        return text
    }
}

struct AllProjectsView: View {
    let projects: [FilteredProject]
    let report: UsageReport
    let range: TimeRange
    var title: String? = nil
    @State private var query = ""
    @AppStorage(SettingsKeys.hiddenProjects, store: AppDefaults.store) private var hiddenRaw = ""
    @AppStorage(SettingsKeys.pinnedProjects, store: AppDefaults.store) private var pinnedRaw = ""

    var body: some View {
        let pinnedSet = ProjectPrefs.parse(pinnedRaw)
        let hiddenSet = ProjectPrefs.parse(hiddenRaw)
        let arranged = ProjectPrefs.arrange(projects, id: { $0.project.name },
                                            pinned: pinnedSet, hidden: hiddenSet).visible
        let search = query.trimmingCharacters(in: .whitespacesAndNewlines)
        let visible = search.isEmpty ? arranged : arranged.filter {
            $0.project.name.localizedStandardContains(search)
        }
        List(visible) { item in
            Group {
            let name = item.project.name
            NavigationLink {
                ProjectDetailView(project: item.project, report: report, range: range)
            } label: {
                ProjectRowView(project: item.projected, currency: report.currency,
                               isPinned: pinnedSet.contains(name), showsChevron: false)
            }
            .listRowInsets(EdgeInsets())
            .contextMenu {
                Button(pinnedSet.contains(name)
                       ? L10n.tr("overview.action.unpin")
                       : L10n.tr("overview.action.pin")) {
                    pinnedRaw = ProjectPrefs.toggle(name, in: pinnedRaw)
                }
                Button(L10n.tr("overview.action.hide"), role: .destructive) {
                    hiddenRaw = ProjectPrefs.serialize(hiddenSet.union([name]))
                }
            }
            }
            .listRowBackground(Tide.card)
        }
        .scrollContentBackground(.hidden)
        .background(Tide.canvas)
        .overlay {
            if visible.isEmpty {
                ContentUnavailableView.search(text: search)
            }
        }
        .listStyle(.insetGrouped)
        .searchable(text: $query, placement: .navigationBarDrawer(displayMode: .always))
        .navigationTitle(title ?? L10n.tr("ios.all_projects"))
        .navigationBarTitleDisplayMode(.inline)
    }
}

struct SubscriptionValueSection: View {
    let report: UsageReport
    @State private var isExpanded = false
    @AppStorage(SettingsKeys.subscriptionOrder, store: AppDefaults.store) private var subscriptionOrderRaw = ""

    var body: some View {
        let defaultRows = SubscriptionValue.rows(of: report)
        let order = SubscriptionOrder.parse(subscriptionOrderRaw)
        let orderedRows = SubscriptionOrder.apply(order: order, to: defaultRows)
        let visibleRows = SubscriptionOrder.visible(orderedRows, expanded: isExpanded, limit: 3)
        let timezone = RangeEngine.timezone(of: report)

        VStack(alignment: .leading, spacing: 8) {
            VStack(spacing: 0) {
                ForEach(Array(visibleRows.enumerated()), id: \.element.id) { index, row in
                    if index > 0 {
                        Divider().padding(.horizontal, 14)
                    }
                    VStack(alignment: .leading, spacing: 9) {
                        HStack(spacing: 7) {
                            BrandMarkView(id: row.agent, size: 16)
                            Text(row.planLabel)
                                .font(.subheadline.weight(.semibold))
                                .lineLimit(1)
                            Spacer(minLength: 8)
                            Text(Fmt.money(row.usage, currency: report.currency))
                                .font(.subheadline.weight(.medium))
                                .monospacedDigit()
                        }
                        HStack(spacing: 4) {
                            Text(Fmt.perMonth(row.monthlyPriceUsd, currency: report.currency))
                            Text("·")
                            Text(Fmt.multiple(row.multiplier))
                            if row.extraUsageEnabled {
                                Text("·")
                                Text(L10n.tr("overview.extra_usage_on"))
                                    .foregroundStyle(IOSPalette.quotaWarn)
                            }
                            Spacer(minLength: 0)
                        }
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .monospacedDigit()

                        let quota = SubscriptionValue.quotaRows(report.quotaWindows?[row.agent], timezone: timezone)
                        if quota.isEmpty {
                            Text(L10n.tr("ios.quota_no_data"))
                                .font(.caption)
                                .foregroundStyle(.tertiary)
                        } else {
                            VStack(alignment: .leading, spacing: 8) {
                                ForEach(quota) { item in
                                    QuotaBarRow(row: item)
                                }
                            }
                        }
                    }
                    .padding(14)
                }

                if orderedRows.count > 3 {
                    Divider().padding(.horizontal, 14)
                    Button {
                        withAnimation(.easeOut(duration: 0.15)) {
                            isExpanded.toggle()
                        }
                    } label: {
                        HStack(spacing: 4) {
                            Text(isExpanded
                                ? L10n.tr("overview.subscription_value.show_less")
                                : L10n.tr("overview.subscription_value.show_more", orderedRows.count - 3))
                                .font(.footnote)
                                .foregroundStyle(Tide.accent)
                            Spacer()
                        }
                        .padding(.horizontal, 14)
                        .padding(.vertical, 11)
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                }
            }
            .kanjoCard()
            Text(L10n.tr("overview.subscription_value.explanation"))
                .font(.caption2)
                .foregroundStyle(.tertiary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }
}

enum BucketKind {
    case unattributed, excluded
}

/// 未归属 / 排除桶：桶没有 by_day，范围下按会话的 started 过滤。
struct BucketDetailView: View {
    let kind: BucketKind
    let report: UsageReport
    @State private var range: TimeRange

    init(kind: BucketKind, report: UsageReport, range: TimeRange) {
        self.kind = kind
        self.report = report
        _range = State(initialValue: range)
    }

    private var currency: String { report.currency }

    var body: some View {
        let resolved = resolvedRange(range, in: report)
        let todayUnknown = TodayStatus.isUnknown(range: resolved.range, report: report)
        let raw = kind == .unattributed ? report.buckets.unattributed : report.buckets.excluded
        let bucket = RangeEngine.filter(raw, range: resolved.spec)
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 22) {
                header(bucket, range: resolved.range, todayUnknown: todayUnknown)
                if !todayUnknown {
                    VStack(alignment: .leading, spacing: 8) {
                        SectionHeader(title: L10n.tr("project.section.sessions", bucket.sessionsDetail.count))
                        SessionListView(sessions: bucket.sessionsDetail, currency: currency)
                            .kanjoCard()
                    }
                }
            }
            .padding(.horizontal, 16)
            .padding(.top, 12)
            .padding(.bottom, 24)
        }
        .background(Tide.canvas)
        .navigationTitle(kind == .unattributed ? L10n.tr("overview.unattributed") : L10n.tr("overview.excluded"))
        .navigationBarTitleDisplayMode(.inline)
    }

    private func header(_ bucket: FilteredBucket, range: TimeRange, todayUnknown: Bool) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            RangeSegmentedPicker(selection: $range, report: report)
            Text(todayUnknown ? "—" : Fmt.money(bucket.cost, currency: currency))
                .font(.system(size: 46, weight: .semibold, design: .rounded))
                .monospacedDigit()
                .lineLimit(1)
                .minimumScaleFactor(0.55)
            if todayUnknown {
                Text(TodayStatus.noUpdateMessage(for: report))
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
                    .fixedSize(horizontal: false, vertical: true)
            } else if bucket.credits > 0 {
                Text(L10n.tr("overview.credits_count", Fmt.credits(bucket.credits)))
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }
            Text(AttributionInfo.explanation(kind == .unattributed ? "none" : "excluded",
                                             threshold: report.config.dominantThreshold))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            RangeCaptionText(range: range, report: report)
        }
        .tideHero(level: 0.42)
    }
}

struct ShareItem: Identifiable {
    let id = UUID()
    let image: UIImage
}

/// 「给个好评」和「给个 Star」。只是打开链接，不弹窗、不拦功能。
struct SupportLinks: View {
    static let review = URL(string: "https://apps.apple.com/app/id6845208563?action=write-review")!

    var body: some View {
        HStack(spacing: 10) {
            link("star.bubble", "ios.support.review", Self.review)
                .accessibilityIdentifier("support.review")
            link("star", "ios.support.star", KanjoLinks.sourceCode)
                .accessibilityIdentifier("support.star")
        }
    }

    private func link(_ symbol: String, _ key: String, _ url: URL) -> some View {
        Link(destination: url) {
            Label(L10n.tr(key), systemImage: symbol)
                .font(.footnote.weight(.semibold))
                .lineLimit(1)
                .minimumScaleFactor(0.7)
                .padding(.horizontal, 10)
                .frame(maxWidth: .infinity, minHeight: 44)
                .background(Tide.card, in: RoundedRectangle(cornerRadius: Tide.controlRadius, style: .continuous))
        }
    }
}

/// 分享完一次图之后请系统弹评分框。同一个版本只请求一次；弹不弹最终由系统决定。
/// 苹果要求用系统的评分框，不能自己画。
enum ReviewPrompt {
    @MainActor
    static func ask(_ requestReview: RequestReviewAction) {
        let key = "ios.review.askedVersion"
        let version = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? ""
        guard AppDefaults.store.string(forKey: key) != version else { return }
        AppDefaults.store.set(version, forKey: key)
        requestReview()
    }
}

/// 可点的仓库链接。
struct RepositoryLink: View {
    var body: some View {
        Link(destination: URL(string: "https://github.com/mammut001/kanjo")!) {
            Text(verbatim: "github.com/mammut001/kanjo")
                .font(.caption)
                .underline()
                .frame(minHeight: 44)
                .contentShape(Rectangle())
        }
        .accessibilityIdentifier("repository.link")
    }
}

/// 分享前先看一眼图片；点右上角才弹系统分享面板。
struct SharePreviewView: View {
    let image: UIImage

    @Environment(\.dismiss) private var dismiss
    @Environment(\.requestReview) private var requestReview
    @State private var shareItem: ShareItem?

    var body: some View {
        NavigationStack {
            ScrollView {
                Image(uiImage: image)
                    .resizable()
                    .scaledToFit()
                    .clipShape(RoundedRectangle(cornerRadius: 16, style: .continuous))
                    .padding(16)
                    .accessibilityIdentifier("share.preview")
            }
            .background(Tide.canvas)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .topBarLeading) {
                    Button(L10n.tr("common.done")) { dismiss() }
                }
                ToolbarItem(placement: .topBarTrailing) {
                    Button {
                        shareItem = ShareItem(image: image)
                    } label: {
                        Image(systemName: "square.and.arrow.up")
                    }
                    .accessibilityLabel(L10n.tr("ios.recap.share"))
                    .accessibilityIdentifier("share.preview.send")
                }
            }
            .sheet(item: $shareItem, onDismiss: { ReviewPrompt.ask(requestReview) }) { item in
                ShareSheet(items: [item.image])
            }
        }
    }
}

struct ShareSheet: UIViewControllerRepresentable {
    let items: [Any]

    func makeUIViewController(context: Context) -> UIActivityViewController {
        UIActivityViewController(activityItems: items, applicationActivities: nil)
    }

    func updateUIViewController(_ uiViewController: UIActivityViewController, context: Context) {}
}

/// 分享用的用量卡片。数据来自 KanjoCore 的 ShareSummary（和 Mac 同一套口径），
/// 版式按手机竖屏重画：Mac 那版依赖 AppKit 的图标、AgentDetailCard 和马赛克组件。
struct ShareCardView: View {
    let summary: ShareSummary

    private static let shownAgents = 6

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            header
            if !summary.topProjects.isEmpty {
                projects
            }
            if !summary.agentRows.isEmpty {
                agents
            }
            chips
            footer
        }
        .padding(18)
        .frame(width: 360)
        .background(Color(white: 0.11))
        .environment(\.colorScheme, .dark)
    }

    private var header: some View {
        HStack(alignment: .top) {
            VStack(alignment: .leading, spacing: 2) {
                Text(verbatim: "Kanjo")
                    .font(.system(size: 15, weight: .semibold))
                Text(summary.rangeLabel)
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
            }
            Spacer(minLength: 8)
            VStack(alignment: .trailing, spacing: 2) {
                Text(Fmt.money(summary.totals.cost, currency: summary.currency))
                    .font(.system(size: 24, weight: .semibold, design: .rounded))
                    .monospacedDigit()
                Text(L10n.tr("share.tokens_sessions", Fmt.tokens(summary.totals.tokens), summary.totals.sessions))
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
            }
        }
    }

    private var projects: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(L10n.tr("share.top_projects"))
                .font(.system(size: 11, weight: .semibold))
                .foregroundStyle(.secondary)
            ForEach(Array(summary.topProjects.enumerated()), id: \.offset) { _, project in
                HStack(spacing: 8) {
                    Text(project.name)
                        .font(.system(size: 12))
                        .lineLimit(1)
                    Spacer(minLength: 6)
                    Text(Fmt.percent(project.share))
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                        .monospacedDigit()
                    Text(Fmt.money(project.cost, currency: summary.currency))
                        .font(.system(size: 12, design: .rounded))
                        .monospacedDigit()
                }
            }
        }
    }

    private var agents: some View {
        let shown = Array(summary.agentRows.prefix(Self.shownAgents))
        let overflow = max(0, summary.agentRows.count - Self.shownAgents)
        return VStack(alignment: .leading, spacing: 6) {
            Text(L10n.tr("share.agents"))
                .font(.system(size: 11, weight: .semibold))
                .foregroundStyle(.secondary)
            ForEach(shown, id: \.agent) { row in
                HStack(spacing: 6) {
                    Circle()
                        .fill(IOSPalette.agent(row.agent))
                        .frame(width: 6, height: 6)
                    Text(row.label)
                        .font(.system(size: 12))
                        .lineLimit(1)
                    Spacer(minLength: 6)
                    Text(Fmt.tokens(row.tokens))
                        .font(.system(size: 12, design: .rounded))
                        .foregroundStyle(.secondary)
                        .monospacedDigit()
                    Text(Fmt.money(row.cost, currency: summary.currency))
                        .font(.system(size: 12, design: .rounded))
                        .monospacedDigit()
                        .frame(minWidth: 60, alignment: .trailing)
                }
            }
            if overflow > 0 {
                Text(L10n.tr("share.more_agents", overflow))
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
            }
        }
    }

    private var chips: some View {
        let total = summary.totals.input + summary.totals.cacheRead
        let hitRate = total > 0 ? Double(summary.totals.cacheRead) / Double(total) : 0.0
        return HStack(spacing: 18) {
            chip(L10n.tr("share.input"), Fmt.tokens(summary.totals.input))
            chip(L10n.tr("share.output"), Fmt.tokens(summary.totals.output))
            chip(L10n.tr("share.cache_read"), Fmt.tokens(summary.totals.cacheRead))
            chip(L10n.tr("share.cache_hit"), Fmt.percent(hitRate))
        }
    }

    private func chip(_ label: String, _ value: String) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(label)
                .font(.system(size: 10))
                .foregroundStyle(.secondary)
            Text(value)
                .font(.system(size: 13, weight: .semibold, design: .rounded))
                .monospacedDigit()
        }
    }

    private var footer: some View {
        HStack {
            Text(L10n.tr("share.updated_format", Fmt.clock(summary.updated)))
            Spacer()
            Text(verbatim: "github.com/mammut001/kanjo")
                .font(.system(size: 10, design: .rounded))
        }
        .font(.system(size: 10))
        .foregroundStyle(.secondary)
    }
}
