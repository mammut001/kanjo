using System.Text;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// 未归属 / 已排除桶按 agent 拆开后要等于桶的合计；有按日数据时不按会话时长估算
/// （1:1 对应 Mac 版 <c>BucketAgentUsageTests.swift</c>）。
/// </summary>
public sealed class BucketAgentUsageTests : KanjoTestCase
{
    // 一个会话从 11-26 01:00 到 11-27 11:00（UTC），大部分用量在 26 日。
    private const string ModelDays = """
        ,"by_model_by_day":[
          {"day":"2026-11-26","model":"m","agent":"codex","cost":3.5,"tokens":{"total":350},"estimated":false},
          {"day":"2026-11-27","model":"m","agent":"codex","cost":0.5,"tokens":{"total":50},"estimated":false}]
        """;

    private const string Template = """
        {"schema_version":1,"generated_at":"2026-11-27T12:00:00Z","timezone":"UTC","currency":"USD","cost_note":"",
         "totals":{"cost":4,"credits":6,"tokens":{"total":400},"sessions":1},"projects":[],
         "subscriptions":{"codex":{"plan":"p","plan_label":"P","monthly_price_usd":1,"cycle_start":"2026-11-27T00:00:00Z",
           "cycle_end":"2026-12-27T00:00:00Z","cycle_source":"manual","extra_usage_enabled":false,"source":"manual"}},
         "buckets":{
           "unattributed":{"cost":4,"credits":6,"tokens":{"total":400},"sessions":1@DAYS@,"sessions_detail":[
             {"id":"s1","agent":"codex","label":"Codex","started":"2026-11-26T01:00:00Z","ended":"2026-11-27T11:00:00Z",
              "models":["m"],"cost":4,"credits":6,"tokens":{"total":400},"share":1,"attribution":"none","subagents":0}]},
           "excluded":{"cost":0,"tokens":{"total":0},"sessions":0,"sessions_detail":[]},
           "parse_failed":{"sessions":0,"files":[]}}}
        """;

    private static readonly DateTimeOffset Now = Ts("2026-11-27T12:00:00Z");

    private static UsageReport Report(bool withModelDays) =>
        ReportDecoder.Decode(Encoding.UTF8.GetBytes(Template.Replace("@DAYS@", withModelDays ? ModelDays : "")));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TestAgentRowsAddUpToTheTotal(bool withModelDays)
    {
        var report = Report(withModelDays);
        foreach (var range in TimeRanges.All)
        {
            var filtered = RangeEngine.Filtered(report, RangeEngine.Spec(range, report, Now), RangeContext.FallbackAgent);
            var summary = AgentSummary.Build(report, filtered, now: Now);
            Assert.Equal(filtered.Cost, summary.Rows.Sum(r => r.Cost), 9);
            Assert.Equal(filtered.Tokens, summary.Rows.Sum(r => r.Tokens));
            Assert.Equal(filtered.Credits, summary.Rows.Sum(r => r.Credits), 9);
        }
    }

    /// <summary>credits 也按记录的日期算，不分给当天没用过的 agent。</summary>
    [Fact]
    public void TestCreditsUseTheRecordedDayAndAgent()
    {
        var report = ReportDecoder.Decode(Encoding.UTF8.GetBytes("""
        {"schema_version":1,"generated_at":"2026-11-27T12:00:00Z","timezone":"UTC","currency":"USD","cost_note":"",
         "totals":{"cost":0,"credits":500,"tokens":{"total":0},"sessions":1},"projects":[
           {"id":"p","name":"p","cost":0,"credits":400,"tokens":{"total":0},"sessions":0,"sessions_detail":[],"by_model":[],
            "by_agent":[{"agent":"qoderwork","label":"QoderWork","cost":0,"credits":100,"tokens":{"total":0},"sessions":0},
                        {"agent":"workbuddy","label":"WorkBuddy","cost":0,"credits":300,"tokens":{"total":0},"sessions":0}],
            "by_day":[{"day":"2026-11-13","cost":0,"tokens":0,"credits":300},{"day":"2026-11-27","cost":0,"tokens":0,"credits":100}],
            "by_model_by_day":[
              {"day":"2026-11-13","model":"m","agent":"workbuddy","cost":0,"credits":300,"tokens":{"total":0},"estimated":false},
              {"day":"2026-11-27","model":"m","agent":"qoderwork","cost":0,"credits":100,"tokens":{"total":0},"estimated":false}]}],
         "buckets":{
           "unattributed":{"cost":0,"credits":100,"tokens":{"total":0},"sessions":1,"by_model_by_day":[
               {"day":"2026-11-26","model":"m","agent":"trae","cost":0,"credits":90,"tokens":{"total":0},"estimated":false},
               {"day":"2026-11-27","model":"m","agent":"trae","cost":0,"credits":10,"tokens":{"total":0},"estimated":false}],
             "sessions_detail":[
             {"id":"s1","agent":"trae","label":"Trae","started":"2026-11-26T12:00:00Z","ended":"2026-11-27T12:00:00Z",
              "models":["m"],"cost":0,"credits":100,"tokens":{"total":0},"share":1,"attribution":"none","subagents":0}]},
           "excluded":{"cost":0,"tokens":{"total":0},"sessions":0,"sessions_detail":[]},
           "parse_failed":{"sessions":0,"files":[]}}}
        """));
        var filtered = RangeEngine.Filtered(report, RangeEngine.Spec(TimeRange.Today, report, Now), RangeContext.FallbackAgent);
        Assert.Equal(110, filtered.Credits, 9);
        var rows = AgentSummary.Build(report, filtered, now: Now).Rows.Where(r => r.Credits > 0)
            .ToDictionary(r => r.Agent, r => r.Credits);
        Assert.Equal(new Dictionary<string, double> { ["qoderwork"] = 100, ["trae"] = 10 }, rows);
    }

    [Fact]
    public void TestTodayAndSubscriptionUseTheRecordedDay()
    {
        var report = Report(withModelDays: true);
        var filtered = RangeEngine.Filtered(report, RangeEngine.Spec(TimeRange.Today, report, Now), RangeContext.FallbackAgent);
        var row = Assert.Single(AgentSummary.Build(report, filtered, now: Now).Rows);
        Assert.Equal("Codex CLI", row.Label);
        Assert.Equal(0.5, row.Cost, 9);
        Assert.Equal(50, row.Tokens);
        Assert.Equal(0.5, Assert.Single(SubscriptionValue.Rows(report, Now)).Usage, 9);
    }
}
