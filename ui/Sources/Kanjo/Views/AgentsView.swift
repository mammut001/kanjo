import AppKit
import SwiftUI
import KanjoCore

/// `--route agents:expanded:<agent>`：固定展开指定 agent 的浮层详情卡，供截图检查。
enum AgentsRoute {
    static let expandedPrefix = "agents:expanded:"

    static func cardId(for agent: String) -> String {
        expandedPrefix + agent
    }

    static func expandedAgent(in anchor: String?) -> String? {
        guard let a = anchor, a.hasPrefix(expandedPrefix) else { return nil }
        let agent = String(a.dropFirst(expandedPrefix.count))
        return agent.isEmpty ? nil : agent
    }
}

/// 终端风 Agent 视图：顶部范围选择 + 总计与 token 占比条 + 每个活跃 agent 一行（含分段刻度额度条）。
/// 悬停在行上方/下方浮出详情卡，点击固定，再次点击行/空白处或按 Esc 收起。
struct AgentsView: View {
    let report: UsageReport
    var panelData: PanelData? = nil
    var scrollAnchor: String? = nil
    let onSelectProject: (String) -> Void

    @Environment(\.isSnapshotMode) private var isSnapshotMode
    @AppStorage(SettingsKeys.appLanguage, store: AppDefaults.store) private var appLanguage = AppLanguage.system.rawValue
    @AppStorage(SettingsKeys.timeRange, store: AppDefaults.store) private var rangeRaw = TimeRange.all.rawValue

    @State private var pinnedAgent: String?

    init(
        report: UsageReport,
        panelData: PanelData? = nil,
        scrollAnchor: String? = nil,
        onSelectProject: @escaping (String) -> Void
    ) {
        self.report = report
        self.panelData = panelData
        self.scrollAnchor = scrollAnchor
        self.onSelectProject = onSelectProject
        _pinnedAgent = State(initialValue: AgentsRoute.expandedAgent(in: scrollAnchor))
    }

    private var cur: String { report.currency }

    var body: some View {
        let ctx = RangeContext(report: report, raw: rangeRaw)
        let filtered: FilteredReport = {
            if let pd = panelData, pd.matches(report: report, spec: ctx.spec) {
                return pd.filteredReport
            } else {
                return ctx.filtered()
            }
        }()
        let summary = panelData?.agentSummary ?? AgentSummary.build(report: report, filtered: filtered, quotaNow: effectiveQuotaNow)

        ScrollViewReader { proxy in
            OptionalScrollView {
                VStack(alignment: .leading, spacing: 14) {
                    header(ctx: ctx, summary: summary)

                    if summary.rows.isEmpty {
                        Text(L10n.tr("agents.empty"))
                            .font(.system(size: 11.5))
                            .foregroundStyle(.secondary)
                            .padding(.horizontal, Metrics.listInset)
                            .padding(.vertical, 12)
                    } else {
                        let quotaLabelWidth = sharedQuotaLabelWidth(for: summary.rows)
                        VStack(alignment: .leading, spacing: 0) {
                            ForEach(Array(summary.rows.enumerated()), id: \.element.id) { index, row in
                                if index > 0 {
                                    RowDivider(inset: Metrics.listInset, trailing: Metrics.listInset)
                                }
                                let isPinned = pinnedAgent == row.agent
                                AgentDetailRow(
                                    row: row,
                                    report: report,
                                    rangeRaw: rangeRaw,
                                    currency: cur,
                                    quotaLabelWidth: quotaLabelWidth,
                                    isPinned: isPinned,
                                    onTogglePin: {
                                        withAnimation(.easeOut(duration: 0.16)) {
                                            pinnedAgent = (pinnedAgent == row.agent) ? nil : row.agent
                                        }
                                    },
                                    onDismiss: {
                                        if pinnedAgent == row.agent {
                                            withAnimation(.easeOut(duration: 0.12)) {
                                                pinnedAgent = nil
                                            }
                                        }
                                    },
                                    onSelectProject: onSelectProject
                                )
                                .id(rowAnchor(row.agent))
                            }
                        }
                    }

                    Text(L10n.tr("overview.generated_footer", Fmt.timestamp(report.generatedAt), report.schemaVersion))
                        .font(.system(size: 10))
                        .foregroundStyle(.tertiary)
                        .padding(.horizontal, Metrics.listInset)
                        .padding(.top, 2)
                }
                .padding(.horizontal, Metrics.flatPagePadding)
                .padding(.top, 8)
                .padding(.bottom, 10)
            }
            .onChange(of: scrollAnchor) { newValue in
                if let agent = AgentsRoute.expandedAgent(in: newValue) {
                    pinnedAgent = agent
                }
            }
            .task(id: scrollAnchor) {
                guard let agent = AgentsRoute.expandedAgent(in: scrollAnchor) else { return }
                try? await Task.sleep(nanoseconds: 250_000_000)
                proxy.scrollTo(rowAnchor(agent), anchor: .top)
            }
        }
    }

