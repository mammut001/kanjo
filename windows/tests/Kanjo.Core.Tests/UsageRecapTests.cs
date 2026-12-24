using System.Globalization;
using System.Reflection;
using System.Text;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>对应 Mac <c>UsageRecapTests.swift</c> 里的 <c>UsageRecapTests</c>（同样的输入和期望值）。</summary>
public sealed class UsageRecapTests : KanjoTestCase
{
    private static UsageRecap Recap(RecapOptions options, UsageReport? report = null) =>
        UsageRecap.Build(report ?? RecapFixture.Report(), options)
        ?? throw new Xunit.Sdk.XunitException("expected a recap");

    [Fact]
    public void TestYearTotalsLeaveOutOtherYears()
    {
        var r = Recap(RecapOptions.ForYear(2026));
        Assert.Equal(1000 + 500 + 300 + 200, r.TotalTokens);     // alpha 的 2025-12-31 不算
        Assert.Equal(20.0, r.Cost, 9);
        Assert.Equal(2, r.ProjectCount);
        Assert.Equal(new[] { "Alpha Secret", "Beta Secret" }, r.TopProjects.Select(p => p.Name).ToArray());
        Assert.Equal(0.75, r.TopProjects[0].Share, 9);
        Assert.Equal(2000, r.Breakdown!.Value.Total);
        Assert.Equal(1600, r.Breakdown!.Value.CacheRead);
        Assert.Equal(1600.0 / 1800.0, r.CacheHitRate ?? 0, 9);
        Assert.Null(r.RecordsStart);                              // records began before January 1
    }

    [Fact]
    public void TestMonthsBusiestDayAndAgent()
    {
        var r = Recap(RecapOptions.ForYear(2026));
        Assert.Equal(UsageRecap.BarUnit.Month, r.Unit);
        Assert.Equal(12, r.Bars.Count);
        Assert.Equal(new UsageRecap.Bar("2026-03-01", 1500), r.Bars[2]);
        Assert.Equal(500, r.Bars[3].Tokens);
        Assert.Equal(r.TotalTokens, r.Bars.Sum(b => b.Tokens));
        Assert.Equal(new UsageRecap.DayUsage("2026-03-01", 1000, 10), r.BusiestDay);
        Assert.Equal("claude", r.TopAgent?.Agent);
        Assert.Equal(0.85, r.TopAgent?.Share ?? 0, 9);
    }

    [Fact]
    public void TestExcludedProjectCountsNowhere()
    {
        var r = Recap(RecapOptions.ForYear(2026, excluded: new HashSet<string>(StringComparer.Ordinal) { "alpha" }));
        Assert.Equal(500, r.TotalTokens);
        Assert.Equal(500, r.Breakdown!.Value.Total);
        Assert.Equal(500, r.Bars.Sum(b => b.Tokens));
        Assert.Equal("2026-04-10", r.BusiestDay?.Day);
        Assert.Equal("codex", r.TopAgent?.Agent);
        Assert.Equal(2.0, r.Plan?.Value ?? 0, 9);                 // 只剩未归属的 claude
        Assert.DoesNotContain("Alpha", Dump(r));
        Assert.Equal("2026-04-10", r.RecordsStart);               // start date must not reveal the excluded project
    }

    [Fact]
    public void TestUnassignedUsageCanBeLeftOut()
    {
        Assert.Equal(200, UsageRecap.UnassignedTokens(RecapFixture.Report(), CustomRange.Year(2026)));
        Assert.Equal(1800, Recap(RecapOptions.ForYear(2026, includeUnassigned: false)).TotalTokens);
    }

    [Fact]
    public void TestMaskingLeavesNoNameIdOrPath()
    {
        foreach (var language in L10n.SupportedLanguages)
        {
            Settings.Set(SettingsKeys.AppLanguage, language);
            L10n.ResetCache();
            var r = Recap(RecapOptions.ForYear(2026, maskNames: true));
            var dump = Dump(r);
            foreach (var secret in new[] { "Secret", "alpha", "beta", "github.com", "/Users/", "branch-x", "title-x" })
            {
                Assert.DoesNotContain(secret, dump);
            }
            Assert.EndsWith("A", r.TopProjects[0].Name);
        }
    }

    [Fact]
    public void TestMaskedNamesPastZ()
    {
        Assert.Equal(
            new[] { "Project A", "Project Z", "Project AA", "Project AZ", "Project BA" },
            new[] { 0, 25, 26, 51, 52 }.Select(UsageRecap.MaskedName).ToArray());
    }

    [Fact]
    public void TestTopCountLimitsRowsNotTotals()
    {
        var r = Recap(RecapOptions.ForYear(2026, topCount: 1));
        Assert.Single(r.TopProjects);
        Assert.Equal(1, r.OtherProjects);
        Assert.Equal(2000, r.TotalTokens);
        Assert.Equal(10, RecapOptions.ForYear(2026, topCount: 99).TopCount);
    }

