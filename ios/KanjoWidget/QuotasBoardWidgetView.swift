import KanjoCore
import SwiftUI
import WidgetKit

/// W7 额度与余额看板（主屏中号 / 大号）：直接展示多工具剩余额度与服务商余额。
struct QuotasBoardWidgetView: View {
    let entry: KanjoWidgetEntry

    @Environment(\.widgetFamily) private var systemFamily
    @Environment(\.kanjoWidgetFamilyOverride) private var familyOverride
    @Environment(\.widgetRenderingMode) private var renderingMode

    private var family: WidgetFamily { familyOverride ?? systemFamily }

    private var rendersInFullColor: Bool {
        if case .fullColor = renderingMode { return true }
        return false
    }

    var body: some View {
        Group {
            if let snapshot = entry.snapshot {
                let now = entry.date
                let stale = snapshot.isStale(now: now)
                let board = snapshot.usageQuotaBoard(now: now)
                if board.isEmpty {
                    WidgetEmptySyncView()
                } else if family == .systemLarge {
                    largeContent(snapshot: snapshot, board: board, now: now, stale: stale)
                } else {
                    mediumContent(snapshot: snapshot, board: board, now: now, stale: stale)
                }
            } else {
                WidgetEmptySyncView()
            }
        }
        .widgetURL(WidgetSnapshotCache.usageDeepLink)
        .containerBackground(for: .widget) {
            Color(uiColor: .systemBackground)
        }
    }

