namespace Kanjo.Core;

// 年度账单 / 自选范围账单的数字（Mac ui/Sources/KanjoCore/UsageRecap.swift 的移植）。纯函数，不依赖 UI。
//
// 两条规则：
// - 被排除的项目先从报告里删掉，再算任何数，所以合计、图表、最常用 agent、订阅对比都不可能带上它；
// - 打码在这里做，UsageRecap 里根本没有真名，画图的一侧想漏也漏不出去。

public enum RecapStyle
{
    Dark,
    Light,
    Receipt,
}

public static class RecapStyles
{
    public static RecapStyle? Parse(string? raw) => raw switch
    {
        "dark" => RecapStyle.Dark,
        "light" => RecapStyle.Light,
        "receipt" => RecapStyle.Receipt,
        _ => null,
    };

    public static string RawValue(this RecapStyle s) => s switch
    {
        RecapStyle.Light => "light",
        RecapStyle.Receipt => "receipt",
        _ => "dark",
    };

    public static string Label(this RecapStyle s) => WindowsL10n.Tr(s switch
    {
        RecapStyle.Light => "settings.appearance.light",
        RecapStyle.Receipt => "recap.style.receipt",
        _ => "settings.appearance.dark",
    });

    public static IReadOnlyList<RecapStyle> All { get; } = [RecapStyle.Dark, RecapStyle.Light, RecapStyle.Receipt];
}

/// <summary>账单的选项。<see cref="Year"/> 为 null 表示自选日期（标题不写年份）。</summary>
public sealed record RecapOptions(
    CustomRange Range,
    int? Year,
    IReadOnlySet<string> Excluded,
    bool IncludeUnassigned,
    int TopCount,
    bool MaskNames)
{
    public const int MinTopCount = 1;
    public const int MaxTopCount = 10;
    public const int DefaultTopCount = 5;

    private static readonly IReadOnlySet<string> NoExcluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>整年：标题写「2026 recap」。</summary>
    public static RecapOptions ForYear(
        int year,
        IReadOnlySet<string>? excluded = null,
        bool includeUnassigned = true,
        int topCount = DefaultTopCount,
        bool maskNames = false) =>
        new(CustomRange.Year(year), year, excluded ?? NoExcluded, includeUnassigned, ClampTopCount(topCount), maskNames);

    /// <summary>自选日期。</summary>
    public static RecapOptions ForRange(
        CustomRange range,
        IReadOnlySet<string>? excluded = null,
        bool includeUnassigned = true,
        int topCount = DefaultTopCount,
        bool maskNames = false) =>
        new(range, null, excluded ?? NoExcluded, includeUnassigned, ClampTopCount(topCount), maskNames);

    public static int ClampTopCount(int n) => Math.Min(Math.Max(n, MinTopCount), MaxTopCount);
}

/// <summary>
/// 哪些项目不算。面板里隐藏的项目默认不算，除非用户在账单里专门勾上（Mac <c>RecapSelection</c>，值类型改成了可变类）。
/// 项目 id 按 <see cref="ProjectPrefs"/> 的规则不分大小写。
/// </summary>
public sealed class RecapSelection
{
    private static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

    public HashSet<string> Excluded { get; }
    public HashSet<string> IncludedHidden { get; }

    public RecapSelection(IEnumerable<string>? excluded = null, IEnumerable<string>? includedHidden = null)
    {
        Excluded = new HashSet<string>(excluded ?? Array.Empty<string>(), Comparer);
        IncludedHidden = new HashSet<string>(includedHidden ?? Array.Empty<string>(), Comparer);
    }

    public IReadOnlySet<string> EffectiveExcluded(IReadOnlySet<string> hidden)
    {
        var result = new HashSet<string>(Excluded, Comparer);
        foreach (var id in hidden)
        {
            if (!IncludedHidden.Contains(id)) result.Add(id);
        }
        return result;
    }

    public void Set(string id, bool included, IReadOnlySet<string> hidden)
    {
        if (included)
        {
            Excluded.Remove(id);
            if (hidden.Contains(id)) IncludedHidden.Add(id);
        }
        else
        {
            IncludedHidden.Remove(id);
            Excluded.Add(id);
        }
    }
}

/// <summary>勾选列表的一行。只给设置界面用，不进图片。</summary>
public sealed record RecapCandidate(string Id, string Name, long Tokens, double Cost);

public sealed record UsageRecap
{
    public sealed record ProjectRow(string Name, long Tokens, double Cost, double Share);

    /// <summary>当天，或当月 1 号。</summary>
    public sealed record Bar(string Start, long Tokens);

    public enum BarUnit
    {
        Day,
        Month,
    }

