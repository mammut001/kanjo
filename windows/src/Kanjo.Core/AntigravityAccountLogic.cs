namespace Kanjo.Core;

/// <summary>账号行右侧该给什么（Swift <c>AntigravityAccountButtonState</c>）。</summary>
public enum AntigravityAccountButtonState
{
    /// <summary>就是现在登录的账号：不给按钮。</summary>
    Current,
    /// <summary>有保存的登录，可以一键切换。</summary>
    CanSwitch,
    /// <summary>还没有保存过登录。</summary>
    NeedSignInOnce,
}

public static class AntigravityAccountLogic
{
    public static AntigravityAccountButtonState ButtonState(AntigravityAccount account, string? currentEmail)
    {
        if (IsCurrent(account, currentEmail)) return AntigravityAccountButtonState.Current;
        return account.SavedLogin
            ? AntigravityAccountButtonState.CanSwitch
            : AntigravityAccountButtonState.NeedSignInOnce;
    }

    /// <summary>邮箱大小写不敏感地比较。</summary>
    public static bool IsCurrent(AntigravityAccount account, string? currentEmail) =>
        currentEmail is not null && account.Email.ToLowerInvariant() == currentEmail.ToLowerInvariant();

    public static string LocalPart(string email)
    {
        var at = email.IndexOf('@');
        return at >= 0 ? email[..at] : email;
    }

    /// <summary>两个账号 local part 相同时显示完整邮箱，否则只显示 local part。</summary>
    public static string DisplayName(string email, IReadOnlyList<string> emails)
    {
        var lp = LocalPart(email);
        var lower = email.ToLowerInvariant();
        var shares = emails.Any(e =>
            !e.Equals(email, StringComparison.OrdinalIgnoreCase) &&
            LocalPart(e).Equals(lp, StringComparison.Ordinal));
        return shares ? email : lp;
    }

    public static string DisplayName(AntigravityAccount account, IReadOnlyList<AntigravityAccount> accounts) =>
        DisplayName(account.Email, accounts.Select(a => a.Email).ToList());

    /// <summary>
    /// Agents 详情卡「按账号」要列的行（Mac <c>displayShares</c>）。用量非空时原样返回；
    /// 这个范围内没有用量时，把配置过的账号按零用量列出来，切换照样能点。
    /// </summary>
    public static IReadOnlyList<AntigravityAccountShare> DisplayShares(
        IReadOnlyList<AntigravityAccountShare> shares,
        IReadOnlyList<AntigravityAccount>? accounts)
    {
        if (shares.Count > 0) return shares;
        if (accounts is not { Count: > 0 }) return [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unique = accounts.Where(a => seen.Add(a.Email)).ToList();
        var emails = unique.Select(a => a.Email).ToList();
        return unique
            .Select(a => new AntigravityAccountShare(a.Email, DisplayName(a.Email, emails), 0, 0.0, 0, 0.0))
            .ToList();
    }

    /// <summary>额度卡账号分区的标题：按窗口类型说明起点。</summary>
    public static string SectionTitle(string windowKind, string windowStartFormatted, string? language = null) =>
        windowKind switch
        {
            "quota_week" => L10n.TrL(language, "overview.agy.title_quota_week", windowStartFormatted),
            "billing_cycle" => L10n.TrL(language, "overview.agy.title_billing_cycle", windowStartFormatted),
            _ => L10n.TrL(language, "overview.agy.title_last_7_days", windowStartFormatted),
        };

    /// <summary>
    /// 非当前账号最后一次看到的额度，一行：<c>5-hour 10% · Weekly 4% · as of 11/17, 21:30</c>。
    /// 没有窗口时返回 null。
    /// </summary>
    public static string? CompactQuotaText(AntigravityAccountQuota quota, TimeZoneInfo timezone,
        string? language = null)
    {
        if (quota.Windows.Count == 0) return null;
        var lang = language ?? L10n.CurrentLanguage;

        // OrderBy 是稳定排序：同一档里保持原来的顺序。
        var parts = quota.Windows
            .OrderBy(w => w.Id == "five_hour" ? 0 : w.Id == "weekly" ? 1 : 2)
            .Select(w => $"{WindowTitle(w, lang)} {PercentText(w.UsedPercent)}")
            .ToList();

        var stamp = ReportDates.ParseTimestamp(quota.CapturedAt) is { } captured
            ? Fmt.NumericDayTime(captured, timezone, lang)
            : quota.CapturedAt;
        parts.Add(L10n.TrL(lang, "overview.agy.as_of", stamp));
        return string.Join(" · ", parts);
    }

    private static string WindowTitle(ExtraQuotaWindow window, string language) => window.Id switch
    {
        "five_hour" => L10n.TrL(language, "overview.quota.five_hour"),
        "weekly" => L10n.TrL(language, "overview.quota.weekly"),
        _ => SubscriptionValue.ExtraWindowTitle(window, language),
    };

    private static string PercentText(double? raw) =>
        raw is { } p && double.IsFinite(p)
            ? $"{(int)Math.Round(Math.Clamp(p, 0, 100), MidpointRounding.AwayFromZero)}%"
            : "—";
}
