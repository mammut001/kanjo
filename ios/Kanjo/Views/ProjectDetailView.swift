import Charts
import KanjoCore
import SwiftUI
import UIKit

struct ProjectDetailView: View {
    let project: Project
    let report: UsageReport
    @State private var range: TimeRange

    init(project: Project, report: UsageReport, range: TimeRange) {
        self.project = project
        self.report = report
        _range = State(initialValue: range)
    }

    private var currency: String { report.currency }

    var body: some View {
        let resolved = resolvedRange(range, in: report)
        let spec = resolved.spec
        let todayUnknown = TodayStatus.isUnknown(range: resolved.range, report: report)
        let result = RangeEngine.filter(project, range: spec, fallbackAgent: OverviewView.fallbackAgent(project))
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 22) {
                header(result, range: resolved.range, todayUnknown: todayUnknown)
                if !todayUnknown {
                    tokensSection(result)
                    agentsSection(result)
                    modelsSection(ModelAggregation.aggregate(project: result, spec: spec))
                    dayChartSection(result)
                    sessionsSection(result)
                }
            }
            .padding(.horizontal, 16)
            .padding(.top, 12)
            .padding(.bottom, 24)
        }
        .background(ReceiptPalette.desk)
        .navigationTitle("")
        .navigationBarTitleDisplayMode(.inline)
    }

    private func header(_ result: FilteredProject, range: TimeRange, todayUnknown: Bool) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(project.name)
                .font(.title2.weight(.semibold))
                .lineLimit(2)
            RangeSegmentedPicker(selection: $range, report: report)
            HStack(alignment: .bottom, spacing: 12) {
                VStack(alignment: .leading, spacing: 4) {
                    HStack(alignment: .firstTextBaseline, spacing: 4) {
                        Text(todayUnknown ? "—" : Fmt.money(result.cost, currency: currency))
                            .font(.system(size: 46, weight: .semibold, design: .monospaced))
                            .monospacedDigit()
                            .lineLimit(1)
                            .minimumScaleFactor(0.55)
                        if let note = report.costNoteDisplayText {
                            Image(systemName: "info.circle")
                                .font(.caption)
                                .foregroundStyle(.tertiary)
                                .accessibilityLabel(note)
                        }
                    }
                    if !todayUnknown {
                        Text(sessionSummary(result))
                            .font(.footnote)
                            .foregroundStyle(.secondary)
                            .monospacedDigit()
                        if result.credits > 0 {
                            Text(L10n.tr("overview.credits_count", Fmt.credits(result.credits)))
                                .font(.footnote)
                                .foregroundStyle(.secondary)
                                .monospacedDigit()
                        }
                    }
                }
                Spacer(minLength: 8)
                VStack(alignment: .trailing, spacing: 3) {
                    Text(L10n.tr("project.last_8_weeks"))
                        .font(.caption2)
                        .foregroundStyle(.secondary)
                    ProjectHeatStrip(weeks: project.heatWeeks(endingOn: report.heatEndDate, timezone: RangeEngine.timezone(of: report)))
                }
                .padding(.bottom, 4)
            }
            if todayUnknown {
                Text(TodayStatus.noUpdateMessage(for: report))
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
                    .fixedSize(horizontal: false, vertical: true)
            }
            RangeCaptionText(range: range, report: report)
        }
    }

    private func sessionSummary(_ result: FilteredProject) -> String {
        guard result.firstActive != nil || result.sessions > 0 else {
            return L10n.tr("project.no_usage_range")
        }
        if result.sessions == 1 {
            return L10n.tr("overview.count.session.singular", result.sessions)
        }
        return L10n.tr("overview.count.session.plural", result.sessions)
    }

    /// 全量范围显示按类型的拆分；其他范围只有 total（和 Mac 一样给一句说明）。
    private func tokensSection(_ result: FilteredProject) -> some View {
        let isAll = resolvedRange(range, in: report).range == .all
        return VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .firstTextBaseline) {
                SectionHeader(title: L10n.tr("project.section.tokens"))
                Spacer(minLength: 8)
                Text(L10n.tr("project.tokens_total", Fmt.tokens(result.tokens)))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }
            VStack(alignment: .leading, spacing: 12) {
                if isAll {
                    tokenBar(project.tokens)
                    VStack(alignment: .leading, spacing: 10) {
                        HStack(spacing: 12) {
                            tokenMetric(L10n.tr("project.token.input"), project.tokens.input,
                                        IOSPalette.tokenInput)
                            tokenMetric(L10n.tr("project.token.output"), project.tokens.output,
                                        IOSPalette.tokenOutput)
                            tokenMetric(L10n.tr("project.token.thinking"), project.tokens.thinking, nil)
                        }
                        HStack(spacing: 12) {
                            tokenMetric(L10n.tr("project.token.cache_read"), project.tokens.cacheRead,
                                        IOSPalette.tokenCacheRead)
                            tokenMetric(L10n.tr("project.token.cache_write"), project.tokens.cacheWrite,
                                        IOSPalette.tokenCacheWrite)
                            Spacer(minLength: 0)
                        }
                    }
                } else {
                    HStack(alignment: .firstTextBaseline, spacing: 8) {
                        Text(Fmt.tokens(result.tokens))
                            .font(.system(size: 15, weight: .medium, design: .monospaced).monospacedDigit())
                        Text(L10n.tr("project.breakdown_all_only"))
                            .font(.caption2)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
            }
            .padding(14)
            .kanjoCard()
        }
    }

    private func tokenBar(_ tokens: Tokens) -> some View {
        let parts: [(tokens: Int, color: Color)] = [
            (tokens.input, IOSPalette.tokenInput),
            (tokens.output, IOSPalette.tokenOutput),
            (tokens.cacheRead, IOSPalette.tokenCacheRead),
            (tokens.cacheWrite, IOSPalette.tokenCacheWrite),
        ]
        let visible = parts.filter { $0.tokens > 0 }
        return GeometryReader { geo in
            let widths = LayoutMath.segmentWidths(
                available: geo.size.width,
                weights: visible.map { Double($0.tokens) },
                gap: 1,
                minWidth: 2
            )
            HStack(spacing: 1) {
                ForEach(Array(visible.enumerated()), id: \.offset) { index, part in
                    Rectangle()
                        .fill(part.color)
                        .frame(width: widths[index])
                }
            }
            .clipShape(Capsule())
        }
        .frame(height: 4)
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
                .font(.system(size: 14, weight: .medium, design: .monospaced).monospacedDigit())
                .lineLimit(1)
                .minimumScaleFactor(0.7)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func agentsSection(_ result: FilteredProject) -> some View {
        let maxCost = result.byAgent.map(\.cost).max() ?? 0
        let shares = SubscriptionValue.shares(project: project.id, report: report)
        return VStack(alignment: .leading, spacing: 8) {
            SectionHeader(title: L10n.tr("project.section.by_agent"))
            VStack(alignment: .leading, spacing: 14) {
                if result.byAgent.isEmpty {
                    Text(L10n.tr("project.no_usage_range"))
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                }
                ForEach(result.byAgent) { agent in
                    VStack(alignment: .leading, spacing: 5) {
                        HStack(spacing: 6) {
                            BrandMarkView(id: agent.agent, size: 15)
                            Text(agent.label)
                                .font(.subheadline)
                                .lineLimit(1)
                                .layoutPriority(3)
                            Spacer(minLength: 6)
                            Text(agentDetail(agent, result: result))
                                .font(.caption2)
                                .foregroundStyle(.secondary)
                                .monospacedDigit()
                                .lineLimit(1)
                                .minimumScaleFactor(0.75)
                                .layoutPriority(1)
                            Text(Fmt.money(agent.cost, currency: currency))
                                .font(.subheadline.weight(.medium))
                                .monospacedDigit()
                                .lineLimit(1)
                                .layoutPriority(2)
                        }
                        GeometryReader { geo in
                            ZStack(alignment: .leading) {
                                Capsule().fill(Color.primary.opacity(0.06))
                                Capsule()
                                    .fill(IOSPalette.agent(agent.agent))
                                    .frame(width: LayoutMath.barWidth(
                                        available: geo.size.width,
                                        fraction: maxCost > 0 ? agent.cost / maxCost : 0
                                    ))
                            }
                        }
                        .frame(height: 8)
                    }
                }
                if !shares.isEmpty {
                    VStack(alignment: .leading, spacing: 3) {
                        ForEach(shares) { share in
                            Text(L10n.tr("project.cycle_share", Self.shareText(share.share), share.planLabel))
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
                    .padding(.top, 1)
                }
            }
            .padding(14)
            .kanjoCard()
        }
    }

    private func agentDetail(_ agent: AgentCost, result: FilteredProject) -> String {
        let percent = Fmt.percent(result.cost > 0 ? agent.cost / result.cost : 0)
        let base: String
        if agent.sessions > 0 {
            base = L10n.tr("project.agent_detail", agent.sessions, Fmt.tokens(agent.tokens.total), percent)
        } else {
            base = L10n.tr("project.agent_detail_no_sessions", Fmt.tokens(agent.tokens.total), percent)
        }
        guard agent.credits > 0 else { return base }
        return base + " · " + L10n.tr("overview.credits_count", Fmt.credits(agent.credits))
    }

    private static func shareText(_ share: Double) -> String {
        share == 0 ? "0%" : Fmt.percent(share)
    }

    private func modelsSection(_ models: [ModelCost]) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .firstTextBaseline) {
                SectionHeader(title: L10n.tr("project.section.by_model"))
                Text(resolvedRange(range, in: report).range.longLabel)
                    .font(.caption2)
                    .foregroundStyle(.tertiary)
            }
            VStack(spacing: 0) {
                if models.isEmpty {
                    Text(L10n.tr("overview.models.no_usage_range"))
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(14)
                }
                ForEach(Array(models.enumerated()), id: \.element.id) { index, model in
                    if index > 0 {
                        Divider().padding(.leading, 14)
                    }
                    ModelRowView(model: model, currency: currency)
                }
            }
            .kanjoCard()
        }
    }

    /// 横轴范围：前后各留一天，只有一天数据时也有刻度（和 Mac 一致）。
    private func dayDomain(_ points: [DayPoint]) -> ClosedRange<Date> {
        let calendar = Calendar.current
        let first = points.first?.date ?? Date(), last = points.last?.date ?? first
        let lower = calendar.date(byAdding: .day, value: -1, to: first) ?? first
        return lower...max(lower, calendar.date(byAdding: .day, value: 2, to: last) ?? last)
    }

    private func dayChartSection(_ result: FilteredProject) -> some View {
        let points = result.byDay.compactMap { day -> DayPoint? in
            guard let date = ReportDates.parseDay(day.day) else { return nil }
            return DayPoint(id: day.day, date: date, cost: day.cost)
        }
        let domain = dayDomain(points)
        let span = domain.upperBound.timeIntervalSince(domain.lowerBound)
        let step = max(1, Int((span / 86_400 / 4).rounded(.up)))
        return VStack(alignment: .leading, spacing: 8) {
            SectionHeader(title: L10n.tr("project.section.by_day"))
            VStack {
                if points.isEmpty {
                    Text(L10n.tr("chart.no_data"))
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                } else {
                    Chart(points) { point in
                        BarMark(
                            x: .value(L10n.tr("chart.day"), point.date, unit: .day),
                            y: .value(L10n.tr("chart.cost"), point.cost)
                        )
                        .foregroundStyle(IOSPalette.agent(dominantKey(result)))
                        .cornerRadius(2)
                    }
                    .chartXScale(domain: domain)
                    .chartXAxis {
                        // 自动刻度在只有几天时会落在小时上，同一天的日期重复出现；这里按天算，最多四段。
                        AxisMarks(values: .stride(by: .day, count: step)) { value in
                            AxisGridLine()
                            AxisTick()
                            if let date = value.as(Date.self),
                               domain.upperBound.timeIntervalSince(date) > span * 0.2 {
                                AxisValueLabel(anchor: .topLeading) {
                                    // 固定尺寸：不然标签限在两个刻度之间，德语会截成「24. Au…」。
                                    // 用现成的字符串：Text(date, format:) 会改用系统语言。
                                    Text(date.formatted(.dateTime.month(.abbreviated).day()
                                        .locale(Locale(identifier: L10n.currentLanguage))))
                                        .fixedSize()
                                }
                            }
                        }
                    }
                    .chartYAxis {
                        AxisMarks(position: .leading)
                    }
                    // 坐标轴上的字再大就互相重叠了。
                    .dynamicTypeSize(...DynamicTypeSize.xLarge)
                    .frame(height: 180)
                }
            }
            .padding(14)
            .kanjoCard()
        }
    }

    private func sessionsSection(_ result: FilteredProject) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            SectionHeader(title: L10n.tr("project.section.sessions", result.sessionsDetail.count))
            SessionListView(sessions: result.sessionsDetail, currency: currency)
                .kanjoCard()
        }
    }

    private func dominantKey(_ result: FilteredProject) -> String {
        dominantAgent(result.byAgent)?.agent ?? result.byAgent.first?.agent ?? "unknown"
    }
}

private struct DayPoint: Identifiable {
    let id: String
    let date: Date
    let cost: Double
}
