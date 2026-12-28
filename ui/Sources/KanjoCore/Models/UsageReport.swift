import Foundation

// 严格对应 CONTRACT.md 的 Codable 模型。字段名用 CodingKeys 映射 snake_case；
// 契约里标注「可为 null」的字段才是 Optional，其余缺失即解码失败。

/// UI 能完整理解的最高 schema 版本。
public let supportedSchemaVersion = 1

public struct UsageReport: Codable, Equatable {
    public var schemaVersion: Int
    public var generatedAt: String
    public var generatedBy: String?     // 产出工具和版本，如 "kanjo 0.1.0"
    public var timezone: String?        // IANA 时区名，所有 YYYY-MM-DD 按它划分
    public var currency: String
    public var costNote: String
    public var config: ReportConfig
    /// 各 agent 的额度窗口（「Since reset」范围用）；旧数据没有这个字段，拿不到的 agent 不出现。
    public var quotaWindows: [String: QuotaWindow]? = nil
    /// 各 agent 的订阅档位（「Subscription value」卡和「Billing cycle」范围用）；旧数据没有这个字段。
    public var subscriptions: [String: Subscription]? = nil
    /// Antigravity 账号本额度周用量与登录状态；旧数据没有这个字段。
    public var antigravityAccounts: AntigravityAccounts? = nil
    /// 本地抓取的按量 API 账号余额（如 DeepSeek、OpenRouter、Moonshot）；旧数据或无凭据时为 nil。
    public var providerBalances: [ProviderBalance]? = nil
    public var totals: Aggregate
    public var projects: [Project]
    public var buckets: Buckets
    /// 按天 × agent × model 的输出速度与 TTFT 累加统计；旧数据或不含性能数据的导出为 nil。
    public var perfByDay: [PerfDay]? = nil

    enum CodingKeys: String, CodingKey {
        case schemaVersion = "schema_version"
        case generatedAt = "generated_at"
        case generatedBy = "generated_by"
        case timezone
        case currency
        case costNote = "cost_note"
        case config
        case quotaWindows = "quota_windows"
        case subscriptions
        case antigravityAccounts = "antigravity_accounts"
        case providerBalances = "provider_balances"
        case totals, projects, buckets
        case perfByDay = "perf_by_day"
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        schemaVersion = try c.decode(Int.self, forKey: .schemaVersion)
        generatedAt = try c.decode(String.self, forKey: .generatedAt)
        generatedBy = try c.decodeIfPresent(String.self, forKey: .generatedBy)
        timezone = try c.decodeIfPresent(String.self, forKey: .timezone)
        currency = try c.decode(String.self, forKey: .currency)
        costNote = try c.decode(String.self, forKey: .costNote)
        config = try c.decodeIfPresent(ReportConfig.self, forKey: .config)
            ?? ReportConfig(dominantThreshold: 0.8)
        // 逐条宽松解码：某个 agent 的条目坏了（如 weekly_resets_at 为 null）只丢这一条，不拒整份报告。
        quotaWindows = try c.decodeIfPresent([String: LossyDecoded<QuotaWindow>].self, forKey: .quotaWindows)?
            .compactMapValues(\.value)
        subscriptions = try c.decodeIfPresent([String: Subscription].self, forKey: .subscriptions)
        antigravityAccounts = try c.decodeIfPresent(AntigravityAccounts.self, forKey: .antigravityAccounts)
        providerBalances = try c.decodeIfPresent([LossyDecoded<ProviderBalance>].self, forKey: .providerBalances)?
            .compactMap(\.value)
        totals = try c.decode(Aggregate.self, forKey: .totals)
        projects = try c.decode([Project].self, forKey: .projects)
        buckets = try c.decode(Buckets.self, forKey: .buckets)
        perfByDay = try c.decodeIfPresent([PerfDay].self, forKey: .perfByDay)
    }

    /// schema_version 高于本 UI 支持的版本：显示警告，继续渲染。
    public var isNewerSchema: Bool { schemaVersion > supportedSchemaVersion }

    /// 报告里所有 agent 的显示名（agent key → label）。
    public var agentLabels: [String: String] {
        var out: [String: String] = [:]
        for p in projects { for a in p.byAgent { out[a.agent] = a.label } }
        return out
    }

    /// 格式化后的 cost_note 文本。若为空或纯空白返回 nil；若为默认英文字符串则返回本地化文案；否则返回原文。
    public var costNoteDisplayText: String? {
        let trimmed = costNote.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.isEmpty { return nil }
        if trimmed == "API-equivalent cost estimated from public API prices. Not actual subscription spend." {
            return L10n.tr("common.cost_note_default")
        }
        return trimmed
    }
}

public struct ReportConfig: Codable, Equatable {
    public var dominantThreshold: Double
    public var noNetwork: Bool?
    public var family: FamilyConfig?

    enum CodingKeys: String, CodingKey {
        case dominantThreshold = "dominant_threshold"
        case noNetwork = "no_network"
        case family
    }

    public init(dominantThreshold: Double, noNetwork: Bool? = nil, family: FamilyConfig? = nil) {
        self.dominantThreshold = dominantThreshold
        self.noNetwork = noNetwork
        self.family = family
    }
}

