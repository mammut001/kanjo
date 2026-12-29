using System.Globalization;
using System.Text;

namespace Kanjo.Core;

/// <summary>金额 / token / 字节等格式化。逐条对应 Mac 版 `Fmt`。</summary>
public static class Fmt
{
    private static readonly CultureInfo Posix = CultureInfo.InvariantCulture;

    private static string Symbol(string currency) =>
        currency.ToUpperInvariant() == "USD" ? "$" : currency.ToUpperInvariant() + " ";

    /// <summary>金额：0 &lt; v &lt; 0.01 显示 "&lt;$0.01"，其余两位小数并带千分位。</summary>
    public static string Money(double v, string currency = "USD")
    {
        var symbol = Symbol(currency);
        if (v > 0 && v < 0.01) return $"<{symbol}0.01";
        if (v < 0 && v > -0.01) return $"-<{symbol}0.01";
        var body = Math.Round(Math.Abs(v), 2, MidpointRounding.AwayFromZero)
            .ToString("#,##0.00", Posix);
        return (v < 0 ? "-" : "") + symbol + body;
    }

    /// <summary>
    /// 图表金额轴的刻度：整数不带小数，其余写到看得出差别为止（"$2.5"、"$0.25"、"$0.02"），不留末尾的 0。
    /// 每天只花几分钱时，固定一位小数会把几个刻度都写成 "$0.0"。
    /// </summary>
    public static string AxisMoney(double v, string currency = "USD")
    {
        if (!double.IsFinite(v)) return "—";
        var magnitude = Math.Abs(v);
        var digits = magnitude is > 0 and < 1
            ? Math.Min(12, (int)Math.Ceiling(-Math.Log10(magnitude)) + 1)
            : 2;
        var body = v.ToString("F" + digits.ToString(Posix), Posix).TrimEnd('0').TrimEnd('.');
        return Symbol(currency) + (body is "-0" or "-" or "" ? "0" : body);
    }

    /// <summary>
    /// 菜单栏 / 托盘金额：&lt; 100 两位小数；100..&lt;10,000 不带小数并带千分位；&gt;= 10,000 紧凑 K/M 一位小数并去尾部 .0。
    /// </summary>
    public static string MenuBarMoney(double v, string currency = "USD")
    {
        var mag = Math.Abs(v);
        var symbol = Symbol(currency);
        var sign = v < 0 ? "-" : "";

        if (mag < 100)
        {
            return Money(v, currency);
        }
        if (Math.Round(mag, MidpointRounding.AwayFromZero) < 10_000)
        {
            var body = Math.Round(mag, MidpointRounding.AwayFromZero).ToString("#,##0", Posix);
            return sign + symbol + body;
        }

        (double Base, string Suffix)[] units = [(1e3, "K"), (1e6, "M"), (1e9, "B"), (1e12, "T")];
        for (var i = 0; i < units.Length; i++)
        {
            var (b, suffix) = units[i];
            var scaled = mag / b;
            var rounded = Math.Round(scaled * 10, MidpointRounding.AwayFromZero) / 10;
            if (rounded < 1000 || i == units.Length - 1)
            {
                var s = rounded.ToString("0.0", Posix);
                var body = s.EndsWith(".0", StringComparison.Ordinal) ? s[..^2] : s;
                return sign + symbol + body + suffix;
            }
        }
        return sign + symbol + ((long)mag).ToString(Posix);
    }

    /// <summary>token：按语言本地化单位（与 Swift Fmt.tokens 一致）。
    /// en/hi: k/M/B；zh-Hans: 万/亿/万亿；ja: 万/億/兆；fr: k/M/Md；de: k/ Mio./ Mrd.；es: k/M/MM（fr/de/es 逗号小数）。</summary>
    public static string Tokens(long n) => Tokens(n, L10n.CurrentLanguage);

