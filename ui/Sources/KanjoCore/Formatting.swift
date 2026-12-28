import Foundation

public enum Fmt {
    /// 金额：0 < v < 0.01 显示 "<$0.01"，其余两位小数并带千分位。
    public static func money(_ v: Double, currency: String = "USD") -> String {
        guard v.isFinite else { return "—" }
        let symbol = currency.uppercased() == "USD" ? "$" : currency.uppercased() + " "
        if v > 0 && v < 0.01 { return "<\(symbol)0.01" }
        if v < 0 && v > -0.01 { return "-<\(symbol)0.01" }
        let f = NumberFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.numberStyle = .decimal
        f.usesGroupingSeparator = true
        f.groupingSeparator = ","
        f.groupingSize = 3
        f.minimumFractionDigits = 2
        f.maximumFractionDigits = 2
        f.roundingMode = .halfUp
        let body = f.string(from: NSNumber(value: abs(v))) ?? String(format: "%.2f", abs(v))
        return (v < 0 ? "-" : "") + symbol + body
    }

    /// 图表金额轴的刻度：整数不带小数，其余写到看得出差别为止（"$2.5"、"$0.25"、"$0.02"），不留末尾的 0。
    /// 每天只花几分钱时，固定一位小数会把几个刻度都写成 "$0.0"。
    public static func axisMoney(_ v: Double, currency: String = "USD") -> String {
        guard v.isFinite else { return "—" }
        let symbol = currency.uppercased() == "USD" ? "$" : currency.uppercased() + " "
        let magnitude = abs(v)
        var digits = 2
        if magnitude > 0, magnitude < 1 { digits = min(12, Int((-log10(magnitude)).rounded(.up)) + 1) }
        var body = String(format: "%.\(digits)f", locale: Locale(identifier: "en_US_POSIX"), v)
        while body.hasSuffix("0") { body.removeLast() }
        if body.hasSuffix(".") { body.removeLast() }
        return symbol + (body == "-0" ? "0" : body)
    }

    /// 账号余额：支持 USD (`$`)、CNY/RMB/JPY (`¥`)、EUR (`€`)、GBP (`£`) 等，保留两位小数并带千分位。
    public static func balance(_ v: Double, currency: String) -> String {
        guard v.isFinite else { return "—" }
        let code = currency.trimmingCharacters(in: .whitespacesAndNewlines).uppercased()
        let symbol: String
        switch code {
        case "USD": symbol = "$"
        case "CNY", "RMB", "JPY": symbol = "¥"
        case "EUR": symbol = "€"
        case "GBP": symbol = "£"
        default: symbol = code.isEmpty ? "" : "\(code) "
        }
        let f = NumberFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.numberStyle = .decimal
        f.usesGroupingSeparator = true
        f.groupingSeparator = ","
        f.groupingSize = 3
        f.minimumFractionDigits = 2
        f.maximumFractionDigits = 2
        f.roundingMode = .halfUp
        let body = f.string(from: NSNumber(value: abs(v))) ?? String(format: "%.2f", abs(v))
        return (v < 0 ? "-" : "") + symbol + body
    }

    /// 计数型额度数字（如 `0`、`300`、`1.5k`、`20k`、`1.2M`）。
    public static func quotaCount(_ v: Double) -> String {
        guard v.isFinite else { return "—" }
        let mag = abs(v)
        let sign = v < 0 ? "-" : ""
        if mag < 1000 {
            return sign + String(Int(mag.rounded()))
        }
        let units: [(Double, String)] = [(1e3, "k"), (1e6, "M"), (1e9, "B")]
        for (i, (base, suffix)) in units.enumerated() {
            let scaled = mag / base
            let rounded = (scaled * 10).rounded() / 10
            if rounded < 1000 || i == units.count - 1 {
                let raw = String(format: "%.1f", locale: Locale(identifier: "en_US_POSIX"), rounded)
                let body = raw.hasSuffix(".0") ? String(raw.dropLast(2)) : raw
                return sign + body + suffix
            }
        }
        return sign + String(Int(mag.rounded()))
    }

