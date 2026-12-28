#if os(macOS)
import Darwin
import Foundation
import XCTest
@testable import KanjoCore

final class CLIDataSourceTimeoutTests: KanjoTestCase {
    /// Runs `command` in a login shell whose `.zprofile` is `profile`.
    private func run(_ command: String, profile: String, timeout: TimeInterval = 8) throws
        -> (status: Int32, out: String, err: String, timedOut: Bool, seconds: TimeInterval) {
        let dir = FileManager.default.temporaryDirectory
            .appendingPathComponent("kanjo-profile-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }
        try profile.write(to: dir.appendingPathComponent(".zprofile"), atomically: true, encoding: .utf8)
        let start = Date()
        let r = try CLIDataSource.run(command: command, cwd: nil, timeout: timeout,
                                      extraEnvironment: ["ZDOTDIR": dir.path])
        return (r.0, String(decoding: r.1, as: UTF8.self), String(decoding: r.2, as: UTF8.self), r.3,
                Date().timeIntervalSince(start))
    }

    func testTextPrintedByTheShellProfileIsNotPartOfTheOutput() throws {
        let r = try run("echo '{\"a\": 1}'; echo problem >&2; exit 3", profile: "echo Welcome back; printf 'no newline'")
        XCTAssertEqual(r.out, "{\"a\": 1}\n")
        XCTAssertEqual(r.err, "problem\n")
        XCTAssertEqual(r.status, 3)
    }

    func testBackgroundProcessFromTheShellProfileDoesNotHoldUpTheCommand() throws {
        let r = try run("echo done", profile: "sleep 20 &!")
        XCTAssertFalse(r.timedOut)
        XCTAssertEqual(r.out, "done\n")
        XCTAssertLessThan(r.seconds, 5)
    }

    func testLargeOutputAndQuietPausesAreReadInFull() throws {
        let r = try run("head -c 3000000 /dev/zero | tr '\\0' x; sleep 0.7; echo end", profile: "")
        XCTAssertEqual(r.out.utf8.count, 3_000_004)
        XCTAssertTrue(r.out.hasSuffix("xend\n"))
    }

    func testTimeoutTerminatesChildProcessTreePromptly() throws {
        let dir = FileManager.default.temporaryDirectory
            .appendingPathComponent("kanjo-timeout-term-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }

        let script = dir.appendingPathComponent("hang.sh")
        let pidFile = dir.appendingPathComponent("child.pid")
        try """
        #!/bin/sh
        sleep 30 &
        echo $! > '\(pidFile.path)'
        wait
        """.write(to: script, atomically: true, encoding: .utf8)

        let start = Date()
        let (_, _, _, timedOut) = try CLIDataSource.run(
            command: "/bin/sh '\(script.path)'",
            cwd: dir,
            timeout: 0.4
        )
        let elapsed = Date().timeIntervalSince(start)

        XCTAssertTrue(timedOut, "Expected command to time out")
        XCTAssertLessThan(elapsed, 6.0, "Timeout should terminate child tree promptly instead of hanging")

        if let text = try? String(contentsOf: pidFile, encoding: .utf8),
           let childPID = pid_t(text.trimmingCharacters(in: .whitespacesAndNewlines)),
           childPID > 0 {
            defer { kill(childPID, SIGKILL) }
            var alive = true
            for _ in 0..<20 {
                if kill(childPID, 0) != 0 {
                    alive = false
                    break
                }
                usleep(50_000)
            }
            XCTAssertFalse(alive, "Child process \(childPID) should have been terminated on timeout")
        }
    }

    func testTimeoutEscalatesToSIGKILLWhenProcessIgnoresSIGTERM() throws {
        let dir = FileManager.default.temporaryDirectory
            .appendingPathComponent("kanjo-timeout-kill-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }

        let script = dir.appendingPathComponent("stubborn.sh")
        let pidFile = dir.appendingPathComponent("stubborn.pid")
        try """
        #!/bin/sh
        trap '' TERM
        /bin/sh -c "trap '' TERM; sleep 30" &
        echo $! > '\(pidFile.path)'
        wait
        """.write(to: script, atomically: true, encoding: .utf8)

        let start = Date()
        let (_, _, _, timedOut) = try CLIDataSource.run(
            command: "/bin/sh '\(script.path)'",
            cwd: dir,
            timeout: 0.3
        )
        let elapsed = Date().timeIntervalSince(start)

        XCTAssertTrue(timedOut, "Expected stubborn command to time out")
        XCTAssertLessThan(elapsed, 8.0, "Timeout should escalate to SIGKILL after grace period instead of hanging")

        if let text = try? String(contentsOf: pidFile, encoding: .utf8),
           let childPID = pid_t(text.trimmingCharacters(in: .whitespacesAndNewlines)),
           childPID > 0 {
            defer { kill(childPID, SIGKILL) }
            var alive = true
            for _ in 0..<20 {
                if kill(childPID, 0) != 0 {
                    alive = false
                    break
                }
                usleep(50_000)
            }
            XCTAssertFalse(alive, "SIGTERM-ignoring child \(childPID) should have been killed via SIGKILL")
        }
    }
}
#endif
