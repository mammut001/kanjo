namespace Kanjo.Core;

/// <summary>
/// 配置写入：所有订阅 / 额度 / 家庭范围的改动都交给 CLI（`kanjo config set|unset`），
/// 参数构造在 <see cref="ConfigCommand"/> 里（和 Mac 版 ConfigCommand.swift 逐条对应）。
/// 缓存已知档位（`config plans --json`），失败时回退到内置档位表。
/// </summary>
public sealed class ConfigDataSource
{
    private readonly object _lock = new();
    private IReadOnlyDictionary<string, IReadOnlyList<KnownPlan>>? _cachedPlans;
    private bool _attempted;

    public Func<CliRunner> Runner { get; set; }

    public ConfigDataSource(Func<CliRunner> runner) => Runner = runner;

    public IReadOnlyDictionary<string, IReadOnlyList<KnownPlan>>? CachedPlans
    {
        get { lock (_lock) return _cachedPlans; }
    }

    /// <summary>读取各 agent 的已知档位；失败或空结果回退到内置表。结果缓存，只尝试一次。可能会起 CLI 进程。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<KnownPlan>> KnownPlans()
    {
        lock (_lock)
        {
            if (_attempted) return _cachedPlans ?? KnownPlan.FallbackPlans;
            _attempted = true;
        }
        var plans = KnownPlan.FallbackPlans;
        try
        {
            plans = Runner().KnownPlans();
        }
        catch (Exception)
        {
            // 用内置表。
        }
        lock (_lock) _cachedPlans = plans;
        return plans;
    }

    /// <summary>
    /// 预热档位表：**不阻塞调用线程**。开设置页时用这个 —— 起 CLI 要几十到几百毫秒，
    /// 放在 UI 线程上会让「打开设置」卡一下。已经有缓存在跑 / 跑过就什么都不做。
    /// 完成后调用 <paramref name="done"/>（经 <see cref="CompletionDispatcher"/> 切回 UI 线程）。
    /// </summary>
    public void BeginLoadKnownPlans(Action? done = null)
    {
        lock (_lock)
        {
            if (_attempted) return;
            _attempted = true; // 占位：避免并发重复起进程
        }
        Task.Run(() =>
        {
            var plans = KnownPlan.FallbackPlans;
            try
            {
                plans = Runner().KnownPlans();
            }
            catch (Exception)
            {
                // 用内置表。
            }
            lock (_lock) _cachedPlans = plans;
            if (done is not null) CompletionDispatcher(done);
        });
    }

    /// <summary>后台完成后的回调切换（UI 注入；Core 不认识 Avalonia）。</summary>
    public Action<Action> CompletionDispatcher { get; set; } = action => action();

    public void ResetCache()
    {
        lock (_lock)
        {
            _cachedPlans = null;
            _attempted = false;
        }
    }

    private void Execute(IReadOnlyList<string> arguments) => Runner().RunChecked(arguments, "config output");

    public void SetAnchorDay(string agent, int? day) =>
        Execute(ConfigCommand.Arguments(agent, day));

    /// <summary>和 ConfigDataSource.setSubscription 一样：价格、档位按需写入，未给价格时清掉覆盖，最后写续费日。</summary>
    public void SetSubscription(string agent, string? plan, double? monthlyPriceUsd, int? anchorDay)
    {
        foreach (var args in SubscriptionArguments(agent, plan, monthlyPriceUsd, anchorDay)) Execute(args);
    }

    public static IReadOnlyList<IReadOnlyList<string>> SubscriptionArguments(
        string agent, string? plan, double? monthlyPriceUsd, int? anchorDay)
    {
        var list = new List<IReadOnlyList<string>>();
        if (monthlyPriceUsd is { } price)
        {
            var text = price == Math.Round(price)
                ? ((long)Math.Round(price)).ToString(System.Globalization.CultureInfo.InvariantCulture)
                : price.ToString(System.Globalization.CultureInfo.InvariantCulture);
            list.Add(ConfigCommand.FieldArguments(agent, "monthly_price_usd", text));
        }
        if (!string.IsNullOrWhiteSpace(plan))
        {
            list.Add(ConfigCommand.FieldArguments(agent, "plan", plan));
        }
        if (monthlyPriceUsd is null)
        {
            list.Add(ConfigCommand.FieldArguments(agent, "monthly_price_usd", null));
        }
        if (anchorDay is { } day)
        {
            list.Add(ConfigCommand.Arguments(agent, day));
        }
        return list;
    }

