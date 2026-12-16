using System.Globalization;
using System.Text.Json;

namespace Kanjo.Core;

/// <summary>按天 × agent × model 累加的生成性能样本（契约 perf_by_day）。</summary>
public sealed record PerfDay(
    string Day,
    string Agent,
    string Model,
    long OutputTokens,
    double GenSeconds,
    int Samples,
    IReadOnlyDictionary<int, int> TtftHistogram)
{
    public static PerfDay Decode(JsonElement e, string path)
    {
        var histogram = new Dictionary<int, int>();
        if (J.Optional(e, "th") is { } th)
        {
            foreach (var (key, count) in J.IntDict(th, J.Child(path, "th")))
            {
                if (count > 0 && int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bucket))
                {
                    histogram[bucket] = histogram.GetValueOrDefault(bucket) + count;
                }
            }
        }
        return new PerfDay(
            J.String(e, "day", path),
            J.String(e, "agent", path),
            J.String(e, "model", path),
            J.Long(e, "o", path),
            J.Number(e, "g", path),
            J.Int(e, "n", path),
            histogram);
    }
}

/// <summary>单个时间段 / 筛选条件下的生成性能汇总（输出速度 + TTFT 中位数）。</summary>
public sealed record PerfSummary(
    long OutputTokens,
    double GenSeconds,
    int SampleCount,
    IReadOnlyDictionary<int, int> TtftHistogram)
{
    /// <summary>平均输出速度（tok/s）：Σo / Σg。无有效样本时为 null。</summary>
    public double? Tps
    {
        get
        {
            if (SampleCount <= 0 || !(GenSeconds > 0)) return null;
            var value = OutputTokens / GenSeconds;
            return double.IsFinite(value) ? value : null;
        }
    }

    public double? TtftMedian => PerfStats.TtftMedian(TtftHistogram);
}

/// <summary>生成性能统计的纯计算逻辑，与 Mac <c>PerfStats.swift</c> 一致。</summary>
public static class PerfStats
{
    public const double TtftBase = 0.05;
    public const double TtftRatio = 1.05;

    /// <summary>TTFT 桶索引 → 半开区间 [Low, High)。</summary>
    public static (double Low, double High) TtftBounds(int bucket) =>
        bucket <= 0
            ? (0.0, TtftBase)
            : (TtftBase * Math.Pow(TtftRatio, bucket - 1), TtftBase * Math.Pow(TtftRatio, bucket));

    /// <summary>按直方图计算 TTFT 中位数（桶内线性插值；偶数个样本取中间两个秩的均值）。</summary>
    public static double? TtftMedian(IReadOnlyDictionary<int, int> histogram)
    {
        var buckets = histogram.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key).ToList();
        var total = buckets.Sum(kv => kv.Value);
        if (total <= 0) return null;

        double AtRank(int rank)
        {
            var seen = 0;
            foreach (var (bucket, count) in buckets)
            {
                if (seen + count >= rank)
                {
                    var (low, high) = TtftBounds(bucket);
                    return low + (high - low) * ((rank - seen - 0.5) / count);
                }
                seen += count;
            }
            return 0;
        }

        return (AtRank((total + 1) / 2) + AtRank((total + 2) / 2)) / 2.0;
    }

    public static IReadOnlyList<PerfDay> Filter(IReadOnlyList<PerfDay>? rows, RangeSpec spec, string agent)
    {
        if (rows is null || rows.Count == 0) return [];
        return rows.Where(row =>
            row.Agent == agent &&
            (spec.IsAll || (spec.DayRange(row.Day) is { } day && spec.IncludesDay(day.Start, day.End, row.Agent))))
            .ToList();
    }

    /// <summary>合并成一个汇总；无有效样本时返回 null。</summary>
    public static PerfSummary? Merge(IEnumerable<PerfDay> rows)
    {
        long o = 0;
        double g = 0;
        var n = 0;
        var histogram = new Dictionary<int, int>();
        foreach (var row in rows)
        {
            if (row.Samples <= 0 && row.OutputTokens <= 0 && !(row.GenSeconds > 0)) continue;
            o += row.OutputTokens;
            g += row.GenSeconds;
            n += row.Samples;
            foreach (var (bucket, count) in row.TtftHistogram)
            {
                histogram[bucket] = histogram.GetValueOrDefault(bucket) + count;
            }
        }
        return n > 0 && g > 0 ? new PerfSummary(o, g, n, histogram) : null;
    }

    public static PerfSummary? Summarize(IReadOnlyList<PerfDay>? rows, RangeSpec spec, string agent) =>
        Merge(Filter(rows, spec, agent));

    public static Dictionary<string, PerfSummary> ByModel(IReadOnlyList<PerfDay>? rows, RangeSpec spec, string agent)
    {
        var output = new Dictionary<string, PerfSummary>(StringComparer.Ordinal);
        foreach (var group in Filter(rows, spec, agent).GroupBy(row => row.Model, StringComparer.Ordinal))
        {
            if (Merge(group) is { } summary) output[group.Key] = summary;
        }
        return output;
    }

    /// <summary>输出速度（如 <c>54.2</c>），无值时 <c>—</c>。</summary>
    public static string FormatSpeedNumber(double? tps) =>
        tps is { } value && double.IsFinite(value) ? value.ToString("F1", CultureInfo.InvariantCulture) : "—";

    /// <summary>TTFT 中位数：不到 1 秒显示 <c>420 ms</c>，其余 <c>1.24s</c>，无值时 <c>—</c>。</summary>
    public static string FormatTtft(double? seconds)
    {
        if (seconds is not { } value || !double.IsFinite(value) || value < 0) return "—";
        var ms = (long)Math.Round(value * 1000, MidpointRounding.AwayFromZero);
        return ms < 1000
            ? $"{ms.ToString(CultureInfo.InvariantCulture)} ms"
            : value.ToString("F2", CultureInfo.InvariantCulture) + "s";
    }
}