    private var effectiveQuotaNow: Date {
        AgentSummary.quotaReference(report: report, now: Date(), isSnapshot: isSnapshotMode)
    }

    private func sharedQuotaLabelWidth(for rows: [AgentSummaryRow]) -> CGFloat {
        let titles = rows.flatMap { $0.quotaRows.map(\.title) }
        guard !titles.isEmpty else { return 46 }
        let font = NSFont.systemFont(ofSize: 9.5)
        let maxW = titles.map {
            ceil(($0 as NSString).size(withAttributes: [.font: font]).width)
        }.max() ?? 46
        return max(44, min(102, maxW + 2))
    }

    private func rowAnchor(_ agent: String) -> String {
        "agents:row:\(agent)"
    }

    // MARK: - 顶部汇总与占比条

    private func header(ctx: RangeContext, summary: AgentSummaryReport) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .center, spacing: 6) {
                if let note = report.costNoteDisplayText {
                    Image(systemName: "info.circle")
                        .font(.system(size: 10.5))
                        .foregroundStyle(.secondary)
                        .hoverTip(note)
                }
                Spacer(minLength: 4)
                RangePicker(
                    raw: $rangeRaw,
                    effective: ctx.range,
                    resetAvailable: ctx.resetAvailable,
                    cycleAvailable: ctx.cycleAvailable
                )
            }
            CustomRangeRow(raw: $rangeRaw, report: report)

            ViewThatFits(in: .horizontal) {
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    Text(Fmt.money(summary.totalCost, currency: cur))
                        .font(.system(size: 22, weight: .semibold, design: .rounded).monospacedDigit())
                        .fixedSize(horizontal: true, vertical: false)
                    Text("·")
                        .font(.system(size: 14, weight: .medium))
                        .foregroundStyle(.tertiary)
                    Text(L10n.tr("overview.tokens_count", Fmt.tokens(summary.totalTokens)))
                        .font(.system(size: 13.5, weight: .medium, design: .rounded).monospacedDigit())
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: true, vertical: false)
                    if summary.totalCredits > 0 {
                        Text("·")
                            .font(.system(size: 14, weight: .medium))
                            .foregroundStyle(.tertiary)
                        Text(L10n.tr("overview.credits_count", Fmt.credits(summary.totalCredits)))
                            .font(.system(size: 13.5, weight: .medium, design: .rounded).monospacedDigit())
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: true, vertical: false)
                            .hoverTip(L10n.tr("common.credits_help"))
                    }
                }

                VStack(alignment: .leading, spacing: 2) {
                    Text(Fmt.money(summary.totalCost, currency: cur))
                        .font(.system(size: 22, weight: .semibold, design: .rounded).monospacedDigit())
                        .lineLimit(1)
                        .minimumScaleFactor(0.75)
                    HStack(alignment: .firstTextBaseline, spacing: 5) {
                        Text(L10n.tr("overview.tokens_count", Fmt.tokens(summary.totalTokens)))
                            .font(.system(size: 12.5, weight: .medium, design: .rounded).monospacedDigit())
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                        if summary.totalCredits > 0 {
                            Text("·")
                                .font(.system(size: 12.5, weight: .medium))
                                .foregroundStyle(.tertiary)
                            Text(L10n.tr("overview.credits_count", Fmt.credits(summary.totalCredits)))
                                .font(.system(size: 12.5, weight: .medium, design: .rounded).monospacedDigit())
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                                .hoverTip(L10n.tr("common.credits_help"))
                        }
                    }
                }
            }
            .hoverTip(report.costNoteDisplayText)
            .padding(.trailing, 36)
            .frame(maxWidth: .infinity, alignment: .leading)
            .overlay(alignment: .topTrailing) {
                CustomRangeButton(raw: $rangeRaw, effective: ctx.range, report: report)
            }

            if let caption = ctx.caption {
                RangeCaption(text: caption, help: ctx.captionHelp)
            }

            if !summary.rows.isEmpty {
                VStack(alignment: .leading, spacing: 6) {
                    proportionBar(rows: summary.rows)
                    topLegend(rows: summary.rows)
                }
            }
        }
        .padding(.horizontal, Metrics.listInset)
    }

    private func proportionBar(rows: [AgentSummaryRow]) -> some View {
        GeometryReader { geo in
            let gap: CGFloat = 1.5
            let widths = LayoutMath.segmentWidths(
                available: geo.size.width,
                weights: rows.map(\.share),
                gap: gap,
                minWidth: 2
            )
            HStack(spacing: gap) {
                ForEach(Array(rows.enumerated()), id: \.element.id) { i, row in
                    Rectangle()
                        .fill(AgentPalette.color(for: row.agent))
                        .frame(width: widths[i])
                        .hoverTip("\(row.label) · \(Fmt.tokens(row.tokens)) (\(Fmt.percent(row.share)))")
                }
            }
            .clipShape(RoundedRectangle(cornerRadius: 3.5, style: .continuous))
        }
        .frame(height: 8)
        .accessibilityLabel(L10n.tr("agents.tokens_share_help"))
    }

    private func topLegend(rows: [AgentSummaryRow]) -> some View {
        let maxShown = 4
        let shown = Array(rows.prefix(maxShown))
        let overflow = max(0, rows.count - maxShown)
        return FlowLayout(spacing: 9, lineSpacing: 3) {
            ForEach(shown) { row in
                HStack(spacing: 4) {
                    RoundedRectangle(cornerRadius: 1.5, style: .continuous)
                        .fill(AgentPalette.color(for: row.agent))
                        .frame(width: 6, height: 6)
                    Text("\(row.label) \(Fmt.percent(row.share))")
                        .font(.system(size: 10).monospacedDigit())
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
            }
            if overflow > 0 {
                Text("+\(overflow)")
                    .font(.system(size: 10).monospacedDigit())
                    .foregroundStyle(.tertiary)
            }
        }
    }
}

