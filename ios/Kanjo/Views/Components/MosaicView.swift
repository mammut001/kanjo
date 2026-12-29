import KanjoCore
import SwiftUI
import UIKit

/// 总览的马赛克：每个项目一块，面积 = 花费，颜色 = 主力 agent。
/// 和 Mac 的 MosaicView 一样的合并规则：小于总面积 1.5% 的项目并成一块灰色「+N」。
struct ProjectMosaic: View {
    let projects: [FilteredProject]
    let report: UsageReport
    let range: TimeRange
    let currency: String

    static let height: CGFloat = 200
    static let gap: CGFloat = 2
    static let mergeThreshold = 0.015
    private static let moreID = "\u{0}more"

    struct Tile: Identifiable {
        enum Kind {
            case project(FilteredProject)
            case more([FilteredProject])
        }

        let id: String
        let kind: Kind
        let cost: Double
        let rect: CGRect

        var color: Color {
            switch kind {
            case .project(let item):
                return dominantAgent(item.byAgent).map { IOSPalette.agent($0.agent) } ?? IOSPalette.neutral
            case .more:
                return IOSPalette.neutral
            }
        }

        var inkColor: Color {
            switch kind {
            case .project(let item):
                return dominantAgent(item.byAgent).map { IOSPalette.ink(onAgent: $0.agent) }
                    ?? IOSPalette.ink(on: AgentColors.neutral)
            case .more:
                return IOSPalette.ink(on: AgentColors.neutral)
            }
        }

        var names: [String] {
            switch kind {
            case .project(let item):
                return [item.project.name]
            case .more(let items):
                return [L10n.tr("mosaic.more.format", items.count), "+\(items.count)"]
            }
        }
    }

    var body: some View {
        GeometryReader { geo in
            let tiles = Self.tiles(projects, size: geo.size)
            ZStack(alignment: .topLeading) {
                ForEach(tiles) { tile in
                    tileView(tile)
                        .frame(width: tile.rect.width, height: tile.rect.height)
                        .position(x: tile.rect.midX, y: tile.rect.midY)
                }
            }
            .frame(width: geo.size.width, height: geo.size.height, alignment: .topLeading)
        }
        .frame(height: Self.height)
    }

    @ViewBuilder
    private func tileView(_ tile: Tile) -> some View {
        switch tile.kind {
        case .project(let item):
            NavigationLink {
                ProjectDetailView(project: item.project, report: report, range: range)
            } label: {
                tileBody(tile)
            }
            .buttonStyle(.plain)
            .accessibilityLabel(item.project.name)
            .accessibilityValue(Fmt.money(tile.cost, currency: currency))
        case .more(let items):
            NavigationLink {
                AllProjectsView(
                    projects: items,
                    report: report,
                    range: range,
                    title: L10n.tr("mosaic.more.format", items.count)
                )
            } label: {
                tileBody(tile)
            }
            .buttonStyle(.plain)
            .accessibilityElement(children: .ignore)
            .accessibilityAddTraits(.isButton)
            .accessibilityLabel(L10n.tr("mosaic.more.format", items.count))
            .accessibilityValue(Fmt.money(tile.cost, currency: currency))
        }
    }

    private func tileBody(_ tile: Tile) -> some View {
        let shape = RoundedRectangle(cornerRadius: 4, style: .continuous)
        return ZStack(alignment: .topLeading) {
            shape.fill(tile.color)
            MosaicLabel(tile: tile, currency: currency)
        }
        .frame(width: tile.rect.width, height: tile.rect.height)
        .clipShape(shape)
        .contentShape(shape)
    }

    static func tiles(_ projects: [FilteredProject], size: CGSize) -> [Tile] {
        let byID = Dictionary(projects.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
        let grouped = Treemap.groupSmall(projects.map { (id: $0.id, value: $0.cost) },
                                         threshold: mergeThreshold)
        var items: [(id: String, value: Double)] = grouped.kept
        if !grouped.merged.isEmpty {
            items.append((id: moreID, value: grouped.mergedValue))
        }
        let half = gap / 2
        let bounds = CGRect(origin: .zero, size: size).insetBy(dx: -half, dy: -half)
        return Treemap.layout(items, in: bounds).compactMap { t in
            let rect = t.rect.insetBy(dx: half, dy: half)
            guard rect.width > 0.5, rect.height > 0.5 else { return nil }
            if t.id == moreID {
                let merged = grouped.merged.compactMap { byID[$0] }
                return Tile(id: t.id, kind: .more(merged), cost: t.value, rect: rect)
            }
            guard let project = byID[t.id] else { return nil }
            return Tile(id: t.id, kind: .project(project), cost: t.value, rect: rect)
        }
    }
}

struct MosaicLabel: View {
    let tile: ProjectMosaic.Tile
    let currency: String

    static let minWidth: CGFloat = 40
    static let minHeight: CGFloat = 18
    static let minVisibleChars = 3
    private static let fullHeight: CGFloat = 40
    private static let padTop: CGFloat = 5
    // 总览用等宽字体，量宽度也要用等宽字体：普通字体更窄，会把放不下的名字当成放得下，切在字中间。
    private static let nameFont = UIFont.monospacedSystemFont(ofSize: 11, weight: .semibold)
    private static let amountFont = UIFont.monospacedSystemFont(ofSize: 10, weight: .regular)

    private static func horizontalPadding(forWidth width: CGFloat) -> CGFloat {
        width < 56 ? 4 : 6
    }

    var body: some View {
        let amount = Fmt.money(tile.cost, currency: currency)
        let fit = Self.fit(names: tile.names, amount: amount, size: tile.rect.size)
        let padX = Self.horizontalPadding(forWidth: tile.rect.width)
        VStack(alignment: .leading, spacing: 1) {
            if let name = fit.name {
                Text(name)
                    .font(.system(size: 11, weight: .semibold, design: .monospaced))
                    .lineLimit(1)
                    .fixedSize()
            }
            if fit.amount {
                Text(amount)
                    .font(.system(size: 10, design: .monospaced))
                    .lineLimit(1)
                    .fixedSize()
            }
        }
        .foregroundStyle(tile.inkColor)
        .padding(.horizontal, padX)
        .padding(.top, Self.padTop)
        .frame(width: tile.rect.width, height: tile.rect.height, alignment: .topLeading)
        .clipped()
    }

    static func fit(names: [String], amount: String, size: CGSize) -> (name: String?, amount: Bool) {
        guard size.width >= minWidth, size.height >= minHeight else { return (nil, false) }
        let padX = horizontalPadding(forWidth: size.width)
        let available = size.width - padX * 2
        guard available > 0 else { return (nil, false) }
        let width = { (text: String, font: UIFont) in
            ceil((text as NSString).size(withAttributes: [.font: font]).width)
        }
        let showAmount = size.height >= fullHeight && width(amount, amountFont) <= available
        // 先找可以完整放下的候选名称（例如 "+12" 优于 "+12…"）。
        if let exact = names.first(where: { width($0, nameFont) <= available }) {
            return (exact, showAmount)
        }
        // 放不下时按顺序尝试用省略号截断，至少保留 3 个可见字符。
        for candidate in names where candidate.count > minVisibleChars {
            for len in stride(from: candidate.count - 1, through: minVisibleChars, by: -1) {
                let truncated = String(candidate.prefix(len)) + "…"
                if width(truncated, nameFont) <= available {
                    return (truncated, showAmount)
                }
            }
        }
        return (nil, false)
    }
}
