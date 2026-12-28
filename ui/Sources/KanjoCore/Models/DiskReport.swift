import Foundation

// CONTRACT.md §10。kind / deletable 遇到不认识的字符串不失败，原样留下。
// reclaimable = deletable 不是 never，且 blocked 为空。

public enum DiskKind: Equatable, Hashable {
    case sessions, scratch, worktrees, cache, memory, other
    case unknown(String)

    public var rawValue: String {
        switch self {
        case .sessions: return "sessions"
        case .scratch: return "scratch"
        case .worktrees: return "worktrees"
        case .cache: return "cache"
        case .memory: return "memory"
        case .other: return "other"
        case .unknown(let s): return s
        }
    }
}

extension DiskKind: Codable {
    public init(from decoder: Decoder) throws {
        let raw = try decoder.singleValueContainer().decode(String.self)
        switch raw {
        case "sessions": self = .sessions
        case "scratch": self = .scratch
        case "worktrees": self = .worktrees
        case "cache": self = .cache
        case "memory": self = .memory
        case "other": self = .other
        default: self = .unknown(raw)
        }
    }

    public func encode(to encoder: Encoder) throws {
        var c = encoder.singleValueContainer()
        try c.encode(rawValue)
    }
}

public enum DiskDeletable: Equatable, Hashable {
    case always, afterImport, whenClean, never
    case unknown(String)

    public var rawValue: String {
        switch self {
        case .always: return "always"
        case .afterImport: return "after_import"
        case .whenClean: return "when_clean"
        case .never: return "never"
        case .unknown(let s): return s
        }
    }
}

extension DiskDeletable: Codable {
    public init(from decoder: Decoder) throws {
        let raw = try decoder.singleValueContainer().decode(String.self)
        switch raw {
        case "always": self = .always
        case "after_import": self = .afterImport
        case "when_clean": self = .whenClean
        case "never": self = .never
        default: self = .unknown(raw)
        }
    }

    public func encode(to encoder: Encoder) throws {
        var c = encoder.singleValueContainer()
        try c.encode(rawValue)
    }
}

public struct DiskReport: Codable, Equatable {
    public var schemaVersion: Int
    public var generatedAt: String
    public var totalBytes: Int
    public var reclaimableBytes: Int
    public var agents: [DiskAgent]
    public var cached: Bool?
    public var scannedAt: String?
    public var scanSeconds: Double?

    enum CodingKeys: String, CodingKey {
        case schemaVersion = "schema_version"
        case generatedAt = "generated_at"
        case totalBytes = "total_bytes"
        case reclaimableBytes = "reclaimable_bytes"
        case agents
        case cached
        case scannedAt = "scanned_at"
        case scanSeconds = "scan_seconds"
    }

    public static let empty = DiskReport(schemaVersion: 1, generatedAt: "", totalBytes: 0, reclaimableBytes: 0, agents: [])

    public init(schemaVersion: Int, generatedAt: String, totalBytes: Int, reclaimableBytes: Int, agents: [DiskAgent],
                cached: Bool? = nil, scannedAt: String? = nil, scanSeconds: Double? = nil) {
        self.schemaVersion = schemaVersion
        self.generatedAt = generatedAt
        self.totalBytes = totalBytes
        self.reclaimableBytes = reclaimableBytes
        self.agents = agents
        self.cached = cached
        self.scannedAt = scannedAt
        self.scanSeconds = scanSeconds
    }

    public var isNewerSchema: Bool { schemaVersion > supportedSchemaVersion }

    public var allEntries: [DiskEntry] { agents.flatMap(\.entries) }

    /// 所有 deletable != never 且 blocked 为空的条目字节之和。应等于 reclaimable_bytes。
    public var summedReclaimableBytes: Int {
        allEntries.filter(\.isReclaimable).reduce(0) { $0 + $1.bytes }
    }
}

public struct DiskAgent: Codable, Equatable, Identifiable {
    public var agent: String
    public var label: String
    public var bytes: Int
    public var entries: [DiskEntry]
    public var id: String { agent }
}

public struct DiskEntry: Codable, Equatable, Identifiable {
    public var id: String
    public var kind: DiskKind
    public var path: String
    public var bytes: Int
    public var files: Int
    /// 空目录时 CLI 写 null。缺失和 null 都当成没有日期，不能让整份报告解码失败。
    public var oldest: String?
    public var newest: String?
    public var deletable: DiskDeletable
    public var blocked: [String]
    public var note: String?
    /// 只有 worktrees 条目有：分支是否已合并进默认分支（nil = 未知或旧 CLI）。
    public var merged: Bool? = nil
    /// 比较用的默认分支，例如 `origin/main`。
    public var mergedInto: String? = nil