    public sealed record DayUsage(string Day, long Tokens, double Cost);

    public sealed record AgentShare(string Agent, string Label, double Share);

    /// <summary>当前账期的订阅费和同期 API 等价金额。报告里没有过去各月的订阅记录，所以不推算全年。</summary>
    public sealed record PlanSummary(double Fees, double Value, double Multiplier);

    /// <summary>年份（整年时）；自选日期为 null。</summary>
    public int? Year { get; init; }

    /// <summary>图上写的日期：从首条记录（或范围起点）到最后一天（不超过报告日期）。</summary>
    public CustomRange Covered { get; init; } = null!;

    /// <summary>记录晚于范围起点才开始时，首条记录的日期。</summary>
    public string? RecordsStart { get; init; }

    public string Currency { get; init; } = "";
    public long TotalTokens { get; init; }
    public double Cost { get; init; }
    public double Credits { get; init; }
    public long Sessions { get; init; }
    public int ProjectCount { get; init; }

    /// <summary>输入 / 输出 / 缓存拆分；报告里这段时间拿不到完整拆分时为 null。</summary>
    public Kanjo.Core.Tokens? Breakdown { get; init; }

    public IReadOnlyList<ProjectRow> TopProjects { get; init; } = [];
    public int OtherProjects { get; init; }
    public BarUnit Unit { get; init; }

    /// <summary>拿不到按天数据时为空。</summary>
    public IReadOnlyList<Bar> Bars { get; init; } = [];

    public DayUsage? BusiestDay { get; init; }
    public AgentShare? TopAgent { get; init; }
    public double? CacheHitRate { get; init; }
    public PlanSummary? Plan { get; init; }

    /// <summary>选定范围里没有任何用量时返回 null。</summary>
    public static UsageRecap? Build(UsageReport full, RecapOptions options)
    {
        var report = Stripped(full, options);
        var timezone = RangeEngine.TimezoneOf(report);
        var now = ReportDates.ParseTimestamp(report.GeneratedAt) ?? DateTimeOffset.UtcNow;
        var today = Time.DayString(timezone, now);
        var spec = options.Range.Spec(timezone);
        var filtered = RangeEngine.Filtered(report, spec, RangeContext.FallbackAgent);
        var projects = filtered.Projects
            .Where(p => p.HasUsage)
            .OrderByDescending(p => p.Tokens)
            .ThenByDescending(p => p.Cost)
            .ToList();
        var total = filtered.Tokens;
        if (!(total > 0 || filtered.Cost > 0 || filtered.Credits > 0)) return null;

        var daily = DailyUsage(filtered, timezone);
        var firstRecord = EarliestDay(report);
        var firstDay = OrdinalMax(options.Range.First, firstRecord ?? options.Range.First);
        var lastDay = OrdinalMax(firstDay, OrdinalMin(options.Range.Last, today));
        var covered = CustomRange.Create(firstDay, lastDay) ?? options.Range;
        var (unit, bars) = BarsFor(daily, options, covered);
        var breakdown = TokenBreakdown(filtered, options);

        var rows = projects.Take(options.TopCount)
            .Select((p, index) => new ProjectRow(
                options.MaskNames ? MaskedName(index) : p.Project.Name,
                p.Tokens, p.Cost, Ratio(p.Tokens, total)))
            .ToList();
        var busiest = BusiestOf(daily);

        return new UsageRecap
        {
            Year = options.Year,
            Covered = covered,
            RecordsStart = firstRecord is { } first && string.CompareOrdinal(first, options.Range.First) > 0 ? first : null,
            Currency = report.Currency,
            TotalTokens = total,
            Cost = filtered.Cost,
            Credits = filtered.Credits,
            Sessions = filtered.Sessions,
            ProjectCount = projects.Count,
            Breakdown = breakdown,
            TopProjects = rows,
            OtherProjects = projects.Count - rows.Count,
            Unit = unit,
            Bars = bars,
            BusiestDay = busiest is { Tokens: > 0 } b ? b : null,
            TopAgent = TopAgentOf(filtered, full.AgentLabels(), total),
            CacheHitRate = breakdown is { } bd ? AgentSummary.CacheHitRate(bd) : null,
            Plan = options.Range.Contains(today) ? PlanOf(report, now) : null,
        };
    }

    /// <summary>范围内有用量的项目，按 token 降序。</summary>
    public static IReadOnlyList<RecapCandidate> Candidates(UsageReport report, CustomRange range)
    {
        var spec = range.Spec(RangeEngine.TimezoneOf(report));
        return report.Projects
            .Select(p => RangeEngine.Filter(p, spec, RangeContext.FallbackAgent(p)))
            .Where(p => p.HasUsage)
            .Select(p => new RecapCandidate(p.Id, p.Project.Name, p.Tokens, p.Cost))
            .OrderByDescending(c => c.Tokens)
            .ThenByDescending(c => c.Cost)
            .ToList();
    }

