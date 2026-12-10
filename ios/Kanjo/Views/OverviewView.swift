import KanjoCore
import SwiftUI
import UIKit

struct OverviewView: View {
    let report: UsageReport
    var deviceName: String? = nil
    var accountCode: String? = nil
    var store: SnapshotStore? = nil
    @State private var range: TimeRange = .all
    @State private var showsCostNote = false

    private static let projectPreviewCount = 3

    private var currency: String { report.currency }

    private var spec: RangeSpec {
        RangeEngine.spec(range, report: report)
    }

    private var filtered: FilteredReport {
        RangeEngine.filtered(report, range: spec, fallbackAgentFor: Self.fallbackAgent)
    }

    static func fallbackAgent(_ project: Project) -> String {
        dominantAgent(project.byAgent)?.agent ?? project.byAgent.first?.agent ?? "unknown"
    }

    var body: some View {
        let result = filtered
        let projects = result.projects.filter(\.hasUsage)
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
                if !(report.subscriptions ?? [:]).isEmpty {
                    subscriptionLink
                }
                agentsLink
                projectsSection(projects)
                modelsSection(result)
                footer
            }
            .padding(.horizontal, 16)
            .padding(.top, 12)
            .padding(.bottom, 24)
        }
        .background(Color(uiColor: .systemGroupedBackground))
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
            RangeSegmentedPicker(selection: $range)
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
        }
        .padding(16)
        .kanjoCard()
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

    private func projectsSection(_ projects: [FilteredProject]) -> some View {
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
                        ProjectRowView(project: item.projected, currency: currency)
                    }
                    .buttonStyle(.plain)
                }
            }
            .kanjoCard()
        }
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

    var body: some View {
        let search = query.trimmingCharacters(in: .whitespacesAndNewlines)
        let visible = search.isEmpty ? projects : projects.filter {
            $0.project.name.localizedStandardContains(search)
        }
        List(visible) { item in
            NavigationLink {
                ProjectDetailView(project: item.project, report: report, range: range)
            } label: {
                ProjectRowView(project: item.projected, currency: report.currency, showsChevron: false)
            }
            .listRowInsets(EdgeInsets())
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
                            AgentDot(agent: row.agent, size: 8)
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