    /// <summary>fr / de / es 的 token 缩写单位（逗号小数、单位前无空格；de 的 Mio./Mrd. 自带前导空格）。其他语言返回 null。</summary>
    private static (double Base, string Suffix)[]? CommaDecimalTokenUnits(string language)
    {
        if (language.StartsWith("fr", StringComparison.Ordinal)) return [(1e3, "k"), (1e6, "M"), (1e9, "Md")];
        if (language.StartsWith("de", StringComparison.Ordinal)) return [(1e3, "k"), (1e6, " Mio."), (1e9, " Mrd.")];
        if (language.StartsWith("es", StringComparison.Ordinal)) return [(1e3, "k"), (1e6, "M"), (1e9, "MM")];
        return null;
    }

    public static string Tokens(long n, string language)
    {
        var v = Math.Abs((double)n);
        var sign = n < 0 ? "-" : "";

        if (language.StartsWith("zh", StringComparison.Ordinal) || language.StartsWith("ja", StringComparison.Ordinal))
        {
            if (v < 10_000) return sign + ((long)v).ToString(Posix);
            (double Base, string Suffix)[] units = language.StartsWith("ja", StringComparison.Ordinal)
                ? [(1e4, "万"), (1e8, "億"), (1e12, "兆")]
                : [(1e4, "万"), (1e8, "亿"), (1e12, "万亿")];
            for (var i = 0; i < units.Length; i++)
            {
                var (b, suffix) = units[i];
                var scaled = v / b;
                if (scaled >= 1000)
                {
                    var rounded = Math.Round(scaled, MidpointRounding.AwayFromZero);
                    if (rounded < 10_000 || i == units.Length - 1)
                    {
                        return sign + ((long)rounded).ToString(Posix) + suffix;
                    }
                    continue;
                }
                else
                {
                    var rounded = Math.Round(scaled * 10, MidpointRounding.AwayFromZero) / 10;
                    if (rounded >= 1000)
                    {
                        var roundedInt = Math.Round(scaled, MidpointRounding.AwayFromZero);
                        if (roundedInt < 10_000 || i == units.Length - 1)
                        {
                            return sign + ((long)roundedInt).ToString(Posix) + suffix;
                        }
                        continue;
                    }
                    if (rounded < 10_000 || i == units.Length - 1)
                    {
                        var s = rounded.ToString("0.0", Posix);
                        var body = s.EndsWith(".0", StringComparison.Ordinal) ? s[..^2] : s;
                        return sign + body + suffix;
                    }
                }
            }
            return sign + ((long)v).ToString(Posix);
        }

        if (CommaDecimalTokenUnits(language) is { } commaUnits)
        {
            if (v < 1000) return sign + ((long)v).ToString(Posix);
            for (var i = 0; i < commaUnits.Length; i++)
            {
                var (b, suffix) = commaUnits[i];
                var scaled = v / b;
                var rounded = Math.Round(scaled * 10, MidpointRounding.AwayFromZero) / 10;
                if (rounded < 1000 || i == commaUnits.Length - 1)
                {
                    var s = rounded.ToString("0.0", Posix).Replace('.', ',');
                    var body = s.EndsWith(",0", StringComparison.Ordinal) ? s[..^2] : s;
                    return sign + body + suffix;
                }
            }
            return sign + ((long)v).ToString(Posix);
        }

        {
            if (v < 1000) return sign + ((long)v).ToString(Posix);
            (double Base, string Suffix)[] units = [(1e3, "k"), (1e6, "M"), (1e9, "B")];
            for (var i = 0; i < units.Length; i++)
            {
                var (b, suffix) = units[i];
                var scaled = v / b;
                var rounded = Math.Round(scaled * 10, MidpointRounding.AwayFromZero) / 10;
                if (rounded < 1000 || i == units.Length - 1)
                {
                    return sign + rounded.ToString("0.0", Posix) + suffix;
                }
            }
            return sign + ((long)v).ToString(Posix);
        }
    }

    /// <summary>托盘 / 菜单栏专用紧凑 token：与 Swift Fmt.menuBarTokens 一致（≥100 时省小数）。</summary>
    public static string MenuBarTokens(long n) => MenuBarTokens(n, L10n.CurrentLanguage);

