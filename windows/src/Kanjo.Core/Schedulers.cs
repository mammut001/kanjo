using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Kanjo.Core;

public enum RefreshActionKind
{
    None,
    RefreshNow,
    ScheduleRefresh,
}

/// <summary>调度动作。<see cref="Delay"/> 只在 <see cref="RefreshActionKind.ScheduleRefresh"/> 时有意义。</summary>
public readonly record struct RefreshAction(RefreshActionKind Kind, TimeSpan Delay)
{
    public static readonly RefreshAction None = new(RefreshActionKind.None, TimeSpan.Zero);
    public static readonly RefreshAction RefreshNow = new(RefreshActionKind.RefreshNow, TimeSpan.Zero);
    public static RefreshAction Schedule(TimeSpan delay) => new(RefreshActionKind.ScheduleRefresh, delay);
}

/// <summary>
/// 纯调度决策引擎：文件事件、后台刷新间隔、刷新中合并、兜底定时器、睡眠/唤醒、节电模式、系统繁忙。
/// 对应 Mac 版 `RefreshScheduler`。
/// </summary>
public sealed class RefreshScheduler
{
    public const int DefaultFallbackMinutes = 30;
    public const int MinimumFallbackMinutes = 15;
    /// <summary>第一个未处理的文件事件至少过这么久才刷新。</summary>
    public static readonly TimeSpan FileEventDelay = TimeSpan.FromSeconds(5);
    /// <summary>后台刷新间隔的默认值（设置里的「Background refresh」，1 分钟）。</summary>
    public static readonly TimeSpan DefaultBackgroundInterval = TimeSpan.FromSeconds(60);

    /// <summary>两次后台刷新之间的最小间隔。</summary>
    public TimeSpan BackgroundInterval { get; private set; } = DefaultBackgroundInterval;
    public bool IsSystemBusy { get; private set; }

    public DateTimeOffset? LastRefreshTime { get; private set; }
    public DateTimeOffset? LastEventTime { get; private set; }
    public DateTimeOffset? FirstUnhandledEventTime { get; private set; }
    public bool IsRefreshing { get; private set; }
    public bool HasPendingEventWhileRefreshing { get; private set; }
    public bool IsAsleep { get; private set; }
    public bool IsLowPowerMode { get; private set; }
    public bool PendingWakeRefresh { get; private set; }
    /// <summary>引擎已经按本调度器的结果挂了一个防抖计时器（睡眠 / 节电时要转成 <see cref="PendingWakeRefresh"/>）。</summary>
    public bool HasScheduledRefresh { get; private set; }
    public int FallbackMinutes { get; set; }

    public RefreshScheduler(int fallbackMinutes = DefaultFallbackMinutes, DateTimeOffset? lastRefreshTime = null,
        TimeSpan? backgroundInterval = null)
    {
        FallbackMinutes = MigrateFallbackMinutes(fallbackMinutes);
        LastRefreshTime = lastRefreshTime;
        BackgroundInterval = backgroundInterval ?? DefaultBackgroundInterval;
    }

    /// <summary>设置里改了后台刷新间隔：已排好的刷新按新间隔重排（Mac <c>onBackgroundIntervalChanged</c>）。</summary>
    public RefreshAction OnBackgroundIntervalChanged(TimeSpan interval, DateTimeOffset? at = null)
    {
        BackgroundInterval = interval;
        return HasScheduledRefresh
            ? ScheduleFileEventRefresh(at ?? DateTimeOffset.UtcNow, LastRefreshTime)
            : RefreshAction.None;
    }

    private RefreshAction ScheduleFileEventRefresh(DateTimeOffset date, DateTimeOffset? minIntervalAnchor)
    {
        var eventTarget = (FirstUnhandledEventTime ?? date) + FileEventDelay;
        var minIntervalTarget = (minIntervalAnchor ?? DateTimeOffset.MinValue) + BackgroundInterval;
        var scheduledTarget = eventTarget > minIntervalTarget ? eventTarget : minIntervalTarget;
        // 不会超过间隔本身：上次刷新之后系统时间可能被调回过。
        var delay = scheduledTarget - date;
        var longest = BackgroundInterval > FileEventDelay ? BackgroundInterval : FileEventDelay;
        return Scheduled(delay < longest ? delay : longest);
    }

    public static int MigrateFallbackMinutes(int stored)
    {
        if (stored == 0) return 0;
        if (stored == 5 || stored < MinimumFallbackMinutes) return DefaultFallbackMinutes;
        return stored;
    }