    /// <summary>未归属到项目的 token；为 0 时设置界面不列这一行。</summary>
    public static long UnassignedTokens(UsageReport report, CustomRange range)
    {
        var spec = range.Spec(RangeEngine.TimezoneOf(report));
        return RangeEngine.Filter(report.Buckets.Unattributed, spec).Tokens
            + RangeEngine.Filter(report.Buckets.Excluded, spec).Tokens;
    }

    /// <summary>有记录的年份，新的在前；总包含报告当年。</summary>
    public static IReadOnlyList<int> Years(UsageReport report)
    {
        var timezone = RangeEngine.TimezoneOf(report);
        var now = ReportDates.ParseTimestamp(report.GeneratedAt) ?? DateTimeOffset.UtcNow;
        var current = Time.LocalDate(timezone, now).Year;
        var earliest = EarliestDay(report);
        var first = earliest is { Length: >= 4 } e && int.TryParse(e.AsSpan(0, 4), out var year) ? year : current;
        var low = Math.Min(first, current);
        return Enumerable.Range(low, current - low + 1).Reverse().ToList();
    }

    /// <summary>1 月里大家要看的是刚过完的一年。</summary>
    public static int DefaultYear(UsageReport report)
    {
        var years = Years(report);
        var timezone = RangeEngine.TimezoneOf(report);
        var now = ReportDates.ParseTimestamp(report.GeneratedAt) ?? DateTimeOffset.UtcNow;
        var month = Time.LocalDate(timezone, now).Month;
        return month == 1 && years.Count > 1 ? years[1] : years[0];
    }

    /// <summary>0 → A … 25 → Z，26 → AA。</summary>
    public static string MaskedName(int index)
    {
        var n = index + 1;
        var letters = "";
        while (n > 0)
        {
            letters = $"{(char)('A' + (n - 1) % 26)}{letters}";
            n = (n - 1) / 26;
        }
        return WindowsL10n.Tr("recap.masked_name", letters);
    }

    // MARK: - 内部

    private static UsageReport Stripped(UsageReport report, RecapOptions options)
    {
        var projects = report.Projects.Where(p => !options.Excluded.Contains(p.Id)).ToList();
        var buckets = report.Buckets;
        if (!options.IncludeUnassigned)
        {
            var empty = new SessionBucket(0, Kanjo.Core.Tokens.Zero, 0, null, null, new RoList<Session>());
            buckets = buckets with { Unattributed = empty, Excluded = empty };
        }
        return report with { Projects = new RoList<Project>(projects), Buckets = buckets };
    }

    private static double Ratio(long part, long total) => total > 0 ? (double)part / total : 0;

    private static string? EarliestDay(UsageReport report)
    {
        var candidates = new List<string>();
        foreach (var project in report.Projects)
        {
            if (project.ByDay.Count > 0)
            {
                candidates.Add(project.ByDay.Select(d => d.Day).OrderBy(d => d, StringComparer.Ordinal).First());
            }
            else if (project.FirstActive is { } firstActive)
            {
                candidates.Add(firstActive);
            }
        }
        if (report.Buckets.Unattributed.FirstActive is { } u) candidates.Add(u);
        if (report.Buckets.Excluded.FirstActive is { } x) candidates.Add(x);
        return candidates.Count == 0 ? null : candidates.OrderBy(d => d, StringComparer.Ordinal).First();
    }

