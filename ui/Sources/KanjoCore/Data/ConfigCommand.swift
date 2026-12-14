#if os(macOS)

import Foundation

/// 续费日只交给 CLI 写配置。nil 表示移除覆盖，让下一次 export 重新检测。
public enum ConfigCommand {
    public static func arguments(agent: String, anchorDay: Int?) throws -> [String] {
        let allowed = CharacterSet(charactersIn: "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-")
        guard !agent.isEmpty, agent.unicodeScalars.allSatisfy({ allowed.contains($0) }) else {
            throw DataSourceError.launchFailed("Invalid subscription agent: \(agent)")
        }
        let key = "subscriptions.\(agent).anchor_day"
        guard let day = anchorDay else { return ["config", "unset", key] }
        guard (1...28).contains(day) else {
            throw DataSourceError.launchFailed("Renewal day must be between 1 and 28.")
        }
        return ["config", "set", key, String(day)]
    }

    public static func fieldArguments(agent: String, field: String, value: String?) throws -> [String] {
        let allowed = CharacterSet(charactersIn: "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-")
        guard !agent.isEmpty, agent.unicodeScalars.allSatisfy({ allowed.contains($0) }) else {
            throw DataSourceError.launchFailed("Invalid subscription agent: \(agent)")
        }
        guard ["anchor_day", "plan", "monthly_price_usd"].contains(field) else {
            throw DataSourceError.launchFailed("Invalid subscription field: \(field)")
        }
        let key = "subscriptions.\(agent).\(field)"
        guard let val = value, !val.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return ["config", "unset", key]
        }
        return ["config", "set", key, val.trimmingCharacters(in: .whitespacesAndNewlines)]
    }

    public static func quotaResetArguments(agent: String, weeklyReset: String?) throws -> [String] {
        let allowed = CharacterSet(charactersIn: "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-")
        guard !agent.isEmpty, agent.unicodeScalars.allSatisfy({ allowed.contains($0) }) else {
            throw DataSourceError.launchFailed("Invalid agent: \(agent)")
        }
        let key = "quota_windows.\(agent).weekly_reset"
        guard let val = weeklyReset, !val.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return ["config", "unset", key]
        }
        return ["config", "set", key, val.trimmingCharacters(in: .whitespacesAndNewlines)]
    }

    public static func familySinceArguments(since: String?) -> [String] {
        let key = "family.since"
        guard let s = since, !s.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return ["config", "unset", key]
        }
        return ["config", "set", key, s.trimmingCharacters(in: .whitespacesAndNewlines)]
    }

    public static func familyAgentsArguments(agents: String?) -> [String] {
        let key = "family.agents"
        guard let a = agents, !a.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return ["config", "unset", key]
        }
        return ["config", "set", key, a.trimmingCharacters(in: .whitespacesAndNewlines)]
    }

    public static func antigravityAccountPlanArguments(email: String, plan: String?) throws -> [String] {
        let trimmedEmail = email.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let allowedEmail = CharacterSet(charactersIn: "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._+-@")
        guard !trimmedEmail.isEmpty,
              trimmedEmail.contains("@"),
              !trimmedEmail.contains(".."),
              !trimmedEmail.hasPrefix("."),
              !trimmedEmail.hasSuffix("."),
              trimmedEmail.unicodeScalars.allSatisfy({ allowedEmail.contains($0) }) else {
            throw DataSourceError.launchFailed("Invalid Antigravity account email: \(email)")
        }
        let key = "antigravity_accounts.\(trimmedEmail).plan"
        guard let plan, !plan.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return ["config", "unset", key]
        }
        return ["config", "set", key, plan.trimmingCharacters(in: .whitespacesAndNewlines)]
    }

    /// 和 DiskCommand 一样只替换最后一个 export，保留 PATH 等 shell 前缀。
    public static func command(from cliCommand: String, arguments: [String]) throws -> String {
        let trimmed = cliCommand.trimmingCharacters(in: .whitespacesAndNewlines)
        guard let token = DiskCommand.lastExportToken(in: trimmed),
              token.upperBound == trimmed.endIndex, token.lowerBound > trimmed.startIndex,
              trimmed[trimmed.index(before: token.lowerBound)].isWhitespace else {
            throw DataSourceError.launchFailed("Editing subscriptions needs a CLI command ending in export.")
        }
        return DiskCommand.replacingExport(in: trimmed, with: arguments.map(DiskCommand.shellWord).joined(separator: " "))
    }

    public static func command(from cliCommand: String, agent: String, anchorDay: Int?) throws -> String {
        let args = try arguments(agent: agent, anchorDay: anchorDay)
        return try command(from: cliCommand, arguments: args)
    }

    public static func plansArguments() -> [String] {
        ["config", "plans", "--json"]
    }

    public static func plansCommand(from cliCommand: String) throws -> String {
        try command(from: cliCommand, arguments: plansArguments())
    }
}