    /// <summary>删除订阅：写入 <c>plan = "none"</c> 墓碑。只 unset 挡不住检测源和 attribution.toml。</summary>
    public void RemoveSubscription(string agent)
    {
        Execute(ConfigCommand.FieldArguments(agent, "plan", "none"));
        Execute(ConfigCommand.FieldArguments(agent, "monthly_price_usd", null));
        Execute(ConfigCommand.Arguments(agent, null));
    }

    /// <summary>重置：只清掉手动覆盖，让检测源重新接管。</summary>
    public void ResetSubscriptionOverrides(string agent)
    {
        Execute(ConfigCommand.FieldArguments(agent, "plan", null));
        Execute(ConfigCommand.FieldArguments(agent, "monthly_price_usd", null));
        Execute(ConfigCommand.Arguments(agent, null));
    }

    public void SetWeeklyReset(string agent, string? reset) =>
        Execute(ConfigCommand.QuotaResetArguments(agent, reset));

    public void SetFamilySince(string? since) =>
        Execute(ConfigCommand.FamilySinceArguments(since));

    public void SetFamilyAgents(string? agents) =>
        Execute(ConfigCommand.FamilyAgentsArguments(agents));

    public void SetWsl(bool enabled) =>
        Execute(ConfigCommand.WslArguments(enabled));

    public void SetAntigravityAccountPlan(string email, string? plan) =>
        Execute(ConfigCommand.AntigravityAccountPlanArguments(email, plan));

    /// <summary>Kanjo 支持的全部 31 个已知 agent（按显示名称排序，与 Mac 版 AgentColors.defaultLabels 一致）。</summary>
    public static IReadOnlyList<string> AllKnownAgents { get; } = AgentColors.DefaultLabels
        .OrderBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase)
        .ThenBy(kv => kv.Key, StringComparer.Ordinal)
        .Select(kv => kv.Key)
        .ToArray();

    /// <summary>
    /// 自定义家庭上报多选候选项：默认返回本地检测到 ∪ 已配置显式 ∪ 核心 8 个 agent；
    /// <paramref name="includeAll"/> 为 true 时展开补齐全部 31 个已知 agent。
    /// </summary>
    public static List<string> CustomAgentOptions(
        UsageReport? report,
        IReadOnlyList<string>? configuredAgents = null,
        bool includeAll = false) =>
        FamilyScopeText.SelectableAgents(report, configuredAgents, includeAll);
}

/// <summary>
/// 设置页的订阅 / 额度 agent 列表（对应 SettingsView.subscriptionAgentList）：
/// 先按报告里的花费顺序，再补只在订阅表里的，再补报告里出现过的，最后是已知 agent 的固定顺序。
/// </summary>
public static class SettingsAgentList
{
    /// <summary>已知 agent 的固定顺序（和 Swift 里的 knownOrder 一字不差）。</summary>
    public static readonly IReadOnlyList<string> KnownOrder =
    [
        "claude", "codex", "antigravity", "grok", "copilot", "minimax", "qwen", "commandcode", "opencode", "pi",
        "workbuddy", "workbuddy_ai", "grok_bot", "qoderwork", "qodercli", "qodercli_cn", "zcode", "kimicode", "musecode",
        "codebuddy", "qoder_ide", "hermes", "openclaw", "devin", "mimocode", "prime_agent", "omp", "deepseek_harness", "qwenwork",
        "trae", "trae_cn",
    ];

    public static List<string> SubscriptionAgents(UsageReport report, string? editingAgent = null)
    {
        var subs = report.Subscriptions?.Keys.ToHashSet(StringComparer.Ordinal)
                   ?? new HashSet<string>(StringComparer.Ordinal);
        var order = RangeCaptionBuilder.AgentOrder(report);
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var agent in order)
        {
            if (subs.Contains(agent) && seen.Add(agent)) list.Add(agent);
        }
        foreach (var agent in subs.OrderBy(a => a, StringComparer.Ordinal))
        {
            if (seen.Add(agent)) list.Add(agent);
        }
        foreach (var agent in order)
        {
            if (seen.Add(agent)) list.Add(agent);
        }
        foreach (var agent in KnownOrder)
        {
            if (seen.Add(agent)) list.Add(agent);
        }
        if (editingAgent is { Length: > 0 } editing && seen.Add(editing)) list.Add(editing);
        return list;
    }

    /// <summary>额度重置一节只列有订阅或有额度窗口的 agent。</summary>
    public static List<string> QuotaAgents(UsageReport report) =>
        SubscriptionAgents(report)
            .Where(a => report.Subscriptions?.ContainsKey(a) == true || report.QuotaWindows?.ContainsKey(a) == true)
            .ToList();
}

