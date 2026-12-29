import Foundation

// 订阅价值（CONTRACT.md 7.4.1）：纯函数。账期用量走 RangeEngine，和「Billing cycle」范围同一套口径。
// 视图只负责把这些数字画出来。

/// 契约要求卡片底部固定的一句，不可隐藏。
public var subscriptionValueExplanation: String {
    L10n.tr("overview.subscription_value.explanation")
}

/// 额度卡的一行。percent 为 nil 时显示「—」（窗口已结束或缓存没有百分比）。
public struct QuotaRow: Equatable, Identifiable {
    public var id: String          // "five_hour" | "weekly" | extra id
    public var title: String
    public var percent: Double?    // 0–100
    public var detail: String      // 重置文案，或「窗口已结束」
    public var compactDetail: String
    public var used: Double?
    public var limit: Double?
    public var unit: String?

    public init(id: String, title: String, percent: Double?, detail: String, compactDetail: String? = nil,
                used: Double? = nil, limit: Double? = nil, unit: String? = nil) {
        self.id = id
        self.title = title
        self.percent = percent
        self.detail = detail
        self.compactDetail = compactDetail ?? detail
        self.used = used
        self.limit = limit
        self.unit = unit
    }
}

/// 进度条色调：≥ 80% 警示，≥ 95% 才用红色。
public enum QuotaLevel: Equatable, Sendable {
    case normal, warning, critical
}

public enum SubscriptionValue {
    public static var assumedDayHelp: String {
        L10n.tr("overview.renewal_day_unknown_help")
    }

    public static func needsRenewalDay(_ sub: Subscription) -> Bool {
        sub.cycleSource == "rolling_30d"
    }

    public static func billingPage(for agent: String) -> URL? {
        switch agent {
        case "claude": return URL(string: "https://claude.ai/settings/billing")
        case "codex": return URL(string: "https://chatgpt.com/settings/billing")
        case "antigravity": return URL(string: "https://one.google.com/subscriptions")
        case "copilot": return URL(string: "https://github.com/settings/copilot")
        case "grok": return URL(string: "https://x.com/settings/premium")
        case "minimax": return URL(string: "https://platform.minimax.io")
        case "qwen": return URL(string: "https://dashscope.console.aliyun.com")
        case "commandcode": return URL(string: "https://commandcode.ai")
        case "opencode": return URL(string: "https://opencode.ai")
        default: return nil
        }
    }

    /// cycle_source 优先：手填档位也可能仍然不知道续费日。
    public static func anchorSource(_ sub: Subscription) -> String {
        switch sub.cycleSource {
        case "rolling_30d": return L10n.tr("settings.source.not_set")
        case "manual": return L10n.tr("settings.source.manual")
        case "subscription_date": return L10n.tr("settings.source.detected")
        default: return sub.source == "manual" ? L10n.tr("settings.source.manual") : L10n.tr("settings.source.detected")
        }
    }

