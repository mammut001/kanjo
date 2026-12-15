import KanjoCore
import SwiftUI
import UIKit

struct OverviewView: View {
    let report: UsageReport
    var deviceName: String? = nil
    var accountCode: String? = nil
    var store: SnapshotStore? = nil
    var onOpenUsage: (() -> Void)? = nil
    @State private var range: TimeRange = .all
    @State private var showsCostNote = false
    @State private var showsHidden = false
    @State private var showsUsageSheet = false
    @State private var shareItem: ShareItem?
    @AppStorage(SettingsKeys.hiddenProjects, store: AppDefaults.store) private var hiddenRaw = ""
    @AppStorage(SettingsKeys.pinnedProjects, store: AppDefaults.store) private var pinnedRaw = ""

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
        let lists = ProjectPrefs.arrange(result.projects.filter(\.hasUsage), id: { $0.project.name },
                                         pinned: ProjectPrefs.parse(pinnedRaw),
                                         hidden: ProjectPrefs.parse(hiddenRaw))
        let projects = lists.visible
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 22) {
                if store?.isSampleMode == true {
                    sampleBanner
                }
                if store?.refreshFailed == true {
                    Text(L10n.tr("menu.refresh_failed_banner"))
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                header(result, projectCount: projects.count)
                let refNow = AgentSummary.quotaReference(
                    report: report,
                    now: Date(),
                    isSnapshot: store?.isSampleMode == true
                )
                let usageBoard = UsageQuotaBoard.build(report: report, now: refNow)
                if !usageBoard.isEmpty {
                    usageQuotaLink(usageBoard)
                }
                if !(report.subscriptions ?? [:]).isEmpty {
                    subscriptionLink
                }
                agentsLink
                projectsSection(projects, hidden: lists.hidden)
                modelsSection(result)
                bucketsSection(result)
                if resolved.range == .all {
                    reconciliationSection
                }
                footer
            }
            .padding(.horizontal, 16)
            .padding(.top, 12)
            .padding(.bottom, 24)
        }
        .background(Color(uiColor: .systemGroupedBackground))
        .sheet(item: $shareItem) { item in
            ShareSheet(items: [item.image])
        }
        .sheet(isPresented: $showsUsageSheet) {
            UsageQuotaSheetView(report: report, deviceName: deviceName, store: store)
        }
    }

    private var sampleBanner: some View {
        HStack(spacing: 10) {
            Image(systemName: "sparkles")
                .foregroundStyle(Color(red: 0xD9 / 255.0, green: 0x77 / 255.0, blue: 0x57 / 255.0))
            Text(L10n.tr("ios.sample.banner"))
                .font(.footnote)
                .foregroundStyle(.secondary)
                .lineLimit(2)
            Spacer(minLength: 6)
            Button {
                Task { await store?.exitSampleMode() }
            } label: {
                Text(L10n.tr("ios.sample.exit"))
                    .font(.footnote.weight(.semibold))
                    .foregroundStyle(.primary)
                    .padding(.horizontal, 10)
                    .padding(.vertical, 4)
                    .background(Color(uiColor: .tertiarySystemFill), in: Capsule())
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 10)
        .background(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .fill(Color(uiColor: .secondarySystemGroupedBackground))
        )
    }

    private func header(_ result: FilteredReport, projectCount: Int) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            RangeSegmentedPicker(selection: $range, report: report)
            HStack(spacing: 8) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(L10n.tr("overview.total_cost"))
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                    Text(Fmt.money(result.cost, currency: currency))
                        .font(.system(size: 46, weight: .semibold, design: .rounded))
                        .monospacedDigit()
                        .lineLimit(1)
                        .minimumScaleFactor(0.55)
                    if result.credits > 0 {
                        Text(L10n.tr("overview.credits_count", Fmt.credits(result.credits)))
                            .font(.subheadline)
                            .foregroundStyle(.secondary)
                            .monospacedDigit()
                    }
                }
                .accessibilityElement(children: .combine)
                Spacer(minLength: 0)
                Button {
                    shareItem = renderShareImage().map(ShareItem.init)
                } label: {
                    Image(systemName: "square.and.arrow.up")
                        .font(.title3)
                        .foregroundStyle(.secondary)
                        .frame(minWidth: 44, minHeight: 44)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel(L10n.tr("menu.copy_usage_image"))
                if let note = report.costNoteDisplayText {
                    Button {
                        showsCostNote = true
                    } label: {
                        Image(systemName: "info.circle")
                            .font(.title3)
                            .foregroundStyle(.secondary)
                            .frame(minWidth: 44, minHeight: 44)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel(note)
                    .alert(L10n.tr("overview.total_cost"), isPresented: $showsCostNote) {
                        Button(L10n.tr("common.done"), role: .cancel) {}
                    } message: {
                        Text(note)
                    }
                }
            }
            Text(summary(result, projectCount: projectCount))
                .font(.footnote)
                .foregroundStyle(.secondary)
                .monospacedDigit()
                .fixedSize(horizontal: false, vertical: true)
            RangeCaptionText(range: resolved.range, report: report)
        }
        .padding(16)
        .kanjoCard()
    }

    private func usageQuotaLink(_ board: UsageQuotaBoard) -> some View {
        Button {
            if let onOpenUsage {
                onOpenUsage()
            } else {
                showsUsageSheet = true
            }
        } label: {
            VStack(alignment: .leading, spacing: 12) {
                HStack(spacing: 8) {
                    Text(L10n.tr("ios.usage_sheet.overview_link"))
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(.primary)
                    Spacer(minLength: 6)
                    if let first = board.balances.first {
                        HStack(spacing: 4) {
                            BrandMarkView(id: first.provider, size: 12)
                            Text(Fmt.balance(first.balance, currency: first.currency))
                                .font(.caption.weight(.medium))
                                .monospacedDigit()
                        }
                        .foregroundStyle(.secondary)
                        .padding(.horizontal, 7)
                        .padding(.vertical, 3)
                        .background(Capsule().fill(Color.primary.opacity(0.06)))
                    }
                    Image(systemName: "chevron.right")
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(.secondary)
                        .accessibilityHidden(true)
                }

                let cards = Array(board.cards.prefix(4))
                if !cards.isEmpty {
                    LazyVGrid(
                        columns: [GridItem(.flexible(), spacing: 10), GridItem(.flexible(), spacing: 10)],
                        alignment: .leading,
                        spacing: 9
                    ) {
                        ForEach(cards) { card in
                            if let primary = glanceRow(for: card) {
                                VStack(alignment: .leading, spacing: 6) {
                                    HStack(spacing: 6) {
                                        BrandMarkView(id: card.agent, size: 15)
                                        Text(card.title)
                                            .font(.caption.weight(.medium))
                                            .lineLimit(1)
                                        Spacer(minLength: 4)
                                        Text(primary.remainingPercent.map { String(format: "%.0f%%", $0) } ?? "—")
                                            .font(.system(.caption, design: .rounded).weight(.semibold))
                                            .foregroundStyle(primary.level == .critical ? IOSPalette.bad : .secondary)
                                            .monospacedDigit()
                                    }
                                    GeometryReader { geo in
                                        let fraction = (primary.remainingPercent ?? 0) / 100.0
                                        let tint: Color = {
                                            switch primary.level {
                                            case .normal: return IOSPalette.agent(card.agent)
                                            case .warning: return IOSPalette.quotaWarn
                                            case .critical: return IOSPalette.bad
                                            }
                                        }()
                                        ZStack(alignment: .leading) {
                                            Capsule().fill(Color.primary.opacity(0.08))
                                            if let pct = primary.remainingPercent, pct > 0 {
                                                Capsule()
                                                    .fill(tint)
                                                    .frame(width: LayoutMath.barWidth(
                                                        available: geo.size.width,
                                                        fraction: fraction,
                                                        minWidth: 3
                                                    ))
                                            }
                                        }
                                    }
                                    .frame(height: 4)
                                }
                                .padding(.horizontal, 10)
                                .padding(.vertical, 8)
                                .background(
                                    RoundedRectangle(cornerRadius: 10, style: .continuous)
                                        .fill(Color.primary.opacity(0.04))
                                )
                            }
                        }
                    }
                }
            }
            .padding(14)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .kanjoCard()
        .accessibilityIdentifier("overview.usageQuotas")
    }

    private func glanceRow(for card: UsageQuotaCard) -> UsageQuotaBarRow? {
        card.rows.first(where: { $0.id == "weekly" && !$0.isEnded })
            ?? card.rows.first(where: { !$0.isEnded && $0.remainingPercent != nil })
            ?? card.rows.first
    }

    private var agentsLink: some View {
        NavigationLink {
            AgentsView(report: report, range: range)
        } label: {
            HStack(spacing: 12) {
                Image(systemName: "person.2")
                    .accessibilityHidden(true)
                Text(L10n.tr("ios.agents"))
                    .font(.subheadline.weight(.semibold))
                Spacer(minLength: 8)
                Image(systemName: "chevron.right")
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(.secondary)
                    .accessibilityHidden(true)
            }
            .padding(.horizontal, 14)
            .padding(.vertical, 8)
            .frame(minHeight: 44)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .kanjoCard()
        .accessibilityIdentifier("overview.agents")
    }

    private var subscriptionLink: some View {
        NavigationLink {
            ScrollView {
                SubscriptionValueSection(report: report)
                    .padding(16)
            }
            .background(Color(uiColor: .systemGroupedBackground))
            .navigationTitle(L10n.tr("overview.section.subscription_value"))
            .navigationBarTitleDisplayMode(.inline)
        } label: {
            HStack(spacing: 12) {
                Image(systemName: "creditcard")
                    .accessibilityHidden(true)
                Text(L10n.tr("overview.section.subscription_value"))
                    .font(.subheadline.weight(.semibold))
                Spacer(minLength: 8)
                Image(systemName: "chevron.right")
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(.secondary)
                    .accessibilityHidden(true)
            }
            .padding(.horizontal, 14)
            .padding(.vertical, 8)
            .frame(minHeight: 44)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .kanjoCard()
        .accessibilityIdentifier("overview.subscriptionValue")
    }

    private func summary(_ result: FilteredReport, projectCount: Int) -> String {
        guard result.firstActive != nil else { return L10n.tr("overview.no_usage") }
        let projectText = projectCount == 1
            ? L10n.tr("overview.count.project.singular", projectCount)
            : L10n.tr("overview.count.project.plural", projectCount)
        var parts = [
            Self.dateRange(result.firstActive, result.lastActive),
            projectText,
        ]
        if result.sessions > 0 {
            parts.append(result.sessions == 1
                ? L10n.tr("overview.count.session.singular", result.sessions)
                : L10n.tr("overview.count.session.plural", result.sessions))
        }
        parts.append(L10n.tr("overview.tokens_count", Fmt.tokens(result.tokens)))
        return parts.joined(separator: " · ")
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

    private func bucketsSection(_ result: FilteredReport) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            SectionHeader(title: L10n.tr("overview.section.not_in_project"))
            VStack(spacing: 0) {
                bucketRow(title: L10n.tr("overview.unattributed"),
                          desc: L10n.tr("overview.unattributed_desc"),
                          bucket: result.unattributed,
                          kind: .unattributed)
                Divider().padding(.leading, 14)
                bucketRow(title: L10n.tr("overview.excluded"),
                          desc: L10n.tr("overview.excluded_desc"),
                          bucket: result.excluded,
                          kind: .excluded)
                if report.buckets.parseFailed.sessions > 0 {
                    Divider().padding(.leading, 14)
                    HStack(spacing: 8) {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(L10n.tr("overview.parse_failed"))
                                .font(.subheadline.weight(.medium))
                            Text(L10n.tr("overview.parse_failed_desc"))
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                        Spacer(minLength: 8)
                        Text(L10n.tr("overview.count.session.plural", report.buckets.parseFailed.sessions))
                            .font(.subheadline)
                            .foregroundStyle(.secondary)
                            .monospacedDigit()
                    }
                    .padding(14)
                }
            }
            .kanjoCard()
        }
    }

    @ViewBuilder
    private func bucketRow(title: String, desc: String, bucket: FilteredBucket, kind: BucketKind) -> some View {
        let row = HStack(spacing: 8) {
            VStack(alignment: .leading, spacing: 2) {
                Text(title)
                    .font(.subheadline.weight(.medium))
                Text(desc)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 8)
            VStack(alignment: .trailing, spacing: 2) {
                Text(Fmt.money(bucket.cost, currency: currency))
                    .font(.subheadline.weight(.medium))
                    .monospacedDigit()
                Text(L10n.tr("overview.tokens_count", Fmt.tokens(bucket.tokens)))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }
            if !bucket.sessionsDetail.isEmpty {
                Image(systemName: "chevron.right")
                    .font(.caption2.weight(.semibold))
                    .foregroundStyle(.tertiary)
            }
        }
        .padding(14)
        .contentShape(Rectangle())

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
        let shown = Array(models.prefix(5))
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
                    ModelRowView(model: model, currency: currency)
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

private struct AllProjectsView: View {
    let projects: [FilteredProject]
    let report: UsageReport
    let range: TimeRange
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
        .overlay {
            if visible.isEmpty {
                ContentUnavailableView.search(text: search)
            }
        }
        .listStyle(.insetGrouped)
        .searchable(text: $query, placement: .navigationBarDrawer(displayMode: .always))
        .navigationTitle(L10n.tr("ios.all_projects"))
        .navigationBarTitleDisplayMode(.inline)
    }
}

private struct SubscriptionValueSection: View {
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
                                    QuotaBarRow(row: item, agent: row.agent)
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
                                .foregroundStyle(Color.accentColor)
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
        let raw = kind == .unattributed ? report.buckets.unattributed : report.buckets.excluded
        let bucket = RangeEngine.filter(raw, range: resolved.spec)
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 22) {
                header(bucket, range: resolved.range)
                VStack(alignment: .leading, spacing: 8) {
                    SectionHeader(title: L10n.tr("project.section.sessions", bucket.sessionsDetail.count))
                    SessionListView(sessions: bucket.sessionsDetail, currency: currency)
                        .kanjoCard()
                }
            }
            .padding(.horizontal, 16)
            .padding(.top, 12)
            .padding(.bottom, 24)
        }
        .background(Color(uiColor: .systemGroupedBackground))
        .navigationTitle(kind == .unattributed ? L10n.tr("overview.unattributed") : L10n.tr("overview.excluded"))
        .navigationBarTitleDisplayMode(.inline)
    }

    private func header(_ bucket: FilteredBucket, range: TimeRange) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            RangeSegmentedPicker(selection: $range, report: report)
            Text(Fmt.money(bucket.cost, currency: currency))
                .font(.system(size: 46, weight: .semibold, design: .rounded))
                .monospacedDigit()
                .lineLimit(1)
                .minimumScaleFactor(0.55)
            if bucket.credits > 0 {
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
        .padding(16)
        .kanjoCard()
    }
}

struct ShareItem: Identifiable {
    let id = UUID()
    let image: UIImage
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
                        .font(.system(size: 12, design: .monospaced))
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
                        .font(.system(size: 12, design: .monospaced))
                        .foregroundStyle(.secondary)
                        .monospacedDigit()
                    Text(Fmt.money(row.cost, currency: summary.currency))
                        .font(.system(size: 12, design: .monospaced))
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
                .font(.system(size: 13, weight: .semibold, design: .monospaced))
                .monospacedDigit()
        }
    }

    private var footer: some View {
        HStack {
            Text(L10n.tr("share.updated_format", Fmt.clock(summary.updated)))
            Spacer()
            Text(verbatim: "github.com/mammut001/kanjo")
                .font(.system(size: 10, design: .monospaced))
        }
        .font(.system(size: 10))
        .foregroundStyle(.secondary)
    }
}
