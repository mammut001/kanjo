import XCTest
@testable import KanjoCore

final class FamilyReportScheduleTests: XCTestCase {
    let dummyURL = "https://usage.example.com"

    func testDisabledState() {
        let should = FamilyReportSchedule.shouldReport(
            enabled: false,
            hasToken: true,
            url: dummyURL,
            lastSuccessAt: nil,
            lastAttemptAt: nil
        )
        XCTAssertFalse(should)
    }

    func testMissingToken() {
        let should = FamilyReportSchedule.shouldReport(
            enabled: true,
            hasToken: false,
            url: dummyURL,
            lastSuccessAt: nil,
            lastAttemptAt: nil
        )
        XCTAssertFalse(should)
    }

    func testURLValidation() {
        // Valid HTTPS URLs
        XCTAssertTrue(FamilyReportSchedule.isValidURL("https://usage.example.com"))
        XCTAssertTrue(FamilyReportSchedule.isValidURL("https://example.com/api"))
        XCTAssertTrue(FamilyReportSchedule.isAllowedFamilyServerURL("https://192.168.1.10:8788"))
        XCTAssertFalse(FamilyReportSchedule.isPlaintextLanHTTPURL("https://usage.example.com"))
        XCTAssertFalse(FamilyReportSchedule.isPlaintextLanHTTPURL("https://192.168.1.10:8788"))

        // Valid loopback HTTP URLs (allowed, not LAN HTTP)
        for url in ["http://127.0.0.1:8788", "http://127.0.1.1:8788", "http://localhost:8788", "http://[::1]:8788"] {
            XCTAssertTrue(FamilyReportSchedule.isAllowedFamilyServerURL(url), "expected allowed: \(url)")
            XCTAssertTrue(FamilyReportSchedule.isValidURL(url), "expected valid: \(url)")
            XCTAssertFalse(FamilyReportSchedule.isPlaintextLanHTTPURL(url), "expected loopback not LAN HTTP: \(url)")
        }

        // Valid private LAN / Tailscale / intranet HTTP URLs (allowed + LAN HTTP hint)
        let allowedLanHTTP = [
            "http://10.0.0.5:8788",
            "http://172.16.0.1:8788",
            "http://172.31.255.254:8788",
            "http://192.168.1.10:8788",
            "http://100.64.0.1:8788",
            "http://100.127.255.254:8788",
            "http://[fe80::1]:8788",
            "http://[fc00::1]:8788",
            "http://[fd7a:115c:a1e0::1]:8788",
            "http://[::ffff:192.168.1.10]:8788",
            "http://nas.local:8788",
            "http://server.lan:8788",
            "http://kanjo.internal:8788",
            "http://usage.home.arpa:8788",
            "http://mybox.tail1234.ts.net:8788",
            "http://nas:8788",
            "http://homelab:8788",
            "http://kanjo-server:8788",
        ]
        for url in allowedLanHTTP {
            XCTAssertTrue(FamilyReportSchedule.isAllowedFamilyServerURL(url), "expected allowed LAN HTTP: \(url)")
            XCTAssertTrue(FamilyReportSchedule.isPlaintextLanHTTPURL(url), "expected plaintext LAN HTTP: \(url)")
        }

        // Disallowed / public HTTP / invalid URLs
        let rejected = [
            "",
            "   ",
            "not-a-url",
            "http://",
            "https://",
            "ftp://127.0.0.1",
            "file:///etc/passwd",
            "http://usage.example.com",
            "http://8.8.8.8:8788",
            "http://1.1.1.1:8788",
            "http://100.63.255.255:8788",
            "http://100.128.0.1:8788",
            "http://172.15.255.255:8788",
            "http://172.32.0.1:8788",
            "http://192.169.1.1:8788",
            "http://[2001:4860:4860::8888]:8788",
            "http://[::ffff:8.8.8.8]:8788",
            "http://134744072:8788",
            "http://0x08080808:8788",
            "http://.local:8788",
            "http://local.example.com:8788",
            "http://ts.net.evil.com:8788",
        ]
        for url in rejected {
            XCTAssertFalse(FamilyReportSchedule.isAllowedFamilyServerURL(url), "expected rejected: \(url)")
            XCTAssertFalse(FamilyReportSchedule.isPlaintextLanHTTPURL(url), "expected rejected not LAN HTTP: \(url)")
        }

        // shouldReport accepts private LAN HTTP and rejects public HTTP
        XCTAssertTrue(FamilyReportSchedule.shouldReport(
            enabled: true,
            hasToken: true,
            url: "http://192.168.1.10:8788",
            lastSuccessAt: nil,
            lastAttemptAt: nil
        ))
        XCTAssertFalse(FamilyReportSchedule.shouldReport(
            enabled: true,
            hasToken: true,
            url: "http://insecure.example.com",
            lastSuccessAt: nil,
            lastAttemptAt: nil
        ))
    }

    func testNoNetwork() {
        let should = FamilyReportSchedule.shouldReport(
            enabled: true,
            hasToken: true,
            url: dummyURL,
            lastSuccessAt: nil,
            lastAttemptAt: nil,
            noNetwork: true
        )
        XCTAssertFalse(should)
    }

    func testFirstTimeReport() {
        let now = Date(timeIntervalSince1970: 1_700_000_000)
        let should = FamilyReportSchedule.shouldReport(
            enabled: true,
            hasToken: true,
            url: dummyURL,
            lastSuccessAt: nil,
            lastAttemptAt: nil,
            now: now
        )
        XCTAssertTrue(should)
    }

