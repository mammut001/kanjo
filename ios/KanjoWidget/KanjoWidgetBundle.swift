import KanjoCore
import SwiftUI
import WidgetKit

/// W1: 今天（主屏小 / 中）
struct KanjoTodayWidget: Widget {
    let kind = "KanjoTodayWidget"

    var body: some WidgetConfiguration {
        StaticConfiguration(kind: kind, provider: KanjoStaticTimelineProvider()) { entry in
            KanjoProGate(entry: entry) { TodayWidgetView(entry: entry) }
        }
        .configurationDisplayName(L10n.tr("ios.widget.today.name"))
        .description(L10n.tr("ios.widget.today.desc"))
        .supportedFamilies([.systemSmall, .systemMedium])
    }
}

/// W2: 额度（主屏小 / 中，支持选 Agent）
struct KanjoQuotaWidget: Widget {
    let kind = "KanjoQuotaWidget"

    var body: some WidgetConfiguration {
        AppIntentConfiguration(
            kind: kind,
            intent: SelectQuotaAgentIntent.self,
            provider: KanjoQuotaIntentTimelineProvider()
        ) { entry in
            KanjoProGate(entry: entry) { QuotaWidgetView(entry: entry) }
        }
        .configurationDisplayName(L10n.tr("ios.widget.quota.name"))
        .description(L10n.tr("ios.widget.quota.desc"))
        .supportedFamilies([.systemSmall, .systemMedium])
    }
}

/// W3: 额度圆环（锁屏圆形，支持选 Agent）
struct KanjoQuotaRingWidget: Widget {
    let kind = "KanjoQuotaRingWidget"

    var body: some WidgetConfiguration {
        AppIntentConfiguration(
            kind: kind,
            intent: SelectQuotaAgentIntent.self,
            provider: KanjoQuotaIntentTimelineProvider()
        ) { entry in
            KanjoProGate(entry: entry) { QuotaRingWidgetView(entry: entry) }
        }
        .configurationDisplayName(L10n.tr("ios.widget.quota_ring.name"))
        .description(L10n.tr("ios.widget.quota_ring.desc"))
        .supportedFamilies([.accessoryCircular])
    }
}

/// W4: 今天 + 5 小时（锁屏矩形，支持选 Agent）
struct KanjoTodayQuotaWidget: Widget {
    let kind = "KanjoTodayQuotaWidget"

    var body: some WidgetConfiguration {
        AppIntentConfiguration(
            kind: kind,
            intent: SelectQuotaAgentIntent.self,
            provider: KanjoQuotaIntentTimelineProvider()
        ) { entry in
            KanjoProGate(entry: entry) { TodayQuotaRectangularWidgetView(entry: entry) }
        }
        .configurationDisplayName(L10n.tr("ios.widget.today_quota.name"))
        .description(L10n.tr("ios.widget.today_quota.desc"))
        .supportedFamilies([.accessoryRectangular])
    }
}

/// W5: 一行（锁屏时钟上方）
struct KanjoInlineWidget: Widget {
    let kind = "KanjoInlineWidget"

    var body: some WidgetConfiguration {
        StaticConfiguration(kind: kind, provider: KanjoStaticTimelineProvider()) { entry in
            KanjoProGate(entry: entry) { TodayInlineWidgetView(entry: entry) }
        }
        .configurationDisplayName(L10n.tr("ios.widget.inline.name"))
        .description(L10n.tr("ios.widget.inline.desc"))
        .supportedFamilies([.accessoryInline])
    }
}

/// W6: 用量（主屏中号；和其他小组件一样读 App Group 缓存）
struct KanjoUsageWidget: Widget {
    let kind = "KanjoUsageWidget"

    var body: some WidgetConfiguration {
        StaticConfiguration(kind: kind, provider: KanjoStaticTimelineProvider()) { entry in
            KanjoProGate(entry: entry) { UsageWidgetView(entry: entry) }
        }
        .configurationDisplayName(L10n.tr("ios.widget.usage.name"))
        .description(L10n.tr("ios.widget.usage.desc"))
        .supportedFamilies([.systemMedium])
    }
}

/// W7: 额度与余额看板（主屏中 / 大）
struct KanjoQuotasBoardWidget: Widget {
    let kind = "KanjoQuotasBoardWidget"

    var body: some WidgetConfiguration {
        StaticConfiguration(kind: kind, provider: KanjoStaticTimelineProvider()) { entry in
            KanjoProGate(entry: entry) { QuotasBoardWidgetView(entry: entry) }
        }
        .configurationDisplayName(L10n.tr("ios.widget.quotas_board.name"))
        .description(L10n.tr("ios.widget.quotas_board.desc"))
        .supportedFamilies([.systemMedium, .systemLarge])
    }
}

@main
struct KanjoWidgetBundle: WidgetBundle {
    init() {
        WidgetSnapshotCache.applySharedLanguagePreference()
    }

    var body: some Widget {
        KanjoTodayWidget()
        KanjoQuotaWidget()
        KanjoQuotaRingWidget()
        KanjoTodayQuotaWidget()
        KanjoInlineWidget()
        KanjoUsageWidget()
        KanjoQuotasBoardWidget()
    }
}