    /// <summary>
    /// 每天的用量。旧报告的桶没有按天数据，跨天的会话分不到某一天；这部分超过 1% 就返回 null，不画图也不猜。
    /// </summary>
    private static Dictionary<string, (long Tokens, double Cost)>? DailyUsage(FilteredReport filtered, TimeZoneInfo timezone)
    {
        var days = new Dictionary<string, (long Tokens, double Cost)>(StringComparer.Ordinal);
        void Add(string day, long tokens, double cost)
        {
            var old = days.TryGetValue(day, out var value) ? value : (0L, 0.0);
            days[day] = (old.Item1 + tokens, old.Item2 + cost);
        }

        foreach (var project in filtered.Projects)
        {
            foreach (var d in project.ByDay) Add(d.Day, d.Tokens, d.Cost);
        }
        foreach (var bucket in new[] { filtered.Unattributed, filtered.Excluded })
        {
            if (bucket.ByModelByDay is { } rows)
            {
                foreach (var row in rows)
                {
                    if (filtered.Spec.Includes(row)) Add(row.Day, row.Usage.Tokens.Total, row.Usage.Cost);
                }
                continue;
            }
            foreach (var session in bucket.SessionsDetail)
            {
                if (session.ByDay is { Count: > 0 } byDay)
                {
                    foreach (var d in byDay)
                    {
                        if (filtered.Spec.DayRange(d.Day) is not { } range) continue;
                        if (filtered.Spec.Includes(range.Start, session.Agent)) Add(d.Day, d.Tokens, d.Cost);
                    }
                }
                else if (session.StartedDate is { } a && session.EndedDate is { } b
                         && Time.DayString(timezone, a) == Time.DayString(timezone, b))
                {
                    Add(Time.DayString(timezone, a), session.Tokens.Total, session.Cost);
                }
            }
        }
        var placed = days.Values.Sum(v => v.Item1);
        return CloseEnough(placed, filtered.Tokens) ? days : null;
    }

    private static bool CloseEnough(long a, long b) => Math.Abs(a - b) <= b / 100;

