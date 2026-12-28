using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// Agent 视图聚合纯函数测试（1:1 对应 Mac 版 <c>AgentSummaryTests.swift</c>，并覆盖 credits 聚合与视图模式设置）。
/// </summary>
public sealed class AgentSummaryTests : KanjoTestCase
{
    [Fact]
    public void TestRowsOrderedByTokensDescAndSharesSumToOne()
    {
        var report = LoadFixture();
        var spec = RangeEngine.Spec(TimeRange.All, report);
        var filtered = RangeEngine.Filtered(report, spec, RangeContext.FallbackAgent);
        var summary = AgentSummary.Build(report, filtered);

        Assert.NotEmpty(summary.Rows);
        // 严格按 tokens 降序，且不含 0 token 的 agent
        var tokens = summary.Rows.Select(r => r.Tokens).ToList();
        Assert.All(tokens, t => Assert.True(t > 0));
        Assert.Equal(tokens.OrderByDescending(t => t).ToList(), tokens);

        // 占比之和严格为 1.0
        var totalShare = summary.Rows.Sum(r => r.Share);
        Assert.Equal(1.0, totalShare, 9);

        // token 汇总与报告一致
        Assert.Equal(summary.TotalTokens, tokens.Sum());
    }

    [Fact]
    public void TestZeroTokenAgentsHiddenInRange()
    {
        var report = LoadFixture();
        // 使用极短窗口（未来日期没有历史 fixture 数据），所有 agent 在该范围下为 0 token，应全部隐藏
        var futureNow = Ts("2030-01-01T12:00:00Z");
        var spec = RangeEngine.Spec(TimeRange.Today, report, futureNow);
        var filtered = RangeEngine.Filtered(report, spec, RangeContext.FallbackAgent);
        var summary = AgentSummary.Build(report, filtered, now: futureNow);

        Assert.Empty(summary.Rows);
        Assert.Equal(0, summary.TotalTokens);
    }

    [Fact]
    public void TestWhereMoneyWentTop4PlusOthersSumToOne()
    {
        var report = LoadFixture();
        var spec = RangeEngine.Spec(TimeRange.All, report);
        var filtered = RangeEngine.Filtered(report, spec, RangeContext.FallbackAgent);
        var summary = AgentSummary.Build(report, filtered);

        // claude 在 sample.json 中出现在超过 4 个项目中，应有 top 4 + others 且占比之和为 1
        var claude = Assert.Single(summary.Rows, r => r.Agent == "claude");
        Assert.Equal(4, claude.ProjectShares.Count);
        var others = claude.OthersProjectShare;
        Assert.NotNull(others);
        Assert.True(others.Count > 0);

        var sumProjectShares = claude.ProjectShares.Sum(p => p.Share) + others.Share;
        Assert.Equal(1.0, sumProjectShares, 9);

        // 降序排列
        var costs = claude.ProjectShares.Select(p => p.Cost).ToList();
        Assert.Equal(costs.OrderByDescending(c => c).ToList(), costs);
        Assert.True(costs[^1] >= 0);
    }