/// Deduplicates concurrent `loadKnownPlans()` requests on `@MainActor` via a single in-flight `Task`.
@MainActor
public final class KnownPlansLoader {
    public private(set) var plans: [String: [KnownPlan]]?
    private var inFlightTask: Task<[String: [KnownPlan]], Never>?

    public init() {}

    @discardableResult
    public func load(fetch: @escaping @Sendable () async -> [String: [KnownPlan]]) async -> [String: [KnownPlan]] {
        if let plans { return plans }
        if let existing = inFlightTask {
            let result = await existing.value
            if self.plans == nil {
                self.plans = result
            }
            return self.plans ?? result
        }
        let task = Task<[String: [KnownPlan]], Never> {
            await fetch()
        }
        inFlightTask = task
        let result = await task.value
        self.plans = result
        if inFlightTask == task {
            inFlightTask = nil
        }
        return result
    }
}

public struct ConfigDataSource {
    private static let cacheLock = NSLock()
    private static var cachedPlans: [String: [KnownPlan]]?
    private static var didAttemptFetch = false

    public static func resetCacheForTesting() {
        cacheLock.withLock {
            cachedPlans = nil
            didAttemptFetch = false
        }
    }

    public let cliCommand: String
    public let workingDirectory: URL?
    public let timeout: TimeInterval

    public init(cliCommand: String, workingDirectory: URL? = nil, timeout: TimeInterval = 300) {
        self.cliCommand = cliCommand
        self.workingDirectory = workingDirectory
        self.timeout = timeout
    }

    public func fetchKnownPlans(useCache: Bool = true) async throws -> [String: [KnownPlan]] {
        if useCache {
            let cachedResult: [String: [KnownPlan]]? = Self.cacheLock.withLock {
                guard Self.didAttemptFetch else { return nil }
                return Self.cachedPlans ?? KnownPlan.fallbackPlans
            }
            if let cachedResult {
                return cachedResult
            }
        }
        let args = ConfigCommand.plansArguments()
        let command: String
        let cwd: URL?
        if let cmd = try? ConfigCommand.command(from: cliCommand, arguments: args) {
            command = cmd
            cwd = workingDirectory
        } else {
            command = (try? ConfigCommand.command(from: CLIDataSource.defaultCommand, arguments: args)) ?? "python3 -m kanjo config plans --json"
            cwd = workingDirectory ?? DefaultPaths.resolvedCLIDirectory()
        }
        let timeout = self.timeout
        let (status, out, _, timedOut) = (try? await Task.detached(priority: .utility) {
            try CLIDataSource.run(command: command, cwd: cwd, timeout: timeout)
        }.value) ?? (-1, Data(), Data(), false)
        let result: [String: [KnownPlan]]
        if timedOut || status != 0 {
            result = KnownPlan.fallbackPlans
        } else if let decoded = try? JSONDecoder().decode([String: [KnownPlan]].self, from: out) {
            result = decoded
        } else {
            result = KnownPlan.fallbackPlans
        }
        if useCache {
            Self.cacheLock.withLock {
                Self.didAttemptFetch = true
                Self.cachedPlans = result
            }
        }
        return result
    }

