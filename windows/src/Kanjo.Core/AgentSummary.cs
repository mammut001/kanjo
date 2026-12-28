namespace Kanjo.Core;

/// <summary>Agent 视图中单条模型明细（匹配总览 ModelAggregation 口径，附带缓存命中率）。</summary>
public sealed record AgentModelRow(
    string Model,
    string Agent,
    Tokens Tokens,
    double Cost,
    double Credits,
    bool Estimated,
    double? CacheHitRate,
    PerfSummary? Perf = null)
{
    public string Id => $"{Agent}/{Model}";
}

/// <summary>Agent 在单个项目上的花费占比（「Where the money went」单段）。</summary>
public sealed record AgentProjectShare(
    string ProjectId,
    string ProjectName,
    double Cost,
    double Share)
{
    public string Id => ProjectId;
}

/// <summary>超出前 4 个项目后合并为「Others」的花费占比。</summary>
public sealed record AgentProjectOthers(
    int Count,
    double Cost,
    double Share);

/// <summary>超出前 8 个模型后合并为「Others (N)」的汇总。</summary>
public sealed record AgentModelOthers(
    int Count,
    long Tokens,
    double Cost);

/// <summary>Antigravity 单个账号在当前范围内的用量占比（对应 Mac <c>AntigravityAccountShare</c>）。</summary>
public sealed record AntigravityAccountShare(
    string? Email,
    string DisplayName,
    long Tokens,
    double CostUsd,
    long Messages,
    double Share)
{
    public string Id => Email ?? "__unattributed__";
    public bool IsUnattributed => Email is null;
}

/// <summary>Agent 视图单行数据（对应 Mac <c>AgentSummaryRow</c>）。</summary>
public sealed record AgentSummaryRow(
    string Agent,
    string Label,
    long Tokens,
    Tokens TokenBreakdown,
    double? CacheHitRate,
    double Cost,
    double Credits,
    double Share,
    Subscription? Subscription,
    double? Multiplier,
    RoList<QuotaRow> QuotaRows,
    RoList<AgentModelRow> Models,
    AgentModelOthers? OthersModel,
    RoList<AgentProjectShare> ProjectShares,
    AgentProjectOthers? OthersProjectShare,
    RoList<AntigravityAccountShare> AntigravityAccountShares,
    PerfSummary? Perf = null)
{
    public string Id => Agent;
}

/// <summary>Agent 视图顶部汇总与行列表（对应 Mac <c>AgentSummaryReport</c>）。</summary>
public sealed record AgentSummaryReport(
    double TotalCost,
    double TotalCredits,
    long TotalTokens,
    RoList<AgentSummaryRow> Rows);

/// <summary>
/// 按 agent 聚合当前范围内的用量、额度窗口、模型分布、项目流向与 Antigravity 账号分布（纯函数，无 UI 依赖）。
/// 对应 Mac 版 <c>AgentSummary.swift</c>。
/// </summary>
public static class AgentSummary
{
    public static DateTimeOffset QuotaReference(UsageReport report, DateTimeOffset now, bool isSnapshot)
    {
        if (!isSnapshot || report.QuotaWindows is not { Count: > 0 } windows) return now;
        var allExpired = windows.Values.All(w =>
            (ReportDates.ParseTimestamp(w.WeeklyResetsAt) ?? DateTimeOffset.MinValue) <= now);
        if (!allExpired) return now;

        DateTimeOffset? earliest = null;
        foreach (var w in windows.Values)
        {
            if (ReportDates.ParseTimestamp(w.FiveHourResetsAt) is { } r &&
                (earliest is null || r < earliest.Value))
            {
                earliest = r;
            }
        }
        if (earliest is { } minReset) return minReset.AddSeconds(-6660);
        return ReportDates.ParseTimestamp(report.GeneratedAt) ?? now;
    }

    /// <summary>缓存命中率：cache_read ÷ (input + cache_read)；分母为 0 时返回 null。</summary>
    public static double? CacheHitRate(Tokens tokens)
    {
        var denom = tokens.Input + tokens.CacheRead;
        return denom > 0 ? (double)tokens.CacheRead / denom : null;
    }