    public static string MenuBarTokens(long n, string language)
    {
        if (language.StartsWith("zh", StringComparison.Ordinal) || language.StartsWith("ja", StringComparison.Ordinal))
        {
            (double Base, string Suffix)[] units = language.StartsWith("ja", StringComparison.Ordinal)
                ? [(1e4, "万"), (1e8, "億"), (1e12, "兆")]
                : [(1e4, "万"), (1e8, "亿"), (1e12, "万亿")];
            return CompactMenuBarTokens(n, 10_000, 10_000, units, ".");
        }
        if (CommaDecimalTokenUnits(language) is { } commaUnits)
        {
            return CompactMenuBarTokens(n, 1000, 1000, commaUnits, ",");
        }
        return CompactMenuBarTokens(n, 1000, 1000, [(1e3, "k"), (1e6, "M"), (1e9, "B")], ".");
    }

    private static string CompactMenuBarTokens(long n, double threshold, double stepLimit,
        (double Base, string Suffix)[] units, string decimalSeparator)
    {
        var v = Math.Abs((double)n);
        var sign = n < 0 ? "-" : "";
        if (v < threshold) return sign + ((long)v).ToString(Posix);

        for (var i = 0; i < units.Length; i++)
        {
            var (b, suffix) = units[i];
            var scaled = v / b;
            var oneDecimal = Math.Round(scaled * 10, MidpointRounding.AwayFromZero) / 10;
            if (scaled >= 100 || oneDecimal >= 100)
            {
                var roundedInt = Math.Round(scaled, MidpointRounding.AwayFromZero);
                if (roundedInt < stepLimit || i == units.Length - 1)
                {
                    return sign + ((long)roundedInt).ToString(Posix) + suffix;
                }
                continue;
            }
            if (oneDecimal < stepLimit || i == units.Length - 1)
            {
                var raw = oneDecimal.ToString("0.0", Posix);
                var localized = decimalSeparator == "." ? raw : raw.Replace('.', decimalSeparator[0]);
                var body = localized.EndsWith(decimalSeparator + "0", StringComparison.Ordinal)
                    ? localized[..^2]
                    : localized;
                return sign + body + suffix;
            }
        }
        return sign + ((long)v).ToString(Posix);
    }

    /// <summary>credits：按 credits 计费的 agent 消耗的点数。带千分位，最多两位小数（去尾零）；0 &lt; |v| &lt; 0.01 显示「&lt;0.01」。</summary>
    public static string Credits(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return "—";
        var mag = Math.Abs(v);
        if (mag > 0 && mag < 0.01) return (v < 0 ? "-" : "") + "<0.01";
        var rounded = Math.Round(mag, 2, MidpointRounding.AwayFromZero);
        var body = rounded.ToString("#,##0.##", Posix);
        return (v < 0 ? "-" : "") + body;
    }

    /// <summary>统一金额与 token 格式化："$12.34 · 1.2亿 token"。</summary>
    public static string CostAndTokens(double cost, long tokens, string currency = "USD", string? language = null)
    {
        var lang = language ?? L10n.CurrentLanguage;
        var c = Money(cost, currency);
        var t = L10n.TrL(lang, "overview.tokens_count", Tokens(tokens, lang));
        return $"{c} · {t}";
    }

    /// <summary>月费：`$100/mo`。整数美元不带小数；价格未知时为「—」。</summary>
    public static string PerMonth(double? v, string currency = "USD")
    {
        if (v is not { } value || double.IsNaN(value) || double.IsInfinity(value)) return "—";
        var suffix = L10n.Tr("fmt.per_month_suffix");
        if (currency.ToUpperInvariant() == "USD" && value == Math.Round(value) && Math.Abs(value) < 1e12)
        {
            return "$" + ((long)Math.Round(value)).ToString(Posix) + suffix;
        }
        return Money(value, currency) + suffix;
    }