    /// <summary>会话跨两天：前一天几乎全是缓存，今天只有一半。今天的拆分不能按整个会话的比例算。</summary>
    [Fact]
    public void TestRangeBreakdownUsesTheModelDaysOfThatRange()
    {
        const string json = """
            {"schema_version": 1, "generated_at": "2026-11-10T12:00:00Z", "timezone": "UTC", "currency": "USD", "cost_note": "",
             "totals": {"cost": 2, "tokens": {"input": 1000, "output": 200, "cache_read": 10000, "cache_write": 0, "thinking": 0, "total": 11200}, "sessions": 1},
             "projects": [{"id": "p", "name": "p", "remote": null, "paths": ["/p"], "cost": 2, "sessions": 1,
              "tokens": {"input": 1000, "output": 200, "cache_read": 10000, "cache_write": 0, "thinking": 0, "total": 11200},
              "first_active": "2026-11-09", "last_active": "2026-11-10",
              "by_agent": [{"agent": "claude", "label": "Claude Code", "cost": 2, "sessions": 1,
               "tokens": {"input": 1000, "output": 200, "cache_read": 10000, "cache_write": 0, "thinking": 0, "total": 11200}}],
              "by_model": [],
              "by_day": [
               {"day": "2026-11-09", "cost": 1, "tokens": 9100, "by_agent": {"claude": 1}, "by_agent_tokens": {"claude": 9100}},
               {"day": "2026-11-10", "cost": 1, "tokens": 2100, "by_agent": {"claude": 1}, "by_agent_tokens": {"claude": 2100}}],
              "by_model_by_day": [
               {"day": "2026-11-09", "model": "m", "agent": "claude", "cost": 1, "estimated": false,
                "tokens": {"input": 0, "output": 100, "cache_read": 9000, "cache_write": 0, "thinking": 0, "total": 9100}},
               {"day": "2026-11-10", "model": "m", "agent": "claude", "cost": 1, "estimated": false,
                "tokens": {"input": 1000, "output": 100, "cache_read": 1000, "cache_write": 0, "thinking": 0, "total": 2100}}],
              "sessions_detail": [{"id": "s", "agent": "claude", "label": "Claude Code", "started": "2026-11-09T10:00:00Z", "ended": "2026-11-10T11:00:00Z",
               "cwd": "/p", "branch": null, "models": ["m"], "title": null, "cost": 2, "share": 1, "attribution": "files", "subagents": 0,
               "tokens": {"input": 1000, "output": 200, "cache_read": 10000, "cache_write": 0, "thinking": 0, "total": 11200}}]}],
             "buckets": {
              "unattributed": {"cost": 0, "tokens": {"total": 0}, "sessions": 0, "sessions_detail": []},
              "excluded": {"cost": 0, "tokens": {"total": 0}, "sessions": 0, "sessions_detail": []},
              "parse_failed": {"sessions": 0, "files": []}}}
            """;
        var now = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var report = ReportDecoder.Decode(json);
        var filtered = RangeEngine.Filtered(
            report, RangeEngine.Spec(TimeRange.Today, report, now), RangeContext.FallbackAgent);
        var row = Assert.Single(AgentSummary.Build(report, filtered, now).Rows);

        Assert.Equal(new Tokens(1000, 100, 1000, 0, 0, 2100), row.TokenBreakdown);
        Assert.Equal(0.5, row.CacheHitRate!.Value, 9);
    }

    [Fact]
    public void TestCacheHitRateMath()
    {
        Assert.Null(AgentSummary.CacheHitRate(new Tokens(0, 100, 0, 0, 0, 100)));
        var t = new Tokens(100, 50, 900, 20, 0, 1070);
        var rate = AgentSummary.CacheHitRate(t);
        Assert.NotNull(rate);
        Assert.Equal(0.9, rate.Value, 9);
    }

    [Fact]
    public void TestAntigravityAccountSharesPopulatedForAntigravityOnly()
    {
        var report = LoadFixture();
        var spec = RangeEngine.Spec(TimeRange.All, report);
        var filtered = RangeEngine.Filtered(report, spec, RangeContext.FallbackAgent);
        var summary = AgentSummary.Build(report, filtered);

        var agy = Assert.Single(summary.Rows, r => r.Agent == "antigravity");
        Assert.NotEmpty(agy.AntigravityAccountShares);
        Assert.Equal(1.0, agy.AntigravityAccountShares.Sum(a => a.Share), 9);
        Assert.Contains(agy.AntigravityAccountShares, a => a.IsUnattributed && a.Tokens > 0);

        var claude = Assert.Single(summary.Rows, r => r.Agent == "claude");
        Assert.Empty(claude.AntigravityAccountShares);
    }