    enum CodingKeys: String, CodingKey {
        case id, kind, path, bytes, files, oldest, newest, deletable, blocked, note, merged
        case mergedInto = "merged_into"
    }

    /// 现在可以交给 `disk clean` 的条目。never 永久留下；blocked 非空时 CLI 会跳过。
    public var isReclaimable: Bool { deletable != .never && blocked.isEmpty }

    /// 分支已合并的 git worktree。
    public var isMergedWorktree: Bool { kind == .worktrees && merged == true }
}

/// Disk 页顶部“N 个工作树已合并 · X 可清理”那一行用的数字。
public struct MergedWorktreeSummary: Equatable {
    /// 分支已合并的 worktree 数（包括暂时被阻止的）。
    public var mergedCount: Int
    /// 其中现在就能清理的 id（已合并、没有改动、空闲）。
    public var reclaimableIDs: [String]
    public var reclaimableBytes: Int

    public init(report: DiskReport) {
        let merged = report.allEntries.filter(\.isMergedWorktree)
        let ready = merged.filter(\.isReclaimable)
        mergedCount = merged.count
        reclaimableIDs = ready.map(\.id)
        reclaimableBytes = ready.reduce(0) { $0 + $1.bytes }
    }

    public var isEmpty: Bool { mergedCount == 0 }
    public var reclaimableCount: Int { reclaimableIDs.count }

    public var text: String {
        mergedCount == 1
            ? L10n.tr("disk.merged.summary.singular", mergedCount, Fmt.bytes(reclaimableBytes))
            : L10n.tr("disk.merged.summary.plural", mergedCount, Fmt.bytes(reclaimableBytes))
    }
}

/// 自动清理已合并 worktree：何时运行、结果怎么说。
public enum MergedWorktreeAutoClean {
    /// 打开开关且有可清理的已合并 worktree 时返回它们的 id。和上一次尝试的集合相同则返回 nil，
    /// 这样 git 拒绝移除的 worktree 不会在每次扫描后被反复尝试。
    public static func candidates(enabled: Bool, report: DiskReport, lastAttempt: Set<String>) -> Set<String>? {
        guard enabled else { return nil }
        let ids = Set(MergedWorktreeSummary(report: report).reclaimableIDs)
        guard !ids.isEmpty, ids != lastAttempt else { return nil }
        return ids
    }

    /// “已自动清理 3 个已合并的工作树，释放 2.1 GB · 14:05”
    public static func line(result: CleanResult, at date: Date) -> String {
        let n = result.moved.count
        let freed = Fmt.bytes(result.freedBytes)
        return n == 1
            ? L10n.tr("disk.merged.auto_result.singular", n, freed, Fmt.clock(date))
            : L10n.tr("disk.merged.auto_result.plural", n, freed, Fmt.clock(date))
    }
}

public struct CleanSkip: Codable, Equatable {
    public var id: String
    public var reason: String
    /// git 自己的错误信息（`worktree_remove_failed` 时可能有）。
    public var detail: String?

    public init(id: String, reason: String, detail: String? = nil) {
        self.id = id
        self.reason = reason
        self.detail = detail
    }
}

public struct CleanResult: Codable, Equatable {
    public var moved: [String]
    public var freedBytes: Int
    public var skipped: [CleanSkip]

    public init(moved: [String], freedBytes: Int, skipped: [CleanSkip]) {
        self.moved = moved
        self.freedBytes = freedBytes
        self.skipped = skipped
    }

    enum CodingKeys: String, CodingKey {
        case moved
        case freedBytes = "freed_bytes"
        case skipped
    }
}

/// blocked 原因的界面短句。不认识的原因保留原文（下划线换成空格）。
public enum DiskBlock {
    public static func short(_ reason: String) -> String {
        switch reason {
        case "not_imported": return L10n.tr("disk.block.not_imported")
        case "uncommitted_changes": return L10n.tr("disk.block.uncommitted_changes")
        case "active": return L10n.tr("disk.block.active")
        case "not_merged": return L10n.tr("disk.block.not_merged")
        case "worktree_remove_failed": return L10n.tr("disk.block.worktree_remove_failed")
        case "nothing_to_move": return L10n.tr("disk.block.nothing_to_move")
        case "move_failed": return L10n.tr("disk.block.move_failed")
        case "changed": return L10n.tr("disk.block.changed")
        case "refused": return L10n.tr("disk.block.refused")
        default: return reason.replacingOccurrences(of: "_", with: " ")
        }
    }

    public static func title(_ reason: String) -> String { L10n.tr("disk.blocked_reason", short(reason)) }