    /// 菜单栏金额：< 100 两位小数（如 `<$0.01`、`$12.34`）；100..<10,000 不带小数并带千分位（`$3,057`）；>= 10,000 紧凑 K/M 一位小数并去尾部 `.0`（`$12.3K`、`$10K`、`$1.2M`）。
    public static func menuBarMoney(_ v: Double, currency: String = "USD") -> String {
        guard v.isFinite else { return "—" }
        let mag = abs(v)
        let symbol = currency.uppercased() == "USD" ? "$" : currency.uppercased() + " "
        let sign = v < 0 ? "-" : ""

        if mag < 100 {
            return money(v, currency: currency)
        } else if mag.rounded() < 10_000 {
            let f = NumberFormatter()
            f.locale = Locale(identifier: "en_US_POSIX")
            f.numberStyle = .decimal
            f.usesGroupingSeparator = true
            f.groupingSeparator = ","
            f.groupingSize = 3
            f.minimumFractionDigits = 0
            f.maximumFractionDigits = 0
            f.roundingMode = .halfUp
            let body = f.string(from: NSNumber(value: mag.rounded())) ?? String(Int(mag.rounded()))
            return sign + symbol + body
        } else {
            let units: [(Double, String)] = [(1e3, "K"), (1e6, "M"), (1e9, "B"), (1e12, "T")]
            for (i, (base, suffix)) in units.enumerated() {
                let scaled = mag / base
                let rounded = (scaled * 10).rounded() / 10
                if rounded < 1000 || i == units.count - 1 {
                    let s = String(format: "%.1f", locale: Locale(identifier: "en_US_POSIX"), rounded)
                    let body = s.hasSuffix(".0") ? String(s.dropLast(2)) : s
                    return sign + symbol + body + suffix
                }
            }
            return sign + symbol + String(Int(mag))
        }
    }

    /// token：按语言本地化单位。
    /// en: k / M / B 缩写，一位小数（如 1.0k、12.3k、188.0M、23.5B）。
    /// zh-Hans: 万 / 亿 / 万亿 进位，<10,000 无分组纯数字；≥1000万/亿 无小数；其余一位小数去尾部 .0（如 9999、1.2万、101.1万、7514万、1.9亿、235亿、1235亿、1.2万亿）。
    /// fr: k / M / Md 缩写，逗号小数，单位前无空格，去尾部 ,0（如 12,3k、188M、23,5Md）。
    public static func tokens(_ n: Int) -> String {
        tokens(n, language: L10n.currentLanguage)
    }

    /// fr / de / es 的 token 缩写单位（逗号小数、单位前无空格）。其他语言返回 nil。
    /// fr: k / M / Md；de: k / Mio. / Mrd.；es: k / M / MM（MM = mil millones）。
    static func commaDecimalTokenUnits(_ language: String) -> ([(Double, String)], String)? {
        if language.hasPrefix("fr") { return ([(1e3, "k"), (1e6, "M"), (1e9, "Md")], "fr") }
        if language.hasPrefix("de") { return ([(1e3, "k"), (1e6, " Mio."), (1e9, " Mrd.")], "de") }
        if language.hasPrefix("es") { return ([(1e3, "k"), (1e6, "M"), (1e9, "MM")], "es") }
        return nil
    }

    public static func tokens(_ n: Int, language: String) -> String {
        let v = abs(Double(n))
        let sign = n < 0 ? "-" : ""

        if language.hasPrefix("zh") || language.hasPrefix("ja") {
            if v < 10_000 { return sign + String(Int(v)) }
            let units: [(Double, String)] = language.hasPrefix("ja")
                ? [(1e4, "万"), (1e8, "億"), (1e12, "兆")]
                : [(1e4, "万"), (1e8, "亿"), (1e12, "万亿")]
            for (i, (base, suffix)) in units.enumerated() {
                let scaled = v / base
                if scaled >= 1000 {
                    let rounded = scaled.rounded()
                    if rounded < 10_000 || i == units.count - 1 {
                        return sign + String(Int(rounded)) + suffix
                    }
                    continue
                } else {
                    let rounded = (scaled * 10).rounded() / 10
                    if rounded >= 1000 {
                        let roundedInt = scaled.rounded()
                        if roundedInt < 10_000 || i == units.count - 1 {
                            return sign + String(Int(roundedInt)) + suffix
                        }
                        continue
                    }
                    if rounded < 10_000 || i == units.count - 1 {
                        let s = String(format: "%.1f", locale: Locale(identifier: "en_US_POSIX"), rounded)
                        let body = s.hasSuffix(".0") ? String(s.dropLast(2)) : s
                        return sign + body + suffix
                    }
                }
            }
            return sign + String(Int(v))
        } else if let (commaUnits, _) = commaDecimalTokenUnits(language) {
            if v < 1000 { return sign + String(Int(v)) }
            let units = commaUnits
            for (i, (base, suffix)) in units.enumerated() {
                let scaled = v / base
                let rounded = (scaled * 10).rounded() / 10
                if rounded < 1000 || i == units.count - 1 {
                    let s = String(format: "%.1f", locale: Locale(identifier: "en_US_POSIX"), rounded)
                    let withComma = s.replacingOccurrences(of: ".", with: ",")
                    let body = withComma.hasSuffix(",0") ? String(withComma.dropLast(2)) : withComma
                    return sign + body + suffix
                }
            }
            return sign + String(Int(v))
        } else {
            if v < 1000 { return sign + String(Int(v)) }
            let units: [(Double, String)] = [(1e3, "k"), (1e6, "M"), (1e9, "B")]
            for (i, (base, suffix)) in units.enumerated() {
                let scaled = v / base
                let rounded = (scaled * 10).rounded() / 10
                if rounded < 1000 || i == units.count - 1 {
                    return sign + String(format: "%.1f", locale: Locale(identifier: "en_US_POSIX"), rounded) + suffix
                }
            }
            return sign + String(Int(v))
        }
    }