    /// 悬停订阅行时的额度卡（契约 quota_windows）：5 小时窗口、周窗口各一行。
    /// 没有该 agent 的窗口时返回空数组（不显示卡片）。5 小时窗口已结束时那一行标「窗口已结束」。
    public static func quotaRows(_ window: QuotaWindow?, timezone: TimeZone, now: Date = Date(),
                                 language: String? = nil) -> [QuotaRow] {
        guard let window else { return [] }
        var rows: [QuotaRow] = []
        if let hours = window.fiveHourWindowHours {
            let reset = window.fiveHourResetsAt.flatMap(ReportDates.parseTimestamp).flatMap { $0 > now ? $0 : nil }
            let unused = isUnused(percent: window.fiveHourUsedPercent, resetsAt: window.fiveHourResetsAt)
            let endedText = L10n.tr(unused ? "overview.quota.unused" : "overview.quota.ended", language: language)
            rows.append(QuotaRow(id: "five_hour", title: windowName(hours: hours),
                                 percent: reset == nil && !unused ? nil : clampPercent(window.fiveHourUsedPercent),
                                 detail: reset.map { resetText($0, timezone: timezone, now: now, language: language) }
                                    ?? endedText,
                                 compactDetail: reset.map { compactResetText($0, timezone: timezone, now: now, language: language) }
                                    ?? endedText))
        }
        if let reset = ReportDates.parseTimestamp(window.weeklyResetsAt) {
            let ended = reset <= now
            let endedText = L10n.tr("overview.quota.ended")
            rows.append(QuotaRow(id: "weekly", title: windowName(hours: window.weeklyWindowHours),
                                 percent: ended ? nil : clampPercent(window.weeklyUsedPercent),
                                 detail: ended ? endedText
                                    : resetText(reset, timezone: timezone, now: now, language: language),
                                 compactDetail: ended ? endedText
                                    : compactResetText(reset, timezone: timezone, now: now, language: language),
                                 used: ended ? nil : window.weeklyUsed,
                                 limit: window.weeklyLimit,
                                 unit: window.weeklyUnit))
        }
        if let extra = window.extraWindows {
            for ew in extra {
                let reset = ew.resetsAt.flatMap(ReportDates.parseTimestamp).flatMap { $0 > now ? $0 : nil }
                let unused = isUnused(percent: ew.usedPercent, resetsAt: ew.resetsAt)
                let endedText = L10n.tr(unused ? "overview.quota.unused" : "overview.quota.ended", language: language)
                rows.append(QuotaRow(
                    id: ew.id,
                    title: extraWindowTitle(ew, language: language),
                    percent: reset == nil && !unused ? nil : clampPercent(ew.usedPercent),
                    detail: reset.map { resetText($0, timezone: timezone, now: now, language: language) }
                        ?? endedText,
                    compactDetail: reset.map { compactResetText($0, timezone: timezone, now: now, language: language) }
                        ?? endedText,
                    used: reset == nil && !unused ? nil : ew.used,
                    limit: ew.limit,
                    unit: ew.unit
                ))
            }
        }
        return rows
    }

    /// 0% 且没有重置时间：窗口从第一次使用才开始计时，这是还没用过，不是已结束。
    static func isUnused(percent: Double?, resetsAt: String?) -> Bool {
        resetsAt.flatMap(ReportDates.parseTimestamp) == nil && (percent.map { $0.isFinite && $0 <= 0 } ?? false)
    }

    /// Localized title for an ``extra_windows`` entry. The Claude/GPT (3p)
    /// buckets (ids ``3p-weekly`` / ``3p-5h``) get a dedicated localized label;
    /// every other id keeps the title the CLI supplied.
    public static func extraWindowTitle(_ ew: ExtraQuotaWindow, language: String? = nil) -> String {
        switch ew.id {
        case "3p-weekly":
            return L10n.tr("overview.quota.claude_gpt_weekly", language: language)
        case "3p-5h":
            return L10n.tr("overview.quota.claude_gpt_five_hour", language: language)
        default:
            return ew.title
        }
    }

    public static func windowName(hours: Int) -> String {
        hours == 720 ? L10n.tr("overview.quota.monthly")
            : hours == 168 ? L10n.tr("overview.quota.weekly")
            : hours == 5 ? L10n.tr("overview.quota.five_hour")
            : L10n.tr("overview.quota.hours", hours)
    }

    /// 「2 小时 5 分后重置 · 周二 10:00」：相对时间 + 报告时区的绝对时间（当天只给时刻）。
    public static func resetText(_ reset: Date, timezone: TimeZone, now: Date = Date(), language: String? = nil) -> String {
        let (rel, abs) = resetParts(reset, timezone: timezone, now: now, language: language)
        return L10n.tr("overview.quota.resets_in", rel, abs)
    }

    /// 紧凑重置文案：「2d 14h · Fri 4:40 PM」，省略前缀以适配 Agent 行单行展示。
    public static func compactResetText(_ reset: Date, timezone: TimeZone, now: Date = Date(), language: String? = nil) -> String {
        let (rel, abs) = resetParts(reset, timezone: timezone, now: now, language: language)
        return "\(rel) · \(abs)"
    }

    private static func resetParts(_ reset: Date, timezone: TimeZone, now: Date, language: String?) -> (String, String) {
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = timezone
        // 24 小时以内省略星期（只显示时刻），避免跨午夜后变成 "4h 49m · Wed 1:25 AM" 导致过长。
        let minutes = max(1, Int((reset.timeIntervalSince(now) / 60).rounded(.up)))
        let template = minutes < 1440 ? "jmm" : "EEEjmm"
        let absolute = RangeCaptionBuilder.templateFormatter(template, cal, language: language).string(from: reset)
        return (relative(from: now, to: reset, language: language), absolute)
    }