public enum FamilyScopeChoice
{
    All = 0,
    AllExceptAntigravity = 1,
    Antigravity = 2,
    Custom = 3,
}

/// <summary>家庭上报的当前范围描述（SettingsView.currentFamilyScopeText）。</summary>
public static class FamilyScopeText
{
    /// <summary>自定义多选的核心 agent 集合（和 Swift 的 familyCoreAgents 一字不差）。</summary>
    public static readonly IReadOnlyList<string> CoreAgents =
    [
        "claude", "codex", "antigravity", "grok", "opencode", "copilot", "qwen", "minimax",
    ];

    /// <summary>Kanjo 支持的全部 31 个已知 agent（按显示名称排序）。</summary>
    public static IReadOnlyList<string> AllKnownAgents => ConfigDataSource.AllKnownAgents;

    /// <summary>
    /// 新用户首次将家庭上报开关从 OFF 切到 ON 且尚未显式配置 family.agents 时，默认写入 "all"。
    /// 已有配置保持不变，向后兼容。
    /// </summary>
    public static bool ShouldDefaultAgentsToAllOnEnable(bool wasEnabled, bool isEnabled, UsageReport? report) =>
        !wasEnabled && isEnabled && report is not null && report.Config.Family?.Agents is null;

    public static FamilyScopeChoice Choice(IReadOnlyList<string>? agents)
    {
        if (agents is null || agents.Count == 0 || (agents.Count == 1 && agents[0] == "antigravity"))
            return FamilyScopeChoice.Antigravity;
        if (agents.Count == 1 && agents[0] == "all")
            return FamilyScopeChoice.All;
        if (agents.Count == 2 && agents.Contains("all") && agents.Contains("-antigravity"))
            return FamilyScopeChoice.AllExceptAntigravity;
        return FamilyScopeChoice.Custom;
    }

    public static IReadOnlyList<string> DetectedAgents(UsageReport? report) =>
        report is null ? Array.Empty<string>() : RangeCaptionBuilder.AgentOrder(report);