public struct FamilyConfig: Codable, Equatable {
    public var since: String?
    public var agents: [String]?

    public init(since: String? = nil, agents: [String]? = nil) {
        self.since = since
        self.agents = agents
    }
}

/// 额度附加窗口（如 Antigravity 中的第三方模型组 Claude / GPT 窗口，或 Claude 的分模型 7d 窗口）。
public struct ExtraQuotaWindow: Codable, Equatable, Identifiable, Sendable {
    public var id: String
    public var title: String
    public var usedPercent: Double?
    public var resetsAt: String?
    public var windowHours: Int?
    public var used: Double?
    public var limit: Double?
    public var unit: String?

    enum CodingKeys: String, CodingKey {
        case id
        case title
        case usedPercent = "used_percent"
        case resetsAt = "resets_at"
        case windowHours = "window_hours"
        case used
        case limit
        case unit
    }

    public init(id: String, title: String, usedPercent: Double? = nil, resetsAt: String? = nil,
                windowHours: Int? = nil, used: Double? = nil, limit: Double? = nil, unit: String? = nil) {
        self.id = id
        self.title = title
        self.usedPercent = usedPercent
        self.resetsAt = resetsAt
        self.windowHours = windowHours
        self.used = used
        self.limit = limit
        self.unit = unit
    }
}

/// 一个 agent 的额度窗口（契约第 2 节 quota_windows）。
public struct QuotaWindow: Codable, Equatable, Sendable {
    public var weeklyResetsAt: String       // 下次周重置，ISO 8601 UTC
    public var weeklyWindowHours: Int
    public var weeklyUsedPercent: Double?   // 0–100；缓存没有或窗口已过时为 nil
    public var weeklyUsed: Double?
    public var weeklyLimit: Double?
    public var weeklyUnit: String?
    public var fiveHourResetsAt: String?
    public var fiveHourWindowHours: Int?
    public var fiveHourUsedPercent: Double?
    public var source: String               // "live" | "cache" | "manual"
    public var extraWindows: [ExtraQuotaWindow]?

    enum CodingKeys: String, CodingKey {
        case weeklyResetsAt = "weekly_resets_at"
        case weeklyWindowHours = "weekly_window_hours"
        case weeklyUsedPercent = "weekly_used_percent"
        case weeklyUsed = "weekly_used"
        case weeklyLimit = "weekly_limit"
        case weeklyUnit = "weekly_unit"
        case fiveHourResetsAt = "five_hour_resets_at"
        case fiveHourWindowHours = "five_hour_window_hours"
        case fiveHourUsedPercent = "five_hour_used_percent"
        case source
        case extraWindows = "extra_windows"
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        weeklyResetsAt = try c.decode(String.self, forKey: .weeklyResetsAt)
        weeklyWindowHours = try c.decode(Int.self, forKey: .weeklyWindowHours)
        weeklyUsedPercent = try c.decodeIfPresent(Double.self, forKey: .weeklyUsedPercent)
        weeklyUsed = try c.decodeIfPresent(Double.self, forKey: .weeklyUsed)
        weeklyLimit = try c.decodeIfPresent(Double.self, forKey: .weeklyLimit)
        weeklyUnit = try c.decodeIfPresent(String.self, forKey: .weeklyUnit)
        fiveHourResetsAt = try c.decodeIfPresent(String.self, forKey: .fiveHourResetsAt)
        fiveHourWindowHours = try c.decodeIfPresent(Int.self, forKey: .fiveHourWindowHours)
        fiveHourUsedPercent = try c.decodeIfPresent(Double.self, forKey: .fiveHourUsedPercent)
        source = try c.decode(String.self, forKey: .source)
        // 附加窗口同样逐条宽松：坏的一条跳过，主窗口照常可用。
        extraWindows = try c.decodeIfPresent([LossyDecoded<ExtraQuotaWindow>].self, forKey: .extraWindows)?
            .compactMap(\.value)
    }

    public init(weeklyResetsAt: String, weeklyWindowHours: Int = 168, weeklyUsedPercent: Double? = nil,
                weeklyUsed: Double? = nil, weeklyLimit: Double? = nil, weeklyUnit: String? = nil,
                fiveHourResetsAt: String? = nil, fiveHourWindowHours: Int? = nil, fiveHourUsedPercent: Double? = nil,
                source: String = "cache", extraWindows: [ExtraQuotaWindow]? = nil) {
        self.weeklyResetsAt = weeklyResetsAt
        self.weeklyWindowHours = weeklyWindowHours
        self.weeklyUsedPercent = weeklyUsedPercent
        self.weeklyUsed = weeklyUsed
        self.weeklyLimit = weeklyLimit
        self.weeklyUnit = weeklyUnit
        self.fiveHourResetsAt = fiveHourResetsAt
        self.fiveHourWindowHours = fiveHourWindowHours
        self.fiveHourUsedPercent = fiveHourUsedPercent
        self.source = source
        self.extraWindows = extraWindows
    }
}

/// 按量 API 账号余额（契约第 2 节 provider_balances）。
public struct ProviderBalance: Codable, Equatable, Identifiable, Sendable {
    public var provider: String
    public var label: String
    public var balance: Double
    public var currency: String
    public var granted: Double?
    public var toppedUp: Double?
    public var fetchedAt: String
    public var source: String

