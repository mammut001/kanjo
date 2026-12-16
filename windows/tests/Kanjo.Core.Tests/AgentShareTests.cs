using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>生成性能（perf_by_day）的解析 / 汇总，以及单个 agent 的分享卡。</summary>
public sealed class AgentShareTests : KanjoTestCase
{
    private static PerfDay Day(string agent, string model, long o, double g, int n, params (int, int)[] th) =>
        new("2026-12-10", agent, model, o, g, n, th.ToDictionary(x => x.Item1, x => x.Item2));

    [Fact]
    public void MergeSumsSamplesAndHistograms()
    {
        var summary = PerfStats.Merge([
            Day("claude", "a", 100, 2, 3, (0, 2)),
            Day("claude", "b", 50, 1, 1, (0, 1), (4, 2)),
        ]);
        Assert.NotNull(summary);
        Assert.Equal(4, summary!.SampleCount);
        Assert.Equal(50.0, summary.Tps);
        Assert.Equal(3, summary.TtftHistogram[0]);
        Assert.Equal(2, summary.TtftHistogram[4]);
        Assert.Null(PerfStats.Merge([Day("claude", "a", 0, 0, 0)]));
    }

    [Fact]
    public void TtftMedianInterpolatesInsideTheBucket()
    {
        // 第 0 桶是 [0, 0.05)：1 个样本落在正中间，2 个样本取 1/4 与 3/4 的均值。
        Assert.Equal(0.025, PerfStats.TtftMedian(new Dictionary<int, int> { [0] = 1 })!.Value, 9);
        Assert.Equal(0.025, PerfStats.TtftMedian(new Dictionary<int, int> { [0] = 2 })!.Value, 9);
        Assert.Null(PerfStats.TtftMedian(new Dictionary<int, int>()));
    }

    [Theory]
    [InlineData(null, "—")]
    [InlineData(0.7064, "706 ms")]
    [InlineData(1.042, "1.04s")]
    public void FormatsTtftLikeTheMacApp(double? seconds, string expected) =>
        Assert.Equal(expected, PerfStats.FormatTtft(seconds));

    [Fact]
    public void DecodesPerfByDayAndSkipsBadRows()
    {
        var json = JsonNode.Parse(File.ReadAllText(FixturePath))!.AsObject();
        json["perf_by_day"] = JsonNode.Parse("""
            [{"day":"2026-12-10","agent":"claude","model":"m","o":120,"g":2.5,"n":4,"th":{"3":2,"x":1}},
             {"day":"2026-12-10","agent":"claude"}]
            """);
        var report = ReportDecoder.Decode(json.ToJsonString());
        var row = Assert.Single(report.PerfByDay!);
        Assert.Equal(120, row.OutputTokens);
        Assert.Equal(2, Assert.Single(row.TtftHistogram).Value);

        json.Remove("perf_by_day");
        Assert.Null(ReportDecoder.Decode(json.ToJsonString()).PerfByDay);
    }

    [Fact]
    public void SummaryAttachesPerfToTheAgentAndItsModels()
    {
        var plain = LoadFixture();
        var now = Ts("2026-01-01T00:00:00Z");
        var ctx = new RangeContext(plain, "all", now);
        var target = AgentSummary.Build(plain, ctx.Filtered(), now: now).Rows.First(r => r.Models.Count > 0);
        var model = target.Models[0].Model;

        var report = plain with { PerfByDay = new RoList<PerfDay>([Day(target.Agent, model, 300, 2, 5, (10, 5))]) };
        var row = AgentSummary.Build(report, new RangeContext(report, "all", now).Filtered(), now: now)
            .Rows.Single(r => r.Agent == target.Agent);
        Assert.Equal(150.0, row.Perf!.Tps);
        Assert.Equal(150.0, row.Models.Single(m => m.Model == model).Perf!.Tps);
    }

    [Fact]
    public void ShareCardShowsOneAgentWithPerformanceAndNoButtons()
    {
        OnUi(() =>
        {
            var report = LoadFixture();
            var now = Ts("2026-01-01T00:00:00Z");
            var rows = AgentSummary.Build(report, new RangeContext(report, "all", now).Filtered(), now: now).Rows;
            var row = rows[0];
            var build = AgentShareView.Prepare(report, "all", row.Agent, now);
            Assert.NotNull(build);

            var view = build!();
            var window = TestWindows.ShowSizedToContent(view);
            try
            {
                view.Measure(Size.Infinity);
                view.Arrange(new Rect(view.DesiredSize));
                Assert.Equal(AgentShareView.CardWidth, view.Bounds.Width);
                var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
                Assert.Contains(row.Label, texts);
                Assert.Contains(L10n.Tr("agents.detail.performance").ToUpperInvariant(), texts);
                Assert.Contains("github.com/mammut001/kanjo", texts);
                Assert.Empty(view.GetVisualDescendants().OfType<Clickable>());
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void UnknownAgentAndHiddenProjects()
    {
        var report = LoadFixture();
        var now = Ts("2026-01-01T00:00:00Z");
        Assert.Null(AgentShareView.Prepare(report, "all", "no-such-agent", now));

        OnUi(() =>
        {
            var rows = AgentSummary.Build(report, new RangeContext(report, "all", now).Filtered(), now: now).Rows;
            var row = rows.First(r => r.ProjectShares.Count > 0);
            var secret = row.ProjectShares[0];
            var view = AgentShareView.Prepare(report, "all", row.Agent, now, new HashSet<string> { secret.ProjectId })!();
            var window = TestWindows.ShowSizedToContent(view);
            try
            {
                view.Measure(Size.Infinity);
                view.Arrange(new Rect(view.DesiredSize));
                var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "");
                Assert.DoesNotContain(texts, t => t.StartsWith(secret.ProjectName + " ", StringComparison.Ordinal));
            }
            finally
            {
                window.Close();
            }
        });
    }
}
