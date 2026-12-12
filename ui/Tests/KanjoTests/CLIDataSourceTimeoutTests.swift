#if os(macOS)
import Darwin
import Foundation
import XCTest
@testable import KanjoCore

final class CLIDataSourceTimeoutTests: KanjoTestCase {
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
