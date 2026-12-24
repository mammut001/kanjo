namespace Kanjo.Core;

/// <summary>
/// 分享图用的用量摘要（Mac <c>ShareSummary</c> 的移植）。
/// 范围、过滤、金额 / token 格式化都走已有的 <see cref="RangeContext"/> / <see cref="RangeEngine"/>；
/// agent 行就是 <see cref="AgentSummary"/> 的行（token 和 credits 都是 0 的 agent 不出现，
/// 按 token、花费、名字排序）。隐藏项目不进马赛克、Top projects 和 agent 的项目分布，但仍算进总额。
/// </summary>
public sealed record ShareSummary(
    IReadOnlyList<ShareSummary.AgentRow> AgentRows,
    ShareSummary.Total Totals,
    IReadOnlyList<ShareSummary.ProjectShare> TopProjects,
    IReadOnlyList<Project> MosaicProjects,
    string RangeLabel,
    string Currency,
    DateTimeOffset Updated)
{
    public sealed record AgentProjectShare(string Name, double Cost);

    public sealed record AgentRow(
        string Agent,
        string Label,
        long Tokens,
        Tokens TokenBreakdown,
        double? CacheHitRate,
        double Cost,
        Subscription? Subscription,
        double? Multiplier,
        long SessionCount,
        IReadOnlyList<AgentProjectShare> ProjectShares);

    public sealed record ProjectShare(string Name, double Cost, double Share);

    public sealed record Total(
        long Tokens,
        double Cost,
        int AgentsCount,
        long Sessions,
        long Input,
        long Output,
        long CacheRead,
        long CacheWrite,
        long Thinking);

    private static readonly IReadOnlySet<string> NoHidden = new HashSet<string>(StringComparer.Ordinal);

    public static ShareSummary Build(
        UsageReport report,
        string? rangeRaw,
        DateTimeOffset? now = null,
        IReadOnlySet<string>? hiddenProjects = null)
    {
        var moment = now ?? DateTimeOffset.UtcNow;
        var hidden = hiddenProjects ?? NoHidden;
        var ctx = new RangeContext(report, rangeRaw, moment);
        var filtered = ctx.Filtered();

        // agent 行直接用 Agents 页那一套聚合（和 Mac 一样）：只有 credits、没有 token 的 agent 也在里面。
        var summary = AgentSummary.Build(report, filtered, now: moment);

        var projectSessionCounts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var project in filtered.Projects)
        {
            foreach (var session in project.SessionsDetail)
                projectSessionCounts[session.Agent] = projectSessionCounts.GetValueOrDefault(session.Agent) + 1;
        }

        var rows = new List<AgentRow>(summary.Rows.Count);
        long totalInput = 0, totalOutput = 0, totalCacheRead = 0, totalCacheWrite = 0, totalThinking = 0;
        foreach (var row in summary.Rows)
        {
            var breakdown = row.TokenBreakdown;
            totalInput += breakdown.Input;
            totalOutput += breakdown.Output;
            totalCacheRead += breakdown.CacheRead;
            totalCacheWrite += breakdown.CacheWrite;
            totalThinking += breakdown.Thinking;

            // 「钱花在哪」不能出现隐藏项目。
            var projectShares = new List<AgentProjectShare>();
            foreach (var project in filtered.Projects)
            {
                if (hidden.Contains(project.Id)) continue;
                var agentCostOnProject = project.ByAgent.FirstOrDefault(a => a.Agent == row.Agent)?.Cost ?? 0;
                if (agentCostOnProject > 0)
                {
                    projectShares.Add(new AgentProjectShare(project.Project.Name, agentCostOnProject));
                }
            }

            rows.Add(new AgentRow(
                row.Agent,
                row.Label,
                row.Tokens,
                breakdown,
                row.CacheHitRate,
                row.Cost,
                row.Subscription,
                row.Multiplier,
                projectSessionCounts.GetValueOrDefault(row.Agent),
                projectShares));
        }

        var projectCosts = new Dictionary<string, (string Name, double Cost)>(StringComparer.Ordinal);
        foreach (var project in filtered.Projects)
        {
            if (hidden.Contains(project.Id)) continue;
            var previous = projectCosts.GetValueOrDefault(project.Id);
            projectCosts[project.Id] = (project.Project.Name, previous.Cost + project.Cost);
        }

        var denom = filtered.Cost > 0 ? filtered.Cost : 1;
        var top = projectCosts.Values
            .OrderByDescending(project => project.Cost)
            .Take(5)
            .Select(project => new ProjectShare(project.Name, project.Cost, project.Cost / denom))
            .ToList();

        var mosaic = filtered.Projects
            .Where(project => project.Cost > 0 && !hidden.Contains(project.Id))
            .Select(project => project.Projected)
            .ToList();

        return new ShareSummary(
            rows,
            new Total(
                filtered.Tokens,
                filtered.Cost,
                rows.Count,
                filtered.Sessions,
                totalInput,
                totalOutput,
                totalCacheRead,
                totalCacheWrite,
                totalThinking),
            top,
            mosaic,
            ctx.Custom?.Label() ?? ctx.Caption ?? ctx.Range.LongLabel(),
            report.Currency,
            ReportDates.ParseTimestamp(report.GeneratedAt) ?? moment);
    }

}
