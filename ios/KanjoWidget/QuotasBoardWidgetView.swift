import KanjoCore
import SwiftUI
import WidgetKit

/// W7 额度与余额看板（主屏中号 / 大号）：每个窗口一格水，水位是剩余额度；大号下面还有服务商余额。
struct QuotasBoardWidgetView: View {
    let entry: KanjoWidgetEntry

    @Environment(\.widgetFamily) private var systemFamily
    @Environment(\.kanjoWidgetFamilyOverride) private var familyOverride
    private var family: WidgetFamily { familyOverride ?? systemFamily }

    var body: some View {
        Group {
            if let snapshot = entry.snapshot {
                let now = entry.date
                let stale = snapshot.isStale(now: now)
                let board = Self.arranged(snapshot.usageQuotaBoard(now: now))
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
        .fontDesign(.rounded)
        .widgetTextSizeLimit()
        .containerBackground(for: .widget) {
            KanjoWidgetBackground(kind: .board, family: family, entry: entry)
        }
    }

    /// 按用户在「小组件排列」里的顺序重排卡片，隐藏的不显示。
    private static func arranged(_ board: UsageQuotaBoard) -> UsageQuotaBoard {
        var copy = board
        copy.cards = WidgetAgentLayout.arrange(board.cards, id: { $0.agent })
        return copy
    }

    private func mediumContent(
        snapshot: WidgetSnapshot,
        board: UsageQuotaBoard,
        now: Date,
        stale: Bool
    ) -> some View {
        // 两列水格，每个 agent 一格，只放最要紧的窗口。
        let cards = Array(board.cards.filter { $0.primaryRow != nil }.prefix(4))
        return VStack(alignment: .leading, spacing: 7) {
            header(title: L10n.tr("ios.tab.quotas"),
                   status: WidgetFormatting.compactStatusText(snapshot: snapshot, now: now))
            ForEach(Array(stride(from: 0, to: cards.count, by: 2)), id: \.self) { start in
                HStack(spacing: 7) {
                    ForEach(cards[start..<min(start + 2, cards.count)]) { card in
                        if let row = card.primaryRow {
                            WidgetQuotaTank(agent: card.agent, title: card.title, row: row, isStale: stale, showsIcon: true)
                        }
                    }
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
    }

    private func header(title: String, status: String) -> some View {
        HStack(spacing: 6) {
            Text(title)
                .font(.caption.weight(.semibold))
                .foregroundStyle(.secondary)
            Spacer(minLength: 4)
            Text(status)
                .font(.caption2)
                .foregroundStyle(.tertiary)
                .monospacedDigit()
                .lineLimit(1)
        }
    }

    /// 大号一格水的行高、agent 名称行高和间距，用来算放得下几个 agent。
    private static let tankRowHeight: CGFloat = 42
    private static let titleHeight: CGFloat = 19
    private static let gap: CGFloat = 7

    /// 一个 agent 最多两格，Antigravity 有两个池，最多四格。
    private static func rows(_ card: UsageQuotaCard) -> [UsageQuotaBarRow] {
        Array(card.rows.prefix(card.agent == "antigravity" ? 4 : 2))
    }

    /// 从前往后取放得下的卡片，至少一张。
    private static func fitting(_ cards: [UsageQuotaCard], height: CGFloat) -> [UsageQuotaCard] {
        var used: CGFloat = 0
        var result: [UsageQuotaCard] = []
        for card in cards {
            let lines = CGFloat((rows(card).count + 1) / 2)
            used += titleHeight + lines * tankRowHeight + max(0, lines - 1) * 5 + (result.isEmpty ? 0 : gap)
            if used > height, !result.isEmpty { break }
            result.append(card)
        }
        return result
    }

    private func largeContent(
        snapshot: WidgetSnapshot,
        board: UsageQuotaBoard,
        now: Date,
        stale: Bool
    ) -> some View {
        GeometryReader { geo in
            let balances = Array(board.balances.prefix(2))
            let reserved = 22 + (balances.isEmpty ? 0 : CGFloat(balances.count) * 21 + 12)
            let cards = Self.fitting(board.cards, height: geo.size.height - reserved)
            VStack(alignment: .leading, spacing: Self.gap) {
                header(title: L10n.tr("ios.usage_sheet.overview_link"),
                       status: WidgetFormatting.statusText(snapshot: snapshot, now: now))
                ForEach(cards) { card in
                    agentTanks(card, stale: stale)
                }
                if !balances.isEmpty {
                    Divider()
                    VStack(alignment: .leading, spacing: 5) {
                        ForEach(balances) { bal in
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
            .frame(width: geo.size.width, height: geo.size.height, alignment: .topLeading)
        }
    }

    private func agentTanks(_ card: UsageQuotaCard, stale: Bool) -> some View {
        let rows = Self.rows(card)
        return VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 6) {
                BrandMarkView(id: card.agent, size: 14)
                Text(card.title)
                    .font(.caption.weight(.semibold))
                if let badge = card.planBadge {
                    Text(badge)
                        .font(.system(size: 10))
                        .foregroundStyle(.secondary)
                }
            }
            .lineLimit(1)
            VStack(spacing: 5) {
                ForEach(Array(stride(from: 0, to: rows.count, by: 2)), id: \.self) { start in
                    HStack(spacing: 6) {
                        ForEach(rows[start..<min(start + 2, rows.count)]) { row in
                            WidgetQuotaTank(agent: card.agent, title: row.label, row: row, isStale: stale, showsIcon: false)
                        }
                    }
                }
            }
            // 卡片少的时候格子可以高一点，但不拉成整屏。
            .frame(maxHeight: CGFloat((rows.count + 1) / 2) * 62)
        }
    }
}