    /// <summary>字节：1000 进位，B / KB / MB / GB / TB。一位小数，去掉末尾的 `.0`。</summary>
    public static string Bytes(long n)
    {
        var sign = n < 0 ? "-" : "";
        var v = (double)Math.Abs(n);
        if (v < 1000) return sign + ((long)Math.Truncate(v)).ToString(Posix) + " B";
        (double Base, string Suffix)[] units = [(1e3, "KB"), (1e6, "MB"), (1e9, "GB"), (1e12, "TB"), (1e15, "PB")];
        for (var i = 0; i < units.Length; i++)
        {
            var (b, suffix) = units[i];
            var scaled = v / b;
            var rounded = Math.Round(scaled * 10, MidpointRounding.AwayFromZero) / 10;
            if (rounded < 1000 || i == units.Length - 1)
            {
                var body = rounded == Math.Round(rounded, MidpointRounding.AwayFromZero)
                    ? ((long)rounded).ToString(Posix)
                    : rounded.ToString("0.0", Posix);
                return sign + body + " " + suffix;
            }
        }
        return sign + ((long)v).ToString(Posix) + " B";
    }

    /// <summary>用量 ÷ 月费，一位小数：`15.7×`。算不出来时为「—」。</summary>
    public static string Multiple(double? m)
    {
        if (m is not { } value || double.IsNaN(value) || double.IsInfinity(value)) return "—";
        return value.ToString("0.0", Posix) + "×";
    }

    public static string Percent(double share)
    {
        var p = share * 100;
        if (p >= 99.95) return "100%";
        if (p < 1) return p.ToString("0.0", Posix) + "%";
        return Math.Round(p, MidpointRounding.AwayFromZero).ToString("0", Posix) + "%";
    }

    /// <summary>账期时间戳按报告时区显示；倒计时按自然日计算，跨夏令时也不会少一天。</summary>
    public static string CycleDates(Subscription sub, TimeZoneInfo timezone) =>
        CycleDates(sub, timezone, L10n.CurrentLanguage);

    public static string CycleDates(Subscription sub, TimeZoneInfo timezone, string? language)
    {
        var start = ReportDates.ParseTimestamp(sub.CycleStart);
        var end = ReportDates.ParseTimestamp(sub.CycleEnd);
        if (start is null || end is null) return L10n.Tr("fmt.cycle_dates_unavailable");
        var lang = language ?? L10n.CurrentLanguage;
        var f = MonthDayFormatter(timezone, lang);
        return $"{f(start.Value)} – {f(end.Value)}";
    }

    public static string Renewal(string cycleEnd, TimeZoneInfo timezone, DateTimeOffset? now = null)
    {
        var end = ReportDates.ParseTimestamp(cycleEnd);
        if (end is null) return L10n.Tr("fmt.renewal_date_unavailable");
        var cal = Time.Zone(timezone);
        var n = now ?? DateTimeOffset.UtcNow;
        var days = Time.DaysBetween(cal, n, end.Value);
        return days switch
        {
            < 0 => L10n.Tr("fmt.renewal_date_passed"),
            0 => L10n.Tr("fmt.renews_today"),
            1 => L10n.Tr("fmt.renews_tomorrow"),
            _ => L10n.Tr("fmt.renews_in_days", days),
        };
    }

    public static string CycleCaption(Subscription sub, TimeZoneInfo timezone, DateTimeOffset? now = null)
    {
        if (SubscriptionValue.NeedsRenewalDay(sub)) return L10n.Tr("fmt.cycle_needs_renewal_day");
        return CycleDates(sub, timezone) + " · " + Renewal(sub.CycleEnd, timezone, now);
    }

    public static string CycleRangeCaption(Subscription sub, TimeZoneInfo timezone, string? language = null)
    {
        var lang = language ?? L10n.CurrentLanguage;
        if (SubscriptionValue.NeedsRenewalDay(sub))
        {
            return L10n.TrL(lang, "fmt.cycle_range_needs_renewal_day", sub.PlanLabel);
        }
        var start = ReportDates.ParseTimestamp(sub.CycleStart);
        if (start is null) return sub.PlanLabel;
        var f = MonthDayFormatter(timezone, lang);
        return L10n.TrL(lang, "fmt.cycle_range_since", sub.PlanLabel, f(start.Value));
    }

