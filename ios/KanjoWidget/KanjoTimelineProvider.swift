import Foundation
import KanjoCore
import WidgetKit

enum KanjoTimelineBuilder {
    static let refreshInterval: TimeInterval = 30 * 60

    static func makeEntries(
        snapshot: WidgetSnapshot?,
        selectedAgentID: String?,
        now: Date = Date(),
        isPro: Bool = true
    ) -> (entries: [KanjoWidgetEntry], reloadDate: Date) {
        let nextRefresh = now.addingTimeInterval(refreshInterval)
        guard let snapshot else {
            let entry = KanjoWidgetEntry(date: now, snapshot: nil, selectedAgentID: selectedAgentID, isPro: isPro)
            return ([entry], nextRefresh)
        }

        var checkpoints = Set<Date>([now])

        // 1. 所有额度重置时刻各插入一条时间线，重置点一到立刻切为“已重置”。
        for resetDate in snapshot.upcomingResetDates(after: now) {
            checkpoints.insert(resetDate)
        }

        // 2. 快照满 2 小时转为过期状态的时刻。
        if let generatedDate = snapshot.generatedDate {
            let staleTransition = generatedDate.addingTimeInterval(WidgetSnapshot.staleThreshold + 1)
            if staleTransition > now {
                checkpoints.insert(staleTransition)
            }
        }

        // 3. 报告时区下跨入次日零点时，今天花费立刻变为“—”。
        let cal = RangeEngine.calendar(timezone: snapshot.resolvedTimezone)
        let todayStart = cal.startOfDay(for: now)
        if let nextMidnight = cal.date(byAdding: .day, value: 1, to: todayStart), nextMidnight > now {
            checkpoints.insert(nextMidnight)
        }

        // 4. 倒计时和「几小时前」跟着时间走。
        checkpoints.formUnion(WidgetSnapshot.clockTicks(after: now))

        let sortedDates = checkpoints.sorted()
        let entries = sortedDates.map { date in
            KanjoWidgetEntry(date: date, snapshot: snapshot, selectedAgentID: selectedAgentID, isPro: isPro)
        }
        return (entries, nextRefresh)
    }
}

/// 小组件实际使用的快照：主 App 在示例模式时用示例数据（日期平移到当前），否则读缓存 / 拉 iCloud。
enum KanjoWidgetData {
    static func cached(now: Date = Date()) -> WidgetSnapshot? {
        if WidgetSnapshotCache.isSampleMode {
            return BundledSampleSnapshotSource().loadWidgetSnapshot(now: now)
        }
        return WidgetSnapshotCache.read()
    }

    static func current(now: Date = Date()) async -> WidgetSnapshot? {
        // 未解锁时小组件只画锁定状态，不用去拉 iCloud。
        guard ProEntitlement.isUnlocked() else { return nil }
        if WidgetSnapshotCache.isSampleMode {
            return BundledSampleSnapshotSource().loadWidgetSnapshot(now: now)
        }
        return await WidgetSnapshotCache.fetchOrFallbackToCache()
    }
}

struct KanjoStaticTimelineProvider: TimelineProvider {
    func placeholder(in context: Context) -> KanjoWidgetEntry {
        .preview()
    }

    func getSnapshot(in context: Context, completion: @escaping (KanjoWidgetEntry) -> Void) {
        WidgetSnapshotCache.applySharedLanguagePreference()
        if context.isPreview {
            completion(.preview())
            return
        }
        // 真实主屏不用示例数据顶上（主 App 处于示例模式时除外）；没缓存就走“打开 Kanjo 设置同步”。
        let isPro = ProEntitlement.isUnlocked()
        completion(KanjoWidgetEntry(date: Date(), snapshot: isPro ? KanjoWidgetData.cached() : nil, isPro: isPro))
    }

    func getTimeline(in context: Context, completion: @escaping (Timeline<KanjoWidgetEntry>) -> Void) {
        Task {
            let now = Date()
            let isPro = ProEntitlement.isUnlocked()
            let snapshot = await KanjoWidgetData.current(now: now)
            let built = KanjoTimelineBuilder.makeEntries(
                snapshot: snapshot,
                selectedAgentID: nil,
                now: now,
                isPro: isPro
            )
            completion(Timeline(entries: built.entries, policy: .after(built.reloadDate)))
        }
    }
}

struct KanjoQuotaIntentTimelineProvider: AppIntentTimelineProvider {
    typealias Entry = KanjoWidgetEntry
    typealias Intent = SelectQuotaAgentIntent

    func placeholder(in context: Context) -> KanjoWidgetEntry {
        .preview()
    }

    func snapshot(for configuration: SelectQuotaAgentIntent, in context: Context) async -> KanjoWidgetEntry {
        WidgetSnapshotCache.applySharedLanguagePreference()
        let selected = configuration.agent?.id
        if context.isPreview {
            return .preview(selectedAgentID: selected)
        }
        let isPro = ProEntitlement.isUnlocked()
        return KanjoWidgetEntry(
            date: Date(),
            snapshot: isPro ? KanjoWidgetData.cached() : nil,
            selectedAgentID: selected,
            isPro: isPro
        )
    }

    func timeline(for configuration: SelectQuotaAgentIntent, in context: Context) async -> Timeline<KanjoWidgetEntry> {
        let now = Date()
        let selected = configuration.agent?.id
        let isPro = ProEntitlement.isUnlocked()
        let snapshot = await KanjoWidgetData.current(now: now)
        let built = KanjoTimelineBuilder.makeEntries(
            snapshot: snapshot,
            selectedAgentID: selected,
            now: now,
            isPro: isPro
        )
        return Timeline(entries: built.entries, policy: .after(built.reloadDate))
    }
}
