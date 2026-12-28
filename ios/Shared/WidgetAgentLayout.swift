import Foundation
import KanjoCore

/// 小组件里各个订阅（agent）的排列：用户在 App 里拖动排序、可隐藏，小组件按这个顺序填位置。
/// 存在 App Group 的 UserDefaults 里，主 App 写、小组件扩展读。
/// 顺序里没有的 agent 排在后面，保持默认顺序；顺序里已经不存在的 agent 直接忽略。
enum WidgetAgentLayout {
    static let orderKey = "widgetAgentOrder"
    static let hiddenKey = "widgetAgentHidden"

    static var order: [String] {
        get {
            SubscriptionOrder.parse(WidgetSnapshotCache.sharedDefaults?.string(forKey: orderKey) ?? "")
        }
        set {
            WidgetSnapshotCache.sharedDefaults?.set(SubscriptionOrder.serialize(newValue), forKey: orderKey)
        }
    }

    static var hidden: Set<String> {
        get {
            Set(SubscriptionOrder.parse(WidgetSnapshotCache.sharedDefaults?.string(forKey: hiddenKey) ?? ""))
        }
        set {
            WidgetSnapshotCache.sharedDefaults?.set(
                SubscriptionOrder.serialize(newValue.sorted()), forKey: hiddenKey
            )
        }
    }

    /// 保存「小组件排列」页的结果。页面只列出当前有额度数据的 agent；
    /// 暂时没有数据的那些不在 `agents` 里，它们之前的位置和隐藏设置要留着。
    static func save(agents: [String], hidden newHidden: Set<String>) {
        order = mergedOrder(agents, saved: order)
        hidden = newHidden.union(hidden.subtracting(agents))
    }

    /// 页面上的 agent 用新顺序，不在页面上的留在原来的位次上。
    static func mergedOrder(_ agents: [String], saved: [String]) -> [String] {
        let shown = Set(agents)
        var result = agents
        for (index, agent) in saved.enumerated() where !shown.contains(agent) {
            result.insert(agent, at: min(index, result.count))
        }
        return result
    }

    static func reset() {
        WidgetSnapshotCache.sharedDefaults?.removeObject(forKey: orderKey)
        WidgetSnapshotCache.sharedDefaults?.removeObject(forKey: hiddenKey)
    }

    /// 按保存的顺序排列；`dropHidden` 为 true 时去掉被隐藏的。
    static func arrange(_ agents: [String], dropHidden: Bool = true) -> [String] {
        arrange(agents, id: { $0 }, order: order, hidden: dropHidden ? hidden : [])
    }

    /// 泛型版本：额度看板按卡片（`card.agent`）排列。
    static func arrange<T>(
        _ items: [T],
        id: (T) -> String,
        order: [String]? = nil,
        hidden: Set<String>? = nil
    ) -> [T] {
        let order = order ?? Self.order
        let hidden = hidden ?? Self.hidden
        let visible = items.filter { !hidden.contains(id($0)) }
        var placed = Set<String>()
        var result: [T] = []
        for agent in order {
            if let item = visible.first(where: { id($0) == agent }), placed.insert(agent).inserted {
                result.append(item)
            }
        }
        for item in visible where !placed.contains(id(item)) {
            result.append(item)
        }
        return result
    }

    /// 设置页用：全部 agent（含已隐藏的）按保存顺序排好。
    static func editableList(_ agents: [String]) -> [String] {
        arrange(agents, id: { $0 }, order: order, hidden: [])
    }
}

extension WidgetSnapshot {
    /// 有额度数据的 agent，按用户在「小组件排列」里设的顺序，隐藏的不出现。
    func arrangedQuotaAgents(now: Date? = nil) -> [String] {
        WidgetAgentLayout.arrange(quotaAgents(now: now))
    }
}