    /// 剩余时长，向上取整到分钟：不到 1 小时给分钟，不到 1 天给时+分，否则天+时。
    public static func relative(from now: Date, to date: Date, language: String? = nil) -> String {
        let minutes = max(1, Int((date.timeIntervalSince(now) / 60).rounded(.up)))
        if minutes < 60 { return L10n.tr("overview.quota.rel_m", language: language, minutes) }
        if minutes < 1440 { return L10n.tr("overview.quota.rel_hm", language: language, minutes / 60, minutes % 60) }
        return L10n.tr("overview.quota.rel_dh", language: language, minutes / 1440, minutes % 1440 / 60)
    }

    public static func level(_ percent: Double?) -> QuotaLevel {
        guard let p = percent else { return .normal }
        return p >= 95 ? .critical : p >= 80 ? .warning : .normal
    }

    private static func clampPercent(_ p: Double?) -> Double? {
        guard let p, p.isFinite else { return nil }
        return min(max(p, 0), 100)
    }

    /// 用量 ÷ 月费。月费为空或不是正数时为 nil（界面显示「—」，不显示倍数）。
    public static func multiplier(usage: Double, monthlyPriceUsd: Double?) -> Double? {
        guard let price = monthlyPriceUsd, price > 0, usage.isFinite else { return nil }
        let m = usage / price
        return m.isFinite ? m : nil
    }

    /// 本项目账期用量 ÷ 该 agent 全部账期用量。总量为 0 时没有占比（调用方跳过这一行）。
    public static func share(part: Double, total: Double) -> Double? {
        guard total > 0, part.isFinite, total.isFinite else { return nil }
        return part / total
    }

    /// 每个有订阅的 agent 一行，按账期用量降序。用量是该 agent 从自己的 cycle_start 到 now，
    /// 全部项目加上 unattributed / excluded 的 API 等价金额。
    public static func rows(of report: UsageReport, now: Date = Date(), cycleUsage: CycleUsage? = nil) -> [SubscriptionRow] {
        let subs = report.subscriptions ?? [:]
        guard !subs.isEmpty else { return [] }
        let usage = cycleUsage ?? self.cycleUsage(of: report, now: now)
        return subs.map { agent, sub in
            let cost = usage.total(for: agent)
            return SubscriptionRow(
                agent: agent, planLabel: sub.planLabel, monthlyPriceUsd: sub.monthlyPriceUsd,
                usage: cost, multiplier: multiplier(usage: cost, monthlyPriceUsd: sub.monthlyPriceUsd),
                extraUsageEnabled: sub.extraUsageEnabled,
                account: sub.account,
                accountsPriced: sub.accountsPriced)
        }.sorted { a, b in
            a.usage != b.usage ? a.usage > b.usage : a.agent < b.agent
        }
    }

    /// 这个项目里、有订阅且账期总量 > 0 的 agent。占比 = 本项目账期 cost ÷ 该 agent 全部账期 cost。
    /// 按占比降序。总量为 0 的 agent 跳过。
    public static func shares(project id: String, report: UsageReport, now: Date = Date()) -> [CycleShare] {
        let subs = report.subscriptions ?? [:]
        guard !subs.isEmpty else { return [] }
        let usage = cycleUsage(of: report, now: now)
        var out: [CycleShare] = []
        for (agent, sub) in subs {
            let total = usage.total(for: agent)
            let part = usage.cost(project: id, agent: agent)
            guard let share = share(part: part, total: total) else { continue }
            out.append(CycleShare(agent: agent, planLabel: sub.planLabel, share: share, projectCost: part))
        }
        return out.sorted { a, b in
            a.share != b.share ? a.share > b.share : a.agent < b.agent
        }
    }

