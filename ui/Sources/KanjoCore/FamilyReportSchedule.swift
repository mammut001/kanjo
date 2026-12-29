import Foundation
#if canImport(Darwin)
import Darwin
#elseif canImport(Glibc)
import Glibc
#endif

/// Pure scheduling and decision logic for family usage reporting (spec batch 2).
public enum FamilyReportSchedule {
    /// Minimum time in seconds (15 minutes) between successful reports.
    public static let successInterval: TimeInterval = 15 * 60

    /// Minimum time in seconds (30 minutes) to wait before retrying after a failed report attempt.
    public static let failureRetryBackoff: TimeInterval = 30 * 60

    private static let localHostSuffixes = [
        ".local",
        ".lan",
        ".internal",
        ".home.arpa",
        ".ts.net",
    ]

    /// Validates whether a server URL is allowed:
    /// - Any `https://` URL with a valid non-empty host.
    /// - `http://` ONLY for loopback (`localhost`, `127.0.0.0/8`, `::1`), RFC 1918 private IPv4
    ///   (`10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`), Tailscale / CGNAT (`100.64.0.0/10`),
    ///   IPv6 link-local (`fe80::/10`) & ULA (`fc00::/7`), or local/intranet hostnames
    ///   (`*.local`, `*.lan`, `*.internal`, `*.home.arpa`, `*.ts.net`, or bare single-label hostnames).
    /// Public-internet `http://` URLs are strictly rejected.
    public static func isAllowedFamilyServerURL(_ urlString: String) -> Bool {
        classifyURL(urlString).allowed
    }

    /// Returns true if `urlString` is an allowed non-loopback plaintext LAN / Tailscale HTTP URL.
    public static func isPlaintextLanHTTPURL(_ urlString: String) -> Bool {
        let result = classifyURL(urlString)
        return result.allowed && result.isLanHTTP
    }

    /// Validates server URL (HTTPS or allowed local/private LAN/Tailscale HTTP).
    public static func isValidURL(_ urlString: String) -> Bool {
        isAllowedFamilyServerURL(urlString)
    }

    private static func classifyURL(_ urlString: String) -> (allowed: Bool, isLanHTTP: Bool) {
        let trimmed = urlString.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty,
              trimmed.rangeOfCharacter(from: .whitespacesAndNewlines) == nil,
              let components = URLComponents(string: trimmed),
              let scheme = components.scheme?.lowercased(),
              scheme == "https" || scheme == "http",
              let rawHost = components.host,
              !rawHost.isEmpty else {
            return (false, false)
        }

        // Strip optional IPv6 brackets if present
        var host = rawHost.lowercased()
        if host.hasPrefix("[") && host.hasSuffix("]") && host.count >= 2 {
            host = String(host.dropFirst().dropLast())
        }
        let norm = host.hasSuffix(".") ? String(host.dropLast()) : host
        guard !norm.isEmpty,
              !norm.hasPrefix("."),
              !norm.hasSuffix("."),
              !norm.contains("..") else {
            return (false, false)
        }

        if scheme == "https" {
            return (true, false)
        }

        // Strict dotted-quad IPv4
        if let octets = parseStrictIPv4(norm) {
            return classifyIPv4(octets.0, octets.1)
        }

        // IPv6 (including optional %zone suffix)
        if norm.contains(":") {
            let ipCandidate = norm.split(separator: "%", maxSplits: 1, omittingEmptySubsequences: false).first.map(String.init) ?? norm
            if let bytes = parseIPv6Bytes(ipCandidate) {
                // IPv4-mapped IPv6 ::ffff:a.b.c.d
                if bytes[0...9].allSatisfy({ $0 == 0 }) && bytes[10] == 0xff && bytes[11] == 0xff {
                    return classifyIPv4(bytes[12], bytes[13])
                }
                // ::1 loopback
                if bytes[0...14].allSatisfy({ $0 == 0 }) && bytes[15] == 1 {
                    return (true, false)
                }
                // fe80::/10 link-local or fc00::/7 ULA
                if (bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0x80) || ((bytes[0] & 0xfe) == 0xfc) {
                    return (true, true)
                }
            }
            return (false, false)
        }

        if norm.contains("%") {
            return (false, false)
        }

        if norm == "localhost" {
            return (true, false)
        }

        for suffix in localHostSuffixes {
            if norm.hasSuffix(suffix) && norm.count > suffix.count {
                let prefix = String(norm.dropLast(suffix.count))
                if !prefix.isEmpty && !prefix.hasSuffix(".") && prefix.split(separator: ".", omittingEmptySubsequences: false).allSatisfy({ isValidHostLabel(String($0)) }) {
                    return (true, true)
                }
                return (false, false)
            }
        }

        if !norm.contains(".") {
            if isValidHostLabel(norm) && containsASCIILetter(norm) && !isHexIntegerLiteral(norm) {
                return (true, true)
            }
            return (false, false)
        }

        return (false, false)
    }

