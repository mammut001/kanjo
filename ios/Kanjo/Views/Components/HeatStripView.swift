import KanjoCore
import SwiftUI

/// 8 周热力条：每格一周，深浅按该周花费分档。
struct ProjectHeatStrip: View {
    let weeks: [WeekCost]
    var cell = CGSize(width: 12, height: 20)
    var radius: CGFloat = 4
    var spacing: CGFloat = 3

    var body: some View {
        let peak = weeks.map(\.cost).max() ?? 0
        HStack(spacing: spacing) {
            ForEach(weeks.indices, id: \.self) { index in
                RoundedRectangle(cornerRadius: radius, style: .continuous)
                    .fill(Tide.heat(HeatStrip.level(weeks[index].cost, max: peak)))
                    .frame(width: cell.width, height: cell.height)
            }
        }
        .fixedSize()
    }
}

extension UsageReport {
    /// 热力条以报告生成日结束；解析不了就用最后活跃日，再不行用今天。
    var heatEndDate: Date {
        ReportDates.parseTimestamp(generatedAt)
            ?? totals.lastActive.flatMap(ReportDates.parseDay)
            ?? Date()
    }
}

extension Project {
    func heatWeeks(endingOn end: Date, timezone: TimeZone) -> [WeekCost] {
        HeatStrip.weekly(byDay, endingOn: end,
                         fallbackAgent: dominantAgent(byAgent)?.agent
                            ?? byAgent.first?.agent
                            ?? "unknown",
                         calendar: RangeEngine.calendar(timezone: timezone))
    }
}
