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
            LazyVStack(alignment: .leading, spacing: 14) {
                if store?.isSampleMode == true {
                    sampleBanner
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
                    summaryHeroCard(current)

                    ForEach(current.cards) { card in
                        QuotaAgentCardView(card: card)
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

    private var sampleBanner: some View {
        HStack(spacing: 10) {
            Image(systemName: "sparkles")
                .foregroundStyle(IOSPalette.agent("claude"))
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
        .kanjoCard()
    }

    /// 顶部状态头卡：与 `OverviewView` 的总览首卡保持完全一致的 `.kanjoCard()` 结构与层级感。
    private func summaryHeroCard(_ current: UsageQuotaBoard) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(alignment: .center, spacing: 8) {
                HStack(spacing: 6) {
                    Text(L10n.tr("ios.usage_sheet.remaining_label"))
                        .font(.subheadline.weight(.semibold))
                    if !current.cards.isEmpty {
                        Text("·")
                            .foregroundStyle(.tertiary)
                        Text(current.cards.count == 1
                             ? L10n.tr("ios.usage_sheet.tool_singular")
                             : L10n.tr("ios.usage_sheet.tools_count", current.cards.count))
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .monospacedDigit()
                    }
                }

                Spacer(minLength: 8)

                if let lowest = current.lowestRemainingRow, let pct = lowest.row.remainingPercent {
                    let isLow = lowest.row.level != .normal
                    HStack(spacing: 5) {
                        Circle()
                            .fill(isLow
                                  ? (lowest.row.level == .critical ? IOSPalette.bad : IOSPalette.quotaWarn)
                                  : IOSPalette.good)
                            .frame(width: 6, height: 6)
                        Text(isLow
                             ? L10n.tr("ios.usage_sheet.low_alert", lowest.card.title, pct)
                             : L10n.tr("ios.usage_sheet.all_healthy"))
                            .font(.caption2.weight(.semibold))
                            .foregroundStyle(isLow && lowest.row.level == .critical ? IOSPalette.bad : .secondary)
                            .monospacedDigit()
                            .lineLimit(1)
                    }
                    .padding(.horizontal, 9)
                    .padding(.vertical, 4)
                    .background(Capsule().fill(Color.primary.opacity(0.06)))
                }
            }

            if !current.balances.isEmpty {
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 8) {
                        ForEach(current.balances) { item in
                            HStack(spacing: 5) {
                                BrandMarkView(id: item.provider, size: 13)
                                Text(item.label)
                                    .font(.caption2)
                                    .foregroundStyle(.secondary)
                                Text(Fmt.balance(item.balance, currency: item.currency))
                                    .font(.caption2.weight(.semibold))
                                    .monospacedDigit()
                            }
                            .padding(.horizontal, 9)
                            .padding(.vertical, 5)
                            .background(Capsule().fill(Color.primary.opacity(0.05)))
                        }
                    }
                }
            }

            ViewThatFits(in: .horizontal) {
                HStack(spacing: 6) {
                    syncTimestampView
                    Spacer(minLength: 6)
                    if let code = visibleAccountCode {
                        accountBadgeView(code)
                    }
                }
                VStack(alignment: .leading, spacing: 6) {
                    syncTimestampView
                    if let code = visibleAccountCode {
                        accountBadgeView(code)
                    }
                }
            }
        }
        .padding(16)
        .kanjoCard()
    }

    private var visibleAccountCode: String? {
        guard store?.isSampleMode != true, let code = activeAccountCode, !code.isEmpty else {
            return nil
        }
        return code
    }

    private var syncTimestampView: some View {
        HStack(spacing: 5) {
            Image(systemName: store?.isSampleMode == true ? "sparkles" : "icloud")
                .font(.caption2)
                .foregroundStyle(.tertiary)
            Text(syncSummaryText)
                .font(.caption)
                .foregroundStyle(.secondary)
                .monospacedDigit()
                .lineLimit(1)
                .fixedSize(horizontal: true, vertical: false)
        }
    }

    private func accountBadgeView(_ code: String) -> some View {
        Text(L10n.tr("sync.account_code", code))
            .font(.system(.caption2, design: .monospaced).weight(.medium))
            .foregroundStyle(.secondary)
            .lineLimit(1)
            .fixedSize(horizontal: true, vertical: false)
            .padding(.horizontal, 7)
            .padding(.vertical, 2.5)
            .background(Capsule().fill(Color.primary.opacity(0.06)))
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
                .padding(.top, 6)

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
        VStack(alignment: .leading, spacing: 11) {
            HStack(spacing: 8) {
                BrandMarkView(id: card.agent, size: 19)
                Text(card.title)
                    .font(.subheadline.weight(.semibold))
                    .lineLimit(1)
                if let badge = card.planBadge {
                    Text(badge)
                        .font(.caption2.weight(.semibold))
                        .foregroundStyle(accent)
                        .lineLimit(1)
                        .padding(.horizontal, 8)
                        .padding(.vertical, 2.5)
                        .background(Capsule().fill(accent.opacity(0.12)))
                }
                Spacer(minLength: 0)
            }

            VStack(alignment: .leading, spacing: 9) {
                ForEach(Array(card.rows.enumerated()), id: \.element.id) { index, row in
                    if shouldInsertPoolDivider(before: index, in: card) {
                        Divider()
                            .opacity(0.45)
                            .padding(.vertical, 1)
                    }
                    QuotaWindowLineView(agent: card.agent, row: row)
                }
            }
        }
        .padding(14)
        .kanjoCard()
    }

    private func shouldInsertPoolDivider(before index: Int, in card: UsageQuotaCard) -> Bool {
        guard card.agent == "antigravity", index > 0 else { return false }
        let prev = card.rows[index - 1].id
        let curr = card.rows[index].id
        let prevIsPrimary = (prev == "five_hour" || prev == "weekly")
        let currIsExtra = (curr != "five_hour" && curr != "weekly")
        return prevIsPrimary && currIsExtra
    }
}

