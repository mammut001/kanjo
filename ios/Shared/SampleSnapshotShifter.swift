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

    /// Days until each sample plan renews. Spread out, so the Subscriptions page shows a real list of dates.
    private static let renewalDays: [String: Int] = [
        "codex": 1,
        "grok": 5,
        "antigravity": 9,
        "claude": 12,
        "copilot": 17,
    ]

    /// Shared with the widgets, so a sample quota resets at the same time there and in the app.
    static func weeklyReset(for agent: String, now: Date) -> Date {
        now.addingTimeInterval(weeklyOffsets[agent] ?? defaultWeeklyOffset)
    }

    static func fiveHourReset(for agent: String, now: Date) -> Date {
        now.addingTimeInterval(fiveHourOffsets[agent] ?? defaultFiveHourOffset)
    }

    private static let extraIDAliases: [String: String] = [
        "antigravity-3p-weekly": "3p-weekly",
        "antigravity-3p-5h": "3p-5h",
    ]

    private static let utcCalendar: Calendar = {
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = TimeZone(secondsFromGMT: 0)!
        return cal
    }()

    static func shift(_ data: Data, now: Date, timeZone: TimeZone) throws -> Data {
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
        let sourceTZ = tzIdentifier.flatMap { $0.isEmpty ? nil : TimeZone(identifier: $0) }
            ?? TimeZone(secondsFromGMT: 0)!
        var sourceCalendar = Calendar(identifier: .gregorian)
        sourceCalendar.timeZone = sourceTZ

        var targetCalendar = Calendar(identifier: .gregorian)
        targetCalendar.timeZone = timeZone

        let truncatedNow = Date(timeIntervalSince1970: floor(now.timeIntervalSince1970))
        let deltaDays = calendarDayDelta(
            from: generatedDate, in: sourceCalendar,
            to: truncatedNow, in: targetCalendar
        )

        var shifted = shiftValue(
            rootDict,
            deltaDays: deltaDays,
            from: sourceCalendar,
            to: targetCalendar
        ) as? [String: Any] ?? rootDict

        shifted = clampFutureSessions(in: shifted, now: truncatedNow, calendar: targetCalendar)
        shifted["timezone"] = timeZone.identifier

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
                let weekReset = formatStamp(weeklyReset(for: agent, now: truncatedNow))
                let fiveReset = formatStamp(fiveHourReset(for: agent, now: truncatedNow))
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
            for (agent, rawSub) in subscriptions {
                guard var sub = rawSub as? [String: Any] else { continue }
                let cycleEnd = truncatedNow.addingTimeInterval(TimeInterval(renewalDays[agent] ?? 12) * 86400)
                sub["cycle_start"] = formatStamp(cycleEnd.addingTimeInterval(-30 * 86400))
                sub["cycle_end"] = formatStamp(cycleEnd)
                sub["anchor_day"] = targetCalendar.component(.day, from: cycleEnd)
                sub["cycle_source"] = "subscription_date"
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
    private static func shiftValue(
        _ value: Any,
        deltaDays: Int,
        from sourceCalendar: Calendar,
        to targetCalendar: Calendar
    ) -> Any {
        if let dict = value as? [String: Any] {
            var out: [String: Any] = Dictionary(minimumCapacity: dict.count)
            for (key, val) in dict {
                let newKey = isDayString(key) ? shiftDay(key, deltaDays: deltaDays) : key
                out[newKey] = shiftValue(val, deltaDays: deltaDays, from: sourceCalendar, to: targetCalendar)
            }
            return out
        }
        if let array = value as? [Any] {
            return array.map { shiftValue($0, deltaDays: deltaDays, from: sourceCalendar, to: targetCalendar) }
        }
        if let str = value as? String {
            if isDayString(str) {
                return shiftDay(str, deltaDays: deltaDays)
            }
            if isStampString(str) {
                return shiftStamp(str, deltaDays: deltaDays, from: sourceCalendar, to: targetCalendar)
            }
        }
        return value
    }

    /// Computes `(day(to in endCalendar) - day(from in startCalendar))`, immune to DST transitions.
    private static func calendarDayDelta(
        from start: Date, in startCalendar: Calendar,
        to end: Date, in endCalendar: Calendar
    ) -> Int {
        let sc = startCalendar.dateComponents([.year, .month, .day], from: start)
        let ec = endCalendar.dateComponents([.year, .month, .day], from: end)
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

    private static func shiftStamp(
        _ string: String,
        deltaDays: Int,
        from sourceCalendar: Calendar,
        to targetCalendar: Calendar
    ) -> String {
        if deltaDays == 0 && sourceCalendar.timeZone == targetCalendar.timeZone {
            return string
        }
        guard let date = parseStamp(string),
              let shifted = shiftWallClock(date, deltaDays: deltaDays, from: sourceCalendar, to: targetCalendar) else {
            return string
        }
        return formatStamp(shifted)
    }

    /// Reads `date`'s local wall-clock time in `sourceCalendar`, adds `deltaDays`, and writes
    /// the same wall-clock time in `targetCalendar`. Nonexistent DST spring-forward times
    /// advance to the next valid instant (the transition time).
    private static func shiftWallClock(
        _ date: Date,
        deltaDays: Int,
        from sourceCalendar: Calendar,
        to targetCalendar: Calendar
    ) -> Date? {
        let sc = sourceCalendar.dateComponents([.year, .month, .day, .hour, .minute, .second], from: date)
        guard let y = sc.year, let m = sc.month, let d = sc.day,
              let hh = sc.hour, let mm = sc.minute, let ss = sc.second,
              let sourceDay = utcCalendar.date(from: DateComponents(year: y, month: m, day: d)),
              let targetDay = utcCalendar.date(byAdding: .day, value: deltaDays, to: sourceDay) else {
            return nil
        }
        let tc = utcCalendar.dateComponents([.year, .month, .day], from: targetDay)
        guard let sy = tc.year, let sm = tc.month, let sd = tc.day else {
            return nil
        }
        let desired = DateComponents(year: sy, month: sm, day: sd, hour: hh, minute: mm, second: ss)
        if let candidate = targetCalendar.date(from: desired) {
            let roundTrip = targetCalendar.dateComponents([.year, .month, .day, .hour, .minute, .second], from: candidate)
            if roundTrip.year == sy && roundTrip.month == sm && roundTrip.day == sd
                && roundTrip.hour == hh && roundTrip.minute == mm && roundTrip.second == ss {
                return candidate
            }
        }
        guard let desiredUTC = utcCalendar.date(from: desired) else {
            return targetCalendar.date(from: desired)
        }
        let desiredKey = wallClockKey(year: sy, month: sm, day: sd, hour: hh, minute: mm, second: ss)
        let tz = targetCalendar.timeZone
        var cursor = desiredUTC.addingTimeInterval(-2 * 86400)
        for _ in 0..<8 {
            guard let transition = tz.nextDaylightSavingTimeTransition(after: cursor) else { break }
            let c = targetCalendar.dateComponents([.year, .month, .day, .hour, .minute, .second], from: transition)
            let key = wallClockKey(
                year: c.year ?? 0, month: c.month ?? 0, day: c.day ?? 0,
                hour: c.hour ?? 0, minute: c.minute ?? 0, second: c.second ?? 0
            )
            if key >= desiredKey {
                return transition
            }
            cursor = transition
        }
        return targetCalendar.date(from: desired)
    }

    private static func wallClockKey(year: Int, month: Int, day: Int, hour: Int, minute: Int, second: Int) -> Int64 {
        let d = Int64(year) * 10000 + Int64(month) * 100 + Int64(day)
        let t = Int64(hour) * 10000 + Int64(minute) * 100 + Int64(second)
        return d * 1_000_000 + t
    }

    private static func clampFutureSessions(in root: [String: Any], now: Date, calendar: Calendar) -> [String: Any] {
        var out = root
        if var projects = out["projects"] as? [[String: Any]] {
            for projectIndex in projects.indices {
                guard var sessions = projects[projectIndex]["sessions_detail"] as? [[String: Any]] else {
                    continue
                }
                for sessionIndex in sessions.indices {
                    sessions[sessionIndex] = clampSession(sessions[sessionIndex], now: now, calendar: calendar)
                }
                projects[projectIndex]["sessions_detail"] = sessions
            }
            out["projects"] = projects
        }
        if var buckets = out["buckets"] as? [String: Any] {
            for (name, rawBucket) in buckets {
                guard var bucket = rawBucket as? [String: Any],
                      var sessions = bucket["sessions_detail"] as? [[String: Any]] else {
                    continue
                }
                for sessionIndex in sessions.indices {
                    sessions[sessionIndex] = clampSession(sessions[sessionIndex], now: now, calendar: calendar)
                }
                bucket["sessions_detail"] = sessions
                buckets[name] = bucket
            }
            out["buckets"] = buckets
        }
        return out
    }

    private static func clampSession(_ session: [String: Any], now: Date, calendar: Calendar) -> [String: Any] {
        guard let startedStr = session["started"] as? String,
              let endedStr = session["ended"] as? String,
              let started = parseStamp(startedStr),
              let ended = parseStamp(endedStr),
              ended > now else {
            return session
        }
        let duration = max(0, ended.timeIntervalSince(started))
        let ownMidnight = calendar.startOfDay(for: started)
        let candidateStart = now.addingTimeInterval(-duration)
        let newStart: Date
        if ownMidnight < now {
            newStart = max(ownMidnight, min(candidateStart, now.addingTimeInterval(-1)))
        } else {
            newStart = min(started, now)
        }
        var updated = session
        updated["started"] = formatStamp(newStart)
        updated["ended"] = formatStamp(now)
        return updated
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