    private func mediumContent(
        snapshot: WidgetSnapshot,
        board: UsageQuotaBoard,
        now: Date,
        stale: Bool
    ) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 6) {
                Text(L10n.tr("ios.tab.quotas"))
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(.secondary)
                if let firstBal = board.balances.first {
                    HStack(spacing: 4) {
                        BrandMarkView(id: firstBal.provider, size: 11)
                        Text(Fmt.balance(firstBal.balance, currency: firstBal.currency))
                            .font(.system(size: 10, weight: .semibold))
                            .monospacedDigit()
                    }
                    .foregroundStyle(.secondary)
                    .padding(.horizontal, 6)
                    .padding(.vertical, 2)
                    .background(Capsule().fill(Color.primary.opacity(0.06)))
                }
                Spacer(minLength: 4)
                Text(WidgetFormatting.compactStatusText(snapshot: snapshot, now: now))
                    .font(.caption2)
                    .foregroundStyle(.tertiary)
                    .monospacedDigit()
            }

            Spacer(minLength: 0)

            VStack(alignment: .leading, spacing: 7) {
                ForEach(Array(board.cards.prefix(4))) { card in
                    if let primary = primaryRow(for: card) {
                        mediumAgentRow(card: card, row: primary, stale: stale)
                    }
                }
            }

            Spacer(minLength: 0)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
    }

    private func mediumAgentRow(card: UsageQuotaCard, row: UsageQuotaBarRow, stale: Bool) -> some View {
        HStack(spacing: 7) {
            BrandMarkView(id: card.agent, size: 14)
            Text(card.title)
                .font(.caption.weight(.medium))
                .lineLimit(1)
                .frame(width: 72, alignment: .leading)

            if let count = row.countText {
                Text(count)
                    .font(.system(size: 10, weight: .medium))
                    .foregroundStyle(row.level == .critical && rendersInFullColor ? IOSPalette.bad : .secondary)
                    .monospacedDigit()
                    .lineLimit(1)
            } else if let countdown = row.countdownText {
                Text(countdown)
                    .font(.system(size: 10))
                    .foregroundStyle(.tertiary)
                    .monospacedDigit()
                    .lineLimit(1)
            }

            Spacer(minLength: 4)

            remainingBar(agent: card.agent, row: row, height: 5, width: 76, stale: stale)

            Text(row.remainingPercent.map { String(format: "%.0f%%", $0) } ?? "—")
                .font(.caption.weight(.semibold))
                .foregroundStyle(percentColor(row: row, stale: stale))
                .monospacedDigit()
                .frame(width: 34, alignment: .trailing)
        }
    }

    private func largeContent(
        snapshot: WidgetSnapshot,
        board: UsageQuotaBoard,
        now: Date,
        stale: Bool
    ) -> some View {
        let maxCards = board.balances.isEmpty ? 4 : 3
        let cards = Array(board.cards.prefix(maxCards))

        return VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 6) {
                Text(L10n.tr("ios.usage_sheet.overview_link"))
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(.secondary)
                Spacer(minLength: 4)
                Text(WidgetFormatting.statusText(snapshot: snapshot, now: now))
                    .font(.caption2)
                    .foregroundStyle(.tertiary)
                    .monospacedDigit()
            }

            VStack(alignment: .leading, spacing: 10) {
                ForEach(Array(cards.enumerated()), id: \.element.id) { index, card in
                    if index > 0 {
                        Divider()
                    }
                    VStack(alignment: .leading, spacing: 5) {
                        HStack(spacing: 6) {
                            BrandMarkView(id: card.agent, size: 15)
                            Text(card.title)
                                .font(.caption.weight(.semibold))
                                .lineLimit(1)
                            if let badge = card.planBadge {
                                Text(badge)
                                    .font(.system(size: 10))
                                    .foregroundStyle(.secondary)
                                    .lineLimit(1)
                            }
                            Spacer(minLength: 0)
                        }

                        ForEach(Array(card.rows.prefix(card.agent == "antigravity" ? 4 : 2))) { row in
                            HStack(spacing: 6) {
                                Text(row.label)
                                    .font(.caption2)
                                    .foregroundStyle(.secondary)
                                    .lineLimit(1)
                                Spacer(minLength: 4)
                                if let count = row.countText {
                                    Text(count)
                                        .font(.system(size: 10, weight: .medium))
                                        .foregroundStyle(row.level == .critical && rendersInFullColor ? IOSPalette.bad : IOSPalette.quotaBarHealthy)
                                        .monospacedDigit()
                                } else if let countdown = row.countdownText {
                                    Text(countdown)
                                        .font(.system(size: 10))
                                        .foregroundStyle(.tertiary)
                                        .monospacedDigit()
                                }
                                remainingBar(agent: card.agent, row: row, height: 5, width: 78, stale: stale)
                                Text(row.remainingPercent.map { String(format: "%.0f%%", $0) } ?? "—")
                                    .font(.caption2.weight(.semibold))
                                    .foregroundStyle(percentColor(row: row, stale: stale))
                                    .monospacedDigit()
                                    .frame(width: 32, alignment: .trailing)
                            }
                        }
                    }
                }
            }

            Spacer(minLength: 0)

            if !board.balances.isEmpty {
                Divider()
                VStack(alignment: .leading, spacing: 4) {
                    Text(L10n.tr("ios.usage_sheet.provider_balances"))
                        .font(.system(size: 10, weight: .semibold))
                        .foregroundStyle(.secondary)
                    ForEach(Array(board.balances.prefix(2))) { bal in
                        HStack(spacing: 6) {
                            BrandMarkView(id: bal.provider, size: 13)
                            Text(bal.label)
                                .font(.caption2.weight(.medium))
                            Spacer(minLength: 4)
                            Text(Fmt.balance(bal.balance, currency: bal.currency))
                                .font(.caption.weight(.semibold))
                                .monospacedDigit()
                        }
                    }
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
    }

    private func primaryRow(for card: UsageQuotaCard) -> UsageQuotaBarRow? {
        card.rows.first(where: { $0.id == "weekly" && !$0.isEnded })
            ?? card.rows.first(where: { !$0.isEnded && $0.remainingPercent != nil })
            ?? card.rows.first
    }

    private func remainingBar(agent: String, row: UsageQuotaBarRow, height: CGFloat, width: CGFloat, stale: Bool) -> some View {
        let fraction = (row.remainingPercent ?? 0) / 100.0
        let tint: Color = {
            guard rendersInFullColor else { return .primary }
            switch row.level {
            case .normal: return IOSPalette.agent(agent)
            case .warning: return IOSPalette.quotaWarn
            case .critical: return IOSPalette.bad
            }
        }()
        return GeometryReader { geo in
            ZStack(alignment: .leading) {
                Capsule().fill(Color.primary.opacity(0.12))
                if let pct = row.remainingPercent, pct > 0 {
                    Capsule()
                        .fill(tint)
                        .frame(width: LayoutMath.barWidth(
                            available: geo.size.width,
                            fraction: fraction,
                            minWidth: 3
                        ))
                        .opacity(stale ? 0.55 : 1.0)
                        .widgetAccentable(!rendersInFullColor)
                }
            }
        }
        .frame(width: width, height: height)
    }

    private func percentColor(row: UsageQuotaBarRow, stale: Bool) -> Color {
        if stale { return .secondary }
        if row.level == .critical && rendersInFullColor { return IOSPalette.bad }
        return .primary
    }
}