    public var id: String { "\(provider)-\(currency)" }

    enum CodingKeys: String, CodingKey {
        case provider
        case label
        case balance
        case currency
        case granted
        case toppedUp = "topped_up"
        case fetchedAt = "fetched_at"
        case source
    }

    public init(provider: String, label: String, balance: Double, currency: String,
                granted: Double? = nil, toppedUp: Double? = nil, fetchedAt: String, source: String = "live") {
        self.provider = provider
        self.label = label
        self.balance = balance
        self.currency = currency
        self.granted = granted
        self.toppedUp = toppedUp
        self.fetchedAt = fetchedAt
        self.source = source
    }
}

/// 解码失败时得到 nil 而不是抛错，用于集合里逐条容错。
struct LossyDecoded<Value: Decodable>: Decodable {
    let value: Value?

    init(from decoder: Decoder) throws {
        do {
            value = try Value(from: decoder)
        } catch {
            #if DEBUG
            print("KanjoCore: skipped undecodable \(Value.self) at \(decoder.codingPath.map(\.stringValue).joined(separator: ".")): \(error)")
            #endif
            value = nil
        }
    }
}

/// 检测到的账号信息（邮箱，以及可选的显示名／组织名）。
public struct SubscriptionAccount: Codable, Equatable, Sendable {
    public var email: String
    public var name: String?

    enum CodingKeys: String, CodingKey {
        case email
        case name
    }

    public init(email: String, name: String? = nil) {
        self.email = email
        self.name = name
    }
}

public struct AntigravityAccountDay: Codable, Equatable, Sendable {
    public var day: String
    public var email: String?
    public var tokens: Int
    public var costUsd: Double
    public var messages: Int

    enum CodingKeys: String, CodingKey {
        case day
        case email
        case tokens
        case costUsd = "cost_usd"
        case messages
    }

    public init(day: String, email: String? = nil, tokens: Int, costUsd: Double, messages: Int = 0) {
        self.day = day
        self.email = email
        self.tokens = tokens
        self.costUsd = costUsd
        self.messages = messages
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        day = try c.decode(String.self, forKey: .day)
        email = try c.decodeIfPresent(String.self, forKey: .email)
        tokens = try c.decode(Int.self, forKey: .tokens)
        costUsd = try c.decode(Double.self, forKey: .costUsd)
        messages = try c.decodeIfPresent(Int.self, forKey: .messages) ?? 0
    }
}

public struct AntigravityAccountPlan: Codable, Equatable, Sendable {
    public var plan: String
    public var planLabel: String
    public var monthlyPriceUsd: Double?

    enum CodingKeys: String, CodingKey {
        case plan
        case planLabel = "plan_label"
        case monthlyPriceUsd = "monthly_price_usd"
    }

    public init(plan: String, planLabel: String, monthlyPriceUsd: Double? = nil) {
        self.plan = plan
        self.planLabel = planLabel
        self.monthlyPriceUsd = monthlyPriceUsd
    }
}

public struct AntigravityAccountQuota: Codable, Equatable, Sendable {
    public var capturedAt: String
    public var windows: [ExtraQuotaWindow]

    enum CodingKeys: String, CodingKey {
        case capturedAt = "captured_at"
        case windows
    }

    public init(capturedAt: String, windows: [ExtraQuotaWindow] = []) {
        self.capturedAt = capturedAt
        self.windows = windows
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        capturedAt = try c.decode(String.self, forKey: .capturedAt)
        windows = try c.decodeIfPresent([ExtraQuotaWindow].self, forKey: .windows) ?? []
    }
}

public struct AntigravityAccounts: Codable, Equatable, Sendable {
    public var windowStart: String
    public var windowKind: String
    public var current: String?
    public var accounts: [AntigravityAccount]
    public var unknown: AntigravityUnknown
    public var byDay: [AntigravityAccountDay]?

    enum CodingKeys: String, CodingKey {
        case windowStart = "window_start"
        case windowKind = "window_kind"
        case current
        case accounts
        case unknown
        case byDay = "by_day"
    }

    public init(
        windowStart: String,
        windowKind: String,
        current: String? = nil,
        accounts: [AntigravityAccount] = [],
        unknown: AntigravityUnknown = AntigravityUnknown(tokens: 0, costUsd: 0.0),
        byDay: [AntigravityAccountDay]? = nil
    ) {
        self.windowStart = windowStart
        self.windowKind = windowKind
        self.current = current
        self.accounts = accounts
        self.unknown = unknown
        self.byDay = byDay
    }
}

public struct AntigravityAccount: Codable, Equatable, Identifiable, Sendable {
    public var id: String { email }
    public var email: String
    public var tokens: Int
    public var costUsd: Double
    public var messages: Int
    public var lastSeen: String?
    public var savedLogin: Bool
    public var plan: AntigravityAccountPlan?
    public var quota: AntigravityAccountQuota?

    enum CodingKeys: String, CodingKey {
        case email
        case tokens
        case costUsd = "cost_usd"
        case messages
        case lastSeen = "last_seen"
        case savedLogin = "saved_login"
        case plan
        case quota
    }