    /// 按各 agent 自己的 cycle_start 过滤后的金额。项目走 by_day，两个桶走 by_model_by_day（旧报告没有时走 sessions_detail）。
    public static func cycleUsage(of report: UsageReport, now: Date = Date()) -> CycleUsage {
        let spec = RangeEngine.spec(.billingCycle, report: report, now: now)
        let filtered = RangeEngine.filtered(report, range: spec, fallbackAgentFor: fallbackAgent)
        var totals: [String: Double] = [:]
        var byProject: [String: [String: Double]] = [:]
        for p in filtered.projects {
            var costs: [String: Double] = [:]
            for a in p.byAgent where a.cost != 0 {
                costs[a.agent] = a.cost
                totals[a.agent, default: 0] += a.cost
            }
            if !costs.isEmpty { byProject[p.id] = costs }
        }
        for bucket in [filtered.unattributed, filtered.excluded] {
            for (agent, usage) in bucket.usageByAgent(in: spec) { totals[agent, default: 0] += usage.cost }
        }
        return CycleUsage(totalByAgent: totals, projectAgentCost: byProject)
    }

    /// 和总览 RangeContext 一样：缺 by_agent 时记到项目的主力 agent。
    private static func fallbackAgent(_ p: Project) -> String {
        dominantAgent(p.byAgent)?.agent ?? p.byAgent.first?.agent ?? "unknown"
    }
}

/// 提醒按 agent 记住关闭状态；新出现的未知续费日仍会提醒。
public enum RenewalNudge {
    public static func parseDismissed(_ raw: String) -> Set<String> {
        Set(raw.split(separator: ",").map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty })
    }

    public static func serializeDismissed(_ agents: Set<String>) -> String {
        agents.sorted().joined(separator: ",")
    }

    public static func pendingAgents(subscriptions: [String: Subscription], dismissed: Set<String>) -> [String] {
        subscriptions.filter { SubscriptionValue.needsRenewalDay($0.value) && !dismissed.contains($0.key) }
            .map(\.key).sorted()
    }
}

/// 设置行的导航字符串同时作为 ScrollViewReader 的 anchor，不依赖报告是否加载。
public enum SubscriptionSettingsRoute {
    public static func anchor(for agent: String) -> String { "settings:subscriptions:\(agent)" }

    public static func parse(_ raw: String) -> (agent: String, isEdit: Bool)? {
        let parts = raw.split(separator: ":", omittingEmptySubsequences: false)
        guard parts.count == 3 || parts.count == 4 else { return nil }
        guard parts[0].lowercased() == "settings", parts[1].lowercased() == "subscriptions", !parts[2].isEmpty else { return nil }
        if parts.count == 4 {
            guard parts[3].lowercased() == "edit" else { return nil }
            return (String(parts[2]).lowercased(), true)
        }
        return (String(parts[2]).lowercased(), false)
    }

    public static func agent(from raw: String) -> String? {
        guard let (agent, isEdit) = parse(raw), !isEdit else { return nil }
        return agent
    }

    public static func editAgent(from raw: String) -> String? {
        guard let (agent, isEdit) = parse(raw), isEdit else { return nil }
        return agent
    }
}

public struct SubscriptionRow: Equatable, Identifiable {
    public var agent: String
    public var planLabel: String
    public var monthlyPriceUsd: Double?
    public var usage: Double
    public var multiplier: Double?
    public var extraUsageEnabled: Bool
    public var account: SubscriptionAccount?
    public var accountsPriced: Int?
    public var id: String { agent }

    public init(
        agent: String,
        planLabel: String,
        monthlyPriceUsd: Double?,
        usage: Double,
        multiplier: Double?,
        extraUsageEnabled: Bool,
        account: SubscriptionAccount? = nil,
        accountsPriced: Int? = nil
    ) {
        self.agent = agent
        self.planLabel = planLabel
        self.monthlyPriceUsd = monthlyPriceUsd
        self.usage = usage
        self.multiplier = multiplier
        self.extraUsageEnabled = extraUsageEnabled
        self.account = account
        self.accountsPriced = accountsPriced
    }
}

public struct CycleShare: Equatable, Identifiable {
    public var agent: String
    public var planLabel: String
    public var share: Double
    public var projectCost: Double
    public var id: String { agent }
}

public struct CycleUsage: Equatable {
    public var totalByAgent: [String: Double]
    public var projectAgentCost: [String: [String: Double]]

    public func total(for agent: String) -> Double { totalByAgent[agent] ?? 0 }

    public func cost(project id: String, agent: String) -> Double {
        projectAgentCost[id]?[agent] ?? 0
    }
}
