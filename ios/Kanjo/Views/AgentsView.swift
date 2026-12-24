import KanjoCore
import SwiftUI
import UIKit

/// 按 agent：每个 agent 的 token / 花费 / credits、额度窗口与订阅倍数；点进去看模型明细与项目流向。
struct AgentsView: View {
    let report: UsageReport
    @State private var range: TimeRange

    init(report: UsageReport, range: TimeRange) {
        self.report = report
        _range = State(initialValue: range)
    }

    private var currency: String { report.currency }

    private var summary: AgentSummaryReport {
        let spec = resolvedRange(range, in: report).spec
        let filtered = RangeEngine.filtered(report, range: spec, fallbackAgentFor: OverviewView.fallbackAgent)
        return AgentSummary.build(report: report, filtered: filtered)
    }

    var body: some View {
        let result = summary
        let todayUnknown = TodayStatus.isUnknown(range: resolvedRange(range, in: report).range, report: report)
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 22) {
                header(result, todayUnknown: todayUnknown)
                if !todayUnknown {
                    if result.rows.isEmpty {
                        Text(L10n.tr("agents.empty"))
                            .font(.footnote)
                            .foregroundStyle(.secondary)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .padding(14)
                            .kanjoCard()
                    } else {
                        VStack(spacing: 0) {
                            ForEach(Array(result.rows.enumerated()), id: \.element.id) { index, row in
                                if index > 0 {
                                    Divider().padding(.horizontal, 14)
                                }
                                NavigationLink {
                                    AgentDetailView(row: row, report: report, range: range)
                                } label: {
                                    AgentRowView(row: row, currency: currency)
                                }
                                .buttonStyle(.plain)
                            }
                        }
                        .kanjoCard()
                    }
                }
            }
            .padding(.horizontal, 16)
            .padding(.top, 12)
            .padding(.bottom, 24)
        }
        .background(Color(uiColor: .systemGroupedBackground))
        .navigationTitle(L10n.tr("ios.agents"))
        .navigationBarTitleDisplayMode(.inline)
    }

    private func header(_ result: AgentSummaryReport, todayUnknown: Bool) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            RangeSegmentedPicker(selection: $range, report: report)
            if todayUnknown {
                Text("—")
                    .font(.system(size: 30, weight: .semibold, design: .rounded))
                    .monospacedDigit()
                Text(TodayStatus.noUpdateMessage(for: report))
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
                    .fixedSize(horizontal: false, vertical: true)
            } else {
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    Text(Fmt.money(result.totalCost, currency: currency))
                        .font(.system(size: 30, weight: .semibold, design: .rounded))
                        .monospacedDigit()
                        .lineLimit(1)
                        .minimumScaleFactor(0.6)
                    Text(L10n.tr("overview.tokens_count", Fmt.tokens(result.totalTokens)))
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .monospacedDigit()
                        .lineLimit(1)
                }
                if result.totalCredits > 0 {
                    Text(L10n.tr("overview.credits_count", Fmt.credits(result.totalCredits)))
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .monospacedDigit()
                }
            }
            RangeCaptionText(range: resolvedRange(range, in: report).range, report: report)
        }
    }
}

private struct AgentRowView: View {
    let row: AgentSummaryRow
    let currency: String

    var body: some View {
        VStack(alignment: .leading, spacing: 9) {
            HStack(spacing: 7) {
                BrandMarkView(id: row.agent, size: 16)
                Text(row.label)
                    .font(.subheadline.weight(.semibold))
                    .lineLimit(1)
                if let sub = row.subscription {
                    Text(sub.planLabel)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
                Spacer(minLength: 8)
                Image(systemName: "chevron.right")
                    .font(.caption2.weight(.semibold))
                    .foregroundStyle(.tertiary)
            }
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                Text(L10n.tr("overview.tokens_count", Fmt.tokens(row.tokens)))
                    .font(.subheadline.weight(.medium))
                    .monospacedDigit()
                Text(Fmt.money(row.cost, currency: currency))
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
                if row.credits > 0 {
                    Text(L10n.tr("overview.credits_count", Fmt.credits(row.credits)))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .monospacedDigit()
                }
                Spacer(minLength: 4)
                if let multiplier = row.multiplier {
                    Text(Fmt.multiple(multiplier))
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(IOSPalette.agent(row.agent))
                        .monospacedDigit()
                }
            }
            if !row.quotaRows.isEmpty {
                VStack(alignment: .leading, spacing: 8) {
                    ForEach(row.quotaRows) { item in
                        QuotaBarRow(row: item, agent: row.agent)
                    }
                }
            }
        }
        .padding(14)
        .contentShape(Rectangle())
    }
}