    [Fact]
    public void TestLateStartIsReported()
    {
        var r = Recap(RecapOptions.ForRange(CustomRange.Create("2025-01-01", "2026-12-31")!));
        Assert.Equal("2025-12-31", r.RecordsStart);
        Assert.Equal(CustomRange.Create("2025-12-31", "2026-04-20"), r.Covered);
    }

    [Fact]
    public void TestShortRangeUsesDays()
    {
        var r = Recap(RecapOptions.ForRange(CustomRange.Create("2026-03-01", "2026-03-05")!));
        Assert.Equal(UsageRecap.BarUnit.Day, r.Unit);
        Assert.Equal(new long[] { 1000, 500, 0, 0, 0 }, r.Bars.Select(b => b.Tokens).ToArray());
        Assert.Null(r.Plan);                                      // the range does not reach the current billing cycle
    }

    [Fact]
    public void TestMissingDataIsOmitted()
    {
        var report = RecapFixture.Report();
        // alpha 跨年，没有按天模型数据就拆不出 2026 的输入输出
        var projects = report.Projects.Select((p, i) => i == 0 ? p with { ByModelByDay = null } : p).ToList();
        report = report with { Projects = new RoList<Project>(projects), Subscriptions = null };
        var r = Recap(RecapOptions.ForYear(2026), report);
        Assert.Null(r.Breakdown);
        Assert.Null(r.CacheHitRate);
        Assert.Null(r.Plan);
        Assert.Null(UsageRecap.Build(report, RecapOptions.ForYear(2024)));
    }

    [Fact]
    public void TestPlanUsesCurrentCycleOnly()
    {
        var plan = Recap(RecapOptions.ForYear(2026)).Plan!;
        Assert.Equal(5.0, plan.Fees, 9);
        Assert.Equal(17.0, plan.Value, 9);                        // 3 月 1 日起的 claude：alpha 15 + 未归属 2
        Assert.Equal(3.4, plan.Multiplier, 9);
    }

    [Fact]
    public void TestYears()
    {
        var report = RecapFixture.Report();
        Assert.Equal(new[] { 2026, 2025 }, UsageRecap.Years(report).ToArray());
        Assert.Equal(2026, UsageRecap.DefaultYear(report));
        report = report with { GeneratedAt = "2026-01-05T12:00:00Z" };
        Assert.Equal(2025, UsageRecap.DefaultYear(report));
    }

    [Fact]
    public void TestHiddenProjectsStartUncheckedAndCanBeChecked()
    {
        var s = new RecapSelection();
        Assert.Equal(new[] { "h" }, s.EffectiveExcluded(new HashSet<string> { "h" }).ToArray());
        s.Set("h", included: true, hidden: new HashSet<string> { "h" });
        Assert.Equal(new[] { "later" }, s.EffectiveExcluded(new HashSet<string> { "h", "later" }).ToArray());
        s.Set("h", included: false, hidden: new HashSet<string> { "h" });
        s.Set("p", included: false, hidden: new HashSet<string> { "h" });
        Assert.Equal(new[] { "h", "p" }, s.EffectiveExcluded(new HashSet<string> { "h" }).Order().ToArray());
        s.Set("p", included: true, hidden: new HashSet<string> { "h" });
        Assert.Equal(new[] { "h" }, s.EffectiveExcluded(new HashSet<string>()).ToArray());
    }

    /// <summary>递归列出所有公开属性的值，等价于 Swift 的 <c>String(reflecting:)</c>，用来检查没有名字 / id / 路径漏出。</summary>
    private static string Dump(object? value)
    {
        switch (value)
        {
            case null:
                return "null";
            case string s:
                return s;
            case bool or int or long or double or Enum:
                return value.ToString()!;
            case System.Collections.IEnumerable list:
                return "[" + string.Join(",", list.Cast<object?>().Select(Dump)) + "]";
        }
        var sb = new StringBuilder(value.GetType().Name).Append('{');
        foreach (var p in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            sb.Append(p.Name).Append('=').Append(Dump(p.GetValue(value))).Append(';');
        }
        return sb.Append('}').ToString();
    }
}

/// <summary>
/// 对应 Mac 测试里的 <c>RecapFixture</c>。alpha：2025-12-31 400、2026-03-01 1000、03-02 500（claude）；
/// beta：04-10 300（codex）；未归属：04-10 200（claude）。
/// </summary>
internal static class RecapFixture
{
    public static UsageReport Report() => ReportDecoder.Decode(Json());

    private static string Money(long n) => (n / 100.0).ToString("R", CultureInfo.InvariantCulture);