    func testFailureBackoff() {
        let now = Date(timeIntervalSince1970: 1_700_000_000)
        // Failure 10 minutes ago (less than 30 minutes backoff)
        let attemptRecent = now.addingTimeInterval(-600)
        let shouldBlocked = FamilyReportSchedule.shouldReport(
            enabled: true,
            hasToken: true,
            url: dummyURL,
            lastSuccessAt: nil,
            lastAttemptAt: attemptRecent,
            now: now
        )
        XCTAssertFalse(shouldBlocked)

        // Failure 35 minutes ago (more than 30 minutes backoff)
        let attemptOld = now.addingTimeInterval(-2100)
        let shouldAllowed = FamilyReportSchedule.shouldReport(
            enabled: true,
            hasToken: true,
            url: dummyURL,
            lastSuccessAt: nil,
            lastAttemptAt: attemptOld,
            now: now
        )
        XCTAssertTrue(shouldAllowed)

        // Failure after last success (success 1 hour ago, failed 10 mins ago -> blocked)
        let lastSuccess = now.addingTimeInterval(-3600)
        let shouldBlockedAfterSuccess = FamilyReportSchedule.shouldReport(
            enabled: true,
            hasToken: true,
            url: dummyURL,
            lastSuccessAt: lastSuccess,
            lastAttemptAt: attemptRecent,
            now: now
        )
        XCTAssertFalse(shouldBlockedAfterSuccess)

        // Failure after last success (success 1 hour ago, failed 35 mins ago -> allowed)
        let shouldAllowedAfterSuccess = FamilyReportSchedule.shouldReport(
            enabled: true,
            hasToken: true,
            url: dummyURL,
            lastSuccessAt: lastSuccess,
            lastAttemptAt: attemptOld,
            now: now
        )
        XCTAssertTrue(shouldAllowedAfterSuccess)
    }

    func testSuccessInterval() {
        let now = Date(timeIntervalSince1970: 1_700_000_000)

        // Success 10 minutes ago (less than 15 minutes) -> not yet
        let success10m = now.addingTimeInterval(-600)
        XCTAssertFalse(FamilyReportSchedule.shouldReport(
            enabled: true,
            hasToken: true,
            url: dummyURL,
            lastSuccessAt: success10m,
            lastAttemptAt: success10m,
            now: now
        ))

        // Success 16 minutes ago (more than 15 minutes) -> allowed
        let success16m = now.addingTimeInterval(-960)
        XCTAssertTrue(FamilyReportSchedule.shouldReport(
            enabled: true,
            hasToken: true,
            url: dummyURL,
            lastSuccessAt: success16m,
            lastAttemptAt: success16m,
            now: now
        ))
    }

    func testClockSkew() {
        let now = Date(timeIntervalSince1970: 1_700_000_000)
        let futureSuccess = now.addingTimeInterval(3600)
        XCTAssertFalse(FamilyReportSchedule.shouldReport(
            enabled: true,
            hasToken: true,
            url: dummyURL,
            lastSuccessAt: futureSuccess,
            lastAttemptAt: nil,
            now: now
        ))
    }

    func testCommandConstruction() {
        let cmdWithLabel = FamilyReportCommand.command(
            from: "python3 -m kanjo export",
            url: "https://usage.example.com",
            memberLabel: "Alice (MacBook)"
        )
        XCTAssertEqual(
            cmdWithLabel,
            "python3 -m kanjo report-family --url https://usage.example.com --member-label 'Alice (MacBook)'"
        )

        let cmdWithoutLabel = FamilyReportCommand.command(
            from: "python3 -m kanjo export",
            url: "https://usage.example.com",
            memberLabel: nil
        )
        XCTAssertEqual(
            cmdWithoutLabel,
            "python3 -m kanjo report-family --url https://usage.example.com"
        )

        // Ensure token is never anywhere in the command
        XCTAssertFalse(cmdWithLabel.contains("token"))
        XCTAssertFalse(cmdWithoutLabel.contains("token"))
    }

    func testTokenStorageMock() {
        let storage = MockFamilyTokenStorage()
        XCTAssertFalse(storage.hasToken())
        XCTAssertNil(storage.loadToken())

        XCTAssertTrue(storage.saveToken("secret-token-123"))
        XCTAssertTrue(storage.hasToken())
        XCTAssertEqual(storage.loadToken(), "secret-token-123")

        XCTAssertTrue(storage.deleteToken())
        XCTAssertFalse(storage.hasToken())
        XCTAssertNil(storage.loadToken())
    }

    func testTimesSavedWithAWrongClockAreIgnored() {
        let now = Date(timeIntervalSince1970: 1_700_000_000)
        func due(_ success: TimeInterval?, _ attempt: TimeInterval?) -> Bool {
            FamilyReportSchedule.shouldReport(
                enabled: true, hasToken: true, url: dummyURL,
                lastSuccessAt: success.map(now.addingTimeInterval), lastAttemptAt: attempt.map(now.addingTimeInterval),
                now: now
            )
        }
        XCTAssertTrue(due(800 * 86400, 800 * 86400))
        XCTAssertTrue(due(nil, 800 * 86400))
        XCTAssertFalse(due(800 * 86400, -60))
    }
}