    public static func explanation(_ reason: String) -> String {
        switch reason {
        case "not_imported":
            return L10n.tr("disk.block.explanation.not_imported")
        case "uncommitted_changes":
            return L10n.tr("disk.block.explanation.uncommitted_changes")
        case "active":
            return L10n.tr("disk.block.explanation.active")
        case "not_merged":
            return L10n.tr("disk.block.explanation.not_merged")
        case "worktree_remove_failed":
            return L10n.tr("disk.block.explanation.worktree_remove_failed")
        case "nothing_to_move":
            return L10n.tr("disk.block.explanation.nothing_to_move")
        case "move_failed":
            return L10n.tr("disk.block.explanation.move_failed")
        case "changed":
            return L10n.tr("disk.block.explanation.changed")
        case "refused":
            return L10n.tr("disk.block.explanation.refused")
        default:
            return L10n.tr("disk.block.explanation.default")
        }
    }
}

/// dry-run 结果的可读计划：路径按条目分组，附数量和大小。确认页和测试共用这一份。
public struct CleanPlanGroup: Equatable {
    public var entryID: String
    public var title: String
    public var paths: [String]
    /// 整目录被移动时用条目自己的字节数；CLI 只列出其中一些文件时没有单文件大小，为 nil。
    public var bytes: Int?
}

public enum CleanPlan {
    public static func groups(report: DiskReport, moved: [String]) -> [CleanPlanGroup] {
        let index: [(entry: DiskEntry, title: String)] = report.agents.flatMap { agent in
            agent.entries.map { ($0, "\(agent.label) · \($0.kind.rawValue)") }
        }
        struct Bucket { var title: String; var paths: [String] = [] }
        var buckets: [String: Bucket] = [:]
        var seen: [String] = []
        var other: [String] = []
        // 路径最长的条目排最前：第一个包含这条路径的就是最贴近的那个。一次清理可能有几万条路径。
        let owners = index.enumerated()
            .map { (offset: $0.offset, length: $0.element.entry.path.utf8.count, path: $0.element.entry.path,
                    folder: $0.element.entry.path + "/") }
            .sorted { $0.length != $1.length ? $0.length > $1.length : $0.offset < $1.offset }
        for path in moved {
            guard let owner = owners.first(where: { path.hasPrefix($0.folder) || path == $0.path }) else {
                other.append(path)
                continue
            }
            let hit = index[owner.offset]
            if buckets[hit.entry.id] == nil { seen.append(hit.entry.id) }
            // 就地追加：取出来改完再放回去，每次都会复制已有的全部路径。
            buckets[hit.entry.id, default: Bucket(title: hit.title)].paths.append(path)
        }
        let order = index.map(\.entry.id)
        let ids = seen.sorted { a, b in
            (order.firstIndex(of: a) ?? Int.max) < (order.firstIndex(of: b) ?? Int.max)
        }
        var result: [CleanPlanGroup] = []
        for id in ids {
            guard let entry = index.first(where: { $0.entry.id == id })?.entry, let bucket = buckets[id] else { continue }
            let whole = bucket.paths.count == 1 && bucket.paths[0] == entry.path
            result.append(CleanPlanGroup(entryID: id, title: bucket.title, paths: bucket.paths,
                                          bytes: whole ? entry.bytes : nil))
        }
        if !other.isEmpty {
            result.append(CleanPlanGroup(entryID: "", title: L10n.tr("disk.card.other"), paths: other, bytes: nil))
        }
        return result
    }

    public static func text(report: DiskReport, result: CleanResult) -> String {
        var blocks = groups(report: report, moved: result.moved).map { groupText($0) }
        blocks.append("Total \(countAndSize(count: result.moved.count, bytes: result.freedBytes))")
        var body = blocks.joined(separator: "\n\n")
        if !result.skipped.isEmpty {
            let lines = result.skipped.map { "\($0.id) — \(DiskBlock.short($0.reason))" }
            body += "\n\nSkipped\n" + lines.joined(separator: "\n")
        }
        return body
    }

    public static func groupText(_ g: CleanPlanGroup) -> String {
        ([g.title] + g.paths + [countAndSize(count: g.paths.count, bytes: g.bytes)]).joined(separator: "\n")
    }

    /// `1 path · 4.6 GB`，没有大小时只写数量（`2 paths`）。
    public static func countAndSize(count: Int, bytes: Int?, language: String? = nil) -> String {
        let paths = count == 1 ? L10n.tr("disk.card.path.singular", language: language, count)
            : L10n.tr("disk.card.path.plural", language: language, count)
        guard let bytes else { return paths }
        return "\(paths) · \(Fmt.bytes(bytes))"
    }
}
