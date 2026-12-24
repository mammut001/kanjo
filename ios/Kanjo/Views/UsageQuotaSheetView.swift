import KanjoCore
import SwiftUI

/// 一级主界面「额度」视图：与 `OverviewView` / `AgentsView` 共用同一套 `.kanjoCard()` 视觉语言与 agent 配色。
/// 所有数据由 Mac 抓取后通过 iCloud 私有库同步，iPhone 端纯只读展示。
struct UsageQuotasView: View {
    let report: UsageReport
    var deviceName: String? = nil
    var accountCode: String? = nil
    var store: SnapshotStore? = nil

    @AppStorage(SettingsKeys.appLanguage, store: AppDefaults.store) private var language = AppLanguage.system.rawValue

    private var activeAccountCode: String? {
        store?.accountCode ?? accountCode
    }

    private var activeReport: UsageReport {
        if case .loaded(let latest) = store?.state {
            return latest
        }
        return report
    }

    private var board: UsageQuotaBoard {
        let lang = language == AppLanguage.system.rawValue ? nil : language
        let currentReport = activeReport
        let refNow = AgentSummary.quotaReference(
            report: currentReport,
            now: Date(),
            isSnapshot: store?.isSampleMode == true
        )
        return UsageQuotaBoard.build(report: currentReport, now: refNow, language: lang)
    }