    /// <summary>文件变化事件（Windows 上是 FileSystemWatcher）。</summary>
    public RefreshAction OnFileEvent(DateTimeOffset? at = null)
    {
        var date = at ?? DateTimeOffset.UtcNow;
        LastEventTime = date;
        FirstUnhandledEventTime ??= date;
        if (IsAsleep || IsLowPowerMode || IsSystemBusy)
        {
            PendingWakeRefresh = true;
            return RefreshAction.None;
        }
        if (IsRefreshing)
        {
            HasPendingEventWhileRefreshing = true;
            return RefreshAction.None;
        }
        // 已经排好的刷新不因为后续事件往后推。
        if (HasScheduledRefresh) return RefreshAction.None;
        return ScheduleFileEventRefresh(date, LastRefreshTime);
    }

    public void OnRefreshStarted(DateTimeOffset? at = null)
    {
        IsRefreshing = true;
        HasPendingEventWhileRefreshing = false;
        HasScheduledRefresh = false;
        FirstUnhandledEventTime = null;
    }

    public RefreshAction OnRefreshFinished(DateTimeOffset? at = null)
    {
        var date = at ?? DateTimeOffset.UtcNow;
        IsRefreshing = false;
        LastRefreshTime = date;
        var followUp = HasPendingEventWhileRefreshing;
        HasPendingEventWhileRefreshing = false;

        if (IsAsleep || IsLowPowerMode || IsSystemBusy)
        {
            // 结果已经过时，但要等唤醒 / 退出节电 / 空下来才能再刷（Mac 同款）。
            if (followUp) PendingWakeRefresh = true;
            return RefreshAction.None;
        }

        PendingWakeRefresh = false;
        return followUp ? ScheduleFileEventRefresh(date, date) : RefreshAction.None;
    }

    /// <summary>
    /// 面板打开时（Mac <c>shouldRefreshOnOpen</c>）：只有显示的还是启动缓存里的旧报告（或从没刷成过），
    /// 且没有刷新在跑，才立刻刷新；平时打开面板看到的就是后台刷好的结果。
    /// </summary>
    public bool ShouldRefreshOnOpen(bool isStaleReport = false) =>
        !IsRefreshing && (isStaleReport || LastRefreshTime is null);

    /// <summary>系统将要睡眠：引擎会取消已挂的计时器，这里记住唤醒后要补刷（Mac <c>onSleep</c>）。</summary>
    public void OnSleep()
    {
        IsAsleep = true;
        DeferScheduledRefresh();
    }

    public RefreshAction OnWake(DateTimeOffset? at = null)
    {
        var date = at ?? DateTimeOffset.UtcNow;
        IsAsleep = false;
        if (IsSystemBusy)
        {
            PendingWakeRefresh = true;
            return RefreshAction.None;
        }
        if (IsLowPowerMode) return RefreshAction.None;
        return ResumeIfIdle(date);
    }

    /// <summary>系统繁忙状态变化（Mac <c>onSystemBusyChanged</c>）：空下来后补上推迟的刷新。</summary>
    public RefreshAction OnSystemBusyChanged(bool busy, DateTimeOffset? at = null)
    {
        IsSystemBusy = busy;
        return busy ? RefreshAction.None : ResumeIfIdle(at ?? DateTimeOffset.UtcNow);
    }

    /// <summary>到点要刷新时系统正忙：记下来，空下来再刷（Mac <c>deferForBusy</c>）。</summary>
    public void DeferForBusy()
    {
        PendingWakeRefresh = true;
        HasScheduledRefresh = false;
    }

    /// <summary>节电模式开关：打开时把已挂的刷新转成恢复后补刷（引擎负责取消计时器）。</summary>
    public RefreshAction OnLowPowerModeChanged(bool enabled, DateTimeOffset? at = null)
    {
        var date = at ?? DateTimeOffset.UtcNow;
        IsLowPowerMode = enabled;
        if (enabled)
        {
            DeferScheduledRefresh();
            return RefreshAction.None;
        }
        return ResumeIfIdle(date);
    }

    private void DeferScheduledRefresh()
    {
        if (HasScheduledRefresh || HasPendingEventWhileRefreshing) PendingWakeRefresh = true;
        HasScheduledRefresh = false;
    }

    /// <summary>睡眠、节电、繁忙都解除后补上推迟的刷新；正在刷新时把补刷留给 <see cref="OnRefreshFinished"/>。</summary>
    private RefreshAction ResumeIfIdle(DateTimeOffset date)
    {
        if (!PendingWakeRefresh && !HasPendingEventWhileRefreshing) return RefreshAction.None;
        if (IsAsleep || IsLowPowerMode || IsSystemBusy)
        {
            PendingWakeRefresh = true;
            return RefreshAction.None;
        }
        if (IsRefreshing)
        {
            HasPendingEventWhileRefreshing = true;
            PendingWakeRefresh = false;
            return RefreshAction.None;
        }
        PendingWakeRefresh = false;
        HasPendingEventWhileRefreshing = false;
        var minIntervalTarget = (LastRefreshTime ?? DateTimeOffset.MinValue) + BackgroundInterval;
        if (date >= minIntervalTarget) return RefreshAction.RefreshNow;
        var delay = minIntervalTarget - date;
        return Scheduled(delay < BackgroundInterval ? delay : BackgroundInterval);
    }

