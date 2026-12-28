using System.Globalization;

namespace Kanjo.Core;

/// <summary>
/// 自选日期范围，两端都含（Mac <c>CustomRange.swift</c> 的移植）。存成 <c>custom:2026-01-01..2026-06-30</c>，
/// 和 <see cref="TimeRange"/> 共用同一个设置项（<see cref="SettingsKeys.TimeRange"/>），
/// 所以面板、菜单栏和分享图都不用另传参数。日期是报告时区里的公历日。
/// </summary>
public sealed record CustomRange
{
    private const string Prefix = "custom:";

    /// <summary>YYYY-MM-DD，含。</summary>
    public string First { get; }

    /// <summary>YYYY-MM-DD，含。</summary>
    public string Last { get; }

    private CustomRange(string first, string last)
    {
        First = first;
        Last = last;
    }

    /// <summary>顺序反了就换过来；不是真实日期返回 null。</summary>
    public static CustomRange? Create(string first, string last)
    {
        if (!IsDay(first) || !IsDay(last)) return null;
        return string.CompareOrdinal(first, last) <= 0 ? new CustomRange(first, last) : new CustomRange(last, first);
    }

    /// <summary>解析存储值；前缀不对、个数不对或日期不合法返回 null（调用方按「全部」处理）。</summary>
    public static CustomRange? Parse(string? raw)
    {
        if (raw is null || !raw.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var days = raw[Prefix.Length..].Split("..");
        return days.Length == 2 ? Create(days[0], days[1]) : null;
    }

    /// <summary>两个时刻所在的报告时区日期，顺序无关。</summary>
    public static CustomRange FromDates(DateTimeOffset a, DateTimeOffset b, TimeZoneInfo timezone)
    {
        var lo = a <= b ? a : b;
        var hi = a <= b ? b : a;
        return new CustomRange(Time.DayString(timezone, lo), Time.DayString(timezone, hi));
    }

    /// <summary>1 月 1 日到 12 月 31 日。</summary>
    public static CustomRange Year(int year) =>
        new(year.ToString("0000", CultureInfo.InvariantCulture) + "-01-01",
            year.ToString("0000", CultureInfo.InvariantCulture) + "-12-31");

    /// <summary>存储值（<c>custom:first..last</c>）。</summary>
    public string Raw => Prefix + First + ".." + Last;

    /// <summary>两端都含。</summary>
    public bool Contains(string day) =>
        string.CompareOrdinal(First, day) <= 0 && string.CompareOrdinal(day, Last) <= 0;

    /// <summary>第一天的零点（报告时区）。</summary>
    public DateTimeOffset StartDate(TimeZoneInfo timezone) => Time.FromLocal(timezone, Midnight(First));

    /// <summary>最后一天的零点（报告时区）。</summary>
    public DateTimeOffset LastDate(TimeZoneInfo timezone) => Time.FromLocal(timezone, Midnight(Last));

    /// <summary>半开区间 [第一天零点, 最后一天的次日零点)，类型为 <see cref="TimeRange.Custom"/>。</summary>
    public RangeSpec Spec(TimeZoneInfo timezone)
    {
        var nextAfterLast = ReportDates.ParseDay(Last)!.Value.AddDays(1);
        return new RangeSpec(
            TimeRange.Custom, timezone,
            StartDate(timezone),
            Time.FromLocal(timezone, nextAfterLast.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified)),
            new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal));
    }

    /// <summary>「Mar 3 – Dec 24, 2026」，按语言排；同一年只写一次年份，只有一天时只写那一天。</summary>
    public string Label(string? language = null)
    {
        var lang = language ?? L10n.CurrentLanguage;
        var a = Midnight(First);
        var b = Midnight(Last);
        if (First == Last) return Fmt.DayText(b, lang);
        var left = a.Year == b.Year ? Fmt.MonthDayText(a, lang) : Fmt.DayText(a, lang);
        return left + " – " + Fmt.DayText(b, lang);
    }

    /// <summary>
    /// 第一次选自选日期时的起点：报告当天往前 29 天到报告当天，两端都含（Mac <c>CustomRange.recentMonth(of:)</c>）。
    /// </summary>
    public static CustomRange RecentMonth(UsageReport report)
    {
        var timezone = RangeEngine.TimezoneOf(report);
        var now = ReportDates.ParseTimestamp(report.GeneratedAt) ?? DateTimeOffset.UtcNow;
        var today = Time.DayString(timezone, now);
        var first = ReportDates.ParseDay(today)!.Value.AddDays(-29).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return Create(first, today)!;
    }

    /// <summary>改起点；起点晚于终点时终点跟到起点（Mac 的 <c>max($0, last)</c>）。</summary>
    public CustomRange WithFirst(string day) =>
        IsDay(day) ? Create(day, string.CompareOrdinal(day, Last) > 0 ? day : Last) ?? this : this;

    /// <summary>改终点；终点早于起点时起点跟到终点（Mac 的 <c>min(first, $0)</c>）。</summary>
    public CustomRange WithLast(string day) =>
        IsDay(day) ? Create(string.CompareOrdinal(day, First) < 0 ? day : First, day) ?? this : this;

    private static DateTime Midnight(string day) =>
        ReportDates.ParseDay(day)!.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);

    private static bool IsDay(string s)
    {
        if (s.Length != 10) return false;
        return ReportDates.ParseDay(s) is { } d && d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) == s;
    }
}