struct AgentCopyButton: View {
    let report: UsageReport
    let rangeRaw: String
    let agentId: String
    let accentColor: Color
    @State private var copied = false

    var body: some View {
        Button {
            let hiddenRaw = AppDefaults.store.string(forKey: SettingsKeys.hiddenProjects) ?? ""
            let hiddenProjects = ProjectPrefs.parse(hiddenRaw)
            if ShareImage.copy(report: report, rangeRaw: rangeRaw, agentId: agentId, hiddenProjects: hiddenProjects) {
                copied = true
                DispatchQueue.main.asyncAfter(deadline: .now() + 1.6) { copied = false }
            }
        } label: {
            Image(systemName: copied ? "checkmark" : "photo.on.rectangle")
                .font(.system(size: 11))
                .foregroundColor(copied ? accentColor : .secondary)
                .frame(width: 22, height: 22)
                .background(Color.primary.opacity(0.06))
                .clipShape(Circle())
        }
        .buttonStyle(.plain)
        .contentShape(Circle())
        .accessibilityLabel(L10n.tr(copied ? "menu.copied" : "menu.copy_usage_image"))
        .hoverTip(L10n.tr(copied ? "menu.copied" : "menu.copy_usage_image"))
    }
}

// MARK: - 单个 Agent 行 + 浮层详情卡

private struct AgentDetailRow: View {
    let row: AgentSummaryRow
    let report: UsageReport
    let rangeRaw: String
    let currency: String
    let quotaLabelWidth: CGFloat
    let isPinned: Bool
    let onTogglePin: () -> Void
    let onDismiss: () -> Void
    let onSelectProject: (String) -> Void

    private var accentColor: Color { AgentPalette.color(for: row.agent) }

    private var antigravityContentKey: String {
        guard row.agent == "antigravity", let agy = report.antigravityAccounts else { return "" }
        let accountsKey = agy.accounts
            .map { "\($0.email.lowercased()):\($0.savedLogin ? 1 : 0)" }
            .joined(separator: ",")
        return "\(agy.current?.lowercased() ?? "")|\(accountsKey)"
    }

    var body: some View {
        Button(action: onTogglePin) {
            rowHeader
                .padding(.horizontal, Metrics.listInset)
                .padding(.vertical, 8)
                .contentShape(Rectangle())
        }
        .buttonStyle(RowButtonStyle(highlighted: isPinned, cornerRadius: Metrics.rowRadius))
        .hoverCard(
            id: AgentsRoute.cardId(for: row.agent),
            isPinned: isPinned,
            contentKey: "\(report.generatedAt)|\(rangeRaw)|\(currency)|\(row.agent)|\(row.cost)|\(row.tokens)|\(row.credits)|\(row.quotaRows.count)|\(row.models.count)|\(antigravityContentKey)",
            onDismiss: onDismiss
        ) {
            AgentDetailCard(
                row: row,
                report: report,
                rangeRaw: rangeRaw,
                currency: currency,
                onSelectProject: { projectId in
                    onDismiss()
                    onSelectProject(projectId)
                }
            )
        }
    }

    // MARK: Line 1 + Quota tick bars

