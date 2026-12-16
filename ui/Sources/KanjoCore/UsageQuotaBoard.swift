import Foundation

/// 手机端 Usage 面板单条进度数据（以剩余百分比展示，贴近随用随看习惯）。
public struct UsageQuotaBarRow: Equatable, Identifiable, Sendable {
    public var id: String
    public var label: String
    /// 剩余百分比（0–100）；窗口已结束或未知时为 nil。
    public var remainingPercent: Double?
    /// 已用百分比（0–100）；窗口已结束或未知时为 nil。
    public var usedPercent: Double?
    /// 倒计时文案（如 "4h 24m"、"4d 18h"）；计数型窗口或已结束窗口可为 nil。
    public var countdownText: String?
    /// 计数型剩余文本（如 "Left 0/20k"）。
    public var countText: String?
    public var level: QuotaLevel
    public var isEnded: Bool

    public init(
        id: String,
        label: String,
        remainingPercent: Double?,
        usedPercent: Double?,
        countdownText: String?,
        countText: String? = nil,
        level: QuotaLevel,
        isEnded: Bool
    ) {
        self.id = id
        self.label = label
        self.remainingPercent = remainingPercent
        self.usedPercent = usedPercent
        self.countdownText = countdownText
        self.countText = countText
        self.level = level
        self.isEnded = isEnded
    }
}

/// 手机端 Usage 面板单张 Agent 卡片。
public struct UsageQuotaCard: Equatable, Identifiable, Sendable {
    public var agent: String
    public var title: String
    public var planBadge: String?
    public var rows: [UsageQuotaBarRow]

    public var id: String { agent }

    public init(agent: String, title: String, planBadge: String?, rows: [UsageQuotaBarRow]) {
        self.agent = agent
        self.title = title
        self.planBadge = planBadge
        self.rows = rows
    }

    /// 一行概览（总览入口、小组件）用的代表窗口：优先活跃的每周窗口，其次任一有百分比的活跃窗口。
    public var primaryRow: UsageQuotaBarRow? {
        rows.first(where: { $0.id == "weekly" && !$0.isEnded && $0.remainingPercent != nil })
            ?? rows.first(where: { !$0.isEnded && $0.remainingPercent != nil })
            ?? rows.first
    }
}

/// 手机端 Usage 面板聚合数据（纯函数构建，无 SwiftUI 依赖）。
public struct UsageQuotaBoard: Equatable, Sendable {
    public var cards: [UsageQuotaCard]
    public var balances: [ProviderBalance]

    public var isEmpty: Bool { cards.isEmpty && balances.isEmpty }

    public init(cards: [UsageQuotaCard], balances: [ProviderBalance]) {
        self.cards = cards
        self.balances = balances
    }

    /// 剩余百分比最低的活跃窗口（用于顶部状态指示 pill）。
    public var lowestRemainingRow: (card: UsageQuotaCard, row: UsageQuotaBarRow)? {
        var best: (card: UsageQuotaCard, row: UsageQuotaBarRow, pct: Double)?
        for card in cards {
            for row in card.rows where !row.isEnded {
                guard let pct = row.remainingPercent else { continue }
                if best == nil || pct < best!.pct {
                    best = (card, row, pct)
                }
            }
        }
        return best.map { ($0.card, $0.row) }
    }

    /// 整体状态：取剩余最少的活跃窗口的等级；没有活跃窗口时视为正常。
    public var overallLevel: QuotaLevel {
        lowestRemainingRow?.row.level ?? .normal
    }

    /// 处于偏低或告急状态的活跃窗口数量。
    public var lowRowCount: Int {
        cards.reduce(0) { total, card in
            total + card.rows.filter { !$0.isEnded && $0.remainingPercent != nil && $0.level != .normal }.count
        }
    }

    private static let priorityOrder: [String: Int] = [
        "claude": 0,
        "antigravity": 1,
        "codex": 2,
        "grok": 3,
        "copilot": 4,
    ]

    private static let shortTitles: [String: String] = [
        "claude": "Claude",
        "antigravity": "Antigravity",
        "codex": "Codex",
        "grok": "Grok",
        "copilot": "Copilot",
    ]