    public init(
        email: String,
        tokens: Int,
        costUsd: Double,
        messages: Int,
        lastSeen: String? = nil,
        savedLogin: Bool = false,
        plan: AntigravityAccountPlan? = nil,
        quota: AntigravityAccountQuota? = nil
    ) {
        self.email = email
        self.tokens = tokens
        self.costUsd = costUsd
        self.messages = messages
        self.lastSeen = lastSeen
        self.savedLogin = savedLogin
        self.plan = plan
        self.quota = quota
    }
}

public struct AntigravityUnknown: Codable, Equatable, Sendable {
    public var tokens: Int
    public var costUsd: Double

    enum CodingKeys: String, CodingKey {
        case tokens
        case costUsd = "cost_usd"
    }

    public init(tokens: Int, costUsd: Double) {
        self.tokens = tokens
        self.costUsd = costUsd
    }
}

/// 一个 agent 的订阅档位（契约第 2 节 subscriptions）。月费未知时 monthlyPriceUsd 为 nil。
public struct Subscription: Codable, Equatable {
    public var plan: String
    public var planLabel: String
    public var monthlyPriceUsd: Double?
    public var cycleStart: String          // 当前账期起点，ISO 8601 UTC
    public var cycleEnd: String            // 下一账期起点
    public var anchorDay: Int?             // rolling_30d 时未知
    public var cycleSource: String         // subscription_date | manual | rolling_30d；容忍未知值
    public var extraUsageEnabled: Bool
    public var source: String              // detected | manual
    public var account: SubscriptionAccount?
    public var accountsPriced: Int?

    enum CodingKeys: String, CodingKey {
        case plan
        case planLabel = "plan_label"
        case monthlyPriceUsd = "monthly_price_usd"
        case cycleStart = "cycle_start"
        case cycleEnd = "cycle_end"
        case anchorDay = "anchor_day"
        case cycleSource = "cycle_source"
        case extraUsageEnabled = "extra_usage_enabled"
        case source
        case account
        case accountsPriced = "accounts_priced"
    }

    public init(plan: String, planLabel: String, monthlyPriceUsd: Double?, cycleStart: String, cycleEnd: String,
                anchorDay: Int?, cycleSource: String, extraUsageEnabled: Bool, source: String,
                account: SubscriptionAccount? = nil, accountsPriced: Int? = nil) {
        self.plan = plan
        self.planLabel = planLabel
        self.monthlyPriceUsd = monthlyPriceUsd
        self.cycleStart = cycleStart
        self.cycleEnd = cycleEnd
        self.anchorDay = anchorDay
        self.cycleSource = cycleSource
        self.extraUsageEnabled = extraUsageEnabled
        self.source = source
        self.account = account
        self.accountsPriced = accountsPriced
    }
}

public struct Tokens: Codable, Equatable, Sendable {
    public var input: Int
    public var output: Int
    public var cacheRead: Int
    public var cacheWrite: Int
    public var thinking: Int
    public var total: Int

    enum CodingKeys: String, CodingKey {
        case input, output
        case cacheRead = "cache_read"
        case cacheWrite = "cache_write"
        case thinking, total
    }

    public init(input: Int = 0, output: Int = 0, cacheRead: Int = 0, cacheWrite: Int = 0, thinking: Int = 0, total: Int = 0) {
        self.input = input; self.output = output; self.cacheRead = cacheRead
        self.cacheWrite = cacheWrite; self.thinking = thinking; self.total = total
    }

    /// 手机快照里的会话只有 `{"total": N}`；其余字段缺失时补 0，total 缺失时用四项之和。
    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        input = try c.decodeIfPresent(Int.self, forKey: .input) ?? 0
        output = try c.decodeIfPresent(Int.self, forKey: .output) ?? 0
        cacheRead = try c.decodeIfPresent(Int.self, forKey: .cacheRead) ?? 0
        cacheWrite = try c.decodeIfPresent(Int.self, forKey: .cacheWrite) ?? 0
        thinking = try c.decodeIfPresent(Int.self, forKey: .thinking) ?? 0
        total = try c.decodeIfPresent(Int.self, forKey: .total)
            ?? (input + output + cacheRead + cacheWrite)
    }

    public static let zero = Tokens()

    public static func + (a: Tokens, b: Tokens) -> Tokens {
        Tokens(input: a.input + b.input, output: a.output + b.output,
               cacheRead: a.cacheRead + b.cacheRead, cacheWrite: a.cacheWrite + b.cacheWrite,
               thinking: a.thinking + b.thinking, total: a.total + b.total)
    }
}

public struct Aggregate: Codable, Equatable {
    public var cost: Double
    /// 按 credits 计费的 agent（Qoder、WorkBuddy、Trae）消耗的 credits；其余 agent 为 0。旧数据没有这个字段。
    public var credits: Double = 0
    public var tokens: Tokens
    public var sessions: Int
    /// 只有 totals 带：去重后的真实会话数。拆分会话在 sessions 里按项目各算 1。
    public var uniqueSessions: Int?
    public var firstActive: String?
    public var lastActive: String?