    /// <summary>"2026-10-22" → "Oct 22, 2026"；nil 或无法解析时原样/占位。</summary>
    public static string Day(string? s, string? language = null)
    {
        if (s is null) return "—";
        var d = ReportDates.ParseDay(s);
        if (d is null) return s;
        var lang = language ?? L10n.CurrentLanguage;
        var f = DayFormatter(lang);
        return f(d.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local));
    }

    /// <summary>ISO 时间戳 → 本地 "yyyy-MM-dd HH:mm"。</summary>
    public static string Timestamp(string s)
    {
        var d = ReportDates.ParseTimestamp(s);
        return d is null ? s : d.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Posix);
    }

    public static string Clock(DateTimeOffset d) => d.ToLocalTime().ToString("HH:mm:ss", Posix);

    /// <summary>
    /// ISO 时间戳 → 短日期 + 短时间（Swift <c>shortDateTime</c>，不传时区时用本机时区）。
    /// 格式按语言写死，和 macOS 的 <c>.short</c> 样式一致，不随系统 ICU 版本变。解析不了时原样返回。
    /// </summary>
    public static string ShortDateTime(string s, TimeZoneInfo? timezone = null, string? language = null)
    {
        if (ReportDates.ParseTimestamp(s) is not { } d) return s;
        var lang = language ?? L10n.CurrentLanguage;
        var local = TimeZoneInfo.ConvertTime(d, timezone ?? TimeZoneInfo.Local).DateTime;
        var date = lang.StartsWith("zh", StringComparison.Ordinal) ? "yyyy/M/d"
            : lang.StartsWith("ja", StringComparison.Ordinal) ? "yyyy/MM/dd"
            : lang.StartsWith("de", StringComparison.Ordinal) ? "dd.MM.yy,"
            : lang.StartsWith("fr", StringComparison.Ordinal) ? "dd/MM/yyyy"
            : lang.StartsWith("es", StringComparison.Ordinal) || lang.StartsWith("hi", StringComparison.Ordinal) ? "d/M/yy,"
            : "M/d/yy,";
        var culture = CultureFor(lang);
        // 分隔符写进单引号：不让文化的日期分隔符替换掉。
        var pattern = date.Replace("/", "'/'", StringComparison.Ordinal);
        return $"{local.ToString(pattern, culture)} {TimeOfDay(local, lang)}";
    }

    /// <summary>
    /// 中等日期 + 短时间（Swift 的 <c>dateStyle = .medium, timeStyle = .short</c>）：
    /// `Dec 19, 2026 at 4:19 PM` / `2026年12月19日 16:19` / `19.12.2026, 16:19`。
    /// </summary>
    public static string MediumDateShortTime(DateTimeOffset date, TimeZoneInfo? timezone = null,
        string? language = null)
    {
        var lang = language ?? L10n.CurrentLanguage;
        var local = TimeZoneInfo.ConvertTime(date, timezone ?? TimeZoneInfo.Local).DateTime;
        var pattern = lang.StartsWith("zh", StringComparison.Ordinal) ? "yyyy年M月d日 HH':'mm"
            : lang.StartsWith("ja", StringComparison.Ordinal) ? "yyyy'/'MM'/'dd H':'mm"
            : lang.StartsWith("de", StringComparison.Ordinal) ? "dd'.'MM'.'yyyy', 'HH':'mm"
            : lang.StartsWith("fr", StringComparison.Ordinal) ? "d MMM yyyy 'à' HH':'mm"
            : lang.StartsWith("es", StringComparison.Ordinal) ? "d MMM yyyy', 'H':'mm"
            : lang.StartsWith("hi", StringComparison.Ordinal) ? "d MMM yyyy', 'h':'mm tt"
            : "MMM d, yyyy 'at' h':'mm tt";
        return local.ToString(pattern, CultureFor(lang));
    }

    /// <summary>
    /// 数字的「月日 时:分」（Swift 的 <c>MdHHmm</c> 模板，24 小时制）：
    /// `11/17, 21:30` / `11/17 21:30` / `17.11., 21:30`。
    /// </summary>
    public static string NumericDayTime(DateTimeOffset date, TimeZoneInfo timezone, string? language = null)
    {
        var lang = language ?? L10n.CurrentLanguage;
        var local = TimeZoneInfo.ConvertTime(date, timezone).DateTime;
        var time = local.ToString("HH':'mm", Posix);
        if (lang.StartsWith("zh", StringComparison.Ordinal) || lang.StartsWith("ja", StringComparison.Ordinal))
        {
            return $"{local.Month}/{local.Day} {time}";
        }
        if (lang.StartsWith("de", StringComparison.Ordinal)) return $"{local.Day}.{local.Month}., {time}";
        if (lang.StartsWith("fr", StringComparison.Ordinal)) return $"{local.Day:00}/{local.Month:00} {time}";
        if (lang.StartsWith("es", StringComparison.Ordinal) || lang.StartsWith("hi", StringComparison.Ordinal))
        {
            return $"{local.Day}/{local.Month}, {time}";
        }
        return $"{local.Month}/{local.Day}, {time}";
    }

    // MARK: - 日期格式器（按语言本地化，与 DateFormatter 的 setLocalizedDateFormatFromTemplate 对齐）

    /// <summary>"Oct 23" / "10月23日" / "23. Okt." / "23 oct." 这类月+日，按报告时区显示。</summary>
    public static string MonthDay(DateTimeOffset date, TimeZoneInfo timezone, string? language)
    {
        var lang = language ?? L10n.CurrentLanguage;
        return MonthDayFormatter(timezone, lang)(date);
    }

    /// <summary>
    /// 月+日+时刻（Swift 的 <c>MMMdHHmm</c> 模板，24 小时制）：
    /// `Oct 3 at 09:05` / `10月3日 09:05` / `3. Okt., 09:05` / `3 oct. à 09:05`。
    /// 日期和时刻之间的连接词：de / hi 照 CLDR 用逗号；en / fr 用 "at" / "à"（与
    /// <see cref="MediumDateShortTime"/> 一致，较新的 CLDR 写逗号，未在 Mac 上实跑核对）；
    /// es 的新旧 CLDR 不一致，仍用空格。
    /// </summary>
    public static string MonthDayTime(DateTimeOffset date, TimeZoneInfo timezone, string? language = null)
    {
        var lang = language ?? L10n.CurrentLanguage;
        var local = TimeZoneInfo.ConvertTime(date, timezone).DateTime;
        var separator = lang.StartsWith("zh", StringComparison.Ordinal) ||
                        lang.StartsWith("ja", StringComparison.Ordinal) ||
                        lang.StartsWith("es", StringComparison.Ordinal) ? " "
            : lang.StartsWith("de", StringComparison.Ordinal) || lang.StartsWith("hi", StringComparison.Ordinal) ? ", "
            : lang.StartsWith("fr", StringComparison.Ordinal) ? " à "
            : " at ";
        return MonthDayText(local, lang) + separator + local.ToString("HH':'mm", Posix);
    }

    internal static string MonthDayText(DateTime local, string lang) =>
        local.ToString(MonthDayPattern(lang), CultureFor(lang));

    /// <summary>"2026-10-22" → "Oct 22"（按语言的「月 + 日」，Mac 的 <c>MMMd</c>）；解析不了原样返回。</summary>
    public static string ShortDay(string day, string? language = null)
    {
        var d = ReportDates.ParseDay(day);
        if (d is null) return day;
        return MonthDayText(d.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), language ?? L10n.CurrentLanguage);
    }

    /// <summary>"2026-10-01" → "Oct"（按语言的月份，Mac 的 <c>MMM</c>）；解析不了原样返回。</summary>
    public static string MonthOfDay(string day, string? language = null)
    {
        var d = ReportDates.ParseDay(day);
        if (d is null) return day;
        var lang = language ?? L10n.CurrentLanguage;
        var pattern = lang.StartsWith("zh", StringComparison.Ordinal) || lang.StartsWith("ja", StringComparison.Ordinal) ? "M月" : "MMM";
        return d.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified).ToString(pattern, CultureFor(lang));
    }

    internal static string DayText(DateTime local, string lang) =>
        local.ToString(DayPattern(lang), CultureFor(lang));

    private static string MonthDayPattern(string lang)
    {
        if (lang.StartsWith("zh", StringComparison.Ordinal) || lang.StartsWith("ja", StringComparison.Ordinal)) return "M月d日";
        if (lang.StartsWith("de", StringComparison.Ordinal)) return "d. MMM";
        if (lang.StartsWith("fr", StringComparison.Ordinal) ||
            lang.StartsWith("es", StringComparison.Ordinal) ||
            lang.StartsWith("hi", StringComparison.Ordinal)) return "d MMM";
        return "MMM d";
    }

    private static string DayPattern(string lang)
    {
        if (lang.StartsWith("zh", StringComparison.Ordinal) || lang.StartsWith("ja", StringComparison.Ordinal)) return "yyyy年M月d日";
        if (lang.StartsWith("de", StringComparison.Ordinal)) return "d. MMM yyyy";
        if (lang.StartsWith("fr", StringComparison.Ordinal) ||
            lang.StartsWith("es", StringComparison.Ordinal) ||
            lang.StartsWith("hi", StringComparison.Ordinal)) return "d MMM yyyy";
        return "MMM d, yyyy";
    }

    internal static Func<DateTimeOffset, string> MonthDayFormatter(TimeZoneInfo timezone, string lang) => d =>
        MonthDayText(TimeZoneInfo.ConvertTime(d, timezone).DateTime, lang);

    internal static Func<DateTime, string> DayFormatter(string lang) => d => DayText(d, lang);

    /// <summary>按语言取 CultureInfo（en / zh-Hans / fr / ja / de / es / hi），找不到就用不变文化。</summary>
    public static CultureInfo CultureFor(string? lang)
    {
        var l = lang ?? L10n.CurrentLanguage;
        try
        {
            if (l.StartsWith("zh", StringComparison.Ordinal)) return CultureInfo.GetCultureInfo("zh-Hans");
            if (l.StartsWith("fr", StringComparison.Ordinal)) return CultureInfo.GetCultureInfo("fr-FR");
            if (l.StartsWith("ja", StringComparison.Ordinal)) return CultureInfo.GetCultureInfo("ja-JP");
            if (l.StartsWith("de", StringComparison.Ordinal)) return CultureInfo.GetCultureInfo("de-DE");
            if (l.StartsWith("es", StringComparison.Ordinal)) return CultureInfo.GetCultureInfo("es-ES");
            if (l.StartsWith("hi", StringComparison.Ordinal)) return CultureInfo.GetCultureInfo("hi-IN");
            return CultureInfo.GetCultureInfo("en-US");
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    /// <summary>该语言的时刻格式（en / hi 12 小时制 "5:05 PM"；zh / fr / ja / de / es 24 小时制 "10:00"）。</summary>
    internal static string TimeOfDay(DateTimeOffset date, string lang)
    {
        var culture = CultureFor(lang);
        // 按语言决定，不读 ShortTimePattern：它随系统 ICU 版本变化（Server 2022 上 zh-Hans 是 "tth:mm"）。
        var uses12 = culture.Name is "en-US" or "hi-IN";
        return date.ToString(uses12 ? "h:mm tt" : "HH:mm", culture);
    }

    /// <summary>星期几 + 时刻，例如 `周二 10:00` / `Sat 4:53 AM` / `sam. 10:00` / `土 10:40`。</summary>
    internal static string WeekdayTime(DateTimeOffset date, TimeZoneInfo timezone, string lang)
    {
        var local = TimeZoneInfo.ConvertTime(date, timezone);
        var culture = CultureFor(lang);
        var day = culture.DateTimeFormat.GetAbbreviatedDayName(local.DayOfWeek);
        return $"{day} {TimeOfDay(local, lang)}";
    }
}