    private RefreshAction Scheduled(TimeSpan delay)
    {
        HasScheduledRefresh = true;
        return RefreshAction.Schedule(delay > TimeSpan.Zero ? delay : TimeSpan.Zero);
    }

    public RefreshAction OnFallbackTimerFired(DateTimeOffset? at = null)
    {
        var date = at ?? DateTimeOffset.UtcNow;
        if (FallbackMinutes <= 0) return RefreshAction.None;
        if (IsAsleep || IsLowPowerMode || IsSystemBusy)
        {
            PendingWakeRefresh = true;
            return RefreshAction.None;
        }
        if (IsRefreshing)
        {
            HasPendingEventWhileRefreshing = true;
            return RefreshAction.None;
        }
        var elapsed = date - (LastRefreshTime ?? DateTimeOffset.MinValue);
        // 负数：上次刷新之后系统时间被调回过。
        return elapsed >= TimeSpan.FromMinutes(FallbackMinutes) || elapsed < TimeSpan.Zero
            ? RefreshAction.RefreshNow
            : RefreshAction.None;
    }
}

/// <summary>保存下来的运行时间，用当前时钟核对。</summary>
internal static class ScheduleClock
{
    /// <summary>比现在晚一天以上，说明是系统时间不对时存下的；等到那时可能要好几年，所以当作没有。</summary>
    public static DateTimeOffset? Plausible(DateTimeOffset? saved, DateTimeOffset now) =>
        saved is { } s && s - now <= TimeSpan.FromDays(1) ? saved : null;
}

/// <summary>发布到网站（spec Part B3 &amp; B4）的纯调度决策。</summary>
public static class PublishSchedule
{
    /// <summary>失败后最小重试间隔。</summary>
    public static readonly TimeSpan FailureRetryBackoff = TimeSpan.FromSeconds(3600);

    public static readonly TimeSpan DailyInterval = TimeSpan.FromSeconds(86400);

    public static readonly TimeSpan WeeklyInterval = TimeSpan.FromSeconds(7 * 86400);

    public static bool ShouldPublish(
        bool enabled,
        string repoPath,
        PublishFrequency frequency,
        DateTimeOffset? lastSuccessAt,
        DateTimeOffset? lastAttemptAt,
        DateTimeOffset? now = null,
        TimeZoneInfo? timeZone = null)
    {
        if (!enabled) return false;
        if (string.IsNullOrWhiteSpace(repoPath)) return false;

        var n = now ?? DateTimeOffset.UtcNow;
        lastSuccessAt = ScheduleClock.Plausible(lastSuccessAt, n);
        lastAttemptAt = ScheduleClock.Plausible(lastAttemptAt, n);

        // Backoff: 上次尝试是失败（在上次成功之后，或从来没有成功过），至少等 1 小时再试。
        if (lastAttemptAt is { } attempt)
        {
            var wasFailure = lastSuccessAt is null || attempt > lastSuccessAt.Value;
            if (wasFailure && n - attempt < FailureRetryBackoff) return false;
        }

        // 从未成功过且已过退避：立刻发布。
        if (lastSuccessAt is not { } success) return true;

        // 时钟回拨保护。
        if (n < success) return false;

        var tz = timeZone ?? TimeZoneInfo.Local;
        switch (frequency)
        {
            case PublishFrequency.Daily:
                return n - success >= DailyInterval;
            case PublishFrequency.Weekly:
                return n - success >= WeeklyInterval;
            default:
            {
                var s = TimeZoneInfo.ConvertTime(success, tz);
                var c = TimeZoneInfo.ConvertTime(n, tz);
                return c.Year > s.Year || (c.Year == s.Year && c.Month > s.Month);
            }
        }
    }
}

/// <summary>家庭用量上报（spec batch 2）的纯调度决策。</summary>
public static class FamilyReportSchedule
{
    /// <summary>两次成功上报之间至少 15 分钟。</summary>
    public static readonly TimeSpan SuccessInterval = TimeSpan.FromMinutes(15);

    /// <summary>失败后至少等 30 分钟再试。</summary>
    public static readonly TimeSpan FailureRetryBackoff = TimeSpan.FromMinutes(30);

    private static readonly string[] LocalHostSuffixes =
    [
        ".local",
        ".lan",
        ".internal",
        ".home.arpa",
        ".ts.net",
    ];