    var body: some View {
        let current = board
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 12) {
                if store?.isSampleMode == true {
                    SampleBanner(store: store)
                }

                if store?.refreshFailed == true {
                    Text(L10n.tr("menu.refresh_failed_banner"))
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }

                if current.isEmpty {
                    emptyCard
                } else {
                    if !current.cards.isEmpty {
                        statusCard(current)

                        SectionHeader(title: L10n.tr("ios.usage_sheet.section_plans"))
                            .padding(.top, 8)

                        ForEach(current.cards) { card in
                            QuotaAgentCardView(card: card)
                        }
                    }

                    if !current.balances.isEmpty {
                        balancesSection(current.balances)
                    }
                }

                footer
            }
            .padding(.horizontal, 16)
            .padding(.top, 12)
            .padding(.bottom, 24)
        }
        .background(Color(uiColor: .systemGroupedBackground))
    }

    /// 顶部状态卡：只回答一个问题——「现在哪一项最紧」。
    /// 同步时间、账户码只在页脚出现一次；余额只在下方余额区出现一次。
    private func statusCard(_ current: UsageQuotaBoard) -> some View {
        let level = current.overallLevel
        let tint = QuotaStyle.levelColor(level)
        let extraLow = current.lowRowCount - (level == .normal ? 0 : 1)
        return VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 7) {
                Circle()
                    .fill(tint)
                    .frame(width: 8, height: 8)
                Text(QuotaStyle.statusTitle(level))
                    .font(.subheadline.weight(.semibold))
                    .foregroundStyle(level == .normal ? Color.primary : tint)
                Spacer(minLength: 8)
                if extraLow > 0 {
                    Text(L10n.tr("ios.usage_sheet.more_low", extraLow))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .monospacedDigit()
                        .lineLimit(1)
                }
            }

            if let lowest = current.lowestRemainingRow, let pct = lowest.row.remainingPercent {
                HStack(alignment: .center, spacing: 14) {
                    Text(QuotaStyle.percentText(pct))
                        .font(.system(size: 44, weight: .semibold, design: .rounded))
                        .foregroundStyle(level == .critical ? IOSPalette.bad : Color.primary)
                        .monospacedDigit()
                        .lineLimit(1)
                        .minimumScaleFactor(0.7)

                    VStack(alignment: .leading, spacing: 3) {
                        HStack(spacing: 6) {
                            BrandMarkView(id: lowest.card.agent, size: 15)
                            Text(verbatim: "\(lowest.card.title) · \(lowest.row.label)")
                                .font(.subheadline.weight(.medium))
                                .lineLimit(1)
                                .minimumScaleFactor(0.85)
                        }
                        Text(lowestCaption(lowest.row))
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .monospacedDigit()
                            .lineLimit(1)
                            .minimumScaleFactor(0.85)
                    }
                    Spacer(minLength: 0)
                }
                .accessibilityElement(children: .combine)
            }
        }
        .padding(16)
        .frame(maxWidth: .infinity, alignment: .leading)
        .kanjoCard()
    }

    private func lowestCaption(_ row: UsageQuotaBarRow) -> String {
        var text = L10n.tr("ios.usage_sheet.lowest_remaining")
        if let countdown = row.countdownText {
            text += " · " + L10n.tr("ios.usage_sheet.resets_in", countdown)
        }
        return text
    }

    private var syncSummaryText: String {
        let updated = Fmt.timestamp(activeReport.generatedAt)
        let activeDevice = store?.deviceName ?? deviceName
        if let activeDevice, !activeDevice.isEmpty {
            return L10n.tr("ios.updated_device", updated, activeDevice)
        }
        return L10n.tr("ios.updated", updated)
    }

    private var footerText: String {
        var text = syncSummaryText
        if store?.isSampleMode != true, let code = activeAccountCode, !code.isEmpty {
            text += " · " + L10n.tr("sync.account_code", code)
        }
        return text
    }

    private var emptyCard: some View {
        VStack(spacing: 10) {
            Image(systemName: "gauge.with.dots.needle.33percent")
                .font(.title2)
                .foregroundStyle(.secondary)
            Text(L10n.tr("ios.usage_sheet.empty"))
                .font(.subheadline.weight(.semibold))
            Text(L10n.tr("ios.usage_sheet.empty_hint"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
        }
        .frame(maxWidth: .infinity)
        .padding(24)
        .kanjoCard()
    }

    private func balancesSection(_ balances: [ProviderBalance]) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            SectionHeader(title: L10n.tr("ios.usage_sheet.provider_balances"))
                .padding(.top, 8)

            VStack(spacing: 0) {
                ForEach(Array(balances.enumerated()), id: \.element.id) { index, item in
                    if index > 0 {
                        Divider().padding(.leading, 44)
                    }
                    HStack(spacing: 10) {
                        BrandMarkView(id: item.provider, size: 18)
                        Text(item.label)
                            .font(.subheadline.weight(.medium))
                            .lineLimit(1)
                        Spacer(minLength: 8)
                        Text(Fmt.balance(item.balance, currency: item.currency))
                            .font(.system(.subheadline, design: .rounded).weight(.semibold))
                            .monospacedDigit()
                            .lineLimit(1)
                    }
                    .padding(.horizontal, 14)
                    .padding(.vertical, 12)
                    .accessibilityElement(children: .combine)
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
}

/// 保留 Sheet 包装器（供深度链接或外部弹窗复用）。
struct UsageQuotaSheetView: View {
    let report: UsageReport
    var deviceName: String? = nil
    var accountCode: String? = nil
    var store: SnapshotStore? = nil

    @Environment(\.dismiss) private var dismiss
    @State private var isRefreshing = false

    var body: some View {
        NavigationStack {
            UsageQuotasView(report: report, deviceName: deviceName, accountCode: accountCode, store: store)
                .refreshable { await triggerRefresh() }
                .navigationTitle(L10n.tr("ios.usage_sheet.title"))
                .navigationBarTitleDisplayMode(.inline)
                .toolbar {
                    if store != nil {
                        ToolbarItem(placement: .topBarLeading) {
                            Button {
                                Task { await triggerRefresh() }
                            } label: {
                                if isRefreshing {
                                    ProgressView().controlSize(.small)
                                } else {
                                    Image(systemName: "arrow.clockwise")
                                }
                            }
                            .disabled(isRefreshing)
                            .accessibilityLabel(L10n.tr("ios.usage_sheet.refresh"))
                        }
                    }
                    ToolbarItem(placement: .topBarTrailing) {
                        Button(L10n.tr("common.done")) { dismiss() }
                            .fontWeight(.semibold)
                    }
                }
        }
    }

    private func triggerRefresh() async {
        guard let store, !isRefreshing else { return }
        isRefreshing = true
        await store.refresh()
        isRefreshing = false
    }
}

private struct QuotaAgentCardView: View {
    let card: UsageQuotaCard

    var body: some View {
        let accent = IOSPalette.agent(card.agent)
        VStack(alignment: .leading, spacing: 14) {
            HStack(spacing: 8) {
                BrandMarkView(id: card.agent, size: 20)
                Text(card.title)
                    .font(.headline)
                    .lineLimit(1)
                Spacer(minLength: 8)
                if let badge = card.planBadge {
                    Text(badge)
                        .font(.caption.weight(.medium))
                        .foregroundStyle(accent)
                        .lineLimit(1)
                        .padding(.horizontal, 8)
                        .padding(.vertical, 3)
                        .background(Capsule().fill(accent.opacity(0.12)))
                }
            }

            VStack(alignment: .leading, spacing: 12) {
                ForEach(Array(card.rows.enumerated()), id: \.element.id) { index, row in
                    if shouldInsertPoolDivider(before: index, in: card) {
                        Divider()
                    }
                    QuotaWindowLineView(agent: card.agent, row: row)
                }
            }
        }
        .padding(16)
        .kanjoCard()
    }

    /// Antigravity 有两个独立额度池（Gemini / 第三方模型），中间用分隔线隔开。
    private func shouldInsertPoolDivider(before index: Int, in card: UsageQuotaCard) -> Bool {
        guard card.agent == "antigravity", index > 0 else { return false }
        let prev = card.rows[index - 1].id
        let curr = card.rows[index].id
        let prevIsPrimary = (prev == "five_hour" || prev == "weekly")
        let currIsExtra = (curr != "five_hour" && curr != "weekly")
        return prevIsPrimary && currIsExtra
    }
}

/// 单个额度窗口：第一行「名称  多久后重置 …… 剩余%」，第二行整宽进度条，有剩余计数时第三行显示计数。
/// 原来是三行（名称/进度条/重置），重置挪到名称旁边后，每个窗口少一行，整页更短。
private struct QuotaWindowLineView: View {
    let agent: String
    let row: UsageQuotaBarRow
    @Environment(\.dynamicTypeSize) private var dynamicTypeSize

    var body: some View {
        VStack(alignment: .leading, spacing: 7) {
            if dynamicTypeSize.isAccessibilitySize {
                VStack(alignment: .leading, spacing: 4) {
                    Text(row.label)
                        .font(.subheadline.weight(.medium))
                        .foregroundStyle(row.isEnded ? Color.secondary : Color.primary)
                        .fixedSize(horizontal: false, vertical: true)
                    HStack(alignment: .firstTextBaseline, spacing: 8) {
                        if !row.isEnded, let countdown = row.countdownText {
                            Text(L10n.tr("ios.usage_sheet.resets_in", countdown))
                                .font(.caption)
                                .foregroundStyle(.secondary)
                                .monospacedDigit()
                                .fixedSize(horizontal: false, vertical: true)
                            Spacer(minLength: 8)
                        }
                        Text(row.remainingPercent.map(QuotaStyle.remainingText) ?? "—")
                            .font(.system(.body, design: .rounded).weight(.semibold))
                            .foregroundStyle(row.isEnded ? Color.secondary : QuotaStyle.percentColor(row.level))
                            .monospacedDigit()
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
            } else {
                HStack(alignment: .firstTextBaseline, spacing: 8) {
                    Text(row.label)
                        .font(.subheadline.weight(.medium))
                        .foregroundStyle(row.isEnded ? Color.secondary : Color.primary)
                        .lineLimit(1)
                        .layoutPriority(1)
                    if !row.isEnded, let countdown = row.countdownText {
                        Text(L10n.tr("ios.usage_sheet.resets_in", countdown))
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .monospacedDigit()
                            .lineLimit(1)
                            .minimumScaleFactor(0.7)
                            .layoutPriority(0)
                    }
                    Spacer(minLength: 8)
                    Text(row.remainingPercent.map(QuotaStyle.remainingText) ?? "—")
                        .font(.system(.body, design: .rounded).weight(.semibold))
                        .foregroundStyle(row.isEnded ? Color.secondary : QuotaStyle.percentColor(row.level))
                        .monospacedDigit()
                        .lineLimit(1)
                        .fixedSize(horizontal: true, vertical: false)
                        .layoutPriority(2)
                }
            }

            if !row.isEnded {
                QuotaProgressBar(
                    remainingPercent: row.remainingPercent,
                    tint: QuotaStyle.barColor(agent: agent, level: row.level)
                )
                .frame(height: 6)

                if let count = row.countText {
                    Text(count)
                        .font(.caption)
                        .foregroundStyle(row.level == .critical ? IOSPalette.bad : Color.secondary)
                        .monospacedDigit()
                        .lineLimit(dynamicTypeSize.isAccessibilitySize ? nil : 1)
                }
            }
        }
        .accessibilityElement(children: .combine)
    }
}

/// 额度相关的配色和文案，额度页、总览入口共用，保证两处颜色和措辞一致。
enum QuotaStyle {
    static func percentText(_ pct: Double) -> String {
        String(format: "%.0f%%", pct)
    }

    static func remainingPercent(fromUsed used: Double?) -> Double? {
        guard let used, used.isFinite else { return nil }
        return max(0, min(100, (100 - used).rounded()))
    }

    static func remainingText(_ remainingPercent: Double) -> String {
        L10n.tr("ios.quota.remaining_percent", percentText(remainingPercent))
    }

    static func levelColor(_ level: QuotaLevel) -> Color {
        switch level {
        case .normal: return IOSPalette.good
        case .warning: return IOSPalette.quotaWarn
        case .critical: return IOSPalette.bad
        }
    }

    static func barColor(agent: String, level: QuotaLevel) -> Color {
        switch level {
        case .normal: return IOSPalette.agent(agent)
        case .warning: return IOSPalette.quotaWarn
        case .critical: return IOSPalette.bad
        }
    }

    static func percentColor(_ level: QuotaLevel) -> Color {
        level == .critical ? IOSPalette.bad : Color.primary
    }

    static func statusTitle(_ level: QuotaLevel) -> String {
        switch level {
        case .normal: return L10n.tr("ios.usage_sheet.all_healthy")
        case .warning: return L10n.tr("ios.usage_sheet.status_warning")
        case .critical: return L10n.tr("ios.usage_sheet.status_critical")
        }
    }
}

/// 剩余量进度条（整宽，自适应容器）。
struct QuotaProgressBar: View {
    let remainingPercent: Double?
    let tint: Color

    var body: some View {
        GeometryReader { geo in
            ZStack(alignment: .leading) {
                Capsule()
                    .fill(IOSPalette.quotaTrack)
                if let pct = remainingPercent, pct > 0 {
                    Capsule()
                        .fill(tint)
                        .frame(width: LayoutMath.barWidth(
                            available: geo.size.width,
                            fraction: pct / 100.0,
                            minWidth: 4
                        ))
                }
            }
        }
        .accessibilityHidden(true)
    }
}