    public static func build(report: UsageReport, now: Date = Date(), language: String? = nil) -> UsageQuotaBoard {
        let planLabels = report.subscriptions?.mapValues(\.planLabel)
        return build(
            quotaWindows: report.quotaWindows,
            planLabels: planLabels,
            providerBalances: report.providerBalances,
            now: now,
            language: language
        )
    }

    public static func build(
        quotaWindows: [String: QuotaWindow]?,
        planLabels: [String: String]?,
        providerBalances: [ProviderBalance]?,
        now: Date = Date(),
        language: String? = nil
    ) -> UsageQuotaBoard {
        let windows = quotaWindows ?? [:]
        let labels = planLabels ?? [:]
        let orderedAgents = windows.keys.sorted { a, b in
            let pa = priorityOrder[a] ?? 99
            let pb = priorityOrder[b] ?? 99
            if pa != pb { return pa < pb }
            return a < b
        }

        var cards: [UsageQuotaCard] = []
        for agent in orderedAgents {
            guard let window = windows[agent] else { continue }
            let rows = buildRows(agent: agent, window: window, now: now, language: language)
            guard !rows.isEmpty else { continue }
            let title = shortTitles[agent] ?? AgentColors.label(for: agent)
            let badge = cleanPlanBadge(agent: agent, planLabel: labels[agent])
            cards.append(UsageQuotaCard(agent: agent, title: title, planBadge: badge, rows: rows))
        }

        let balances = providerBalances ?? []
        return UsageQuotaBoard(cards: cards, balances: balances)
    }

    static func cleanPlanBadge(agent: String, planLabel: String?) -> String? {
        guard let raw = planLabel?.trimmingCharacters(in: .whitespacesAndNewlines), !raw.isEmpty else {
            return nil
        }
        let prefixes: [String]
        switch agent {
        case "claude": prefixes = ["Claude "]
        case "antigravity": prefixes = ["Google ", "Antigravity "]
        case "codex": prefixes = ["ChatGPT ", "OpenAI ", "Codex "]
        case "copilot": prefixes = ["GitHub Copilot ", "Copilot "]
        case "grok": prefixes = ["Grok "]
        default: prefixes = []
        }
        for prefix in prefixes {
            if raw.lowercased().hasPrefix(prefix.lowercased()) {
                let trimmed = String(raw.dropFirst(prefix.count)).trimmingCharacters(in: .whitespacesAndNewlines)
                if !trimmed.isEmpty { return trimmed }
            }
        }
        return raw
    }

    private static func buildRows(
        agent: String,
        window: QuotaWindow,
        now: Date,
        language: String?
    ) -> [UsageQuotaBarRow] {
        var rows: [UsageQuotaBarRow] = []

        if agent == "antigravity" {
            // Antigravity 双池：Gemini 5h/7d 与 Claude/GPT 5h/7d 按截图顺序展示
            if let hours = window.fiveHourWindowHours {
                rows.append(makeRow(
                    id: "five_hour",
                    label: L10n.tr("ios.usage_sheet.gemini_five_hour", language: language),
                    usedPercent: window.fiveHourUsedPercent,
                    resetsAt: window.fiveHourResetsAt,
                    now: now,
                    language: language
                ))
                _ = hours
            }
            if window.weeklyResetsAt.isEmpty == false {
                rows.append(makeRow(
                    id: "weekly",
                    label: L10n.tr("ios.usage_sheet.gemini_weekly", language: language),
                    usedPercent: window.weeklyUsedPercent,
                    resetsAt: window.weeklyResetsAt,
                    now: now,
                    language: language
                ))
            }
            let extras = window.extraWindows ?? []
            let sortedExtras = extras.sorted { a, b in
                let aRank = (a.windowHours ?? 999)
                let bRank = (b.windowHours ?? 999)
                if aRank != bRank { return aRank < bRank }
                return a.id < b.id
            }
            for ew in sortedExtras {
                let label: String
                switch ew.id {
                case "3p-5h", "antigravity-3p-5h":
                    label = L10n.tr("ios.usage_sheet.claude_gpt_five_hour", language: language)
                case "3p-weekly", "antigravity-3p-weekly":
                    label = L10n.tr("ios.usage_sheet.claude_gpt_weekly", language: language)
                default:
                    label = SubscriptionValue.extraWindowTitle(ew, language: language)
                }
                rows.append(makeRow(
                    id: ew.id,
                    label: label,
                    usedPercent: ew.usedPercent,
                    resetsAt: ew.resetsAt,
                    usedCount: ew.used,
                    limitCount: ew.limit,
                    now: now,
                    language: language
                ))
            }
            return rows
        }

        if let hours = window.fiveHourWindowHours {
            rows.append(makeRow(
                id: "five_hour",
                label: shortWindowLabel(hours: hours, unit: nil, language: language),
                usedPercent: window.fiveHourUsedPercent,
                resetsAt: window.fiveHourResetsAt,
                now: now,
                language: language
            ))
        }

        if !window.weeklyResetsAt.isEmpty {
            rows.append(makeRow(
                id: "weekly",
                label: shortWindowLabel(hours: window.weeklyWindowHours, unit: window.weeklyUnit, language: language),
                usedPercent: window.weeklyUsedPercent,
                resetsAt: window.weeklyResetsAt,
                usedCount: window.weeklyUsed,
                limitCount: window.weeklyLimit,
                now: now,
                language: language
            ))
        }

        for ew in window.extraWindows ?? [] {
            let label = ew.unit.map { shortWindowLabel(hours: ew.windowHours ?? 720, unit: $0, language: language) }
                ?? SubscriptionValue.extraWindowTitle(ew, language: language)
            rows.append(makeRow(
                id: ew.id,
                label: label,
                usedPercent: ew.usedPercent,
                resetsAt: ew.resetsAt,
                usedCount: ew.used,
                limitCount: ew.limit,
                now: now,
                language: language
            ))
        }

        return rows
    }