    public static AgentSummaryReport Build(
        UsageReport report,
        FilteredReport filtered,
        DateTimeOffset? now = null,
        DateTimeOffset? quotaNow = null,
        CycleUsage? cycleUsage = null,
        IReadOnlyList<ModelCost>? models = null,
        string? language = null)
    {
        var agentCost = new Dictionary<string, double>(StringComparer.Ordinal);
        var agentTokens = new Dictionary<string, long>(StringComparer.Ordinal);
        var agentCredits = new Dictionary<string, double>(StringComparer.Ordinal);
        var agentLabels = report.AgentLabels();

        // 1. 从项目（按日过滤后）汇总每个 agent 的花费、token 与 credits
        foreach (var fp in filtered.Projects)
        {
            foreach (var a in fp.ByAgent)
            {
                agentCost[a.Agent] = agentCost.GetValueOrDefault(a.Agent) + a.Cost;
                agentTokens[a.Agent] = agentTokens.GetValueOrDefault(a.Agent) + a.Tokens.Total;
                agentCredits[a.Agent] = agentCredits.GetValueOrDefault(a.Agent) + a.Credits;
                if (!agentLabels.TryGetValue(a.Agent, out var existing) || existing == a.Agent)
                {
                    agentLabels[a.Agent] = a.Label;
                }
            }
        }

        // 2. 从 unattributed / excluded 桶中补齐对应 agent 的花费、token 与 credits
        foreach (var bucket in new[] { filtered.Unattributed, filtered.Excluded })
        {
            foreach (var (agent, usage) in bucket.UsageByAgent(filtered.Spec))
            {
                agentCost[agent] = agentCost.GetValueOrDefault(agent) + usage.Cost;
                agentTokens[agent] = agentTokens.GetValueOrDefault(agent) + usage.Tokens;
                agentCredits[agent] = agentCredits.GetValueOrDefault(agent) + usage.Credits;
            }
        }
        foreach (var s in filtered.Unattributed.SessionsDetail.Concat(filtered.Excluded.SessionsDetail))
        {
            if (!agentLabels.TryGetValue(s.Agent, out var existing) || existing == s.Agent)
            {
                // 会话的 label 可能是来源名（如 Antigravity 的 "agy"），agent 行优先用 agent 的显示名
                agentLabels[s.Agent] = AgentColors.DefaultLabels.GetValueOrDefault(s.Agent) ?? s.Label;
            }
        }

        // 3. 隐藏范围内 0 token 且 0 credits 的 agent；按 tokens 降序（平局按花费降序、agent 升序）
        var activeKeys = new HashSet<string>(agentTokens.Keys, StringComparer.Ordinal);
        activeKeys.UnionWith(agentCredits.Keys);
        var activeAgents = activeKeys
            .Where(a => agentTokens.GetValueOrDefault(a) > 0 || agentCredits.GetValueOrDefault(a) > 0)
            .OrderByDescending(a => agentTokens.GetValueOrDefault(a))
            .ThenByDescending(a => agentCost.GetValueOrDefault(a))
            .ThenBy(a => a, StringComparer.Ordinal)
            .ToList();

        long totalActiveTokens = 0;
        foreach (var a in activeAgents) totalActiveTokens += agentTokens.GetValueOrDefault(a);

        // 4. 预先准备跨行共享的数据（避免重复全量计算）
        var allModels = models ?? ModelAggregation.Aggregate(filtered);
        var modelsByAgent = new Dictionary<string, List<ModelCost>>(StringComparer.Ordinal);
        foreach (var m in allModels)
        {
            if (!modelsByAgent.TryGetValue(m.Agent, out var list))
            {
                list = [];
                modelsByAgent[m.Agent] = list;
            }
            list.Add(m);
        }

        var effectiveNow = now ?? DateTimeOffset.UtcNow;
        var effectiveQuotaNow = quotaNow ?? effectiveNow;
        var resolvedCycleUsage = cycleUsage ?? SubscriptionValue.CycleUsageOf(report, effectiveNow);
        var tz = RangeEngine.TimezoneOf(report);
        var exactBreakdowns = ExactAllTimeBreakdowns(report);
        var inRangeSessionsByAgent = CollectInRangeSessions(filtered);
        var modelsAreExact = HasModelDays(filtered);

        // 5. 构建每个 agent 的行数据
        var rows = new List<AgentSummaryRow>(activeAgents.Count);
        foreach (var agent in activeAgents)
        {
            var tokens = agentTokens.GetValueOrDefault(agent);
            var cost = agentCost.GetValueOrDefault(agent);
            var credits = agentCredits.GetValueOrDefault(agent);
            var share = totalActiveTokens > 0 ? (double)tokens / totalActiveTokens : 0.0;

            Tokens breakdown;
            if (filtered.Spec.IsAll)
            {
                breakdown = exactBreakdowns.TryGetValue(agent, out var exact) && exact.Total > 0
                    ? exact
                    : Tokens.WithTotal(tokens);
            }
            else
            {
                breakdown = ApportionedBreakdown(
                    tokens,
                    modelsAreExact
                        ? (modelsByAgent.GetValueOrDefault(agent) ?? []).Aggregate(Tokens.Zero, (sum, m) => sum + m.Tokens)
                        : null,
                    inRangeSessionsByAgent.GetValueOrDefault(agent) ?? [],
                    filtered.Spec,
                    exactBreakdowns.TryGetValue(agent, out var fb) ? fb : null);
            }

            var sub = report.Subscriptions is not null && report.Subscriptions.TryGetValue(agent, out var foundSub)
                ? foundSub
                : null;
            var multiplier = sub is not null
                ? SubscriptionValue.Multiplier(resolvedCycleUsage.Total(agent), sub.MonthlyPriceUsd)
                : null;

            var quotaWindow = report.QuotaWindows is not null && report.QuotaWindows.TryGetValue(agent, out var foundQuota)
                ? foundQuota
                : null;
            var quotaRows = new RoList<QuotaRow>(
                SubscriptionValue.QuotaRows(quotaWindow, tz, effectiveQuotaNow, language));

            var sortedAgentModels = (modelsByAgent.GetValueOrDefault(agent) ?? [])
                .OrderByDescending(m => m.Cost)
                .ThenByDescending(m => m.Tokens.Total)
                .ThenBy(m => m.Model, StringComparer.Ordinal)
                .ToList();
            var (agentModelRows, othersModel) = BuildTopModels(
                sortedAgentModels, PerfStats.ByModel(report.PerfByDay, filtered.Spec, agent));

            var (projectShares, othersProjectShare) = BuildProjectShares(agent, filtered.Projects);
            var agyAccountShares = agent == "antigravity"
                ? BuildAntigravityAccountShares(report.AntigravityAccounts, filtered.Spec, language)
                : RoList<AntigravityAccountShare>.Empty;
            var label = agentLabels.GetValueOrDefault(agent) ?? AgentColors.Label(agent);

            rows.Add(new AgentSummaryRow(
                agent,
                label,
                tokens,
                breakdown,
                CacheHitRate(breakdown),
                cost,
                credits,
                share,
                sub,
                multiplier,
                quotaRows,
                agentModelRows,
                othersModel,
                projectShares,
                othersProjectShare,
                agyAccountShares,
                PerfStats.Summarize(report.PerfByDay, filtered.Spec, agent)));
        }

        return new AgentSummaryReport(
            filtered.Cost,
            filtered.Credits,
            filtered.Tokens,
            new RoList<AgentSummaryRow>(rows));
    }