    private var rowHeader: some View {
        VStack(alignment: .leading, spacing: 5) {
            ViewThatFits(in: .horizontal) {
                // 优先单行展示：色点 + agent 名 + (订阅与月费) ... token + 花费 + 倍数
                HStack(alignment: .firstTextBaseline, spacing: 5) {
                    agentIdentity(inlinePlan: true)
                    Spacer(minLength: 6)
                    metricsCluster
                }
                // 放不下时把订阅名与月费折到第二行小字，保证 token 数、花费、倍数始终完整可见
                VStack(alignment: .leading, spacing: 2) {
                    HStack(alignment: .firstTextBaseline, spacing: 5) {
                        agentIdentity(inlinePlan: false)
                        Spacer(minLength: 6)
                        metricsCluster
                    }
                    if let sub = row.subscription {
                        planCaption(sub)
                            .padding(.leading, 13)
                    }
                }
            }

            if !row.quotaRows.isEmpty {
                VStack(alignment: .leading, spacing: 3.5) {
                    ForEach(row.quotaRows) { q in
                        QuotaTickRow(
                            agent: row.agent,
                            row: q,
                            labelWidth: quotaLabelWidth
                        )
                    }
                }
                .padding(.leading, 12)
            }
        }
        .monospacedDigit()
    }

    @ViewBuilder
    private func agentIdentity(inlinePlan: Bool) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Circle()
                .fill(accentColor)
                .frame(width: 7, height: 7)
                .alignmentGuide(.firstTextBaseline) { $0[.bottom] - 1 }
            Text(row.label)
                .font(.system(size: 12.5, weight: .semibold))
                .lineLimit(1)
                .fixedSize(horizontal: true, vertical: false)
            if inlinePlan, let sub = row.subscription {
                planCaption(sub)
                    .fixedSize(horizontal: true, vertical: false)
            }
        }
    }

    private func planCaption(_ sub: Subscription) -> some View {
        let price = Fmt.perMonth(sub.monthlyPriceUsd, currency: currency)
        let text = sub.monthlyPriceUsd != nil ? "\(sub.planLabel) · \(price)" : sub.planLabel
        return Text(text)
            .font(.system(size: 10))
            .foregroundStyle(.secondary)
            .lineLimit(1)
    }

    private var metricsCluster: some View {
        HStack(alignment: .firstTextBaseline, spacing: 5) {
            Text(Fmt.tokens(row.tokens))
                .font(.system(size: 12, weight: .semibold, design: .rounded))
                .foregroundStyle(.primary)
                .fixedSize(horizontal: true, vertical: false)
            Text(Fmt.money(row.cost, currency: currency))
                .font(.system(size: 11, weight: .medium, design: .rounded))
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: true, vertical: false)
            if row.credits > 0 {
                Text(L10n.tr("overview.credits_count", Fmt.credits(row.credits)))
                    .font(.system(size: 11, weight: .medium, design: .rounded))
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: true, vertical: false)
            }
            if let m = row.multiplier {
                Text(Fmt.multiple(m))
                    .font(.system(size: 11, weight: .semibold, design: .rounded))
                    .foregroundStyle(accentColor)
                    .fixedSize(horizontal: true, vertical: false)
            }
        }
    }
}

struct AgentDetailCard: View {
    let row: AgentSummaryRow
    let report: UsageReport
    let rangeRaw: String
    let currency: String
    let forShare: Bool
    let onSelectProject: (String) -> Void

    init(row: AgentSummaryRow, report: UsageReport, rangeRaw: String, currency: String, forShare: Bool = false, onSelectProject: @escaping (String) -> Void = { _ in }) {
        self.row = row
        self.report = report
        self.rangeRaw = rangeRaw
        self.currency = currency
        self.forShare = forShare
        self.onSelectProject = onSelectProject
    }

    private var accentColor: Color { AgentPalette.color(for: row.agent) }

    private var displayAccountShares: [AntigravityAccountShare] {
        guard !forShare, row.agent == "antigravity" else {
            return row.antigravityAccountShares
        }
        return AntigravityAccountLogic.displayShares(
            shares: row.antigravityAccountShares,
            accounts: report.antigravityAccounts?.accounts
        )
    }

    var body: some View {
        let accountShares = displayAccountShares
        let content = VStack(alignment: .leading, spacing: 9) {
            headerBlock
            tokensBlock
            Divider().opacity(0.45)
            perfBlock
            if !accountShares.isEmpty {
                Divider().opacity(0.45)
                byAccountBlock(shares: accountShares)
            }
            if !row.models.isEmpty {
                Divider().opacity(0.45)
                modelsBlock
            }
            if !row.projectShares.isEmpty {
                Divider().opacity(0.45)
                whereMoneyWentBlock
            }
        }
        .monospacedDigit()

        if forShare {
            content.environment(\.isShareRender, true)
        } else {
            content.hoverCard()
        }
    }

