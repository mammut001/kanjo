using Kanjo.App;
using Xunit;

namespace Kanjo.Core.Tests;

public sealed class FooterStatusTests : KanjoTestCase
{
    [Fact]
    public void TestUpdatedAtUsesLastRefreshOutsideSnapshotMode()
    {
        var lastRefresh = new DateTimeOffset(2026, 6, 15, 10, 15, 0, TimeSpan.Zero);
        var now = lastRefresh.AddMinutes(90);

        var chosen = ShortDate.UpdatedAt(lastRefresh, now, snapshotMode: false);

        Assert.Equal(lastRefresh, chosen);
        var expectedClock = lastRefresh.ToLocalTime().ToString("HH:mm");
        var currentClock = now.ToLocalTime().ToString("HH:mm");
        Assert.NotEqual(currentClock, expectedClock);
        Assert.Equal(
            $"Updated {expectedClock}",
            L10n.TrL(null, "menu.updated_at", ShortDate.Clock(chosen!.Value)));
    }

    [Fact]
    public void TestUpdatedAtUsesReportTimeInSnapshotMode()
    {
        var lastRefresh = new DateTimeOffset(2026, 6, 15, 10, 15, 0, TimeSpan.Zero);
        var reportTime = new DateTimeOffset(2026, 6, 14, 22, 40, 0, TimeSpan.FromHours(2));

        var chosen = ShortDate.UpdatedAt(lastRefresh, reportTime, snapshotMode: true);

        Assert.Equal(reportTime, chosen);
        var expectedClock = reportTime.ToLocalTime().ToString("HH:mm");
        Assert.Equal(
            $"Updated {expectedClock}",
            L10n.TrL(null, "menu.updated_at", ShortDate.Clock(chosen!.Value)));
    }

    [Fact]
    public void TestUpdatedAtReturnsNullWhenNeverRefreshed()
    {
        var now = new DateTimeOffset(2026, 6, 15, 11, 45, 0, TimeSpan.Zero);

        Assert.Null(ShortDate.UpdatedAt(null, now, snapshotMode: false));
        Assert.Null(ShortDate.UpdatedAt(null, now, snapshotMode: true));
    }
}