    /// <summary>「Where the money went」：单 agent 在各项目的花费占比（前 4 名 + Others）。</summary>
    public static (RoList<AgentProjectShare> Top, AgentProjectOthers? Others) BuildProjectShares(
        string agent,
        IReadOnlyList<FilteredProject> projects,
        ISet<string>? excluding = null)
    {
        var raw = new List<(string Id, string Name, double Cost)>();
        foreach (var fp in projects)
        {
            if (excluding is not null && excluding.Contains(fp.Id)) continue;
            var a = fp.ByAgent.FirstOrDefault(x => x.Agent == agent);
            if (a is not null && a.Cost > 0)
            {
                raw.Add((fp.Id, fp.Project.Name, a.Cost));
            }
        }

        raw.Sort((a, b) =>
        {
            if (a.Cost != b.Cost) return b.Cost.CompareTo(a.Cost);
            return string.CompareOrdinal(a.Id, b.Id);
        });

        var totalCost = raw.Sum(x => x.Cost);
        if (!(totalCost > 0)) return (RoList<AgentProjectShare>.Empty, null);

        var top = raw.Take(4)
            .Select(x => new AgentProjectShare(x.Id, x.Name, x.Cost, x.Cost / totalCost))
            .ToList();

        var rest = raw.Skip(4).ToList();
        AgentProjectOthers? others = null;
        if (rest.Count > 0)
        {
            var restCost = rest.Sum(x => x.Cost);
            if (restCost > 0)
            {
                others = new AgentProjectOthers(rest.Count, restCost, restCost / totalCost);
            }
        }

        return (new RoList<AgentProjectShare>(top), others);
    }

