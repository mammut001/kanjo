namespace Kanjo.Core;

/// <summary>设置页的四个分页（对应 Mac 的 <c>SettingsTab</c>，顺序一致）。</summary>
public enum SettingsTab
{
    General,
    Subscriptions,
    Sync,
    Data,
}

/// <summary>分页的标题、锚点和选页 / 可见性规则（逐条照抄 Mac）。</summary>
public static class SettingsTabs
{
    public static IReadOnlyList<SettingsTab> All { get; } =
        [SettingsTab.General, SettingsTab.Subscriptions, SettingsTab.Sync, SettingsTab.Data];

    private static string RawValue(SettingsTab tab) => tab switch
    {
        SettingsTab.Subscriptions => "subscriptions",
        SettingsTab.Sync => "sync",
        SettingsTab.Data => "data",
        _ => "general",
    };

    public static string TitleKey(this SettingsTab tab) => $"settings.tab.{RawValue(tab)}";

    public static string Anchor(this SettingsTab tab) => $"settings:{RawValue(tab)}";

    /// <summary>打开设置时落在哪一页（Mac 的 <c>SettingsTab.initialTab</c>）。</summary>
    public static SettingsTab Initial(string? anchor, string? editingAgent)
    {
        if (editingAgent is not null) return SettingsTab.Subscriptions;
        if (anchor is null) return SettingsTab.General;
        if (anchor == RouteAnchors.SettingsBottom || anchor == SettingsTab.Subscriptions.Anchor() ||
            SubscriptionSettingsRoute.Parse(anchor) is not null)
        {
            return SettingsTab.Subscriptions;
        }
        if (anchor == SettingsTab.Sync.Anchor()) return SettingsTab.Sync;
        if (anchor == SettingsTab.Data.Anchor()) return SettingsTab.Data;
        return SettingsTab.General;
    }

    /// <summary>只有订阅页的锚点需要滚动（Mac 的 <c>shouldScroll</c>）。</summary>
    public static bool ShouldScroll(SettingsTab tab, string? anchor) =>
        tab == SettingsTab.Subscriptions && anchor is not null &&
        (anchor == RouteAnchors.SettingsBottom || SubscriptionSettingsRoute.Parse(anchor) is not null);

    /// <summary>
    /// 订阅页要列出哪些 agent：有订阅、有额度窗口、有账号的 Antigravity、正在编辑 / 由链接指向 /
    /// 刚从「添加订阅」里选中的。其余的收在菜单里（Mac 的 <c>visibleAgents</c>）。
    /// </summary>
    public static List<string> VisibleSubscriptionAgents(
        IEnumerable<string> allAgents, UsageReport report, string? editingAgent, string? routedAgent,
        string? addingAgent) =>
        allAgents.Where(agent =>
                report.Subscriptions?.ContainsKey(agent) == true ||
                report.QuotaWindows?.ContainsKey(agent) == true ||
                (agent == "antigravity" && report.AntigravityAccounts?.Accounts is { Count: > 0 }) ||
                agent == editingAgent || agent == routedAgent || agent == addingAgent)
            .ToList();
}
