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
        .fontDesign(.monospaced)
        .widgetTextSizeLimit()
        .containerBackground(for: .widget) {
            IOSPalette.widgetPaper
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
        let cards = Array(board.cards.prefix(4))
        return VStack(alignment: .leading, spacing: 0) {
            header(title: L10n.tr("ios.tab.quotas"),
                   status: WidgetFormatting.compactStatusText(snapshot: snapshot, now: now))
            Spacer(minLength: 10)
            VStack(spacing: 0) {
                ForEach(Array(cards.enumerated()), id: \.element.id) { index, card in
                    if index > 0 { Spacer(minLength: 4) }
                    if let primary = card.primaryRow {
                        quotaLine(
                            agent: card.agent,
                            title: card.title,
                            titleWidth: 78,
                            titleFont: .caption.weight(.medium),
                            row: primary,
                            stale: stale
                        )
                    }
                }
            }
            .frame(maxHeight: .infinity)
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

    /// 一行：品牌图标 · 名称 · 自适应宽度的进度条 · 剩余% · 重置倒计时。
    /// 倒计时放在百分比后面，列宽固定，几行之间上下对齐；进度条吃掉剩下的宽度。
    private func quotaLine(
        agent: String,
        title: String,
        titleWidth: CGFloat,
        titleFont: Font,
        row: UsageQuotaBarRow,
        stale: Bool,
        showsIcon: Bool = true
    ) -> some View {
        HStack(spacing: 7) {
            if showsIcon {
                BrandMarkView(id: agent, size: 14)
            }
            Text(title)
                .font(titleFont)
                .foregroundStyle(showsIcon ? Color.primary : Color.secondary)
                .lineLimit(1)
                .minimumScaleFactor(0.85)
                .frame(width: titleWidth, alignment: .leading)
            remainingBar(agent: agent, row: row, height: 6, stale: stale)
            Text(row.remainingPercent.map { String(format: "%.0f%%", $0) } ?? "—")
                .font(.caption.weight(.semibold))
                .foregroundStyle(percentColor(row: row, stale: stale))
                .monospacedDigit()
                .lineLimit(1)
                .frame(width: 34, alignment: .trailing)
            Text(row.countdownText ?? "")
                .font(.system(size: 10))
                .foregroundStyle(.secondary)
                .monospacedDigit()
                .lineLimit(1)
                .minimumScaleFactor(0.7)
                // 德语 "2 h 15 Min."、日语 "2時間15分" 比英文 "2h 15m" 长，列宽留够，进度条让出空间。
                .frame(width: 52, alignment: .trailing)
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

        // 印地语等语言的系统行高更大，间距收紧一点才放得下 4 个 Antigravity 行 + 余额。
        return VStack(alignment: .leading, spacing: 6) {
            header(title: L10n.tr("ios.usage_sheet.overview_link"),
                   status: WidgetFormatting.statusText(snapshot: snapshot, now: now))

            VStack(alignment: .leading, spacing: 7) {
                ForEach(Array(cards.enumerated()), id: \.element.id) { index, card in
                    if index > 0 {
                        Divider()
                    }
                    VStack(alignment: .leading, spacing: 4) {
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
                            quotaLine(
                                agent: card.agent,
                                title: row.label,
                                titleWidth: 76,
                                titleFont: .caption2,
                                row: row,
                                stale: stale,
                                showsIcon: false
                            )
                        }
                    }
                }
            }

            Spacer(minLength: 0)

            if !board.balances.isEmpty {
                Divider()
                VStack(alignment: .leading, spacing: 5) {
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

    private func remainingBar(agent: String, row: UsageQuotaBarRow, height: CGFloat, stale: Bool) -> some View {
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
        .frame(maxWidth: .infinity)
        .frame(height: height)
    }

    private func percentColor(row: UsageQuotaBarRow, stale: Bool) -> Color {
        if stale { return .secondary }
        if row.level == .critical && rendersInFullColor { return IOSPalette.bad }
        return .primary
    }
}