    private var headerBlock: some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            AgentDot(agent: row.agent, size: 7)
                .alignmentGuide(.firstTextBaseline) { $0[.bottom] - 1 }
            Text(row.label)
                .font(.system(size: 12, weight: .semibold))
                .lineLimit(1)
            if let sub = row.subscription {
                Text(sub.planLabel)
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
            Spacer()
            if !forShare {
                AgentCopyButton(report: report, rangeRaw: rangeRaw, agentId: row.agent, accentColor: accentColor)
            }
        }
    }

    private var tokensBlock: some View {
        let t = row.tokenBreakdown
        return VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .firstTextBaseline) {
                SectionTitle(L10n.tr("agents.detail.tokens"))
                Spacer(minLength: 6)
                Text("\(L10n.tr("agents.detail.cache_hit")) \(row.cacheHitRate.map(Fmt.percent) ?? "—")")
                    .font(.system(size: 10, weight: .medium))
                    .foregroundStyle(.secondary)
            }
            tokenCompositionBar(t)
            HStack(spacing: 8) {
                tokenStat(L10n.tr("project.token.input"), t.input, AgentPalette.tokenInput)
                tokenStat(L10n.tr("project.token.output"), t.output, AgentPalette.tokenOutput)
                tokenStat(L10n.tr("project.token.cache_read"), t.cacheRead, AgentPalette.tokenCacheRead)
                tokenStat(L10n.tr("project.token.cache_write"), t.cacheWrite, AgentPalette.tokenCacheWrite)
            }
        }
    }

    private func tokenCompositionBar(_ t: Tokens) -> some View {
        let parts: [(tokens: Int, color: Color)] = [
            (t.input, AgentPalette.tokenInput),
            (t.output, AgentPalette.tokenOutput),
            (t.cacheRead, AgentPalette.tokenCacheRead),
            (t.cacheWrite, AgentPalette.tokenCacheWrite),
        ].filter { $0.tokens > 0 }
        return GeometryReader { geo in
            let widths = LayoutMath.segmentWidths(
                available: geo.size.width,
                weights: parts.map { Double($0.tokens) },
                gap: 1,
                minWidth: 2
            )
            HStack(spacing: 1) {
                ForEach(Array(parts.enumerated()), id: \.offset) { i, p in
                    Rectangle()
                        .fill(p.color)
                        .frame(width: widths[i])
                }
            }
            .clipShape(Capsule())
        }
        .frame(height: 3.5)
    }

    private func tokenStat(_ label: String, _ count: Int, _ color: Color) -> some View {
        VStack(alignment: .leading, spacing: 1) {
            HStack(spacing: 3.5) {
                Circle().fill(color).frame(width: 5, height: 5)
                Text(label)
                    .font(.system(size: 9.5))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
            Text(Fmt.tokens(count))
                .font(.system(size: 11, weight: .medium, design: .rounded))
                .lineLimit(1)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var perfBlock: some View {
        let perf = row.perf
        let speedStr = perf?.tps.map { L10n.tr("agents.detail.tok_per_sec", PerfStats.formatSpeedNumber($0)) } ?? "—"
        let ttftStr = PerfStats.formatTTFT(perf?.ttftMedian)
        let sampleCaption: String = {
            guard let n = perf?.sampleCount, n > 0 else {
                return L10n.tr("agents.detail.no_samples")
            }
            return n == 1
                ? L10n.tr("agents.detail.samples.singular", n)
                : L10n.tr("agents.detail.samples.plural", n)
        }()

        return VStack(alignment: .leading, spacing: 5) {
            HStack(alignment: .firstTextBaseline) {
                SectionTitle(L10n.tr("agents.detail.performance"))
                Spacer(minLength: 6)
                Text(sampleCaption)
                    .font(.system(size: 9.5))
                    .foregroundStyle(.tertiary)
            }
            HStack(spacing: 16) {
                VStack(alignment: .leading, spacing: 1) {
                    Text(L10n.tr("agents.detail.output_speed"))
                        .font(.system(size: 9.5))
                        .foregroundStyle(.secondary)
                    Text(speedStr)
                        .font(.system(size: 11.5, weight: .medium, design: .rounded))
                        .foregroundStyle(perf?.tps == nil ? .tertiary : .primary)
                }
                VStack(alignment: .leading, spacing: 1) {
                    Text(L10n.tr("agents.detail.ttft_median"))
                        .font(.system(size: 9.5))
                        .foregroundStyle(.secondary)
                    Text(ttftStr)
                        .font(.system(size: 11.5, weight: .medium, design: .rounded))
                        .foregroundStyle(perf?.ttftMedian == nil ? .tertiary : .primary)
                }
                Spacer(minLength: 0)
            }
        }
    }

    private func matchedAccount(for share: AntigravityAccountShare) -> AntigravityAccount? {
        guard !forShare,
              let email = share.email?.lowercased(),
              let accounts = report.antigravityAccounts?.accounts else {
            return nil
        }
        return accounts.first { $0.email.lowercased() == email }
    }

    private func byAccountBlock(shares: [AntigravityAccountShare]) -> some View {
        let agy = report.antigravityAccounts
        return VStack(alignment: .leading, spacing: 6) {
            SectionTitle(L10n.tr("agents.detail.by_account"))
            VStack(alignment: .leading, spacing: 6) {
                ForEach(shares) { acc in
                    let isDimmed = acc.tokens == 0 && acc.costUsd == 0
                    let matched = matchedAccount(for: acc)
                    let isCurrent = matched.map {
                        AntigravityAccountLogic.buttonState(for: $0, currentEmail: agy?.current) == .current
                    } ?? false
                    let showActionButton = (matched != nil && !isCurrent)

                    VStack(alignment: .leading, spacing: 2.5) {
                        if showActionButton, let matched {
                            HStack(alignment: .center, spacing: 6) {
                                Text(acc.displayName)
                                    .font(.system(size: 10.5, weight: isDimmed ? .regular : .medium))
                                    .foregroundStyle(isDimmed ? .secondary : .primary)
                                    .lineLimit(1)
                                    .truncationMode(.middle)
                                    .hoverTip(acc.email)
                                    .opacity(isDimmed ? 0.5 : 1.0)
                                Spacer(minLength: 6)
                                AgyAccountActionButton(account: matched, currentEmail: agy?.current)
                                    .fixedSize(horizontal: true, vertical: false)
                            }
                            HStack(alignment: .firstTextBaseline, spacing: 4) {
                                Spacer(minLength: 0)
                                accountShareNumbers(acc, isDimmed: isDimmed)
                            }
                        } else {
                            HStack(alignment: .firstTextBaseline, spacing: 4) {
                                Text(acc.displayName)
                                    .font(.system(size: 10.5, weight: isDimmed ? .regular : .medium))
                                    .foregroundStyle(isDimmed ? .secondary : .primary)
                                    .lineLimit(1)
                                    .truncationMode(.middle)
                                    .hoverTip(acc.email)
                                    .opacity(isDimmed ? 0.5 : 1.0)
                                if isCurrent {
                                    Text(L10n.tr("overview.agy.current_badge"))
                                        .font(.system(size: 9.5, weight: .semibold))
                                        .foregroundStyle(accentColor)
                                        .fixedSize(horizontal: true, vertical: false)
                                }
                                Spacer(minLength: 6)
                                accountShareNumbers(acc, isDimmed: isDimmed)
                            }
                        }
                        QuotaBar(fraction: acc.share, color: accentColor, height: 3)
                            .opacity(isDimmed ? 0.5 : 1.0)
                    }
                }
            }
            if !forShare, row.agent == "antigravity", let accounts = agy?.accounts, !accounts.isEmpty {
                AgySwitchFeedbackBlock(accounts: accounts)
            }
        }
    }

    private func accountShareNumbers(_ acc: AntigravityAccountShare, isDimmed: Bool) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 4) {
            Text(Fmt.tokens(acc.tokens))
                .font(.system(size: 10.5, weight: .medium, design: .rounded))
                .foregroundStyle(isDimmed ? .tertiary : .primary)
                .fixedSize(horizontal: true, vertical: false)
            Text("·")
                .font(.system(size: 9.5))
                .foregroundStyle(.tertiary)
            Text(Fmt.percent(acc.share))
                .font(.system(size: 10.5, weight: .semibold, design: .rounded))
                .foregroundStyle(isDimmed ? AnyShapeStyle(.tertiary) : AnyShapeStyle(accentColor))
                .fixedSize(horizontal: true, vertical: false)
            Text("·")
                .font(.system(size: 9.5))
                .foregroundStyle(.tertiary)
            Text(Fmt.money(acc.costUsd, currency: currency))
                .font(.system(size: 10.5, weight: .medium, design: .rounded))
                .foregroundStyle(isDimmed ? .tertiary : .secondary)
                .fixedSize(horizontal: true, vertical: false)
        }
        .opacity(isDimmed ? 0.5 : 1.0)
    }

    private var modelsBlock: some View {
        let hasCredits = row.models.contains { $0.credits > 0 }
        return VStack(alignment: .leading, spacing: 5) {
            SectionTitle(L10n.tr("agents.detail.models"))
            Grid(alignment: .leading, horizontalSpacing: 4.5, verticalSpacing: 4) {
                GridRow {
                    Text(L10n.tr("project.model")).frame(maxWidth: .infinity, alignment: .leading)
                    Text(L10n.tr("project.section.tokens")).gridColumnAlignment(.trailing)
                    Text(L10n.tr("agents.detail.models.hit")).gridColumnAlignment(.trailing)
                    Text(L10n.tr("agents.detail.models.speed")).gridColumnAlignment(.trailing)
                    Text(L10n.tr("project.cost")).gridColumnAlignment(.trailing)
                    if hasCredits { Text(L10n.tr("project.credits")).gridColumnAlignment(.trailing) }
                }
                .font(.system(size: 9.5))
                .foregroundStyle(.tertiary)

                ForEach(row.models) { m in
                    let speed = m.perf?.tps.map { "\(PerfStats.formatSpeedNumber($0))/s" } ?? "—"
                    let hit = m.cacheHitRate.map(Fmt.percent) ?? "—"
                    GridRow {
                        HStack(spacing: 3) {
                            Text(m.model)
                                .font(.system(size: 9.5, design: .monospaced))
                                .lineLimit(1)
                                .truncationMode(.middle)
                            if m.estimated {
                                Badge(text: L10n.tr("project.estimated"), style: .warn,
                                      help: L10n.tr("project.estimated_help"))
                            }
                        }
                        .frame(maxWidth: .infinity, alignment: .leading)

                        Text(Fmt.tokens(m.tokens.total))
                            .font(.system(size: 10))
                            .foregroundStyle(.secondary)
                        Text(hit)
                            .font(.system(size: 9.5))
                            .foregroundStyle(m.cacheHitRate == nil ? .tertiary : .secondary)
                        Text(speed)
                            .font(.system(size: 9.5))
                            .foregroundStyle(m.perf?.tps == nil ? .tertiary : .secondary)
                        Text(Fmt.money(m.cost, currency: currency))
                            .font(.system(size: 10, weight: .medium))
                        if hasCredits {
                            Text(Fmt.credits(m.credits))
                                .font(.system(size: 10))
                                .foregroundStyle(.secondary)
                        }
                    }
                }
                if let others = row.othersModel {
                    GridRow {
                        Text(L10n.tr("agents.detail.models.others", others.count))
                            .font(.system(size: 9.5))
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                            .frame(maxWidth: .infinity, alignment: .leading)

                        Text(Fmt.tokens(others.tokens))
                            .font(.system(size: 10))
                            .foregroundStyle(.secondary)
                        Text("—")
                            .font(.system(size: 9.5))
                            .foregroundStyle(.tertiary)
                        Text("—")
                            .font(.system(size: 9.5))
                            .foregroundStyle(.tertiary)
                        Text(Fmt.money(others.cost, currency: currency))
                            .font(.system(size: 10, weight: .medium))
                            .foregroundStyle(.secondary)
                    }
                }
            }
        }
    }

    private var whereMoneyWentBlock: some View {
        VStack(alignment: .leading, spacing: 6) {
            SectionTitle(L10n.tr("agents.detail.where_money_went"))
            projectProportionBar
            FlowLayout(spacing: 8, lineSpacing: 4) {
                ForEach(Array(row.projectShares.enumerated()), id: \.element.id) { idx, seg in
                    projectChip(index: idx, seg: seg)
                }
                if let others = row.othersProjectShare {
                    HStack(spacing: 4) {
                        RoundedRectangle(cornerRadius: 1.5, style: .continuous)
                            .fill(AgentPalette.neutral)
                            .frame(width: 6, height: 6)
                        Text("\(L10n.tr("agents.detail.others")) (\(others.count)) \(Fmt.percent(others.share))")
                            .font(.system(size: 10))
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    }
                    .padding(.horizontal, 4)
                    .padding(.vertical, 1.5)
                    .hoverTip("\(L10n.tr("agents.detail.others")) (\(others.count)) · \(Fmt.money(others.cost, currency: currency)) (\(Fmt.percent(others.share)))")
                }
            }
        }
    }

    private var projectProportionBar: some View {
        let gap: CGFloat = 1.5
        let weights: [Double] = row.projectShares.map(\.share)
            + (row.othersProjectShare.map { [$0.share] } ?? [])
        return GeometryReader { geo in
            let widths = LayoutMath.segmentWidths(
                available: geo.size.width,
                weights: weights,
                gap: gap,
                minWidth: 3
            )
            HStack(spacing: gap) {
                ForEach(Array(row.projectShares.enumerated()), id: \.element.id) { idx, seg in
                    projectBarSegment(index: idx, seg: seg, width: widths[idx])
                }
                if let others = row.othersProjectShare {
                    let othersWidth = widths[row.projectShares.count]
                    Rectangle()
                        .fill(AgentPalette.neutral)
                        .frame(width: othersWidth)
                        .hoverTip("\(L10n.tr("agents.detail.others")) (\(others.count)) · \(Fmt.money(others.cost, currency: currency)) (\(Fmt.percent(others.share)))")
                }
            }
            .clipShape(RoundedRectangle(cornerRadius: 3, style: .continuous))
        }
        .frame(height: 7)
    }

    private func projectSegmentColor(index: Int) -> Color {
        if index == 0 {
            return accentColor
        }
        let paletteKeys = ["codex", "grok", "antigravity", "opencode", "copilot"]
            .filter { $0 != row.agent }
        let key = paletteKeys[(index - 1) % paletteKeys.count]
        return AgentPalette.color(for: key)
    }

    private func projectChip(index: Int, seg: AgentProjectShare) -> some View {
        let label = HStack(spacing: 4) {
            RoundedRectangle(cornerRadius: 1.5, style: .continuous)
                .fill(projectSegmentColor(index: index))
                .frame(width: 6, height: 6)
            Text("\(seg.projectName) \(Fmt.percent(seg.share))")
                .font(.system(size: 10))
                .foregroundStyle(.primary)
                .lineLimit(1)
        }
        .padding(.horizontal, 4)
        .padding(.vertical, 1.5)
        .background(RoundedRectangle(cornerRadius: 4, style: .continuous).fill(Color.primary.opacity(0.05)))
        .contentShape(Rectangle())

        if forShare {
            return AnyView(label)
        } else {
            return AnyView(Button {
                onSelectProject(seg.projectId)
            } label: {
                label
            }
            .buttonStyle(.plain)
            .hoverTip("\(seg.projectName) · \(Fmt.money(seg.cost, currency: currency)) (\(Fmt.percent(seg.share))) · \(L10n.tr("agents.detail.open_project_help", seg.projectName))"))
        }
    }

    private func projectBarSegment(index: Int, seg: AgentProjectShare, width: CGFloat) -> some View {
        let rect = Rectangle()
            .fill(projectSegmentColor(index: index))
            .frame(width: width)

        if forShare {
            return AnyView(rect)
        } else {
            return AnyView(Button {
                onSelectProject(seg.projectId)
            } label: {
                rect
            }
            .buttonStyle(.plain)
            .hoverTip("\(seg.projectName) · \(Fmt.money(seg.cost, currency: currency)) (\(Fmt.percent(seg.share)))"))
        }
    }
}