    private static func classifyIPv4(_ b0: UInt8, _ b1: UInt8) -> (allowed: Bool, isLanHTTP: Bool) {
        if b0 == 127 {
            return (true, false)
        }
        if b0 == 10
            || (b0 == 172 && b1 >= 16 && b1 <= 31)
            || (b0 == 192 && b1 == 168)
            || (b0 == 100 && b1 >= 64 && b1 <= 127) {
            return (true, true)
        }
        return (false, false)
    }

    private static func parseStrictIPv4(_ host: String) -> (UInt8, UInt8, UInt8, UInt8)? {
        let parts = host.split(separator: ".", omittingEmptySubsequences: false)
        guard parts.count == 4 else { return nil }
        var octets: [UInt8] = []
        octets.reserveCapacity(4)
        for part in parts {
            guard !part.isEmpty, part.count <= 3 else { return nil }
            if part.count > 1 && part.first == "0" { return nil }
            guard part.allSatisfy({ $0 >= "0" && $0 <= "9" }),
                  let val = UInt8(part) else {
                return nil
            }
            octets.append(val)
        }
        return (octets[0], octets[1], octets[2], octets[3])
    }

    private static func parseIPv6Bytes(_ host: String) -> [UInt8]? {
        var addr = in6_addr()
        let ok = host.withCString { cstr in
            inet_pton(AF_INET6, cstr, &addr)
        }
        guard ok == 1 else { return nil }
        return withUnsafeBytes(of: &addr) { Array($0) }
    }

    private static func isValidHostLabel(_ label: String) -> Bool {
        let bytes = Array(label.utf8)
        guard !bytes.isEmpty && bytes.count <= 63 else { return false }
        let isAlnum: (UInt8) -> Bool = { ($0 >= 97 && $0 <= 122) || ($0 >= 48 && $0 <= 57) }
        guard isAlnum(bytes.first!) && isAlnum(bytes.last!) else { return false }
        return bytes.allSatisfy { isAlnum($0) || $0 == 45 } // '-'
    }

    private static func containsASCIILetter(_ s: String) -> Bool {
        s.utf8.contains { $0 >= 97 && $0 <= 122 }
    }

    private static func isHexIntegerLiteral(_ s: String) -> Bool {
        guard s.hasPrefix("0x") && s.count > 2 else { return false }
        return s.dropFirst(2).utf8.allSatisfy { ($0 >= 48 && $0 <= 57) || ($0 >= 97 && $0 <= 102) }
    }

    /// Check whether a scheduled family report should run.
    ///
    /// - Parameters:
    ///   - enabled: Whether family reporting is enabled in settings.
    ///   - hasToken: Whether the report token exists in Keychain.
    ///   - url: Target family server URL.
    ///   - lastSuccessAt: Timestamp of the last successful report, if any.
    ///   - lastAttemptAt: Timestamp of the last report attempt, if any.
    ///   - now: Current time (defaults to Date()).
    ///   - noNetwork: Whether network operations are currently suppressed.
    /// - Returns: True if a report should be performed.
    public static func shouldReport(
        enabled: Bool,
        hasToken: Bool,
        url: String,
        lastSuccessAt: Date?,
        lastAttemptAt: Date?,
        now: Date = Date(),
        noNetwork: Bool = false
    ) -> Bool {
        guard enabled else { return false }
        guard hasToken else { return false }
        guard isValidURL(url) else { return false }
        guard !noNetwork else { return false }

        let lastSuccessAt = ScheduleClock.plausible(lastSuccessAt, now: now)
        let lastAttemptAt = ScheduleClock.plausible(lastAttemptAt, now: now)

        // Backoff: if last attempt was a failure (after last success, or no success yet),
        // wait at least failureRetryBackoff (30 minutes) before retrying.
        if let attempt = lastAttemptAt {
            let wasFailure = lastSuccessAt == nil || attempt > lastSuccessAt!
            if wasFailure && now.timeIntervalSince(attempt) < failureRetryBackoff {
                return false
            }
        }

        // If never succeeded yet and backoff passed, report immediately
        guard let success = lastSuccessAt else {
            return true
        }

        // Guard against clock skews backwards
        guard now >= success else { return false }

        return now.timeIntervalSince(success) >= successInterval
    }
}

/// Helper to build the `report-family` CLI command line string.
/// Note: The token is NEVER placed in the command arguments.
public enum FamilyReportCommand {
    public static func command(from cliCommand: String, url: String, memberLabel: String?) -> String {
        var parts = [DiskCommand.replacingExport(in: cliCommand, with: "report-family").trimmingCharacters(in: .whitespaces)]
        parts.append("--url")
        parts.append(DiskCommand.shellWord(url.trimmingCharacters(in: .whitespacesAndNewlines)))
        if let label = memberLabel?.trimmingCharacters(in: .whitespacesAndNewlines), !label.isEmpty {
            parts.append("--member-label")
            parts.append(DiskCommand.shellWord(label))
        }
        return parts.joined(separator: " ")
    }
}
