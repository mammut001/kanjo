using System.Globalization;
using System.Text.Json;

namespace Kanjo.Core;

/// <summary>
/// 读 CLI 最近一次完整导出（<c>export-last.json</c>），让启动时立刻有上一份结果可看，
/// 实时刷新在后台跑（对应 Mac 的 <c>LastExportCache</c>）。
/// </summary>
public sealed class LastExportCache
{
    public const string FileName = "export-last.json";

    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromDays(7);

    public string FilePath { get; }

    public LastExportCache(string? directory = null) =>
        FilePath = Path.Combine(directory ?? DefaultDirectory(), FileName);

    /// <summary>
    /// 和 <c>cli/kanjo/cache.py:_cache_dir</c> / <c>winsupport.py:kanjo_cache_dir</c> 一致：
    /// <c>KANJO_CACHE_DIR</c> → Windows 上 <c>%LOCALAPPDATA%\kanjo\cache</c>，
    /// 其它平台（测试）<c>XDG_CACHE_HOME/kanjo</c> → <c>~/.cache/kanjo</c>。
    /// </summary>
    public static string DefaultDirectory(Func<string, string?>? environment = null, bool? isWindows = null)
    {
        var env = environment ?? Environment.GetEnvironmentVariable;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string Expand(string path) =>
            path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal)
                ? home + path[1..]
                : path;

        if (env("KANJO_CACHE_DIR") is { Length: > 0 } explicitDirectory) return Expand(explicitDirectory);
        if (isWindows ?? OperatingSystem.IsWindows())
        {
            var local = env("LOCALAPPDATA") is { Length: > 0 } value ? value : AppPaths.LocalAppData();
            return Path.Combine(local, AppPaths.CliDirectoryName, "cache");
        }
        var baseDirectory = env("XDG_CACHE_HOME") is { Length: > 0 } xdg ? Expand(xdg) : Path.Combine(home, ".cache");
        return Path.Combine(baseDirectory, AppPaths.CliDirectoryName);
    }

    /// <summary>缺失、读不了、超过 <paramref name="maxAge"/>（或时间在未来）、解不开都返回 null。</summary>
    public UsageReport? Load(DateTimeOffset? now = null, TimeSpan? maxAge = null)
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var data = File.ReadAllBytes(FilePath);
            using var document = JsonDocument.Parse(data.AsMemory(ReportDecoderOffset(data)));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("scanned_at", out var scanned) || scanned.ValueKind != JsonValueKind.Number)
            {
                return null;
            }
            var seconds = (now ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds() / 1000.0 - scanned.GetDouble();
            if (!(seconds >= 0 && seconds < (maxAge ?? DefaultMaxAge).TotalSeconds)) return null;
            return root.TryGetProperty("doc", out var doc) && doc.ValueKind == JsonValueKind.Object
                ? UsageReport.Decode(doc)
                : null;
        }
        catch (Exception)
        {
            // 坏缓存不该挡住启动。
            return null;
        }
    }

    private static int ReportDecoderOffset(byte[] data) =>
        data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;

    /// <summary>启动缓存只给 CLI 来源用（<c>--data</c> 和截图模式都不读）。</summary>
    public static bool ShouldUse(SourceKind kind, bool hasDataOverride, bool snapshot) =>
        kind == SourceKind.Cli && !hasDataOverride && !snapshot;
}

/// <summary>过期报告的页脚文字：时间按报告时区显示，不是今天就带上日期（对应 Mac 的 <c>StaleReportText</c>）。</summary>
public static class StaleReportText
{
    public static string? Timestamp(string generatedAt, TimeZoneInfo timezone, DateTimeOffset? now = null,
        string? language = null)
    {
        if (ReportDates.ParseTimestamp(generatedAt) is not { } date) return null;
        var local = TimeZoneInfo.ConvertTime(date, timezone);
        var today = TimeZoneInfo.ConvertTime(now ?? DateTimeOffset.UtcNow, timezone);
        var time = local.ToString("HH':'mm", CultureInfo.InvariantCulture);
        if (local.Date == today.Date) return time;
        var lang = language ?? L10n.CurrentLanguage;
        var day = local.Year == today.Year
            ? Fmt.MonthDay(date, timezone, lang)
            : Fmt.Day(local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), lang);
        return $"{day} {time}";
    }

    /// <summary>「Data from 09:12 · updating…」/「Data from Jul 3 18:00」。</summary>
    public static string FooterStatus(string? generatedAt, TimeZoneInfo timezone, bool isLoading,
        DateTimeOffset? now = null, string? language = null)
    {
        var formatted = generatedAt is null ? null : Timestamp(generatedAt, timezone, now, language);
        if (formatted is null)
        {
            return L10n.TrL(language, isLoading ? "menu.refreshing" : "menu.not_refreshed_yet");
        }
        return L10n.TrL(language, isLoading ? "menu.stale_updating" : "menu.stale_at", formatted);
    }
}
