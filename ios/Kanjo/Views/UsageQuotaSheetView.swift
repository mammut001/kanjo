import KanjoCore
import SwiftUI

/// 独立额度与余额面板：展示各工具剩余额度、倒计时与按量 API 账号余额。
/// 所有数据由 Mac 抓取后通过 iCloud 私有库同步，iPhone 端纯只读展示。
struct UsageQuotaSheetView: View {
    let report: UsageReport
    var deviceName: String? = nil
    var store: SnapshotStore? = nil

    @Environment(\.dismiss) private var dismiss
    @AppStorage(SettingsKeys.appLanguage, store: AppDefaults.store) private var language = AppLanguage.system.rawValue
    @State private var isRefreshing = false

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
        NavigationStack {
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 14) {
                    if store?.refreshFailed == true {
                        Text(L10n.tr("menu.refresh_failed_banner"))
                            .font(.footnote)
                            .foregroundStyle(.secondary)
                            .frame(maxWidth: .infinity, alignment: .leading)
                    }

                    if current.isEmpty {
                        emptyCard
                    } else {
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
                .padding(.bottom, 28)
            }
            .background(Color(uiColor: .systemGroupedBackground))
            .refreshable {
                await triggerRefresh()
            }
            .navigationTitle(L10n.tr("ios.usage_sheet.title"))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                if store != nil {
                    ToolbarItem(placement: .topBarLeading) {
                        Button {
                            Task { await triggerRefresh() }
                        } label: {
                            if isRefreshing {
                                ProgressView()
                                    .controlSize(.small)
                            } else {
                                Image(systemName: "arrow.clockwise")
                            }
                        }
                        .disabled(isRefreshing)
                        .accessibilityLabel(L10n.tr("ios.usage_sheet.refresh"))
                    }
                }
                ToolbarItem(placement: .topBarTrailing) {
                    Button(L10n.tr("common.done")) {
                        dismiss()
                    }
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
            Text(L10n.tr("ios.usage_sheet.provider_balances"))
                .font(.subheadline.weight(.medium))
                .foregroundStyle(.secondary)
                .padding(.horizontal, 4)
                .padding(.top, 6)

            VStack(spacing: 0) {
                ForEach(Array(balances.enumerated()), id: \.element.id) { index, item in
                    if index > 0 {
                        Divider().padding(.leading, 44)
                    }
                    HStack(spacing: 10) {
                        ProviderGlyph(provider: item.provider)
                        Text(item.label)
                            .font(.subheadline.weight(.medium))
                            .lineLimit(1)
                        Spacer(minLength: 8)
                        Text(Fmt.balance(item.balance, currency: item.currency))
                            .font(.subheadline.weight(.medium))
                            .monospacedDigit()
                            .lineLimit(1)
                    }
                    .padding(.horizontal, 16)
                    .padding(.vertical, 13)
                    .accessibilityElement(children: .combine)
                }
            }
            .kanjoCard()
        }
    }

    private var footer: some View {
        let updated = Fmt.timestamp(activeReport.generatedAt)
        let activeDevice = store?.deviceName ?? deviceName
        let text: String = {
            if let activeDevice, !activeDevice.isEmpty {
                return L10n.tr("ios.updated_device", updated, activeDevice)
            }
            return L10n.tr("ios.updated", updated)
        }()
        return Text(text)
            .font(.caption2)
            .foregroundStyle(.tertiary)
            .frame(maxWidth: .infinity, alignment: .center)
            .padding(.top, 4)
    }
}

private struct QuotaAgentCardView: View {
    let card: UsageQuotaCard

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 8) {
                AgentGlyph(agent: card.agent)
                Text(card.title)
                    .font(.subheadline.weight(.semibold))
                    .lineLimit(1)
                if let badge = card.planBadge {
                    Text(badge)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
                Spacer(minLength: 0)
            }

            VStack(alignment: .leading, spacing: 11) {
                ForEach(card.rows) { row in
                    QuotaWindowLineView(row: row)
                }
            }
        }
        .padding(16)
        .kanjoCard()
    }
}

private struct QuotaWindowLineView: View {
    let row: UsageQuotaBarRow

    var body: some View {
        HStack(alignment: .center, spacing: 10) {
            Text(row.label)
                .font(.subheadline)
                .foregroundStyle(.primary)
                .lineLimit(1)
                .minimumScaleFactor(0.85)

            Spacer(minLength: 4)

            if let countText = row.countText {
                Text(countText)
                    .font(.caption.weight(.medium))
                    .foregroundStyle(IOSPalette.quotaBarHealthy)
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
                            .fill(barTint)
                            .frame(width: LayoutMath.barWidth(
                                available: geo.size.width,
                                fraction: fraction,
                                minWidth: 3
                            ))
                    }
                }
            }
            .frame(width: 82, height: 6)

            Text(row.remainingPercent.map { String(format: "%.0f%%", $0) } ?? "—")
                .font(.subheadline.weight(.medium))
                .foregroundStyle(percentColor)
                .monospacedDigit()
                .frame(width: 44, alignment: .trailing)
                .lineLimit(1)
        }
        .accessibilityElement(children: .combine)
    }

    private var barTint: Color {
        switch row.level {
        case .normal: return IOSPalette.quotaBarHealthy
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

private struct AgentGlyph: View {
    let agent: String

    var body: some View {
        Image(systemName: symbolName)
            .font(.system(size: 13, weight: .semibold))
            .foregroundStyle(IOSPalette.agent(agent))
            .frame(width: 18, height: 18)
            .accessibilityHidden(true)
    }

    private var symbolName: String {
        switch agent {
        case "claude": return "sparkle"
        case "antigravity": return "triangle"
        case "codex": return "circle.hexagongrid"
        case "grok": return "slash.circle"
        case "copilot": return "person.crop.circle"
        default: return "cpu"
        }
    }
}

private struct ProviderGlyph: View {
    let provider: String

    var body: some View {
        Image(systemName: symbolName)
            .font(.system(size: 13, weight: .semibold))
            .foregroundStyle(IOSPalette.provider(provider))
            .frame(width: 18, height: 18)
            .accessibilityHidden(true)
    }

    private var symbolName: String {
        switch provider.lowercased() {
        case "deepseek": return "water.waves"
        case "openrouter": return "arrow.triangle.branch"
        case "moonshot": return "moon.stars"
        default: return "wallet.pass"
        }
    }
}