    private func execute(args: [String]) async throws {
        let command = try ConfigCommand.command(from: cliCommand, arguments: args)
        let cwd = workingDirectory
        let timeout = self.timeout
        let (status, _, err, timedOut) = try await Task.detached(priority: .userInitiated) {
            try CLIDataSource.run(command: command, cwd: cwd, timeout: timeout, qualityOfService: .userInitiated)
        }.value
        if timedOut { throw DataSourceError.commandTimedOut(command: command, seconds: Int(timeout)) }
        guard status == 0 else {
            throw DataSourceError.commandFailed(command: command, status: status,
                                                stderr: String(decoding: err, as: UTF8.self))
        }
    }

    public func setAnchorDay(agent: String, day: Int?) async throws {
        let args = try ConfigCommand.arguments(agent: agent, anchorDay: day)
        try await execute(args: args)
    }

    public func setSubscription(agent: String, plan: String?, monthlyPriceUsd: Double?, anchorDay: Int?) async throws {
        if let price = monthlyPriceUsd {
            let priceStr = price.truncatingRemainder(dividingBy: 1) == 0 ? String(format: "%.0f", price) : String(price)
            let args = try ConfigCommand.fieldArguments(agent: agent, field: "monthly_price_usd", value: priceStr)
            try await execute(args: args)
        }
        if let plan = plan, !plan.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            let args = try ConfigCommand.fieldArguments(agent: agent, field: "plan", value: plan)
            try await execute(args: args)
        }
        if monthlyPriceUsd == nil {
            let args = try ConfigCommand.fieldArguments(agent: agent, field: "monthly_price_usd", value: nil)
            try await execute(args: args)
        }
        if let day = anchorDay {
            let args = try ConfigCommand.arguments(agent: agent, anchorDay: day)
            try await execute(args: args)
        }
    }

    /// 删除订阅：写入 `plan = "none"` 墓碑。只 unset 挡不住检测源和 attribution.toml，
    /// 下一轮 export 会把订阅原样重建出来。
    public func removeSubscription(agent: String) async throws {
        try await execute(args: try ConfigCommand.fieldArguments(agent: agent, field: "plan", value: "none"))
        try await execute(args: try ConfigCommand.fieldArguments(agent: agent, field: "monthly_price_usd", value: nil))
        try await execute(args: try ConfigCommand.arguments(agent: agent, anchorDay: nil))
    }

    /// 重置：只清掉手动覆盖，让检测源重新接管。
    public func resetSubscriptionOverrides(agent: String) async throws {
        try await execute(args: try ConfigCommand.fieldArguments(agent: agent, field: "plan", value: nil))
        try await execute(args: try ConfigCommand.fieldArguments(agent: agent, field: "monthly_price_usd", value: nil))
        try await execute(args: try ConfigCommand.arguments(agent: agent, anchorDay: nil))
    }

    public func setWeeklyReset(agent: String, reset: String?) async throws {
        let args = try ConfigCommand.quotaResetArguments(agent: agent, weeklyReset: reset)
        try await execute(args: args)
    }

    public func setFamilySince(_ since: String?) async throws {
        let args = ConfigCommand.familySinceArguments(since: since)
        try await execute(args: args)
    }

    public func setFamilyAgents(_ agents: String?) async throws {
        let args = ConfigCommand.familyAgentsArguments(agents: agents)
        try await execute(args: args)
    }

    public func setAntigravityAccountPlan(email: String, plan: String?) async throws {
        let args = try ConfigCommand.antigravityAccountPlanArguments(email: email, plan: plan)
        try await execute(args: args)
    }
}

#endif
