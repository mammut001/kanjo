import XCTest
@testable import KanjoCore

final class TemporaryProjectsTests: KanjoTestCase {
    private let home = "/Users/me"

    private func project(_ id: String, remote: String? = nil, paths: [String]? = nil,
                         missing: Bool = true, days: Int = 1) -> Project {
        let byDay = (0..<days).map { DayCost(day: String(format: "2026-12-%02d", $0 + 1), cost: 1, tokens: 1) }
        return Project(id: id, name: id, remote: remote, paths: paths ?? [id], pathMissing: missing,
                       cost: 1, tokens: Tokens(total: 1), sessions: 1,
                       byAgent: [], byModel: [], byDay: byDay, byBranch: [], sessionsDetail: [])
    }

    private func ids(_ projects: [Project], pinned: Set<String> = []) -> Set<String> {
        TemporaryProjects.ids(in: projects, pinned: pinned, home: home)
    }

    func testNameTemplate() {
        XCTAssertEqual(TemporaryProjects.nameTemplate("pipishrimp-relay-1798173001-13179-0"), "pipishrimp-relay-#")
        XCTAssertEqual(TemporaryProjects.nameTemplate("job_a1b2c3d4"), "job-#")
        XCTAssertEqual(TemporaryProjects.nameTemplate("550e8400-e29b-41d4-a716-446655440000"), "#")
        for name in ["kanjo", "app-2", "site-2026", "k12-teaching", "reussir-en-francais", "web3"] {
            XCTAssertNil(TemporaryProjects.nameTemplate(name), name)
        }
    }

    func testBatchesOfAnyToolAreTemporary() {
        let relay = ["1798173001-13179-0", "1798173073-16695-0", "1798173084-18559-0"]
            .map { "/Users/me/pipishrimp-relay-worktrees/pipishrimp-relay-\($0)" }
        let other = ["a1b2c3d4", "9f8e7d6c", "0011aabb"].map { "/Users/me/sandboxes/job_\($0)" }
        XCTAssertEqual(ids((relay + other).map { project($0) }), Set(relay + other))
        // 会话的工作目录在一次性目录的子目录里也算。
        let nested = relay.map { $0 + "/books-out" }
        XCTAssertEqual(ids(nested.map { project($0) }), Set(nested))
        // 同一批里还没清掉的那个跟着一起收。
        XCTAssertEqual(ids([project(relay[0], missing: false), project(relay[1]), project(relay[2])]), Set(relay))
    }

    func testMissingFoldersInsideWorktreeOrScratchFolders() {
        let gone = "/Users/me/orca/worktrees/mako"
        XCTAssertEqual(ids([project(gone)]), [gone])
        XCTAssertEqual(ids([project(gone, missing: false)]), [])
    }

    func testRealProjectsStay() {
        // 整个父目录被移走：全部缺失，但名字不是机器起的。
        XCTAssertEqual(ids(["app", "site", "notes", "app-2", "app-3"].map { project("/Users/me/code/\($0)") }), [])
        // 按日期命名、还在的文件夹。
        XCTAssertEqual(ids(["20261201", "20261202", "20261203"].map { project("/Users/me/log/\($0)", missing: false) }), [])
        // 不够一批，或用了很多天。
        let runs = ["111111", "222222", "333333"].map { "/Users/me/x/run-\($0)" }
        XCTAssertEqual(ids(runs.prefix(2).map { project($0) }), [])
        XCTAssertEqual(ids(runs.map { project($0, days: 4) }), [])
        // 能对上仓库的 worktree 已经归到真实项目。
        XCTAssertEqual(ids(runs.map { project("github.com/me/\($0.suffix(6))", remote: "github.com/me/app", paths: [$0]) }), [])
        // 用户目录名带编号时，下面的项目不能被当成一批。
        XCTAssertEqual(ids(["a", "b", "c"].map { project("/Users/me123456/code/\($0)") }), [])
    }

    func testPinnedStaysInTheProjectList() {
        let runs = ["111111", "222222", "333333"].map { "/Users/me/x/run-\($0)" }
        XCTAssertEqual(ids(runs.map { project($0) }, pinned: [runs[0]]), Set(runs.dropFirst()))
    }
}