private struct QuotaWindowLineView: View {
    let agent: String
    let row: UsageQuotaBarRow

    var body: some View {
        HStack(alignment: .center, spacing: 8) {
            Text(row.label)
                .font(.subheadline)
                .foregroundStyle(.primary)
                .lineLimit(1)
                .minimumScaleFactor(0.85)

            Spacer(minLength: 4)

            if let countText = row.countText {
                Text(countText)
                    .font(.caption.weight(.medium))
                    .foregroundStyle(row.level == .critical ? IOSPalette.bad : .secondary)
                    .monospacedDigit()
                    .lineLimit(1)
            } else if let countdown = row.countdownText {
                Text(countdown)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
                    .lineLimit(1)
            }

            GeometryReader { geo in
                let fraction = (row.remainingPercent ?? 0) / 100.0
                ZStack(alignment: .leading) {
                    Capsule()
                        .fill(IOSPalette.quotaTrack)
                    if let pct = row.remainingPercent, pct > 0 {
                        Capsule()
                            .fill(barColor)
                            .frame(width: LayoutMath.barWidth(
                                available: geo.size.width,
                                fraction: fraction,
                                minWidth: 4
                            ))
                    }
                }
            }
            .frame(width: 84, height: 6)

            Text(row.remainingPercent.map { String(format: "%.0f%%", $0) } ?? "—")
                .font(.system(.subheadline, design: .rounded).weight(.semibold))
                .foregroundStyle(percentColor)
                .monospacedDigit()
                .frame(width: 42, alignment: .trailing)
                .lineLimit(1)
        }
        .accessibilityElement(children: .combine)
    }

    private var barColor: Color {
        switch row.level {
        case .normal: return IOSPalette.agent(agent)
        case .warning: return IOSPalette.quotaWarn
        case .critical: return IOSPalette.bad
        }
    }

    private var percentColor: Color {
        switch row.level {
        case .critical: return IOSPalette.bad
        case .normal, .warning: return .primary
        }
    }
}