    /// <summary>
    /// 本地报告检测到的 agent ∪ 已配置的显式 agent ∪ 核心 agent 集合（去重、保持清晰顺序）。
    /// 当 <paramref name="includeAll"/> 为 true 时，额外补齐全部 31 个已知 agent（按显示名称排序）。
    /// 与 Mac 版 <c>SettingsView.familySelectableAgents</c> 逐条对应。
    /// </summary>
    public static List<string> SelectableAgents(
        UsageReport? report,
        IReadOnlyList<string>? configuredAgents = null,
        bool includeAll = false)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var agent in DetectedAgents(report))
        {
            if (seen.Add(agent)) result.Add(agent);
        }
        if (configuredAgents is not null)
        {
            foreach (var raw in configuredAgents)
            {
                var trimmed = raw.Trim();
                if (trimmed.Length == 0 ||
                    string.Equals(trimmed, "all", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith('-'))
                {
                    continue;
                }
                if (seen.Add(trimmed)) result.Add(trimmed);
            }
        }
        foreach (var agent in CoreAgents)
        {
            if (seen.Add(agent)) result.Add(agent);
        }
        if (includeAll)
        {
            foreach (var agent in AllKnownAgents)
            {
                if (seen.Add(agent)) result.Add(agent);
            }
        }
        return result;
    }

    /// <summary>
    /// 从预设切到「自定义选择…」时的初始勾选集合（永不为空）。
    /// 与 Mac 版 <c>SettingsView.initialCustomFamilyAgents</c> 逐条对应。
    /// </summary>
    public static HashSet<string> InitialCustomSelection(
        IReadOnlyList<string>? configuredAgents,
        IReadOnlyList<string> selectableAgents,
        IReadOnlyList<string> detectedAgents)
    {
        var baseAgents = detectedAgents.Count > 0 ? detectedAgents : selectableAgents;
        if (configuredAgents is null || configuredAgents.Count == 0 ||
            (configuredAgents.Count == 1 && configuredAgents[0] == "antigravity"))
        {
            return new HashSet<string>(StringComparer.Ordinal) { "antigravity" };
        }
        if (configuredAgents.Any(a => string.Equals(a, "all", StringComparison.OrdinalIgnoreCase)))
        {
            var excluded = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in configuredAgents)
            {
                if (entry.StartsWith('-'))
                {
                    var key = entry[1..].Trim();
                    if (key.Length > 0) excluded.Add(key);
                }
            }
            var fromBase = baseAgents.Where(a => !excluded.Contains(a)).ToList();
            if (fromBase.Count > 0) return new HashSet<string>(fromBase, StringComparer.Ordinal);

            var fromSelectable = selectableAgents.Where(a => !excluded.Contains(a)).ToList();
            if (fromSelectable.Count > 0) return new HashSet<string>(fromSelectable, StringComparer.Ordinal);

            return selectableAgents.Count > 0
                ? new HashSet<string>(StringComparer.Ordinal) { selectableAgents[0] }
                : new HashSet<string>(StringComparer.Ordinal) { "claude" };
        }

        var explicitAgents = configuredAgents
            .Select(a => a.Trim())
            .Where(a => a.Length > 0 &&
                        !string.Equals(a, "all", StringComparison.OrdinalIgnoreCase) &&
                        !a.StartsWith('-'))
            .ToList();
        if (explicitAgents.Count > 0)
        {
            return new HashSet<string>(explicitAgents, StringComparer.Ordinal);
        }
        if (baseAgents.Count > 0) return new HashSet<string>(baseAgents, StringComparer.Ordinal);
        return selectableAgents.Count > 0
            ? new HashSet<string>(StringComparer.Ordinal) { selectableAgents[0] }
            : new HashSet<string>(StringComparer.Ordinal) { "claude" };
    }

    public static List<string> OrderedCustomAgents(
        IReadOnlySet<string> selected,
        IReadOnlyList<string> selectableAgents)
    {
        var ordered = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var agent in selectableAgents)
        {
            if (selected.Contains(agent) && seen.Add(agent)) ordered.Add(agent);
        }
        foreach (var agent in selected.OrderBy(a => a, StringComparer.Ordinal))
        {
            if (seen.Add(agent)) ordered.Add(agent);
        }
        return ordered;
    }

    /// <summary>
    /// 勾选 / 取消勾选自定义集合里的一个 agent；试图取消最后一个已选 agent 时返回 null（阻止清空）。
    /// </summary>
    public static HashSet<string>? ToggleCustomAgent(
        IReadOnlySet<string> current,
        string agent,
        bool isSelected)
    {
        var next = new HashSet<string>(current, StringComparer.Ordinal);
        if (isSelected)
        {
            next.Add(agent);
        }
        else
        {
            if (next.Contains(agent) && next.Count <= 1) return null;
            next.Remove(agent);
        }
        return next.Count > 0 ? next : null;
    }

    public static string AgentsText(IReadOnlyList<string>? agents, string? language = null)
    {
        var lang = language ?? L10n.CurrentLanguage;
        return Choice(agents) switch
        {
            FamilyScopeChoice.All => L10n.TrL(lang, "settings.family.scope.agents_all"),
            FamilyScopeChoice.AllExceptAntigravity => L10n.TrL(lang, "settings.family.scope.agents_all_except_antigravity"),
            FamilyScopeChoice.Antigravity => L10n.TrL(lang, "settings.family.scope.agents_antigravity"),
            FamilyScopeChoice.Custom => L10n.TrL(lang, "settings.family.scope.agents_custom",
                string.Join(", ", agents ?? Array.Empty<string>())),
            _ => L10n.TrL(lang, "settings.family.scope.agents_antigravity"),
        };
    }

    public static string? ConfigArgumentForChoice(FamilyScopeChoice choice) => choice switch
    {
        FamilyScopeChoice.All => "all",
        FamilyScopeChoice.AllExceptAntigravity => "all,-antigravity",
        FamilyScopeChoice.Antigravity => null,
        _ => null,
    };

    public static string Make(FamilyConfig? config, string? language = null)
    {
        var lang = language ?? L10n.CurrentLanguage;
        var agentsText = AgentsText(config?.Agents, lang);
        var since = config?.Since;
        if (!string.IsNullOrEmpty(since))
        {
            return $"{agentsText} · {L10n.TrL(lang, "settings.family.scope.since_date", since)}";
        }
        return agentsText;
    }
}
