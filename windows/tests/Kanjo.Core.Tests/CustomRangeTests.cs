using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>对应 Mac <c>UsageRecapTests.swift</c> 里的 <c>CustomRangeTests</c>（同样的输入和期望值）。</summary>
public sealed class CustomRangeTests : KanjoTestCase
{
    [Fact]
    public void TestRoundTripAndOrder()
    {
        var r = CustomRange.Create("2026-06-30", "2026-01-01")!;
        Assert.Equal("custom:2026-01-01..2026-06-30", r.Raw);
        Assert.Equal(r, CustomRange.Parse(r.Raw));
    }

    [Fact]
    public void TestBadValuesFallBackToAll()
    {
        var report = RecapFixture.Report();
        foreach (var raw in new[]
                 {
                     "custom", "custom:", "custom:2026-02-30..2026-03-01", "custom:2026-1-1..2026-03-01", "custom:2026-01-01",
                 })
        {
            Assert.Null(CustomRange.Parse(raw));
            Assert.Equal(TimeRange.All, new RangeContext(report, raw, DateTimeOffset.UtcNow).Range);
        }
    }

    [Fact]
    public void TestBothEndsAreIncluded()
    {
        var report = RecapFixture.Report();
        var raw = "custom:2026-03-01..2026-03-02";
        var spec = new RangeContext(report, raw, DateTimeOffset.UtcNow).Spec;
        var filtered = RangeEngine.Filtered(report, spec, RangeContext.FallbackAgent);
        Assert.Equal(
            new[] { "2026-03-01", "2026-03-02" },
            filtered.Project_("alpha")!.ByDay.Select(d => d.Day).ToArray());
    }

    /// <summary>只改结束日期时，面板不能拿旧的计算结果来用。</summary>
    [Fact]
    public void TestPanelDataDistinguishesEndDate()
    {
        var report = RecapFixture.Report();
        var now = DateTimeOffset.UtcNow;
        var cached = new RangeContext(report, "custom:2026-03-01..2026-03-02", now).Spec;
        RangeSpec Spec(string raw) => new RangeContext(report, raw, now).Spec;
        Assert.True(PanelDataKey.Matches(report.GeneratedAt, cached, report, Spec("custom:2026-03-01..2026-03-02")));
        Assert.False(PanelDataKey.Matches(report.GeneratedAt, cached, report, Spec("custom:2026-03-01..2026-03-03")));
    }

    [Fact]
    public void TestOneDayIsNotWrittenAsARange()
    {
        Assert.Equal("Mar 3, 2026", CustomRange.Parse("custom:2026-03-03..2026-03-03")!.Label("en"));
        Assert.Equal("Mar 3 – Mar 4, 2026", CustomRange.Parse("custom:2026-03-03..2026-03-04")!.Label("en"));
    }

    [Fact]
    public void TestCustomIsNotAFixedRange()
    {
        Assert.DoesNotContain(TimeRange.Custom, TimeRanges.All);
        Assert.Equal(7, TimeRanges.All.Count);
    }
}
