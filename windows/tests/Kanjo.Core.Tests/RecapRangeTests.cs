using Kanjo.App;
using Kanjo.App.Views;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>自选日期的起点、起止互相夹住的规则，以及账单里月 / 日标签的语言（Mac <c>CustomRangeTests</c> / <c>UsageRecapTests</c> 的补充）。</summary>
public sealed class RecapRangeTests : KanjoTestCase
{
    [Fact]
    public void RecentMonthIsThirtyDaysEndingOnTheReportDay()
    {
        // sample.json：generated_at 2026-10-23 02:00Z，报告时区 Asia/Shanghai，当天是 10-23。
        var range = CustomRange.RecentMonth(LoadFixture());
        Assert.Equal("2026-09-24", range.First);
        Assert.Equal("2026-10-23", range.Last);
    }

    [Fact]
    public void MovingFromPastToMovesToTooSoItStaysOrdered()
    {
        var range = CustomRange.Create("2026-03-01", "2026-03-31")!;
        var later = range.WithFirst("2026-04-10");
        Assert.Equal("2026-04-10", later.First);
        Assert.Equal("2026-04-10", later.Last);
    }

    [Fact]
    public void MovingToBeforeFromPullsFromBackToTo()
    {
        var range = CustomRange.Create("2026-03-01", "2026-03-31")!;
        var earlier = range.WithLast("2026-02-01");
        Assert.Equal("2026-02-01", earlier.First);
        Assert.Equal("2026-02-01", earlier.Last);
        Assert.Equal("2026-03-01", range.WithLast("2026-03-15").First);
    }

    [Fact]
    public void InvalidDayKeepsTheRangeAsItWas()
    {
        var range = CustomRange.Create("2026-03-01", "2026-03-31")!;
        Assert.Equal(range, range.WithFirst("2026-02-30"));
        Assert.Equal(range, range.WithLast("2026-1-5"));
    }

    [Theory]
    [InlineData("en", "2026-10-22", "Oct 22")]
    [InlineData("zh-Hans", "2026-10-22", "10月22日")]
    [InlineData("de", "2026-10-22", "22. Okt.")]
    public void ShortDayFollowsTheLanguage(string language, string day, string expected) =>
        Assert.Equal(expected, Fmt.ShortDay(day, language));

    [Theory]
    [InlineData("en", "2026-10-01", "Oct")]
    [InlineData("zh-Hans", "2026-10-01", "10月")]
    public void MonthOfDayFollowsTheLanguage(string language, string day, string expected) =>
        Assert.Equal(expected, Fmt.MonthOfDay(day, language));

    [Fact]
    public void UnreadableDayIsReturnedAsIs()
    {
        Assert.Equal("nonsense", Fmt.ShortDay("nonsense", "en"));
        Assert.Equal("nonsense", Fmt.MonthOfDay("nonsense", "en"));
    }

    [Fact]
    public void RecapFileNamesCarryTheYearOrTheDatesNeverAProjectName()
    {
        Assert.Equal("kanjo-2026.png", RecapStudioView.FileName(RecapOptions.ForYear(2026)));
        Assert.Equal("kanjo-2026-03-01-2026-03-31.png",
            RecapStudioView.FileName(RecapOptions.ForRange(CustomRange.Create("2026-03-01", "2026-03-31")!)));
    }

    [Fact]
    public void RecapFlagsRejectAnUnknownStyleOrABadRangeWithoutRendering()
    {
        OnUi(() =>
        {
            var output = Path.Combine(TempDir(), "recap.png");
            var neon = new[] { "--share-image", output, "--data", FixturePath, "--recap", "neon" };
            Assert.Equal(1, ShareImageRunner.Run(output, neon));
            Assert.False(File.Exists(output));

            var badRange = new[]
            {
                "--share-image", output, "--data", FixturePath, "--recap", "dark",
                "--recap-range", "2026-03-31..2026-03-01X",
            };
            Assert.Equal(1, ShareImageRunner.Run(output, badRange));
            Assert.False(File.Exists(output));
        });
    }
}
