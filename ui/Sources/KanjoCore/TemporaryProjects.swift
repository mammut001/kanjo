import Foundation

// 工具每跑一次就新建一个目录（worktree、沙盒等），目录清掉后每个都会变成一个「路径缺失」的项目。
// 这里按特征认，不认具体工具的名字。只有「路径缺失」不够：被移走或删掉的真实项目也缺失。
//
// 没有 remote 的项目，满足下面任一条就算临时：
// 1. 路径已缺失，且全部路径都是 `isTemporaryPath`（worktrees / scratch 等目录里）。
// 2. 属于一批机器命名的目录：同一个父目录下，把名字里的编号换成 `#` 后相同的目录至少 3 个，
//    其中至少一半已缺失。只有最多 3 天有用量的项目才参与，长期使用的目录不算一次性。

public enum TemporaryProjects {
    static let minBatch = 3
    static let maxActiveDays = 3

    /// 收进「临时」分组的项目 id。`projects` 要传整份报告的项目，成批的判断才完整；置顶过的留在列表里。
    public static func ids(in projects: [Project], pinned: Set<String>, home: String = NSHomeDirectory()) -> Set<String> {
        var result: Set<String> = []
        var batches: [String: Batch] = [:]
        for p in projects where p.remote == nil && isAbsolute(p.id) {
            if p.pathMissing && ([p.id] + p.paths).allSatisfy({ isTemporaryPath($0, home: home) }) {
                result.insert(p.id)
            }
            guard p.byDay.count <= maxActiveDays else { continue }
            for (key, folder) in numberedFolders(in: p.id) {
                batches[key, default: Batch()].add(id: p.id, folder: folder, missing: p.pathMissing)
            }
        }
        for batch in batches.values where batch.isDisposable { result.formUnion(batch.ids) }
        return result.subtracting(pinned)
    }

    private struct Batch {
        var ids: Set<String> = []
        /// 目录名 → 是否缺失。同一目录下有多个项目时，有一个还在就算还在。
        var folders: [String: Bool] = [:]

        mutating func add(id: String, folder: String, missing: Bool) {
            ids.insert(id)
            folders[folder] = (folders[folder] ?? true) && missing
        }

        var isDisposable: Bool {
            folders.count >= TemporaryProjects.minBatch && folders.values.filter { $0 }.count * 2 >= folders.count
        }
    }

    private static func isAbsolute(_ path: String) -> Bool {
        path.hasPrefix("/") || path.dropFirst().hasPrefix(":")
    }

    /// 路径里每一层机器命名的目录：键是「父目录 + 名字模板」，值是目录名。
    private static func numberedFolders(in path: String) -> [(key: String, folder: String)] {
        let parts = path.split(whereSeparator: { $0 == "/" || $0 == "\\" }).map(String.init)
        return parts.indices.compactMap { i in
            guard let template = nameTemplate(parts[i]) else { return nil }
            return (key: (parts[..<i] + [template]).joined(separator: "/"), folder: parts[i])
        }
    }

    /// `run-1798173001-13179-0` → `run-#`；`job_a1b2c3d4` → `job-#`。
    /// 没有 6 位以上的编号时返回 nil：`app-2`、`site-2026` 是人起的名字。
    static func nameTemplate(_ name: String) -> String? {
        var tokens: [String] = []
        var machineMade = false
        for token in name.split(whereSeparator: { "-_.".contains($0) }) {
            let digits = token.utf8.filter { (48...57).contains($0) }.count
            let isHex = token.allSatisfy { $0.isASCII && $0.isHexDigit }
            let isID = digits > 0 && (isHex || (token.count >= 6 && digits >= 2))
            if isID {
                if token.count >= 6 { machineMade = true }
                if tokens.last != "#" { tokens.append("#") }
            } else {
                tokens.append(String(token))
            }
        }
        return machineMade ? tokens.joined(separator: "-") : nil
    }
}