    /// 菜单栏专用紧凑 Token 格式化：保留各语言本地化单位，但在数量 >= 100 时省略小数、整数部分去除尾部 `.0` / `,0`，
    /// 以减少菜单栏占用宽度（如 `124.4万` → `124万`，`1.0k` → `1k`，`188.0M` → `188M`）。
    public static func menuBarTokens(_ n: Int) -> String {
        menuBarTokens(n, language: L10n.currentLanguage)
    }

    public static func menuBarTokens(_ n: Int, language: String) -> String {
        if language.hasPrefix("zh") || language.hasPrefix("ja") {
            return compactMenuBarTokens(
                n,
                threshold: 10_000,
                stepLimit: 10_000,
                units: language.hasPrefix("ja")
                    ? [(1e4, "万"), (1e8, "億"), (1e12, "兆")]
                    : [(1e4, "万"), (1e8, "亿"), (1e12, "万亿")],
                decimalSeparator: "."
            )
        } else if let (units, _) = commaDecimalTokenUnits(language) {
            return compactMenuBarTokens(
                n,
                threshold: 1000,
                stepLimit: 1000,
                units: units,
                decimalSeparator: ","
            )
        } else {
            return compactMenuBarTokens(
                n,
                threshold: 1000,
                stepLimit: 1000,
                units: [(1e3, "k"), (1e6, "M"), (1e9, "B")],
                decimalSeparator: "."
            )
        }
    }

    private static func compactMenuBarTokens(
        _ n: Int,
        threshold: Double,
        stepLimit: Double,
        units: [(Double, String)],
        decimalSeparator: String
    ) -> String {
        let v = abs(Double(n))
        let sign = n < 0 ? "-" : ""
        if v < threshold { return sign + String(Int(v)) }

        for (i, (base, suffix)) in units.enumerated() {
            let scaled = v / base
            let oneDecimal = (scaled * 10).rounded() / 10
            if scaled >= 100 || oneDecimal >= 100 {
                let roundedInt = scaled.rounded()
                if roundedInt < stepLimit || i == units.count - 1 {
                    return sign + String(Int(roundedInt)) + suffix
                }
                continue
            }
            if oneDecimal < stepLimit || i == units.count - 1 {
                let raw = String(format: "%.1f", locale: Locale(identifier: "en_US_POSIX"), oneDecimal)
                let localized = decimalSeparator == "." ? raw : raw.replacingOccurrences(of: ".", with: decimalSeparator)
                let body = localized.hasSuffix("\(decimalSeparator)0") ? String(localized.dropLast(2)) : localized
                return sign + body + suffix
            }
        }
        return sign + String(Int(v))
    }

    /// credits：按 credits 计费的 agent 消耗的点数。带千分位，最多两位小数（去尾零）；0 < |v| < 0.01 显示「<0.01」。
    public static func credits(_ v: Double) -> String {
        let mag = abs(v)
        if mag > 0 && mag < 0.01 { return (v < 0 ? "-" : "") + "<0.01" }
        let f = NumberFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.numberStyle = .decimal
        f.usesGroupingSeparator = true
        f.groupingSeparator = ","
        f.groupingSize = 3
        f.minimumFractionDigits = 0
        f.maximumFractionDigits = 2
        f.roundingMode = .halfUp
        let body = f.string(from: NSNumber(value: mag)) ?? String(format: "%.2f", mag)
        return (v < 0 ? "-" : "") + body
    }