    [Fact]
    public void TestModelsCappedAtTop8ByCostWithOthers()
    {
        var report = LoadFixture();
        // 替换 antigravity 模型为 10 个：m-1..m-9 按花费 9.0..1.0，外加高 token 低花费的 m-cheap ($0.05, 500k tok)
        var customModels = Enumerable.Range(1, 9)
            .Select(idx => new ModelCost(
                $"m-{idx}",
                "antigravity",
                10 - idx,
                Tokens.WithTotal(idx * 100L),
                Estimated: false))
            .Append(new ModelCost(
                "m-cheap",
                "antigravity",
                0.05,
                Tokens.WithTotal(500_000),
                Estimated: false))
            .ToList();

        var updatedProjects = report.Projects
            .Select((p, i) =>
            {
                var stripped = p.ByModel.Where(m => m.Agent != "antigravity").ToList();
                if (i == 0) stripped.AddRange(customModels);
                return p with { ByModel = new RoList<ModelCost>(stripped) };
            })
            .ToList();

        static Session ClearAntigravityModels(Session s) =>
            s.Agent == "antigravity" ? s with { Models = RoList<string>.Empty } : s;

        var updatedBuckets = report.Buckets with
        {
            Unattributed = report.Buckets.Unattributed with
            {
                SessionsDetail = new RoList<Session>(
                    report.Buckets.Unattributed.SessionsDetail.Select(ClearAntigravityModels)),
            },
            Excluded = report.Buckets.Excluded with
            {
                SessionsDetail = new RoList<Session>(
                    report.Buckets.Excluded.SessionsDetail.Select(ClearAntigravityModels)),
            },
        };

        var modified = report with
        {
            Projects = new RoList<Project>(updatedProjects),
            Buckets = updatedBuckets,
        };

        var spec = RangeEngine.Spec(TimeRange.All, modified);
        var filtered = RangeEngine.Filtered(modified, spec, RangeContext.FallbackAgent);
        var summary = AgentSummary.Build(modified, filtered);

        var agy = Assert.Single(summary.Rows, r => r.Agent == "antigravity");
        Assert.Equal(8, agy.Models.Count);
        Assert.Equal(Enumerable.Range(1, 8).Select(i => $"m-{i}").ToList(), agy.Models.Select(m => m.Model).ToList());
        var costs = agy.Models.Select(m => m.Cost).ToList();
        Assert.Equal(costs.OrderByDescending(c => c).ToList(), costs);

        var others = agy.OthersModel;
        Assert.NotNull(others);
        Assert.Equal(2, others.Count);
        Assert.Equal(900 + 500_000, others.Tokens);
        Assert.Equal(1.0 + 0.05, others.Cost, 9);

        // 不超过 8 个模型的 agent 没有 Others 行
        var claude = Assert.Single(summary.Rows, r => r.Agent == "claude");
        Assert.True(claude.Models.Count <= 8);
        Assert.Null(claude.OthersModel);

        // 本地化 Others (N) 文案
        Assert.Equal("Others (2)", L10n.TrL("en", "agents.detail.models.others", 2));
        Assert.Equal("其他模型 (2)", L10n.TrL("zh-Hans", "agents.detail.models.others", 2));
        Assert.Equal("Autres (2)", L10n.TrL("fr", "agents.detail.models.others", 2));
    }

