import Foundation

/// Shifts dates, day keys, timestamps, quota reset windows, and subscription cycles
/// in a `sample-snapshot.json` payload so the bundled sample always looks current.
enum SampleSnapshotShifter {
    enum ShiftError: Error {
        case invalidJSON
        case missingGeneratedAt
        case invalidGeneratedAt(String)
        case serializationFailed
    }

    // Time left until each window resets (matches ios/AppStore/tools/shift_sample.py).
    // 5-hour windows must stay under 5 hours.
    private static let weeklyOffsets: [String: TimeInterval] = [
        "claude": 2 * 86400 + 14 * 3600 + 30 * 60,
        "codex": 3 * 86400 + 8 * 3600 + 30 * 60,
        "grok": 4 * 86400 + 2 * 3600 + 30 * 60,
        "copilot": 12 * 86400 + 6 * 3600 + 30 * 60,
        "antigravity": 4 * 86400 + 6 * 3600 + 30 * 60,
    ]
    private static let fiveHourOffsets: [String: TimeInterval] = [
        "claude": 3 * 3600 + 40 * 60,
        "codex": 4 * 3600 + 20 * 60,
        "antigravity": 2 * 3600 + 50 * 60,
    ]
    private static let defaultWeeklyOffset: TimeInterval = 3 * 86400
    private static let defaultFiveHourOffset: TimeInterval = 3 * 3600

    private static let extraIDAliases: [String: String] = [
        "antigravity-3p-weekly": "3p-weekly",
        "antigravity-3p-5h": "3p-5h",
    ]

    private static let utcCalendar: Calendar = {
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = TimeZone(secondsFromGMT: 0)!
        return cal
    }()

    static func shift(_ data: Data, now: Date) throws -> Data {
        guard let rawObject = try? JSONSerialization.jsonObject(with: data),
              let rootDict = rawObject as? [String: Any] else {
            throw ShiftError.invalidJSON
        }
        guard let generatedAt = rootDict["generated_at"] as? String else {
            throw ShiftError.missingGeneratedAt
        }
        guard let generatedDate = parseStamp(generatedAt) else {
            throw ShiftError.invalidGeneratedAt(generatedAt)
        }

        let tzIdentifier = rootDict["timezone"] as? String
        let tz = tzIdentifier.flatMap { $0.isEmpty ? nil : TimeZone(identifier: $0) }
            ?? TimeZone(secondsFromGMT: 0)!
        var reportCalendar = Calendar(identifier: .gregorian)
        reportCalendar.timeZone = tz

        let truncatedNow = Date(timeIntervalSince1970: floor(now.timeIntervalSince1970))
        let deltaDays = calendarDayDelta(from: generatedDate, to: truncatedNow, calendar: reportCalendar)

        var shifted = shiftValue(rootDict, deltaDays: deltaDays, reportCalendar: reportCalendar) as? [String: Any] ?? rootDict

        let nowStamp = formatStamp(truncatedNow)
        shifted["generated_at"] = nowStamp

        if var balances = shifted["provider_balances"] as? [[String: Any]] {
            for index in balances.indices {
                balances[index]["fetched_at"] = nowStamp
            }
            shifted["provider_balances"] = balances
        }

        if var windows = shifted["quota_windows"] as? [String: Any] {
            for (agent, rawWindow) in windows {
                guard var window = rawWindow as? [String: Any] else { continue }
                let weekReset = formatStamp(truncatedNow.addingTimeInterval(weeklyOffsets[agent] ?? defaultWeeklyOffset))
                let fiveReset = formatStamp(truncatedNow.addingTimeInterval(fiveHourOffsets[agent] ?? defaultFiveHourOffset))
                window["weekly_resets_at"] = weekReset
                if isNonZeroNumber(window["five_hour_window_hours"]) {
                    window["five_hour_resets_at"] = fiveReset
                }
                if var extras = window["extra_windows"] as? [[String: Any]] {
                    for index in extras.indices {
                        let isFiveHour = intValueIfNumber(extras[index]["window_hours"]) == 5
                        extras[index]["resets_at"] = isFiveHour ? fiveReset : weekReset
                        if let id = extras[index]["id"] as? String, let alias = extraIDAliases[id] {
                            extras[index]["id"] = alias
                        }
                    }
                    window["extra_windows"] = extras
                }
                windows[agent] = window
            }
            shifted["quota_windows"] = windows
        }

        if var subscriptions = shifted["subscriptions"] as? [String: Any] {
            let cycleStart = formatStamp(truncatedNow.addingTimeInterval(-18 * 86400))
            let cycleEnd = formatStamp(truncatedNow.addingTimeInterval(12 * 86400))
            for (agent, rawSub) in subscriptions {
                guard var sub = rawSub as? [String: Any] else { continue }
                sub["cycle_start"] = cycleStart
                sub["cycle_end"] = cycleEnd
                subscriptions[agent] = sub
            }
            shifted["subscriptions"] = subscriptions
        }

        guard JSONSerialization.isValidJSONObject(shifted) else {
            throw ShiftError.serializationFailed
        }
        return try JSONSerialization.data(withJSONObject: shifted, options: [.sortedKeys])
    }

    /// Recursively shifts every `YYYY-MM-DD` key/value and `YYYY-MM-DDTHH:MM:SSZ` value.
    private static func shiftValue(_ value: Any, deltaDays: Int, reportCalendar: Calendar) -> Any {
        if let dict = value as? [String: Any] {
            var out: [String: Any] = Dictionary(minimumCapacity: dict.count)
            for (key, val) in dict {
                let newKey = isDayString(key) ? shiftDay(key, deltaDays: deltaDays) : key
                out[newKey] = shiftValue(val, deltaDays: deltaDays, reportCalendar: reportCalendar)
            }
            return out
        }
        if let array = value as? [Any] {
            return array.map { shiftValue($0, deltaDays: deltaDays, reportCalendar: reportCalendar) }
        }
        if let str = value as? String {
            if isDayString(str) {
                return shiftDay(str, deltaDays: deltaDays)
            }
            if isStampString(str) {
                return shiftStamp(str, deltaDays: deltaDays, reportCalendar: reportCalendar)
            }
        }
        return value
    }