    private static func shortWindowLabel(hours: Int, unit: String?, language: String?) -> String {
        if let unit = unit?.lowercased() {
            if unit == "credits" {
                return L10n.tr("ios.usage_sheet.ai_credits", language: language)
            }
            if unit == "requests" {
                return L10n.tr("ios.usage_sheet.premium_requests", language: language)
            }
            if unit == "chat" {
                return L10n.tr("ios.usage_sheet.copilot_chat", language: language)
            }
            if unit == "completions" {
                return L10n.tr("ios.usage_sheet.copilot_completions", language: language)
            }
        }
        switch hours {
        case 5: return L10n.tr("ios.widget.five_hour_short", language: language)
        case 168: return L10n.tr("ios.widget.weekly_short", language: language)
        case 720: return L10n.tr("overview.quota.monthly", language: language)
        default: return "\(hours)h"
        }
    }

    private static func makeRow(
        id: String,
        label: String,
        usedPercent: Double?,
        resetsAt: String?,
        usedCount: Double? = nil,
        limitCount: Double? = nil,
        now: Date,
        language: String?
    ) -> UsageQuotaBarRow {
        let parsedReset = resetsAt.flatMap(ReportDates.parseTimestamp)
        let isExpired = parsedReset.map { $0 <= now } ?? false
        let resetDate = isExpired ? nil : parsedReset
        let isFreshUnused = (parsedReset == nil) && (usedPercent.map { $0.isFinite && $0 <= 0.0 } ?? false)
        let isEnded = isExpired || (resetDate == nil && !isFreshUnused)
        let clampedUsed: Double? = isEnded ? nil : usedPercent.flatMap { p in
            p.isFinite ? min(max(p, 0), 100) : nil
        }
        let remaining: Double? = clampedUsed.map { max(0, min(100, (100 - $0).rounded())) }
        let level = SubscriptionValue.level(clampedUsed)

        var countText: String? = nil
        if !isEnded, let used = usedCount, let limit = limitCount, limit > 0, used.isFinite, limit.isFinite {
            let rem = max(0, limit - used)
            countText = L10n.tr(
                "ios.usage_sheet.remaining_ratio",
                language: language,
                Fmt.quotaCount(rem),
                Fmt.quotaCount(limit)
            )
        }
        let countdown = resetDate.map { SubscriptionValue.relative(from: now, to: $0, language: language) }

        return UsageQuotaBarRow(
            id: id,
            label: label,
            remainingPercent: remaining,
            usedPercent: clampedUsed,
            countdownText: countdown,
            countText: countText,
            level: level,
            isEnded: isEnded
        )
    }
}