    /// <summary>整年固定 12 根月柱；自选范围不超过两个月画日柱，否则画月柱。</summary>
    private static (UsageRecap.BarUnit Unit, IReadOnlyList<UsageRecap.Bar> Bars) BarsFor(
        Dictionary<string, (long Tokens, double Cost)>? daily, RecapOptions options, CustomRange covered)
    {
        var range = options.Year is null ? covered : options.Range;
        var start = ReportDates.ParseDay(range.First)!.Value;
        var end = ReportDates.ParseDay(range.Last)!.Value;
        var length = end.DayNumber - start.DayNumber;
        var unit = options.Year is null && length < 62 ? UsageRecap.BarUnit.Day : UsageRecap.BarUnit.Month;
        if (daily is null || !daily.Values.Any(v => v.Tokens > 0)) return (unit, []);

        var sums = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (day, usage) in daily)
        {
            var key = unit == UsageRecap.BarUnit.Day ? day : day[..7] + "-01";
            sums[key] = sums.GetValueOrDefault(key) + usage.Tokens;
        }
        var bars = new List<UsageRecap.Bar>();
        var cursor = unit == UsageRecap.BarUnit.Day ? start : new DateOnly(start.Year, start.Month, 1);
        while (cursor <= end)
        {
            var key = cursor.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            bars.Add(new UsageRecap.Bar(key, sums.GetValueOrDefault(key)));
            cursor = unit == UsageRecap.BarUnit.Day ? cursor.AddDays(1) : cursor.AddMonths(1);
        }
        return (unit, bars);
    }

    /// <summary>
    /// 范围内的 token 拆分。整段落在范围内的项目直接用它的合计；跨出范围的要靠按天的模型数据。
    /// 有一项拿不到，或加起来和总数对不上，就整个不给。
    /// </summary>
    private static Kanjo.Core.Tokens? TokenBreakdown(FilteredReport filtered, RecapOptions options)
    {
        Kanjo.Core.Tokens? Part(Kanjo.Core.Tokens whole, string? first, string? last, RoList<ModelDayCost>? rows)
        {
            if (first is not null && last is not null && options.Range.Contains(first) && options.Range.Contains(last))
            {
                return whole;
            }
            if (rows is null) return null;
            var sum = Kanjo.Core.Tokens.Zero;
            foreach (var row in rows)
            {
                if (filtered.Spec.Includes(row)) sum += row.Usage.Tokens;
            }
            return sum;
        }

        var total = Kanjo.Core.Tokens.Zero;
        foreach (var p in filtered.Projects.Where(p => p.Tokens > 0))
        {
            if (Part(p.Project.Tokens, p.Project.FirstActive, p.Project.LastActive, p.Project.ByModelByDay) is not { } t)
            {
                return null;
            }
            total += t;
        }
        foreach (var bucket in new[] { filtered.Unattributed, filtered.Excluded }.Where(b => b.Tokens > 0))
        {
            // 桶过滤后只剩范围内的会话；没有按天数据时，只有完全落在范围内的会话才有准确拆分。
            if (bucket.ByModelByDay is { } rows)
            {
                foreach (var row in rows)
                {
                    if (filtered.Spec.Includes(row)) total += row.Usage.Tokens;
                }
            }
            else
            {
                foreach (var s in bucket.SessionsDetail)
                {
                    if (filtered.Spec.InRangeCostAndTokens(s).Tokens != s.Tokens.Total) return null;
                    total += s.Tokens;
                }
            }
        }
        var parts = total.Input + total.Output + total.CacheRead + total.CacheWrite;
        return parts > 0 && CloseEnough(parts, filtered.Tokens) ? total : null;
    }

    /// <summary>max(by:) 的规则：token 小的「更小」；token 相同时 key 大的「更小」，所以并列时取日期最早的。</summary>
    private static DayUsage? BusiestOf(Dictionary<string, (long Tokens, double Cost)>? daily)
    {
        if (daily is null) return null;
        KeyValuePair<string, (long Tokens, double Cost)>? best = null;
        foreach (var kv in daily)
        {
            if (best is not { } current || DayLess(current, kv)) best = kv;
        }
        return best is { } top ? new UsageRecap.DayUsage(top.Key, top.Value.Tokens, top.Value.Cost) : null;
    }

    private static bool DayLess(KeyValuePair<string, (long Tokens, double Cost)> a, KeyValuePair<string, (long Tokens, double Cost)> b) =>
        a.Value.Tokens != b.Value.Tokens
            ? a.Value.Tokens < b.Value.Tokens
            : string.CompareOrdinal(a.Key, b.Key) > 0;

    private static UsageRecap.AgentShare? TopAgentOf(FilteredReport filtered, IReadOnlyDictionary<string, string> labels, long total)
    {
        var tokens = new Dictionary<string, long>(StringComparer.Ordinal);
        void Add(string agent, long amount) => tokens[agent] = tokens.GetValueOrDefault(agent) + amount;

        foreach (var project in filtered.Projects)
        {
            foreach (var a in project.ByAgent) Add(a.Agent, a.Tokens.Total);
        }
        foreach (var bucket in new[] { filtered.Unattributed, filtered.Excluded })
        {
            if (bucket.ByModelByDay is { } rows)
            {
                foreach (var row in rows)
                {
                    if (filtered.Spec.Includes(row)) Add(row.Usage.Agent, row.Usage.Tokens.Total);
                }
            }
            else
            {
                foreach (var s in bucket.SessionsDetail) Add(s.Agent, filtered.Spec.InRangeCostAndTokens(s).Tokens);
            }
        }

        KeyValuePair<string, long>? best = null;
        foreach (var kv in tokens)
        {
            if (best is not { } current) best = kv;
            else if (current.Value != kv.Value ? current.Value < kv.Value : string.CompareOrdinal(current.Key, kv.Key) > 0)
            {
                best = kv;
            }
        }
        if (best is not { } top || top.Value <= 0) return null;
        return new UsageRecap.AgentShare(
            top.Key,
            labels.GetValueOrDefault(top.Key) ?? AgentColors.Label(top.Key),
            Ratio(top.Value, total));
    }

    /// <summary>只看月费已知的订阅；没有就不给。</summary>
    private static UsageRecap.PlanSummary? PlanOf(UsageReport report, DateTimeOffset now)
    {
        var priced = SubscriptionValue.Rows(report, now).Where(r => (r.MonthlyPriceUsd ?? 0) > 0).ToList();
        var fees = priced.Sum(r => r.MonthlyPriceUsd ?? 0);
        var value = priced.Sum(r => r.Usage);
        if (!(value > 0)) return null;
        return SubscriptionValue.Multiplier(value, fees) is { } m
            ? new UsageRecap.PlanSummary(fees, value, m)
            : null;
    }

    private static string OrdinalMax(string a, string b) => string.CompareOrdinal(a, b) >= 0 ? a : b;

    private static string OrdinalMin(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? a : b;
}

/// <summary>
/// 面板数据能否沿用的判断（Mac <c>PanelData.matches</c>）。Windows 版没有 PanelData 这个整包缓存，
/// 所以把这条规则单独放在这里：界面要缓存某个范围的计算结果时用它。
/// </summary>
public static class PanelDataKey
{
    public static bool Matches(string cachedGeneratedAt, RangeSpec cached, UsageReport report, RangeSpec wanted) =>
        cachedGeneratedAt == report.GeneratedAt
        && cached.Range == wanted.Range
        && cached.Start == wanted.Start
        // 其他范围的 end 是「现在」，一直在动；自选范围的 end 是用户选的。
        && (wanted.Range != TimeRange.Custom || cached.End == wanted.End)
        && SameAgentStarts(cached.AgentStarts, wanted.AgentStarts)
        && cached.Timezone.Equals(wanted.Timezone);

    private static bool SameAgentStarts(IReadOnlyDictionary<string, DateTimeOffset> a, IReadOnlyDictionary<string, DateTimeOffset> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (agent, start) in a)
        {
            if (!b.TryGetValue(agent, out var other) || other != start) return false;
        }
        return true;
    }
}