    /// 统一金额与 token 格式化："$12.34 · 1.2亿 token"。
    public static func costAndTokens(cost: Double, tokens: Int, currency: String = "USD", language: String? = nil) -> String {
        let lang = language ?? L10n.currentLanguage
        let c = money(cost, currency: currency)
        let t = L10n.tr("overview.tokens_count", language: lang, Fmt.tokens(tokens, language: lang))
        return "\(c) · \(t)"
    }

    /// 月费：`$100/mo`。整数美元不带小数；价格未知时为「—」。
    public static func perMonth(_ v: Double?, currency: String = "USD") -> String {
        guard let v, v.isFinite else { return "—" }
        let suffix = L10n.tr("fmt.per_month_suffix")
        if currency.uppercased() == "USD", v == v.rounded(), abs(v) < 1e12 {
            return "$\(Int(v.rounded()))" + suffix
        }
        return money(v, currency: currency) + suffix
    }

    /// 字节：1000 进位，B / KB / MB / GB / TB。一位小数，去掉末尾的 `.0`（`1.1 GB`、`626 MB`）。
    public static func bytes(_ n: Int) -> String {
        let sign = n < 0 ? "-" : ""
        let v = Double(abs(n))
        if v < 1000 { return sign + String(Int(v.rounded(.towardZero))) + " B" }
        let units: [(Double, String)] = [(1e3, "KB"), (1e6, "MB"), (1e9, "GB"), (1e12, "TB"), (1e15, "PB")]
        for (i, (base, suffix)) in units.enumerated() {
            let scaled = v / base
            let rounded = (scaled * 10).rounded() / 10
            if rounded < 1000 || i == units.count - 1 {
                let body = rounded == rounded.rounded()
                    ? String(Int(rounded))
                    : String(format: "%.1f", locale: Locale(identifier: "en_US_POSIX"), rounded)
                return sign + body + " " + suffix
            }
        }
        return sign + String(Int(v)) + " B"
    }

    /// 用量 ÷ 月费，一位小数：`15.7×`。算不出来（月费为空或不是正数）时为「—」。
    public static func multiple(_ m: Double?) -> String {
        guard let m, m.isFinite else { return "—" }
        return String(format: "%.1f", locale: Locale(identifier: "en_US_POSIX"), m) + "×"
    }

    public static func percent(_ share: Double) -> String {
        guard share.isFinite else { return "—" }
        let p = share * 100
        if p >= 99.95 { return "100%" }
        if p < 1 { return String(format: "%.1f%%", p) }
        return String(format: "%.0f%%", p)
    }

    /// 账期时间戳按报告时区显示；倒计时按自然日计算，跨夏令时也不会少一天。
    public static func cycleDates(_ sub: Subscription, timezone: TimeZone) -> String {
        guard let start = ReportDates.parseTimestamp(sub.cycleStart),
              let end = ReportDates.parseTimestamp(sub.cycleEnd) else { return L10n.tr("fmt.cycle_dates_unavailable") }
        let f = DateFormatter()
        f.locale = Locale(identifier: L10n.currentLanguage)
        f.calendar = Calendar(identifier: .gregorian)
        f.timeZone = timezone
        f.setLocalizedDateFormatFromTemplate("MMMd")
        return "\(f.string(from: start)) – \(f.string(from: end))"
    }

    public static func renewal(_ cycleEnd: String, timezone: TimeZone, now: Date = Date()) -> String {
        guard let end = ReportDates.parseTimestamp(cycleEnd) else { return L10n.tr("fmt.renewal_date_unavailable") }
        let cal = RangeEngine.calendar(timezone: timezone)
        let days = cal.dateComponents([.day], from: cal.startOfDay(for: now), to: cal.startOfDay(for: end)).day ?? 0
        switch days {
        case ..<0: return L10n.tr("fmt.renewal_date_passed")
        case 0: return L10n.tr("fmt.renews_today")
        case 1: return L10n.tr("fmt.renews_tomorrow")
        default: return L10n.tr("fmt.renews_in_days", days)
        }
    }

    public static func cycleCaption(_ sub: Subscription, timezone: TimeZone, now: Date = Date()) -> String {
        if SubscriptionValue.needsRenewalDay(sub) {
            return L10n.tr("fmt.cycle_needs_renewal_day")
        }
        return cycleDates(sub, timezone: timezone) + " · " + renewal(sub.cycleEnd, timezone: timezone, now: now)
    }