    [Fact]
    public void TestCreditsAggregatedAcrossProjectsAndBuckets()
    {
        var report = LoadFixture();
        var p0 = report.Projects[0];

        var qoderTokens = new Tokens(1_000, 500, 2_000, 0, 0, 3_500);
        var qoderAgent = new AgentCost("qoder_ide", "Qoder IDE", 0, qoderTokens, 2, Credits: 12.5);
        var qoderModel = new ModelCost("qoder-pro", "qoder_ide", 0, qoderTokens, Estimated: false, Credits: 12.5);
        var bucketSession = new Session(
            "qoder-bucket-1",
            "qoder_ide",
            "Qoder IDE",
            "2026-10-20T10:00:00Z",
            "2026-10-20T10:05:00Z",
            null,
            null,
            new RoList<string>(["qoder-pro"]),
            0,
            new Tokens(500, 250, 0, 0, 0, 750),
            1.0,
            "none",
            0,
            null,
            null,
            Credits: 4.25);
        // 0-token 但有 credits 的 agent 也应保留在 Agent 视图中
        var creditOnlySession = new Session(
            "trae-bucket-1",
            "trae",
            "Trae",
            "2026-10-20T11:00:00Z",
            "2026-10-20T11:05:00Z",
            null,
            null,
            new RoList<string>(["trae-auto"]),
            0,
            Tokens.Zero,
            1.0,
            "none",
            0,
            null,
            null,
            Credits: 7.0);

        var updatedProjects = report.Projects.ToList();
        updatedProjects[0] = p0 with
        {
            ByAgent = new RoList<AgentCost>(p0.ByAgent.Append(qoderAgent)),
            ByModel = new RoList<ModelCost>(p0.ByModel.Append(qoderModel)),
            Credits = p0.Credits + 12.5,
        };
        var updatedUnattributed = report.Buckets.Unattributed with
        {
            SessionsDetail = new RoList<Session>(
                report.Buckets.Unattributed.SessionsDetail.Append(bucketSession).Append(creditOnlySession)),
            Credits = report.Buckets.Unattributed.Credits + 11.25,
        };
        var modified = report with
        {
            Projects = new RoList<Project>(updatedProjects),
            Buckets = report.Buckets with { Unattributed = updatedUnattributed },
            Totals = report.Totals with { Credits = report.Totals.Credits + 23.75 },
        };

        var spec = RangeEngine.Spec(TimeRange.All, modified);
        var filtered = RangeEngine.Filtered(modified, spec, RangeContext.FallbackAgent);
        var summary = AgentSummary.Build(modified, filtered);

        Assert.Equal(23.75, summary.TotalCredits, 9);

        var qoder = Assert.Single(summary.Rows, r => r.Agent == "qoder_ide");
        Assert.Equal("Qoder IDE", qoder.Label);
        Assert.Equal(3_500 + 750, qoder.Tokens);
        Assert.Equal(16.75, qoder.Credits, 9);
        Assert.Contains(qoder.Models, m => m.Model == "qoder-pro" && Math.Abs(m.Credits - 16.75) < 1e-9);

        var trae = Assert.Single(summary.Rows, r => r.Agent == "trae");
        Assert.Equal(0, trae.Tokens);
        Assert.Equal(7.0, trae.Credits, 9);
    }

    [Fact]
    public void TestPanelViewModeSettingsAndDevRoutes()
    {
        var dir = TempDir();
        var path = AppSettings.FilePathFor(dir, null);
        var settings = new AppSettings(path);

        // 默认 projects，且不提前写盘
        Assert.Equal(PanelViewMode.Projects, settings.PanelViewMode);
        Assert.False(settings.Has(SettingsKeys.PanelViewMode));

        settings.PanelViewMode = PanelViewMode.Agents;
        var reloaded = new AppSettings(path);
        Assert.Equal(PanelViewMode.Agents, reloaded.PanelViewMode);
        Assert.Equal("agents", reloaded.GetString(SettingsKeys.PanelViewMode));

        reloaded.PanelViewMode = PanelViewMode.Projects;
        Assert.Equal(PanelViewMode.Projects, new AppSettings(path).PanelViewMode);

        // DevRoutes 支持 agents 与 agents:expanded:<agent>
        Assert.Equal(AppRouteKind.Agents, DevRoutes.Resolve("agents", null)!.Kind);
        Assert.Null(DevRoutes.Resolve("agents:expanded:claude", null));
        var expanded = DevRoutes.Resolve("agents:expanded:claude", LoadFixture())!;
        Assert.Equal(AppRouteKind.Agents, expanded.Kind);
        Assert.Equal("claude", RouteAnchors.AgentsExpandedAgent(expanded.Anchor));
    }
}