private struct AgentDetailView: View {
    let row: AgentSummaryRow
    let report: UsageReport
    let range: TimeRange

    private var currency: String { report.currency }

    var body: some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 22) {
                tokensSection
                if !row.models.isEmpty {
                    modelsSection
                }
                if row.perf?.tps != nil || row.perf?.ttftMedian != nil {
                    perfSection
                }
                projectsSection
            }
            .padding(.horizontal, 16)
            .padding(.top, 12)
            .padding(.bottom, 24)
        }
        .background(Color(uiColor: .systemGroupedBackground))
        .navigationTitle(row.label)
        .navigationBarTitleDisplayMode(.inline)
    }

    private var tokensSection: some View {
        let t = row.tokenBreakdown
        return VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .firstTextBaseline) {
                SectionHeader(title: L10n.tr("agents.detail.tokens"))
                Spacer(minLength: 8)
                Text("\(L10n.tr("agents.detail.cache_hit")) \(row.cacheHitRate.map(Fmt.percent) ?? "—")")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }
            VStack(alignment: .leading, spacing: 10) {
                HStack(spacing: 12) {
                    tokenMetric(L10n.tr("project.token.input"), t.input, IOSPalette.tokenInput)
                    tokenMetric(L10n.tr("project.token.output"), t.output, IOSPalette.tokenOutput)
                    tokenMetric(L10n.tr("project.token.thinking"), t.thinking, nil)
                }
                HStack(spacing: 12) {
                    tokenMetric(L10n.tr("project.token.cache_read"), t.cacheRead, IOSPalette.tokenCacheRead)
                    tokenMetric(L10n.tr("project.token.cache_write"), t.cacheWrite, IOSPalette.tokenCacheWrite)
                    Spacer(minLength: 0)
                }
            }
            .padding(14)
            .kanjoCard()
        }
    }

    private func tokenMetric(_ label: String, _ value: Int, _ color: Color?) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack(spacing: 4) {
                if let color {
                    Circle().fill(color).frame(width: 6, height: 6)
                } else {
                    Circle().strokeBorder(Color.secondary, lineWidth: 1).frame(width: 6, height: 6)
                }
                Text(label)
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
            Text(Fmt.tokens(value))
                .font(.system(size: 14, weight: .medium, design: .rounded).monospacedDigit())
                .lineLimit(1)
                .minimumScaleFactor(0.7)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var modelsSection: some View {
        VStack(alignment: .leading, spacing: 8) {
            SectionHeader(title: L10n.tr("agents.detail.models"))
            VStack(spacing: 0) {
                ForEach(Array(row.models.enumerated()), id: \.element.id) { index, model in
                    if index > 0 {
                        Divider().padding(.leading, 14)
                    }
                    modelRow(model)
                }
            }
            .kanjoCard()
        }
    }

    private func modelRow(_ model: AgentModelRow) -> some View {
        HStack(spacing: 8) {
            Text(model.model)
                .font(.system(.subheadline, design: .monospaced))
                .lineLimit(1)
                .truncationMode(.middle)
            if model.estimated {
                Text(L10n.tr("project.estimated"))
                    .font(.caption2)
                    .foregroundStyle(IOSPalette.quotaWarn)
            }
            Spacer(minLength: 8)
            Text(Fmt.tokens(model.tokens.total))
                .font(.caption)
                .foregroundStyle(.secondary)
                .monospacedDigit()
            if model.credits > 0 {
                Text(L10n.tr("overview.credits_count", Fmt.credits(model.credits)))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }
            Text(Fmt.money(model.cost, currency: currency))
                .font(.subheadline.weight(.medium))
                .monospacedDigit()
                .frame(minWidth: 64, alignment: .trailing)
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 9)
    }

    private var perfSection: some View {
        let perf = row.perf
        let speed = perf?.tps.map { L10n.tr("agents.detail.tok_per_sec", PerfStats.formatSpeedNumber($0)) } ?? "—"
        let ttft = PerfStats.formatTTFT(perf?.ttftMedian)
        return VStack(alignment: .leading, spacing: 8) {
            SectionHeader(title: L10n.tr("agents.detail.performance"))
            HStack(spacing: 16) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(L10n.tr("agents.detail.output_speed"))
                        .font(.caption2)
                        .foregroundStyle(.secondary)
                    Text(speed)
                        .font(.system(size: 15, weight: .medium, design: .rounded).monospacedDigit())
                        .foregroundStyle(perf?.tps == nil ? .tertiary : .primary)
                }
                VStack(alignment: .leading, spacing: 2) {
                    Text(L10n.tr("agents.detail.ttft_median"))
                        .font(.caption2)
                        .foregroundStyle(.secondary)
                    Text(ttft)
                        .font(.system(size: 15, weight: .medium, design: .rounded).monospacedDigit())
                        .foregroundStyle(perf?.ttftMedian == nil ? .tertiary : .primary)
                }
                Spacer(minLength: 0)
            }
            .padding(14)
            .kanjoCard()
        }
    }

    private var projectsSection: some View {
        // 未归属 / 排除的用量不属于任何项目；补一行，让这里的合计等于列表里的金额。
        let inProjects = row.projectShares.reduce(0) { $0 + $1.cost } + (row.othersProjectShare?.cost ?? 0)
        let outside = row.cost - inProjects
        return VStack(alignment: .leading, spacing: 8) {
            SectionHeader(title: L10n.tr("agents.detail.where_money_went"))
            VStack(spacing: 0) {
                if row.projectShares.isEmpty && row.othersProjectShare == nil && outside <= 0.005 {
                    Text(L10n.tr("agents.detail.no_project_cost"))
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(14)
                }
                ForEach(Array(row.projectShares.enumerated()), id: \.element.id) { index, share in
                    if index > 0 {
                        Divider().padding(.leading, 14)
                    }
                    if let project = report.projects.first(where: { $0.id == share.projectId }) {
                        NavigationLink {
                            ProjectDetailView(project: project, report: report, range: range)
                        } label: {
                            shareRow(name: share.projectName, cost: share.cost, share: share.share, navigates: true)
                        }
                        .buttonStyle(.plain)
                    } else {
                        shareRow(name: share.projectName, cost: share.cost, share: share.share, navigates: false)
                    }
                }
                if let others = row.othersProjectShare {
                    if !row.projectShares.isEmpty {
                        Divider().padding(.leading, 14)
                    }
                    shareRow(name: "\(L10n.tr("agents.detail.others")) (\(others.count))",
                             cost: others.cost, share: others.share, navigates: false)
                }
                if outside > 0.005 {
                    if !row.projectShares.isEmpty || row.othersProjectShare != nil {
                        Divider().padding(.leading, 14)
                    }
                    shareRow(name: L10n.tr("overview.section.not_in_project"), cost: outside,
                             share: row.cost > 0 ? outside / row.cost : 0, navigates: false)
                }
            }
            .kanjoCard()
        }
    }

    private func shareRow(name: String, cost: Double, share: Double, navigates: Bool) -> some View {
        HStack(spacing: 8) {
            Text(name)
                .font(.subheadline)
                .lineLimit(1)
            Spacer(minLength: 8)
            Text(Fmt.percent(share))
                .font(.caption)
                .foregroundStyle(.secondary)
                .monospacedDigit()
            Text(Fmt.money(cost, currency: currency))
                .font(.subheadline.weight(.medium))
                .monospacedDigit()
                .frame(minWidth: 64, alignment: .trailing)
            if navigates {
                Image(systemName: "chevron.right")
                    .font(.caption2.weight(.semibold))
                    .foregroundStyle(.tertiary)
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 11)
        .contentShape(Rectangle())
    }
}