    enum CodingKeys: String, CodingKey {
        case cost, credits, tokens, sessions
        case uniqueSessions = "unique_sessions"
        case firstActive = "first_active"
        case lastActive = "last_active"
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        cost = try c.decode(Double.self, forKey: .cost)
        credits = try c.decodeIfPresent(Double.self, forKey: .credits) ?? 0
        tokens = try c.decode(Tokens.self, forKey: .tokens)
        sessions = try c.decode(Int.self, forKey: .sessions)
        uniqueSessions = try c.decodeIfPresent(Int.self, forKey: .uniqueSessions)
        firstActive = try c.decodeIfPresent(String.self, forKey: .firstActive)
        lastActive = try c.decodeIfPresent(String.self, forKey: .lastActive)
    }
}

public struct Project: Codable, Equatable, Identifiable {
    public var id: String
    public var name: String
    public var remote: String?
    public var paths: [String]
    public var pathMissing: Bool

    public var cost: Double
    /// 项目内按 credits 计费的 agent 消耗的 credits；旧数据没有这个字段。
    public var credits: Double = 0
    public var tokens: Tokens
    public var sessions: Int
    public var firstActive: String?
    public var lastActive: String?

    public var byAgent: [AgentCost]
    public var byModel: [ModelCost]
    public var byModelByDay: [ModelDayCost]? = nil
    public var byDay: [DayCost]
    public var byBranch: [BranchCost]
    public var sessionsDetail: [Session]

    enum CodingKeys: String, CodingKey {
        case id, name, remote, paths
        case pathMissing = "path_missing"
        case cost, credits, tokens, sessions
        case firstActive = "first_active"
        case lastActive = "last_active"
        case byAgent = "by_agent"
        case byModel = "by_model"
        case byModelByDay = "by_model_by_day"
        case byDay = "by_day"
        case byBranch = "by_branch"
        case sessionsDetail = "sessions_detail"
    }

    public init(id: String, name: String, remote: String?, paths: [String], pathMissing: Bool,
                cost: Double, credits: Double = 0, tokens: Tokens, sessions: Int,
                firstActive: String? = nil, lastActive: String? = nil,
                byAgent: [AgentCost], byModel: [ModelCost], byDay: [DayCost],
                byBranch: [BranchCost], sessionsDetail: [Session]) {
        self.id = id
        self.name = name
        self.remote = remote
        self.paths = paths
        self.pathMissing = pathMissing
        self.cost = cost
        self.credits = credits
        self.tokens = tokens
        self.sessions = sessions
        self.firstActive = firstActive
        self.lastActive = lastActive
        self.byAgent = byAgent
        self.byModel = byModel
        self.byDay = byDay
        self.byBranch = byBranch
        self.sessionsDetail = sessionsDetail
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decode(String.self, forKey: .id)
        name = try c.decode(String.self, forKey: .name)
        remote = try c.decodeIfPresent(String.self, forKey: .remote)
        paths = try c.decodeIfPresent([String].self, forKey: .paths) ?? []
        pathMissing = try c.decodeIfPresent(Bool.self, forKey: .pathMissing) ?? false
        cost = try c.decode(Double.self, forKey: .cost)
        credits = try c.decodeIfPresent(Double.self, forKey: .credits) ?? 0
        tokens = try c.decode(Tokens.self, forKey: .tokens)
        sessions = try c.decode(Int.self, forKey: .sessions)
        firstActive = try c.decodeIfPresent(String.self, forKey: .firstActive)
        lastActive = try c.decodeIfPresent(String.self, forKey: .lastActive)
        byAgent = try c.decode([AgentCost].self, forKey: .byAgent)
        byModel = try c.decode([ModelCost].self, forKey: .byModel)
        byModelByDay = try c.decodeIfPresent([ModelDayCost].self, forKey: .byModelByDay)
        byDay = try c.decode([DayCost].self, forKey: .byDay)
        byBranch = try c.decodeIfPresent([BranchCost].self, forKey: .byBranch) ?? []
        sessionsDetail = try c.decodeIfPresent([Session].self, forKey: .sessionsDetail) ?? []
    }
}

public struct AgentCost: Codable, Equatable, Identifiable {
    public var agent: String
    public var label: String
    public var cost: Double
    public var credits: Double = 0
    public var tokens: Tokens
    public var sessions: Int
    public var id: String { agent }

    enum CodingKeys: String, CodingKey {
        case agent, label, cost, credits, tokens, sessions
    }

    public init(agent: String, label: String, cost: Double, credits: Double = 0, tokens: Tokens, sessions: Int) {
        self.agent = agent
        self.label = label
        self.cost = cost
        self.credits = credits
        self.tokens = tokens
        self.sessions = sessions
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        agent = try c.decode(String.self, forKey: .agent)
        label = try c.decode(String.self, forKey: .label)
        cost = try c.decode(Double.self, forKey: .cost)
        credits = try c.decodeIfPresent(Double.self, forKey: .credits) ?? 0
        tokens = try c.decode(Tokens.self, forKey: .tokens)
        sessions = try c.decode(Int.self, forKey: .sessions)
    }
}

public struct ModelCost: Codable, Equatable, Identifiable {
    public var model: String
    public var agent: String
    public var cost: Double
    public var credits: Double = 0
    public var tokens: Tokens
    public var estimated: Bool
    public var id: String { agent + "/" + model }