    public static func cycleRangeCaption(_ sub: Subscription, timezone: TimeZone, language: String? = nil) -> String {
        let lang = language ?? L10n.currentLanguage
        if SubscriptionValue.needsRenewalDay(sub) {
            return L10n.tr("fmt.cycle_range_needs_renewal_day", language: lang, sub.planLabel)
        }
        guard let start = ReportDates.parseTimestamp(sub.cycleStart) else { return sub.planLabel }
        let f = DateFormatter()
        f.locale = Locale(identifier: lang)
        f.calendar = Calendar(identifier: .gregorian)
        f.timeZone = timezone
        f.setLocalizedDateFormatFromTemplate("MMMd")
        return L10n.tr("fmt.cycle_range_since", language: lang, sub.planLabel, f.string(from: start))
    }

    private static let shortDay: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "MMM d, yyyy"
        return f
    }()
    private static let dateTime: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "yyyy-MM-dd HH:mm"
        return f
    }()
    private static let time: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "HH:mm:ss"
        return f
    }()

    /// 相对时间（"5 minutes ago"），跟随应用语言而不是系统语言。
    public static func relative(_ date: Date, now: Date = Date(), language: String? = nil) -> String {
        let formatter = RelativeDateTimeFormatter()
        formatter.locale = Locale(identifier: language ?? L10n.currentLanguage)
        formatter.unitsStyle = .full
        return formatter.localizedString(for: date, relativeTo: now)
    }

    /// "2026-10-22" → "Oct 22, 2026"；nil 或无法解析时原样/占位。
    public static func day(_ s: String?, language: String? = nil) -> String {
        guard let s else { return "—" }
        guard let d = ReportDates.parseDay(s) else { return s }
        let f = DateFormatter()
        f.locale = Locale(identifier: language ?? L10n.currentLanguage)
        f.calendar = Calendar(identifier: .gregorian)
        f.setLocalizedDateFormatFromTemplate("yMMMd")
        return f.string(from: d)
    }

    /// ISO 时间戳 → 本地 "yyyy-MM-dd HH:mm"。
    public static func timestamp(_ s: String) -> String {
        guard let d = ReportDates.parseTimestamp(s) else { return s }
        return dateTime.string(from: d)
    }

    /// ISO 时间戳 → 本地简短日期时间（短日期 + 短时间）。
    public static func shortDateTime(_ s: String, timezone: TimeZone? = nil, language: String? = nil) -> String {
        guard let d = ReportDates.parseTimestamp(s) else { return s }
        let f = DateFormatter()
        f.locale = Locale(identifier: language ?? L10n.currentLanguage)
        f.calendar = Calendar(identifier: .gregorian)
        if let timezone { f.timeZone = timezone }
        f.dateStyle = .short
        f.timeStyle = .short
        return f.string(from: d)
    }

    public static func clock(_ d: Date) -> String { time.string(from: d) }
}

/// 菜单栏文本生成器：纯逻辑，方便测试。
public enum MenuBarText {
    /// 菜单栏文本（金额）：金额优先，开启 `showRange` 且为固定窗口时显示后缀（如 `$3,057 · 30d`）；其他情况无后缀。
    public static func make(cost: Double, currency: String = "USD", range: TimeRange, showRange: Bool = true) -> String {
        let amount = Fmt.menuBarMoney(cost, currency: currency)
        guard showRange, let suffix = range.menuBarSuffix, !suffix.isEmpty else {
            return amount
        }
        return "\(amount) · \(suffix)"
    }

    /// 菜单栏文本（Token）：使用紧凑 `Fmt.menuBarTokens`，可选带 `tok` 单位与时间范围后缀。
    public static func make(
        tokens: Int,
        range: TimeRange,
        language: String? = nil,
        includeUnit: Bool = true,
        showRange: Bool = true
    ) -> String {
        let number = language.map { Fmt.menuBarTokens(tokens, language: $0) } ?? Fmt.menuBarTokens(tokens)
        let formatted = includeUnit ? "\(number) tok" : number
        guard showRange, let suffix = range.menuBarSuffix, !suffix.isEmpty else {
            return formatted
        }
        return "\(formatted) · \(suffix)"
    }

    /// 统一入口，支持按模式格式化。
    public static func make(
        mode: MenuBarMode,
        cost: Double,
        tokens: Int,
        currency: String = "USD",
        range: TimeRange,
        language: String? = nil,
        includeTokenUnit: Bool = true,
        showRange: Bool = true
    ) -> String {
        switch mode {
        case .cost:
            return make(cost: cost, currency: currency, range: range, showRange: showRange)
        case .tokens:
            return make(tokens: tokens, range: range, language: language, includeUnit: includeTokenUnit, showRange: showRange)
        }
    }
}