// MARK: - 分段刻度进度条（终端风）

/// 20 根圆角竖条组成的额度刻度条：已用部分用 agent 色（≥80% 警示色，≥95% 红色），空刻度淡色。
struct QuotaTickBar: View {
    let percent: Double?
    let color: Color
    var segments: Int = 20

    var body: some View {
        let filled: Int = {
            guard let p = percent else { return 0 }
            let clamped = min(100, max(0, p))
            return Int((clamped / 100.0 * Double(segments)).rounded())
        }()

        HStack(spacing: 1) {
            ForEach(0..<segments, id: \.self) { i in
                RoundedRectangle(cornerRadius: 0.75, style: .continuous)
                    .fill(i < filled ? color : Color.primary.opacity(0.14))
                    .frame(width: 1.5, height: 9)
            }
        }
        .fixedSize()
    }
}

private struct QuotaTickRow: View {
    private static let percentWidth: CGFloat = 34

    let agent: String
    let row: QuotaRow
    let labelWidth: CGFloat

    private var barColor: Color {
        switch SubscriptionValue.level(row.percent) {
        case .normal: return AgentPalette.color(for: agent)
        case .warning: return AgentPalette.quotaWarn
        case .critical: return AgentPalette.bad
        }
    }

    var body: some View {
        HStack(alignment: .center, spacing: 4) {
            Text(row.title)
                .font(.system(size: 9.5))
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .frame(width: labelWidth, alignment: .leading)

            QuotaTickBar(percent: row.percent, color: barColor)

            Text(row.percent.map { "\(Int($0.rounded()))%" } ?? "—")
                .font(.system(size: 9.5, weight: .semibold, design: .rounded))
                .foregroundStyle(row.percent == nil ? AnyShapeStyle(.tertiary) : AnyShapeStyle(barColor))
                .lineLimit(1)
                .fixedSize(horizontal: true, vertical: false)
                .frame(width: Self.percentWidth, alignment: .trailing)

            Spacer(minLength: 2)

            Text(row.compactDetail)
                .font(.system(size: 9.5))
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .minimumScaleFactor(0.85)
                .hoverTip(row.detail)
        }
        .monospacedDigit()
    }
}