    enum CodingKeys: String, CodingKey {
        case model, agent, cost, credits, tokens, estimated
    }

    public init(model: String, agent: String, cost: Double, credits: Double = 0, tokens: Tokens, estimated: Bool = false) {
        self.model = model
        self.agent = agent
        self.cost = cost
        self.credits = credits
        self.tokens = tokens
        self.estimated = estimated
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        model = try c.decode(String.self, forKey: .model)
        agent = try c.decode(String.self, forKey: .agent)
        cost = try c.decode(Double.self, forKey: .cost)
        credits = try c.decodeIfPresent(Double.self, forKey: .credits) ?? 0
        tokens = try c.decode(Tokens.self, forKey: .tokens)
        estimated = try c.decodeIfPresent(Bool.self, forKey: .estimated) ?? false
    }
}

public struct DayCost: Codable, Equatable, Identifiable {
    public var day: String      // YYYY-MM-DD，本地时区
    public var cost: Double
    public var tokens: Int      // total
    public var credits: Double = 0            // 当天消耗的 credits；旧数据没有这个字段
    public var byAgent: [String: Double]? = nil   // 当天各 agent 的 cost；旧数据没有这个字段
    public var byAgentTokens: [String: Int]? = nil  // 当天各 agent 的 tokens.total；旧数据没有这个字段
    public var id: String { day }

    enum CodingKeys: String, CodingKey {
        case day, cost, tokens, credits
        case byAgent = "by_agent"
        case byAgentTokens = "by_agent_tokens"
    }

    public init(day: String, cost: Double, tokens: Int, credits: Double = 0,
                byAgent: [String: Double]? = nil, byAgentTokens: [String: Int]? = nil) {
        self.day = day
        self.cost = cost
        self.tokens = tokens
        self.credits = credits
        self.byAgent = byAgent
        self.byAgentTokens = byAgentTokens
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        day = try c.decode(String.self, forKey: .day)
        cost = try c.decode(Double.self, forKey: .cost)
        tokens = try c.decode(Int.self, forKey: .tokens)
        credits = try c.decodeIfPresent(Double.self, forKey: .credits) ?? 0
        byAgent = try c.decodeIfPresent([String: Double].self, forKey: .byAgent)
        byAgentTokens = try c.decodeIfPresent([String: Int].self, forKey: .byAgentTokens)
    }
}

public struct ModelDayCost: Codable, Equatable {
    public var day: String
    public var model: String
    public var agent: String
    public var cost: Double
    /// 只有按 credits 计费的 agent 才有；旧数据和其他 agent 没有这个字段。
    public var credits: Double = 0
    public var tokens: Tokens
    public var estimated: Bool

    enum CodingKeys: String, CodingKey {
        case day, model, agent, cost, credits, tokens, estimated
    }

    public init(day: String, model: String, agent: String, cost: Double, credits: Double = 0,
                tokens: Tokens, estimated: Bool) {
        self.day = day
        self.model = model
        self.agent = agent
        self.cost = cost
        self.credits = credits
        self.tokens = tokens
        self.estimated = estimated
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        day = try c.decode(String.self, forKey: .day)
        model = try c.decode(String.self, forKey: .model)
        agent = try c.decode(String.self, forKey: .agent)
        cost = try c.decode(Double.self, forKey: .cost)
        credits = try c.decodeIfPresent(Double.self, forKey: .credits) ?? 0
        tokens = try c.decode(Tokens.self, forKey: .tokens)
        estimated = try c.decode(Bool.self, forKey: .estimated)
    }
}

public struct BranchCost: Codable, Equatable, Identifiable {
    public var branch: String
    public var cost: Double
    public var sessions: Int
    public var id: String { branch }
}

public struct Session: Codable, Equatable, Identifiable {
    public var id: String
    public var agent: String
    public var label: String
    public var started: String
    public var ended: String
    public var cwd: String?             // 日志里没有工作目录时为 null
    public var branch: String?
    public var models: [String]
    public var cost: Double
    public var credits: Double = 0
    public var tokens: Tokens
    public var share: Double
    public var attribution: String
    public var subagents: Int
    public var title: String?
    public var byDay: [DayCost]? = nil

    enum CodingKeys: String, CodingKey {
        case id, agent, label, started, ended, cwd, branch, models, cost, credits, tokens, share, attribution, subagents, title
        case byDay = "by_day"
    }

    public init(
        id: String,
        agent: String,
        label: String,
        started: String,
        ended: String,
        cwd: String? = nil,
        branch: String? = nil,
        models: [String] = [],
        cost: Double,
        credits: Double = 0,
        tokens: Tokens,
        share: Double,
        attribution: String,
        subagents: Int,
        title: String? = nil,
        byDay: [DayCost]? = nil
    ) {
        self.id = id
        self.agent = agent
        self.label = label
        self.started = started
        self.ended = ended
        self.cwd = cwd
        self.branch = branch
        self.models = models
        self.cost = cost
        self.credits = credits
        self.tokens = tokens
        self.share = share
        self.attribution = attribution
        self.subagents = subagents
        self.title = title
        self.byDay = byDay
    }