    private static readonly Regex AuthorityHostRegex = new(
        @"^https?://(?:[^/@]*@)?(\[[^\]]+\]|[^/:?#]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// 校验服务器 URL 是否允许：
    /// - 任意有效 host 的 https://
    /// - http:// 仅限回环（localhost / 127.0.0.0/8 / ::1）、RFC 1918 私网、Tailscale/CGNAT（100.64.0.0/10）、
    ///   IPv6 链路本地（fe80::/10）与 ULA（fc00::/7），以及内网主机名（*.local / *.lan / *.internal / *.home.arpa / *.ts.net / 单标签主机名）。
    /// 严格拒绝公网明文 http://。
    /// </summary>
    public static bool IsAllowedFamilyServerUrl(string urlString) => ClassifyUrl(urlString).Allowed;

    /// <summary>是否为允许的非回环局域网 / Tailscale 明文 http:// 地址。</summary>
    public static bool IsPlaintextLanHttpUrl(string urlString)
    {
        var result = ClassifyUrl(urlString);
        return result.Allowed && result.IsLanHttp;
    }

    /// <summary>校验服务器 URL（HTTPS 或允许的本地 / 私网 / Tailscale HTTP）。</summary>
    public static bool IsValidUrl(string urlString) => IsAllowedFamilyServerUrl(urlString);

    private static (bool Allowed, bool IsLanHttp) ClassifyUrl(string? urlString)
    {
        if (string.IsNullOrWhiteSpace(urlString)) return (false, false);
        var trimmed = urlString.Trim();
        foreach (var ch in trimmed)
        {
            if (char.IsWhiteSpace(ch)) return (false, false);
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return (false, false);
        var scheme = uri.Scheme.ToLowerInvariant();
        if (scheme is not ("https" or "http")) return (false, false);

        var rawHost = uri.Host;
        if (string.IsNullOrEmpty(rawHost)) return (false, false);
        if (rawHost.StartsWith('[') && rawHost.EndsWith(']') && rawHost.Length >= 2)
        {
            rawHost = rawHost[1..^1];
        }

        var host = rawHost.ToLowerInvariant();
        var norm = host.EndsWith('.') ? host[..^1] : host;
        if (norm.Length == 0 || norm.StartsWith('.') || norm.EndsWith('.') || norm.Contains("..", StringComparison.Ordinal))
        {
            return (false, false);
        }

        if (scheme == "https") return (true, false);

        // 提取原始 authority host，拦截 System.Uri 把整数/十六进制 IP（如 http://134744072）悄悄转为 IPv4 的绕过。
        var origMatch = AuthorityHostRegex.Match(trimmed);
        var origHost = origMatch.Success ? origMatch.Groups[1].Value.ToLowerInvariant() : "";
        if (origHost.StartsWith('[') && origHost.EndsWith(']') && origHost.Length >= 2)
        {
            origHost = origHost[1..^1];
        }
        var origNorm = origHost.EndsWith('.') ? origHost[..^1] : origHost;

        if (TryParseStrictIPv4(origNorm, out var b0, out var b1, out _, out _))
        {
            return ClassifyIPv4(b0, b1);
        }

        if (uri.HostNameType == UriHostNameType.IPv4)
        {
            return (false, false);
        }

        if (norm.Contains(':'))
        {
            var pctIdx = norm.IndexOf('%');
            var ipCandidate = pctIdx >= 0 ? norm[..pctIdx] : norm;
            if (IPAddress.TryParse(ipCandidate, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (ip.IsIPv4MappedToIPv6)
                {
                    var v4 = ip.MapToIPv4().GetAddressBytes();
                    return ClassifyIPv4(v4[0], v4[1]);
                }
                if (IPAddress.IsLoopback(ip))
                {
                    return (true, false);
                }
                var bytes = ip.GetAddressBytes();
                if ((bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0x80) || ((bytes[0] & 0xfe) == 0xfc))
                {
                    return (true, true);
                }
            }
            return (false, false);
        }

        if (norm.Contains('%')) return (false, false);

        if (norm == "localhost") return (true, false);

        foreach (var suffix in LocalHostSuffixes)
        {
            if (norm.EndsWith(suffix, StringComparison.Ordinal) && norm.Length > suffix.Length)
            {
                var prefix = norm[..^suffix.Length];
                if (prefix.Length > 0 && !prefix.EndsWith('.') && AllValidHostLabels(prefix))
                {
                    return (true, true);
                }
                return (false, false);
            }
        }

        if (!norm.Contains('.'))
        {
            if (IsValidHostLabel(norm) && ContainsAsciiLetter(norm) && !IsHexIntegerLiteral(norm))
            {
                return (true, true);
            }
            return (false, false);
        }

        return (false, false);
    }

    private static (bool Allowed, bool IsLanHttp) ClassifyIPv4(byte b0, byte b1)
    {
        if (b0 == 127) return (true, false);
        if (b0 == 10
            || (b0 == 172 && b1 >= 16 && b1 <= 31)
            || (b0 == 192 && b1 == 168)
            || (b0 == 100 && b1 >= 64 && b1 <= 127))
        {
            return (true, true);
        }
        return (false, false);
    }

    private static bool TryParseStrictIPv4(string host, out byte b0, out byte b1, out byte b2, out byte b3)
    {
        b0 = b1 = b2 = b3 = 0;
        var parts = host.Split('.');
        if (parts.Length != 4) return false;
        Span<byte> octets = stackalloc byte[4];
        for (var i = 0; i < 4; i++)
        {
            var part = parts[i];
            if (part.Length is 0 or > 3) return false;
            if (part.Length > 1 && part[0] == '0') return false;
            var val = 0;
            foreach (var ch in part)
            {
                if (ch is < '0' or > '9') return false;
                val = val * 10 + (ch - '0');
            }
            if (val > 255) return false;
            octets[i] = (byte)val;
        }
        b0 = octets[0];
        b1 = octets[1];
        b2 = octets[2];
        b3 = octets[3];
        return true;
    }

    private static bool AllValidHostLabels(string prefix)
    {
        foreach (var label in prefix.Split('.'))
        {
            if (!IsValidHostLabel(label)) return false;
        }
        return true;
    }

    private static bool IsValidHostLabel(string label)
    {
        if (label.Length is 0 or > 63) return false;
        static bool IsAlnum(char c) => (c is >= 'a' and <= 'z') || (c is >= '0' and <= '9');
        if (!IsAlnum(label[0]) || !IsAlnum(label[^1])) return false;
        foreach (var c in label)
        {
            if (!IsAlnum(c) && c != '-') return false;
        }
        return true;
    }

    private static bool ContainsAsciiLetter(string s)
    {
        foreach (var c in s)
        {
            if (c is >= 'a' and <= 'z') return true;
        }
        return false;
    }

    private static bool IsHexIntegerLiteral(string s)
    {
        if (!s.StartsWith("0x", StringComparison.Ordinal) || s.Length <= 2) return false;
        for (var i = 2; i < s.Length; i++)
        {
            var c = s[i];
            if (!((c is >= '0' and <= '9') || (c is >= 'a' and <= 'f'))) return false;
        }
        return true;
    }

    public static bool ShouldReport(
        bool enabled,
        bool hasToken,
        string url,
        DateTimeOffset? lastSuccessAt,
        DateTimeOffset? lastAttemptAt,
        DateTimeOffset? now = null,
        bool noNetwork = false)
    {
        if (!enabled) return false;
        if (!hasToken) return false;
        if (!IsValidUrl(url)) return false;
        if (noNetwork) return false;

        var n = now ?? DateTimeOffset.UtcNow;
        lastSuccessAt = ScheduleClock.Plausible(lastSuccessAt, n);
        lastAttemptAt = ScheduleClock.Plausible(lastAttemptAt, n);

        if (lastAttemptAt is { } attempt)
        {
            var wasFailure = lastSuccessAt is null || attempt > lastSuccessAt.Value;
            if (wasFailure && n - attempt < FailureRetryBackoff) return false;
        }

        if (lastSuccessAt is not { } success) return true;

        if (n < success) return false;
        return n - success >= SuccessInterval;
    }
}

public enum FamilyReportStatusStateKind
{
    NoNetwork,
    NoServer,
    InProgress,
    MissingToken,
    Failed,
    LastReported,
    Never,
}

public sealed record FamilyReportStatusState(FamilyReportStatusStateKind Kind, string? Error, DateTimeOffset? Date);

public static class FamilyReportStatus
{
    public static FamilyReportStatusState State(
        string url, bool hasToken, bool isReporting, string? lastError, DateTimeOffset? lastSuccessAt, bool noNetwork)
    {
        if (noNetwork) return new FamilyReportStatusState(FamilyReportStatusStateKind.NoNetwork, null, null);
        var trimmed = url.Trim();
        if (trimmed.Length == 0 || !FamilyReportSchedule.IsValidUrl(trimmed))
        {
            return new FamilyReportStatusState(FamilyReportStatusStateKind.NoServer, null, null);
        }
        if (isReporting) return new FamilyReportStatusState(FamilyReportStatusStateKind.InProgress, null, null);
        if (!hasToken) return new FamilyReportStatusState(FamilyReportStatusStateKind.MissingToken, null, null);
        if (lastError is { } err) return new FamilyReportStatusState(FamilyReportStatusStateKind.Failed, err, null);
        if (lastSuccessAt is { } success) return new FamilyReportStatusState(FamilyReportStatusStateKind.LastReported, null, success);
        return new FamilyReportStatusState(FamilyReportStatusStateKind.Never, null, null);
    }

    public static string Text(
        string url, bool hasToken, bool isReporting, string? lastError, DateTimeOffset? lastSuccessAt,
        bool noNetwork, DateTimeOffset? now = null, string? language = null)
    {
        var state = State(url, hasToken, isReporting, lastError, lastSuccessAt, noNetwork);
        var lang = language ?? L10n.CurrentLanguage;
        return state.Kind switch
        {
            FamilyReportStatusStateKind.NoNetwork => L10n.TrL(lang, "settings.family.status.no_network"),
            FamilyReportStatusStateKind.NoServer => L10n.TrL(lang, "settings.family.status.no_server"),
            FamilyReportStatusStateKind.InProgress => L10n.TrL(lang, "settings.family.status.in_progress"),
            FamilyReportStatusStateKind.MissingToken => L10n.TrL(lang, "settings.family.status.missing_token"),
            FamilyReportStatusStateKind.Failed => L10n.TrL(lang, "settings.family.status.failed", state.Error ?? ""),
            FamilyReportStatusStateKind.LastReported =>
                L10n.TrL(lang, "settings.family.status.last_reported", RelativeText(state.Date!.Value, now ?? DateTimeOffset.UtcNow, lang)),
            _ => L10n.TrL(lang, "settings.family.status.never"),
        };
    }

    /// <summary>相对时间（"5 minutes ago"），近似 Swift 的 RelativeDateTimeFormatter(.full)。</summary>
    public static string RelativeText(DateTimeOffset date, DateTimeOffset now, string? language)
    {
        var lang = language ?? L10n.CurrentLanguage;
        var delta = now - date;
        var future = delta < TimeSpan.Zero;
        var span = future ? -delta : delta;
        if (span.TotalSeconds < 60)
        {
            if (lang.StartsWith("zh", StringComparison.Ordinal)) return future ? "片刻后" : "刚刚";
            if (lang.StartsWith("fr", StringComparison.Ordinal)) return future ? "dans un instant" : "à l'instant";
            if (lang.StartsWith("ja", StringComparison.Ordinal)) return future ? "まもなく" : "たった今";
            if (lang.StartsWith("de", StringComparison.Ordinal)) return future ? "in einem Moment" : "gerade eben";
            if (lang.StartsWith("es", StringComparison.Ordinal)) return future ? "en un momento" : "justo ahora";
            if (lang.StartsWith("hi", StringComparison.Ordinal)) return future ? "कुछ ही देर में" : "अभी-अभी";
            return future ? "in a moment" : "just now";
        }
        // 7–29 天按周说（Mac 的 RelativeDateTimeFormatter 有「周」这一档）。
        var (value, unit) = span.TotalMinutes < 60 ? ((int)span.TotalMinutes, "minute")
            : span.TotalHours < 24 ? ((int)span.TotalHours, "hour")
            : span.TotalDays < 7 ? ((int)span.TotalDays, "day")
            : span.TotalDays < 30 ? ((int)(span.TotalDays / 7), "week")
            : span.TotalDays < 365 ? ((int)(span.TotalDays / 30), "month")
            : ((int)(span.TotalDays / 365), "year");
        var num = value.ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (lang.StartsWith("zh", StringComparison.Ordinal))
        {
            var names = new Dictionary<string, string>
            {
                ["minute"] = "分钟", ["hour"] = "小时", ["day"] = "天", ["week"] = "周", ["month"] = "个月", ["year"] = "年",
            };
            return future ? $"{num} {names[unit]}后" : $"{num} {names[unit]}前";
        }
        if (lang.StartsWith("fr", StringComparison.Ordinal))
        {
            var names = new Dictionary<string, string>
            {
                ["minute"] = "minute", ["hour"] = "heure", ["day"] = "jour", ["week"] = "semaine",
                ["month"] = "mois", ["year"] = "an",
            };
            // 「mois」单复数同形。
            var plural = value > 1 && unit is not "month" ? "s" : "";
            return future ? $"dans {num} {names[unit]}{plural}" : $"il y a {num} {names[unit]}{plural}";
        }
        if (lang.StartsWith("ja", StringComparison.Ordinal))
        {
            var names = new Dictionary<string, string>
            {
                ["minute"] = "分", ["hour"] = "時間", ["day"] = "日", ["week"] = "週間", ["month"] = "か月", ["year"] = "年",
            };
            return future ? $"{num}{names[unit]}後" : $"{num}{names[unit]}前";
        }
        if (lang.StartsWith("de", StringComparison.Ordinal))
        {
            var names = new Dictionary<string, (string One, string Many)>
            {
                ["minute"] = ("Minute", "Minuten"), ["hour"] = ("Stunde", "Stunden"),
                ["day"] = ("Tag", "Tagen"), ["week"] = ("Woche", "Wochen"), ["month"] = ("Monat", "Monaten"),
                ["year"] = ("Jahr", "Jahren"),
            };
            var word = value == 1 ? names[unit].One : names[unit].Many;
            return future ? $"in {num} {word}" : $"vor {num} {word}";
        }
        if (lang.StartsWith("es", StringComparison.Ordinal))
        {
            var names = new Dictionary<string, (string One, string Many)>
            {
                ["minute"] = ("minuto", "minutos"), ["hour"] = ("hora", "horas"),
                ["day"] = ("día", "días"), ["week"] = ("semana", "semanas"), ["month"] = ("mes", "meses"),
                ["year"] = ("año", "años"),
            };
            var word = value == 1 ? names[unit].One : names[unit].Many;
            return future ? $"en {num} {word}" : $"hace {num} {word}";
        }
        if (lang.StartsWith("hi", StringComparison.Ordinal))
        {
            var names = new Dictionary<string, (string One, string Many)>
            {
                ["minute"] = ("मिनट", "मिनट"), ["hour"] = ("घंटा", "घंटे"),
                ["day"] = ("दिन", "दिन"), ["week"] = ("सप्ताह", "सप्ताह"), ["month"] = ("महीना", "महीने"),
                ["year"] = ("साल", "साल"),
            };
            var word = value == 1 ? names[unit].One : names[unit].Many;
            return future ? $"{num} {word} में" : $"{num} {word} पहले";
        }
        var en = value == 1 ? unit : unit + "s";
        return future ? $"in {num} {en}" : $"{num} {en} ago";
    }
}

/// <summary>
/// 旧版家庭设置的一次性迁移：早期版本 `familyReportURL` 有内置默认值 `https://usage.paytonpei.top`，
/// 曾经启用但没写过 URL 的老用户迁移一次。
/// </summary>
public static class FamilyReportMigration
{
    public const string LegacyDefaultUrl = "https://usage.paytonpei.top";

    /// <summary>返回是否真的写入了 URL。</summary>
    public static bool Migrate(AppSettings? settings = null)
    {
        var store = settings ?? AppSettings.ForLaunch();
        if (store.Bool(SettingsKeys.FamilyReportMigrationDone, false)) return false;
        try
        {
            var isEnabled = store.Bool(SettingsKeys.FamilyReportEnabled, false);
            var hasStoredUrl = store.Raw(SettingsKeys.FamilyReportUrl) is not null;
            if (isEnabled && !hasStoredUrl)
            {
                store.Set(SettingsKeys.FamilyReportUrl, LegacyDefaultUrl);
                return true;
            }
            return false;
        }
        finally
        {
            store.Set(SettingsKeys.FamilyReportMigrationDone, true);
        }
    }
}

/// <summary>首次扫描提示：没有报告且耗时 ≥ 3 秒时展示。</summary>
public static class FirstScanHint
{
    public static readonly TimeSpan Threshold = TimeSpan.FromSeconds(3.0);

    public static bool ShouldShow(bool hasReport, TimeSpan elapsed) => !hasReport && elapsed >= Threshold;

    public static bool ShouldShow(bool hasReport, double elapsedSeconds) =>
        ShouldShow(hasReport, TimeSpan.FromSeconds(elapsedSeconds));

    public static bool ShouldShow(UsageReport? report, TimeSpan elapsed) => ShouldShow(report is not null, elapsed);

    public static bool ShouldShow(UsageReport? report, double elapsedSeconds) =>
        ShouldShow(report is not null, TimeSpan.FromSeconds(elapsedSeconds));

    public static bool ShouldShowHint(bool hasReport, TimeSpan elapsed) => ShouldShow(hasReport, elapsed);

    public static bool ShouldShowHint(UsageReport? report, TimeSpan elapsed) => ShouldShow(report, elapsed);

    /// <summary>首次扫描解释文案。</summary>
    public static string Explanation(string? language = null) => L10n.TrL(language, "menu.first_scan_hint");

    /// <summary>已用时间文案（如 "已用 12 秒" / "12 s elapsed" / "12 s écoulées"）。</summary>
    public static string ElapsedText(int seconds, string? language = null) =>
        L10n.TrL(language, "menu.first_scan_elapsed", Math.Max(0, seconds));

    public static string ElapsedText(TimeSpan elapsed, string? language = null) =>
        ElapsedText((int)Math.Max(0, Math.Floor(elapsed.TotalSeconds)), language);
}

/// <summary>磁盘页刷新状态：刷新时始终保留上一份报告。</summary>
public sealed class DiskReportState
{
    public DiskReport? Report { get; private set; }
    public bool IsLoading { get; private set; }

    public DiskReportState(DiskReport? report = null) => Report = report;

    public bool HasReport => Report is not null;

    public bool IsRescanning => HasReport && IsLoading;

    public bool BeginRefresh()
    {
        if (IsLoading) return false;
        IsLoading = true;
        return true;
    }

    public void FinishRefresh(DiskReport? report = null)
    {
        if (report is not null) Report = report;
        IsLoading = false;
    }

    public bool IsStale(TimeSpan? maxAge = null, DateTimeOffset? now = null)
    {
        if (Report is not { } report) return true;
        var date = ReportDates.ParseTimestamp(report.ScannedAt ?? report.GeneratedAt);
        if (date is null) return true;
        return (now ?? DateTimeOffset.UtcNow) - date.Value > (maxAge ?? TimeSpan.FromHours(6));
    }
}

public static class DiskScanCaption
{
    public static string Text(DiskReport report, DateTimeOffset? now = null)
    {
        var date = ReportDates.ParseTimestamp(report.ScannedAt ?? report.GeneratedAt);
        if (date is null) return L10n.Tr("disk.scan_time_unknown");
        var seconds = Math.Max(0, ((now ?? DateTimeOffset.UtcNow) - date.Value).TotalSeconds);
        if (seconds < 60) return L10n.Tr("disk.scanned_just_now");
        if (seconds < 3600) return L10n.Tr("disk.scanned_min_ago", (int)(seconds / 60));
        if (seconds < 86400) return L10n.Tr("disk.scanned_hr_ago", (int)(seconds / 3600));
        var days = (int)(seconds / 86400);
        return days == 1 ? L10n.Tr("disk.scanned_day_ago", days) : L10n.Tr("disk.scanned_days_ago", days);
    }
}

/// <summary>云端同步指纹：totals + quota 百分比的稳定字符串。</summary>
public static class SyncFingerprint
{
    public static string Make(UsageReport report)
    {
        var parts = new List<string>
        {
            $"cost:{(long)Math.Round(report.Totals.Cost * 100, MidpointRounding.AwayFromZero)}",
            $"tokens:{report.Totals.Tokens.Total}",
            $"sessions:{report.Totals.Sessions}",
        };

        var windows = report.QuotaWindows ?? new Dictionary<string, QuotaWindow>();
        foreach (var agent in windows.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            var window = windows[agent];
            parts.Add($"{agent}.weekly:{Percent(window.WeeklyUsedPercent)}");
            if (window.WeeklyUsed is { } used && window.WeeklyLimit is { } limit)
            {
                parts.Add($"{agent}.weekly_count:{Rounded(used)}/{Rounded(limit)}");
            }
            parts.Add($"{agent}.five:{Percent(window.FiveHourUsedPercent)}");
            var extras = (window.ExtraWindows ?? []).OrderBy(e => e.Id, StringComparer.Ordinal);
            foreach (var extra in extras)
            {
                parts.Add($"{agent}.{extra.Id}:{Percent(extra.UsedPercent)}");
            }
        }
        // Mac 的 ProviderBalance.id 是「provider-currency」。
        foreach (var (id, balance) in (report.ProviderBalances ?? [])
                     .Select(b => (Id: $"{b.Provider}-{b.Currency}", b.Balance))
                     .OrderBy(b => b.Id, StringComparer.Ordinal))
        {
            parts.Add($"bal.{id}:{Rounded(balance * 100)}");
        }
        return string.Join("|", parts);
    }

    private static string Percent(double? value) => value is { } v ? Rounded(v) : "-";

    private static string Rounded(double value) =>
        ((long)Math.Round(value, MidpointRounding.AwayFromZero)).ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>菜单栏（Windows 上是托盘 tooltip）文本生成器：纯逻辑，方便测试。</summary>
public static class MenuBarText
{
    /// <summary>金额：金额优先，开启 <paramref name="showRange"/> 且为固定窗口时显示后缀（如 `$3,057 · 30d`）。</summary>
    public static string Make(double cost, string currency, TimeRange range, bool showRange = true)
    {
        var amount = Fmt.MenuBarMoney(cost, currency);
        var suffix = showRange ? range.MenuBarSuffix() : null;
        return string.IsNullOrEmpty(suffix) ? amount : $"{amount} · {suffix}";
    }

    /// <summary>Token：紧凑数字，可选带 `tok` 单位与时间范围后缀（如 `23.5B tok · 30d`）。</summary>
    public static string Make(long tokens, TimeRange range, string? language = null, bool includeUnit = true,
        bool showRange = true)
    {
        var formatted = language is null ? Fmt.MenuBarTokens(tokens) : Fmt.MenuBarTokens(tokens, language);
        if (includeUnit) formatted += " tok";
        var suffix = showRange ? range.MenuBarSuffix() : null;
        return string.IsNullOrEmpty(suffix) ? formatted : $"{formatted} · {suffix}";
    }

    /// <summary>统一入口，支持按模式格式化。</summary>
    public static string Make(MenuBarMode mode, double cost, long tokens, string currency, TimeRange range,
        string? language = null, bool includeUnit = true, bool showRange = true) =>
        mode == MenuBarMode.Tokens
            ? Make(tokens, range, language, includeUnit, showRange)
            : Make(cost, currency, range, showRange);
}