    /// <summary>
    /// 当前范围内 Antigravity 各账号用量占比（按日粒度，对应 Mac <c>AntigravityAccountLogic.shares</c>）。
    /// 活跃账号按 tokens 降序；未归属账号紧随其后；范围内 0 用量账号排在底部。
    /// </summary>
    public static RoList<AntigravityAccountShare> BuildAntigravityAccountShares(
        AntigravityAccounts? agy,
        RangeSpec spec,
        string? language = null)
    {
        if (agy?.ByDay is not { Count: > 0 } byDay) return RoList<AntigravityAccountShare>.Empty;

        var byEmail = new Dictionary<string, (string Email, long Tokens, double CostUsd, long Messages)>(
            StringComparer.Ordinal);
        long unattributedTokens = 0;
        double unattributedCost = 0;
        long unattributedMessages = 0;

        foreach (var entry in byDay)
        {
            if (!spec.IsAll)
            {
                if (spec.DayRange(entry.Day) is not { } range ||
                    !spec.IncludesDay(range.Start, range.End, "antigravity"))
                {
                    continue;
                }
            }

            var rawEmail = entry.Email?.Trim();
            if (!string.IsNullOrEmpty(rawEmail))
            {
                var key = rawEmail.ToLowerInvariant();
                if (!byEmail.TryGetValue(key, out var existing))
                {
                    existing = (rawEmail, 0, 0, 0);
                }
                byEmail[key] = (
                    existing.Email,
                    existing.Tokens + entry.Tokens,
                    existing.CostUsd + entry.CostUsd,
                    existing.Messages + entry.Messages);
            }
            else
            {
                unattributedTokens += entry.Tokens;
                unattributedCost += entry.CostUsd;
                unattributedMessages += entry.Messages;
            }
        }

        var totalTokens = byEmail.Values.Sum(v => v.Tokens) + unattributedTokens;
        var totalCost = byEmail.Values.Sum(v => v.CostUsd) + unattributedCost;
        if (totalTokens <= 0 && !(totalCost > 0)) return RoList<AntigravityAccountShare>.Empty;

        double ShareFraction(long tokens, double cost)
        {
            if (totalTokens > 0) return (double)tokens / totalTokens;
            if (totalCost > 0) return cost / totalCost;
            return 0.0;
        }

        var canonicalEmails = new List<string>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var acc in agy.Accounts)
        {
            var key = acc.Email.ToLowerInvariant();
            if (seenKeys.Add(key)) canonicalEmails.Add(acc.Email);
        }
        foreach (var kv in byEmail.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            if (seenKeys.Add(kv.Key)) canonicalEmails.Add(kv.Value.Email);
        }

        var activeRows = new List<AntigravityAccountShare>();
        var zeroRows = new List<AntigravityAccountShare>();

        foreach (var email in canonicalEmails)
        {
            var key = email.ToLowerInvariant();
            byEmail.TryGetValue(key, out var agg);
            var tokens = agg.Tokens;
            var cost = agg.CostUsd;
            var messages = agg.Messages;
            var displayName = AntigravityAccountLogic.DisplayName(email, canonicalEmails);
            var row = new AntigravityAccountShare(
                email,
                displayName,
                tokens,
                cost,
                messages,
                ShareFraction(tokens, cost));
            if (tokens > 0 || cost > 0) activeRows.Add(row);
            else zeroRows.Add(row);
        }

        activeRows.Sort((a, b) =>
        {
            if (a.Tokens != b.Tokens) return b.Tokens.CompareTo(a.Tokens);
            if (a.CostUsd != b.CostUsd) return b.CostUsd.CompareTo(a.CostUsd);
            return string.CompareOrdinal(a.Email ?? "", b.Email ?? "");
        });