    /// 手机快照的精简会话没有 id / label / share / attribution / subagents / by_day。
    /// 兜底值保证范围过滤和列表仍能工作，同时不改变完整导出的语义。
    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        agent = try c.decode(String.self, forKey: .agent)
        started = try c.decode(String.self, forKey: .started)
        ended = try c.decode(String.self, forKey: .ended)
        cost = try c.decode(Double.self, forKey: .cost)
        credits = try c.decodeIfPresent(Double.self, forKey: .credits) ?? 0
        tokens = try c.decode(Tokens.self, forKey: .tokens)
        id = try c.decodeIfPresent(String.self, forKey: .id) ?? "\(agent)@\(started)"
        label = try c.decodeIfPresent(String.self, forKey: .label) ?? AgentColors.label(for: agent)
        cwd = try c.decodeIfPresent(String.self, forKey: .cwd)
        branch = try c.decodeIfPresent(String.self, forKey: .branch)
        models = try c.decodeIfPresent([String].self, forKey: .models) ?? []
        share = try c.decodeIfPresent(Double.self, forKey: .share) ?? 1
        attribution = try c.decodeIfPresent(String.self, forKey: .attribution) ?? "none"
        subagents = try c.decodeIfPresent(Int.self, forKey: .subagents) ?? 0
        title = try c.decodeIfPresent(String.self, forKey: .title)
        byDay = try c.decodeIfPresent([DayCost].self, forKey: .byDay)
    }

    public var startedDate: Date? { ReportDates.parseTimestamp(started) }
    public var endedDate: Date? { ReportDates.parseTimestamp(ended) }
}

/// unattributed / excluded：Aggregate 外加 sessions_detail。
public struct SessionBucket: Codable, Equatable {
    public var cost: Double
    public var credits: Double = 0
    public var tokens: Tokens
    public var sessions: Int
    public var firstActive: String?
    public var lastActive: String?
    public var sessionsDetail: [Session]
    public var byModelByDay: [ModelDayCost]? = nil

    enum CodingKeys: String, CodingKey {
        case cost, credits, tokens, sessions
        case firstActive = "first_active"
        case lastActive = "last_active"
        case sessionsDetail = "sessions_detail"
        case byModelByDay = "by_model_by_day"
    }

    public init(cost: Double, credits: Double = 0, tokens: Tokens, sessions: Int, firstActive: String? = nil,
                lastActive: String? = nil, sessionsDetail: [Session]) {
        self.cost = cost
        self.credits = credits
        self.tokens = tokens
        self.sessions = sessions
        self.firstActive = firstActive
        self.lastActive = lastActive
        self.sessionsDetail = sessionsDetail
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        cost = try c.decode(Double.self, forKey: .cost)
        credits = try c.decodeIfPresent(Double.self, forKey: .credits) ?? 0
        tokens = try c.decode(Tokens.self, forKey: .tokens)
        sessions = try c.decode(Int.self, forKey: .sessions)
        firstActive = try c.decodeIfPresent(String.self, forKey: .firstActive)
        lastActive = try c.decodeIfPresent(String.self, forKey: .lastActive)
        sessionsDetail = try c.decodeIfPresent([Session].self, forKey: .sessionsDetail) ?? []
        byModelByDay = try c.decodeIfPresent([ModelDayCost].self, forKey: .byModelByDay)
    }
}

public struct ParseFailedBucket: Codable, Equatable {
    public var sessions: Int
    public var files: [String]

    enum CodingKeys: String, CodingKey {
        case sessions, files
    }

    public init(sessions: Int, files: [String]) {
        self.sessions = sessions
        self.files = files
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        sessions = try c.decode(Int.self, forKey: .sessions)
        files = try c.decodeIfPresent([String].self, forKey: .files) ?? []
    }
}

public struct Buckets: Codable, Equatable {
    public var unattributed: SessionBucket
    public var excluded: SessionBucket
    public var parseFailed: ParseFailedBucket

    enum CodingKeys: String, CodingKey {
        case unattributed, excluded
        case parseFailed = "parse_failed"
    }
}

/// 按天 × agent × model 累加的生成性能样本（契约 perf_by_day）。
public struct PerfDay: Codable, Equatable, Sendable {
    public var day: String
    public var agent: String
    public var model: String
    public var o: Int
    public var g: Double
    public var n: Int
    public var th: [String: Int]

    enum CodingKeys: String, CodingKey {
        case day, agent, model, o, g, n, th
    }

    public init(day: String, agent: String, model: String, o: Int, g: Double, n: Int, th: [String: Int] = [:]) {
        self.day = day
        self.agent = agent
        self.model = model
        self.o = o
        self.g = g
        self.n = n
        self.th = th
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        day = try c.decode(String.self, forKey: .day)
        agent = try c.decode(String.self, forKey: .agent)
        model = try c.decode(String.self, forKey: .model)
        o = try c.decode(Int.self, forKey: .o)
        g = try c.decode(Double.self, forKey: .g)
        n = try c.decode(Int.self, forKey: .n)
        th = try c.decodeIfPresent([String: Int].self, forKey: .th) ?? [:]
    }
}