    /// Computes `(day(to) - day(from))` in `calendar`'s local time zone, immune to DST transitions.
    private static func calendarDayDelta(from start: Date, to end: Date, calendar: Calendar) -> Int {
        let sc = calendar.dateComponents([.year, .month, .day], from: start)
        let ec = calendar.dateComponents([.year, .month, .day], from: end)
        guard let sUTC = utcCalendar.date(from: DateComponents(year: sc.year, month: sc.month, day: sc.day)),
              let eUTC = utcCalendar.date(from: DateComponents(year: ec.year, month: ec.month, day: ec.day)) else {
            return 0
        }
        return utcCalendar.dateComponents([.day], from: sUTC, to: eUTC).day ?? 0
    }

    private static func shiftDay(_ string: String, deltaDays: Int) -> String {
        guard deltaDays != 0 else { return string }
        let bytes = Array(string.utf8)
        guard let y = parseDigits(bytes, 0, 4),
              let m = parseDigits(bytes, 5, 2),
              let d = parseDigits(bytes, 8, 2),
              (1...12).contains(m), (1...31).contains(d),
              let date = utcCalendar.date(from: DateComponents(year: y, month: m, day: d)) else {
            return string
        }
        let check = utcCalendar.dateComponents([.year, .month, .day], from: date)
        guard check.year == y, check.month == m, check.day == d,
              let shifted = utcCalendar.date(byAdding: .day, value: deltaDays, to: date) else {
            return string
        }
        let c = utcCalendar.dateComponents([.year, .month, .day], from: shifted)
        guard let sy = c.year, let sm = c.month, let sd = c.day else { return string }
        return String(format: "%04d-%02d-%02d", sy, sm, sd)
    }

    private static func shiftStamp(_ string: String, deltaDays: Int, reportCalendar: Calendar) -> String {
        guard deltaDays != 0 else { return string }
        guard let date = parseStamp(string),
              let shifted = reportCalendar.date(byAdding: .day, value: deltaDays, to: date) else {
            return string
        }
        return formatStamp(shifted)
    }

    private static func isDayString(_ string: String) -> Bool {
        let bytes = Array(string.utf8)
        guard bytes.count == 10, bytes[4] == 45, bytes[7] == 45 else { return false }
        return [0, 1, 2, 3, 5, 6, 8, 9].allSatisfy { isASCIIDigit(bytes[$0]) }
    }

    private static func isStampString(_ string: String) -> Bool {
        let bytes = Array(string.utf8)
        guard bytes.count == 20,
              bytes[4] == 45, bytes[7] == 45,
              bytes[10] == 84, bytes[13] == 58, bytes[16] == 58,
              bytes[19] == 90 else {
            return false
        }
        return [0, 1, 2, 3, 5, 6, 8, 9, 11, 12, 14, 15, 17, 18].allSatisfy { isASCIIDigit(bytes[$0]) }
    }

    private static func parseStamp(_ string: String) -> Date? {
        guard isStampString(string) else { return nil }
        let bytes = Array(string.utf8)
        guard let y = parseDigits(bytes, 0, 4),
              let m = parseDigits(bytes, 5, 2),
              let d = parseDigits(bytes, 8, 2),
              let hh = parseDigits(bytes, 11, 2),
              let mm = parseDigits(bytes, 14, 2),
              let ss = parseDigits(bytes, 17, 2),
              (1...12).contains(m), (1...31).contains(d),
              (0...23).contains(hh), (0...59).contains(mm), (0...59).contains(ss) else {
            return nil
        }
        let comps = DateComponents(year: y, month: m, day: d, hour: hh, minute: mm, second: ss)
        guard let date = utcCalendar.date(from: comps) else { return nil }
        let check = utcCalendar.dateComponents([.year, .month, .day, .hour, .minute, .second], from: date)
        guard check.year == y, check.month == m, check.day == d,
              check.hour == hh, check.minute == mm, check.second == ss else {
            return nil
        }
        return date
    }

    private static func formatStamp(_ date: Date) -> String {
        let c = utcCalendar.dateComponents([.year, .month, .day, .hour, .minute, .second], from: date)
        return String(
            format: "%04d-%02d-%02dT%02d:%02d:%02dZ",
            c.year ?? 0, c.month ?? 0, c.day ?? 0,
            c.hour ?? 0, c.minute ?? 0, c.second ?? 0
        )
    }

    private static func isASCIIDigit(_ byte: UInt8) -> Bool {
        byte >= 48 && byte <= 57
    }

    private static func parseDigits(_ bytes: [UInt8], _ offset: Int, _ length: Int) -> Int? {
        var value = 0
        for i in offset..<(offset + length) {
            let b = bytes[i]
            guard isASCIIDigit(b) else { return nil }
            value = value * 10 + Int(b - 48)
        }
        return value
    }

    private static func isNonZeroNumber(_ value: Any?) -> Bool {
        guard let number = value as? NSNumber, CFGetTypeID(number) != CFBooleanGetTypeID() else {
            return false
        }
        return number.doubleValue != 0
    }

    private static func intValueIfNumber(_ value: Any?) -> Int? {
        guard let number = value as? NSNumber, CFGetTypeID(number) != CFBooleanGetTypeID() else {
            return nil
        }
        return number.intValue
    }
}