    private static string Tokens(long n) =>
        "{\"input\": " + n / 10 + ", \"output\": " + n / 20 + ", \"cache_read\": " + n * 8 / 10 +
        ", \"cache_write\": " + n / 20 + ", \"thinking\": 0, \"total\": " + n + "}";

    private static string Day(string d, string agent, long n) =>
        "{\"day\": \"" + d + "\", \"cost\": " + Money(n) + ", \"tokens\": " + n +
        ", \"by_agent\": {\"" + agent + "\": " + Money(n) + "}, \"by_agent_tokens\": {\"" + agent + "\": " + n + "}}";

    private static string ModelDay(string d, string agent, long n) =>
        "{\"day\": \"" + d + "\", \"model\": \"m\", \"agent\": \"" + agent + "\", \"cost\": " + Money(n) +
        ", \"tokens\": " + Tokens(n) + ", \"estimated\": false}";

    private static string Session(string agent, string at, long n) =>
        "{\"id\": \"s-" + at + "\", \"agent\": \"" + agent + "\", \"label\": \"" + agent +
        "\", \"started\": \"" + at + "T10:00:00Z\", \"ended\": \"" + at + "T11:00:00Z\"," +
        " \"cwd\": \"/Users/x/alpha\", \"branch\": \"branch-x\", \"title\": \"title-x\"," +
        " \"cost\": " + Money(n) + ", \"tokens\": " + Tokens(n) +
        ", \"share\": 1, \"attribution\": \"files\", \"subagents\": 0}";

    private static string Project(string id, string name, string agent, (string Day, long N)[] days)
    {
        var sum = days.Sum(d => d.N);
        var byDay = string.Join(",", days.Select(d => Day(d.Day, agent, d.N)));
        var byModelByDay = string.Join(",", days.Select(d => ModelDay(d.Day, agent, d.N)));
        var sessions = string.Join(",", days.Select(d => Session(agent, d.Day, d.N)));
        return "{\"id\": \"" + id + "\", \"name\": \"" + name + "\", \"remote\": \"github.com/x/" + id +
               "\", \"paths\": [\"/Users/x/" + id + "\"]," +
               " \"cost\": " + Money(sum) + ", \"tokens\": " + Tokens(sum) + ", \"sessions\": " + days.Length +
               ", \"first_active\": \"" + days[0].Day + "\", \"last_active\": \"" + days[^1].Day + "\"," +
               " \"by_agent\": [{\"agent\": \"" + agent + "\", \"label\": \"" + agent + "\", \"cost\": " + Money(sum) +
               ", \"tokens\": " + Tokens(sum) + ", \"sessions\": " + days.Length + "}]," +
               " \"by_model\": [], \"by_day\": [" + byDay + "]," +
               " \"by_model_by_day\": [" + byModelByDay + "]," +
               " \"sessions_detail\": [" + sessions + "]}";
    }

    private static string Subscription(string plan, string label, string price) =>
        "{\"plan\": \"" + plan + "\", \"plan_label\": \"" + label + "\", \"monthly_price_usd\": " + price +
        ", \"cycle_start\": \"2026-03-01T00:00:00Z\", \"cycle_end\": \"2026-05-01T00:00:00Z\", \"anchor_day\": 1," +
        " \"cycle_source\": \"manual\", \"extra_usage_enabled\": false, \"source\": \"manual\"}";

    private static string Json() =>
        "{\"schema_version\": 1, \"generated_at\": \"2026-04-20T12:00:00Z\", \"timezone\": \"UTC\"," +
        " \"currency\": \"USD\", \"cost_note\": \"\"," +
        " \"subscriptions\": {\"claude\": " + Subscription("pro", "Claude Pro", "5") +
        ", \"codex\": " + Subscription("x", "X", "null") + "}," +
        " \"totals\": {\"cost\": 24, \"tokens\": " + Tokens(2400) + ", \"sessions\": 5}," +
        " \"projects\": [" +
        Project("alpha", "Alpha Secret", "claude", [("2025-12-31", 400), ("2026-03-01", 1000), ("2026-03-02", 500)]) + "," +
        Project("beta", "Beta Secret", "codex", [("2026-04-10", 300)]) + "]," +
        " \"buckets\": {" +
        "\"unattributed\": {\"cost\": 2, \"tokens\": " + Tokens(200) + ", \"sessions\": 1," +
        " \"first_active\": \"2026-04-10\", \"last_active\": \"2026-04-10\"," +
        " \"sessions_detail\": [" + Session("claude", "2026-04-10", 200) + "]," +
        " \"by_model_by_day\": [" + ModelDay("2026-04-10", "claude", 200) + "]}," +
        "\"excluded\": {\"cost\": 0, \"tokens\": " + Tokens(0) + ", \"sessions\": 0, \"sessions_detail\": []}," +
        "\"parse_failed\": {\"sessions\": 0, \"files\": []}}}";
}