// MARK: - 日期

public enum ReportDates {
    private static let isoFractional: ISO8601DateFormatter = {
        let f = ISO8601DateFormatter()
        f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return f
    }()
    private static let iso: ISO8601DateFormatter = {
        let f = ISO8601DateFormatter()
        f.formatOptions = [.withInternetDateTime]
        return f
    }()

    public static func parseTimestamp(_ s: String) -> Date? {
        if let d = fastParse(s) { return d }
        return iso.date(from: s) ?? isoFractional.date(from: s)
    }

    private static func fastParse(_ s: String) -> Date? {
        let bytes = Array(s.utf8)
        guard bytes.count >= 20 else { return nil }

        // Shape: YYYY-MM-DDTHH:MM:SS...
        let isDigit: (UInt8) -> Bool = { $0 >= 48 && $0 <= 57 }
        for i in [0,1,2,3,5,6,8,9,11,12,14,15,17,18] {
            if !isDigit(bytes[i]) { return nil }
        }
        guard bytes[4] == 45, bytes[7] == 45, bytes[10] == 84, bytes[13] == 58, bytes[16] == 58 else { return nil }
        
        let y = (Int(bytes[0]-48)*1000 + Int(bytes[1]-48)*100 + Int(bytes[2]-48)*10 + Int(bytes[3]-48))
        let m = (Int(bytes[5]-48)*10 + Int(bytes[6]-48))
        let d = (Int(bytes[8]-48)*10 + Int(bytes[9]-48))
        let hh = (Int(bytes[11]-48)*10 + Int(bytes[12]-48))
        let mm = (Int(bytes[14]-48)*10 + Int(bytes[15]-48))
        let ss = (Int(bytes[17]-48)*10 + Int(bytes[18]-48))
        
        guard m >= 1 && m <= 12 && hh < 24 && mm < 60 && ss < 60 else { return nil }
        let daysInMonth = [31, (y % 4 == 0 && (y % 100 != 0 || y % 400 == 0)) ? 29 : 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31]
        guard d >= 1 && d <= daysInMonth[m-1] else { return nil }
        
        var pos = 19
        var fraction: TimeInterval = 0
        if pos < bytes.count, bytes[pos] == 46 { // .
            pos += 1
            var millis = 0
            var count = 0
            while pos < bytes.count, isDigit(bytes[pos]) {
                if count < 3 {
                    millis = millis * 10 + Int(bytes[pos]-48)
                    count += 1
                }
                pos += 1
            }
            if count == 0 { return nil } // . followed by nothing
            // If fewer than 3 digits, scale up
            while count < 3 {
                millis *= 10
                count += 1
            }
            fraction = Double(millis) / 1000.0
            
            // Skip remaining digits
            while pos < bytes.count, isDigit(bytes[pos]) {
                pos += 1
            }
        }
        
        var secondsFromGMT = 0
        if pos < bytes.count {
            if bytes[pos] == 90 { // Z
                pos += 1
            } else if bytes[pos] == 43 || bytes[pos] == 45 { // + or -
                guard pos + 5 < bytes.count else { return nil }
                let sign = bytes[pos] == 45 ? -1 : 1
                for i in [pos+1, pos+2, pos+4, pos+5] { if !isDigit(bytes[i]) { return nil } }
                guard bytes[pos+3] == 58 else { return nil }
                let h = (Int(bytes[pos+1]-48)*10 + Int(bytes[pos+2]-48))
                let m = (Int(bytes[pos+4]-48)*10 + Int(bytes[pos+5]-48))
                secondsFromGMT = sign * (h * 3600 + m * 60)
                pos += 6
            } else { return nil }
        } else { return nil } // Must have timezone
        
        guard pos == bytes.count else { return nil } // Trailing characters
        
        // Days from civil formula
        let y_c = y - (m <= 2 ? 1 : 0)
        let era = (y_c >= 0 ? y_c : y_c - 399) / 400
        let yoe = y_c - era * 400
        let doy = (153 * (m + (m > 2 ? -3 : 9)) + 2) / 5 + d - 1
        let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy
        let days = era * 146097 + doe - 719468
        
        return Date(timeIntervalSince1970: TimeInterval(days * 86400 + hh * 3600 + mm * 60 + ss) + fraction - TimeInterval(secondsFromGMT))
    }

    /// "YYYY-MM-DD"（契约里的本地日期）→ 本地当天的开始。
    /// 智利、埃及等地夏令时开始那天没有零点，`DateFormatter` 会返回 nil；`Calendar` 给出当天最早的时刻。
    public static func parseDay(_ s: String) -> Date? {
        parseDay(s, timeZone: .current)
    }

    static func parseDay(_ s: String, timeZone: TimeZone) -> Date? {
        let parts = s.split(separator: "-", omittingEmptySubsequences: false)
        guard parts.count == 3, let year = Int(parts[0]), let month = Int(parts[1]), let day = Int(parts[2])
        else { return nil }
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = timeZone
        guard let date = calendar.date(from: DateComponents(year: year, month: month, day: day)),
              calendar.dateComponents([.year, .month, .day], from: date)
                == DateComponents(year: year, month: month, day: day)
        else { return nil }
        return date
    }
}