        var output = new List<AntigravityAccountShare>(activeRows.Count + zeroRows.Count + 1);
        output.AddRange(activeRows);
        if (unattributedTokens > 0 || unattributedCost > 0)
        {
            output.Add(new AntigravityAccountShare(
                null,
                L10n.TrL(language, "agents.detail.unattributed"),
                unattributedTokens,
                unattributedCost,
                unattributedMessages,
                ShareFraction(unattributedTokens, unattributedCost)));
        }
        output.AddRange(zeroRows);
        return new RoList<AntigravityAccountShare>(output);
    }

    /// <summary>比例条分段宽度计算（对应 Mac <c>LayoutMath.segmentWidths</c>）：保证有限非负且不溢出轨道。</summary>
    public static double[] SegmentWidths(
        double available,
        IReadOnlyList<double> weights,
        double gap = 1,
        double minWidth = 2)
    {
        var result = new double[weights.Count];
        if (!double.IsFinite(available) || available <= 0 || weights.Count == 0) return result;

        var positive = new double[weights.Count];
        var count = 0;
        double total = 0;
        for (var i = 0; i < weights.Count; i++)
        {
            var w = weights[i];
            if (double.IsFinite(w) && w > 0)
            {
                positive[i] = w;
                count++;
                total += w;
            }
        }
        if (count == 0 || !double.IsFinite(total) || total <= 0) return result;

        var gaps = gap * Math.Max(count - 1, 0);
        var track = Math.Max(available - gaps, 0);
        if (track <= 0) return result;

        var floor = Math.Min(minWidth, track / count);
        for (var i = 0; i < weights.Count; i++)
        {
            if (positive[i] <= 0) continue;
            var raw = track * (positive[i] / total);
            result[i] = double.IsFinite(raw) ? Math.Max(raw, floor) : 0;
        }
        return result;
    }

    /// <summary>
    /// 画条子用的段宽：<see cref="SegmentWidths"/> 把小段撑到最小宽度之后总宽可能超出轨道，
    /// 超出的部分从最宽的段里扣掉（扣到最小宽度还不够就接着扣下一个最宽的），末尾的小段才不会被挤出条外。
    /// </summary>
    public static double[] FittedSegmentWidths(
        double available,
        IReadOnlyList<double> weights,
        double gap = 1,
        double minWidth = 2)
    {
        var widths = SegmentWidths(available, weights, gap, minWidth);
        var visible = widths.Count(w => w > 0);
        if (visible == 0) return widths;

        var gaps = gap * (visible - 1);
        var floor = Math.Min(minWidth, Math.Max(available - gaps, 0) / visible);
        var excess = widths.Sum() + gaps - available;
        for (var pass = 0; pass < visible && excess > 0; pass++)
        {
            var widest = Array.IndexOf(widths, widths.Max());
            var take = Math.Min(excess, widths[widest] - floor);
            if (take <= 0) break;
            widths[widest] -= take;
            excess -= take;
        }
        return widths;
    }

    // MARK: - Helpers

    private static Dictionary<string, Tokens> ExactAllTimeBreakdowns(UsageReport report)
    {
        var output = new Dictionary<string, Tokens>(StringComparer.Ordinal);
        foreach (var p in report.Projects)
        {
            foreach (var a in p.ByAgent)
            {
                output[a.Agent] = output.GetValueOrDefault(a.Agent, Tokens.Zero) + a.Tokens;
            }
        }
        foreach (var s in report.Buckets.Unattributed.SessionsDetail.Concat(report.Buckets.Excluded.SessionsDetail))
        {
            output[s.Agent] = output.GetValueOrDefault(s.Agent, Tokens.Zero) + s.Tokens;
        }
        return output;
    }

    /// <summary>范围内有用量的项目和桶都带按天的模型数据：各模型的 token 拆分是准确值，不必按会话估算。</summary>
    private static bool HasModelDays(FilteredReport filtered) =>
        filtered.Projects.All(p => p.Tokens == 0 || p.Project.ByModelByDay is not null)
        && new[] { filtered.Unattributed, filtered.Excluded }.All(b => b.Tokens == 0 || b.ByModelByDay is not null);

    private static Dictionary<string, List<Session>> CollectInRangeSessions(FilteredReport filtered)
    {
        var output = new Dictionary<string, List<Session>>(StringComparer.Ordinal);
        void Add(Session s)
        {
            if (!output.TryGetValue(s.Agent, out var list))
            {
                list = [];
                output[s.Agent] = list;
            }
            list.Add(s);
        }
        foreach (var fp in filtered.Projects)
        {
            foreach (var s in fp.SessionsDetail) Add(s);
        }
        foreach (var s in filtered.Unattributed.SessionsDetail.Concat(filtered.Excluded.SessionsDetail))
        {
            Add(s);
        }
        return output;
    }

    private static Tokens ApportionedBreakdown(
        long targetTokens,
        Tokens? exactBreakdown,
        IReadOnlyList<Session> inRangeSessions,
        RangeSpec spec,
        Tokens? fallbackBreakdown)
    {
        if (targetTokens <= 0) return Tokens.Zero;

        // 准确拆分优先；没有它才按会话估算。
        if (exactBreakdown is { } exact && exact.Input + exact.Output + exact.CacheRead + exact.CacheWrite > 0)
        {
            inRangeSessions = [];
            fallbackBreakdown = exact;
        }

        double wInput = 0;
        double wOutput = 0;
        double wCacheRead = 0;
        double wCacheWrite = 0;
        double wThinking = 0;

        foreach (var s in inRangeSessions)
        {
            var (_, t, _) = spec.InRangeUsage(s);
            if (t <= 0) continue;
            var denom = (double)Math.Max(
                s.Tokens.Input + s.Tokens.Output + s.Tokens.CacheRead + s.Tokens.CacheWrite,
                s.Tokens.Total);
            if (!(denom > 0)) continue;
            var scale = t / denom;
            wInput += s.Tokens.Input * scale;
            wOutput += s.Tokens.Output * scale;
            wCacheRead += s.Tokens.CacheRead * scale;
            wCacheWrite += s.Tokens.CacheWrite * scale;
            wThinking += s.Tokens.Thinking * scale;
        }

        var weightedSum = wInput + wOutput + wCacheRead + wCacheWrite;
        double[] weights;
        double thinkingRatio;
        if (weightedSum > 0)
        {
            weights = [wInput, wOutput, wCacheRead, wCacheWrite];
            thinkingRatio = wOutput > 0 ? Math.Clamp(wThinking / wOutput, 0.0, 1.0) : 0.0;
        }
        else if (fallbackBreakdown is { } fb &&
                 (fb.Input + fb.Output + fb.CacheRead + fb.CacheWrite) > 0)
        {
            weights = [fb.Input, fb.Output, fb.CacheRead, fb.CacheWrite];
            thinkingRatio = fb.Output > 0 ? Math.Clamp((double)fb.Thinking / fb.Output, 0.0, 1.0) : 0.0;
        }
        else
        {
            return Tokens.WithTotal(targetTokens);
        }

        var parts = Apportion(targetTokens, weights);
        var outTokens = parts[1];
        var thinking = (long)Math.Round(outTokens * thinkingRatio, MidpointRounding.AwayFromZero);
        return new Tokens(
            parts[0],
            outTokens,
            parts[2],
            parts[3],
            Math.Min(thinking, outTokens),
            targetTokens);
    }

    private static long[] Apportion(long total, IReadOnlyList<double> weights)
    {
        var result = new long[weights.Count];
        if (weights.Count == 0 || total <= 0) return result;
        double sumW = 0;
        for (var i = 0; i < weights.Count; i++) sumW += weights[i];
        if (!(sumW > 0)) return result;

        var quotas = new double[weights.Count];
        var remainders = new (int Index, double Remainder)[weights.Count];
        long sumInt = 0;
        for (var i = 0; i < weights.Count; i++)
        {
            var q = total * (weights[i] / sumW);
            var floored = (long)Math.Floor(q);
            quotas[i] = q;
            result[i] = floored;
            remainders[i] = (i, q - floored);
            sumInt += floored;
        }

        var leftover = total - sumInt;
        Array.Sort(remainders, (a, b) =>
        {
            if (Math.Abs(a.Remainder - b.Remainder) > 1e-9) return b.Remainder.CompareTo(a.Remainder);
            return a.Index.CompareTo(b.Index);
        });
        var distribute = (int)Math.Min(leftover, remainders.Length);
        for (var i = 0; i < distribute; i++)
        {
            result[remainders[i].Index] += 1;
        }
        return result;
    }

    private static (RoList<AgentModelRow> Top, AgentModelOthers? Others) BuildTopModels(
        IReadOnlyList<ModelCost> sortedModels,
        IReadOnlyDictionary<string, PerfSummary> perfByModel,
        int limit = 8)
    {
        var top = sortedModels.Take(limit)
            .Select(m => new AgentModelRow(
                m.Model,
                m.Agent,
                m.Tokens,
                m.Cost,
                m.Credits,
                m.Estimated,
                CacheHitRate(m.Tokens),
                perfByModel.GetValueOrDefault(m.Model)))
            .ToList();

        var rest = sortedModels.Skip(limit).ToList();
        AgentModelOthers? others = null;
        if (rest.Count > 0)
        {
            others = new AgentModelOthers(
                rest.Count,
                rest.Sum(m => m.Tokens.Total),
                rest.Sum(m => m.Cost));
        }

        return (new RoList<AgentModelRow>(top), others);
    }
}
