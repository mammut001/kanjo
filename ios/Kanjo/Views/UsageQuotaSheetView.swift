import KanjoCore
import SwiftUI

/// 一级主界面「额度」视图：展示所有工具的剩余额度、倒计时与按量 API 账号余额。
/// 所有数据由 Mac 抓取后通过 iCloud 私有库同步，iPhone 端纯只读展示。
struct UsageQuotasView: View {
    let report: UsageReport
    var deviceName: String? = nil
    var store: SnapshotStore? = nil

    @AppStorage(SettingsKeys.appLanguage, store: AppDefaults.store) private var language = AppLanguage.system.rawValue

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

                if !current.isEmpty {
                    statusHeader(current)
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
            .padding(.top, 10)
            .padding(.bottom, 28)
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
        .background(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .fill(Color(uiColor: .secondarySystemGroupedBackground))
        )
    }

    private func statusHeader(_ current: UsageQuotaBoard) -> some View {
        HStack(spacing: 8) {
            Text(L10n.tr("ios.usage_sheet.remaining_label"))
                .font(.caption.weight(.semibold))
                .foregroundStyle(.secondary)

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
                        .font(.caption2.weight(.medium))
                        .foregroundStyle(isLow && lowest.row.level == .critical ? IOSPalette.bad : .secondary)
                        .monospacedDigit()
                        .lineLimit(1)
                }
                .padding(.horizontal, 9)
                .padding(.vertical, 4)
                .background(
                    Capsule()
                        .fill(Color(uiColor: .secondarySystemGroupedBackground))
                )
                .overlay(
                    Capsule()
                        .stroke(Color.primary.opacity(0.06), lineWidth: 0.5)
                )
            }
        }
        .padding(.horizontal, 4)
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
        .quotaCardSurface()
    }

    private func balancesSection(_ balances: [ProviderBalance]) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(L10n.tr("ios.usage_sheet.provider_balances"))
                .font(.subheadline.weight(.semibold))
                .foregroundStyle(.secondary)
                .padding(.horizontal, 4)
                .padding(.top, 8)

            VStack(spacing: 0) {
                ForEach(Array(balances.enumerated()), id: \.element.id) { index, item in
                    if index > 0 {
                        Divider().padding(.leading, 46)
                    }
                    HStack(spacing: 10) {
                        BrandMarkView(id: item.provider, size: 20)
                        Text(item.label)
                            .font(.subheadline.weight(.semibold))
                            .lineLimit(1)
                        Spacer(minLength: 8)
                        Text(Fmt.balance(item.balance, currency: item.currency))
                            .font(.system(.body, design: .rounded).weight(.semibold))
                            .monospacedDigit()
                            .lineLimit(1)
                    }
                    .padding(.horizontal, 16)
                    .padding(.vertical, 14)
                    .accessibilityElement(children: .combine)
                }
            }
            .quotaCardSurface()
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
            .padding(.top, 6)
    }
}

/// 保留 Sheet 包装器（供深度链接或外部弹窗复用）。
struct UsageQuotaSheetView: View {
    let report: UsageReport
    var deviceName: String? = nil
    var store: SnapshotStore? = nil

    @Environment(\.dismiss) private var dismiss
    @State private var isRefreshing = false

    var body: some View {
        NavigationStack {
            UsageQuotasView(report: report, deviceName: deviceName, store: store)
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

private struct QuotaCardSurface: ViewModifier {
    @Environment(\.colorScheme) private var scheme

    func body(content: Content) -> some View {
        let shape = RoundedRectangle(cornerRadius: 20, style: .continuous)
        content
            .background(Color(uiColor: .secondarySystemGroupedBackground), in: shape)
            .overlay(
                shape.stroke(Color.primary.opacity(scheme == .dark ? 0.08 : 0.05), lineWidth: 0.5)
            )
            .shadow(
                color: Color.black.opacity(scheme == .dark ? 0 : 0.035),
                radius: 10,
                x: 0,
                y: 3
            )
    }
}

private extension View {
    func quotaCardSurface() -> some View { modifier(QuotaCardSurface()) }
}

private struct QuotaAgentCardView: View {
    let card: UsageQuotaCard

    var body: some View {
        VStack(alignment: .leading, spacing: 13) {
            HStack(spacing: 9) {
                BrandMarkView(id: card.agent, size: 20)
                Text(card.title)
                    .font(.system(.body, design: .rounded).weight(.semibold))
                    .lineLimit(1)
                if let badge = card.planBadge {
                    Text(badge)
                        .font(.caption2.weight(.medium))
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                        .padding(.horizontal, 8)
                        .padding(.vertical, 3)
                        .background(Capsule().fill(Color.primary.opacity(0.06)))
                }
                Spacer(minLength: 0)
            }

            VStack(alignment: .leading, spacing: 11) {
                ForEach(Array(card.rows.enumerated()), id: \.element.id) { index, row in
                    if shouldInsertPoolDivider(before: index, in: card) {
                        Divider()
                            .opacity(0.45)
                            .padding(.vertical, 1)
                    }
                    QuotaWindowLineView(row: row)
                }
            }
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 15)
        .quotaCardSurface()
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
                    .foregroundStyle(row.level == .critical ? IOSPalette.bad : IOSPalette.quotaBarHealthy)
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
                                minWidth: 4
                            ))
                    }
                }
            }
            .frame(width: 88, height: 7)

            Text(row.remainingPercent.map { String(format: "%.0f%%", $0) } ?? "—")
                .font(.subheadline.weight(.semibold))
                .foregroundStyle(percentColor)
                .monospacedDigit()
                .frame(width: 44, alignment: .trailing)
                .lineLimit(1)
        }
        .accessibilityElement(children: .combine)
    }

    private var barTint: AnyShapeStyle {
        switch row.level {
        case .normal:
            return AnyShapeStyle(
                LinearGradient(
                    colors: [
                        IOSPalette.quotaBarHealthy,
                        IOSPalette.quotaBarHealthy.opacity(0.82),
                    ],
                    startPoint: .leading,
                    endPoint: .trailing
                )
            )
        case .warning:
            return AnyShapeStyle(IOSPalette.quotaWarn)
        case .critical:
            return AnyShapeStyle(IOSPalette.bad)
        }
    }

    private var percentColor: Color {
        switch row.level {
        case .critical: return IOSPalette.bad
        case .normal, .warning: return .primary
        }
    }
}
