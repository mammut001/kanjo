using Xunit;

namespace Kanjo.Core.Tests;

public sealed class WatcherPathsStateTests
{
    private static DateTimeOffset At(int minutes) => DateTimeOffset.FromUnixTimeSeconds(1_700_000_000 + minutes * 60);

    [Fact]
    public void TestFetchesAgainOnlyAfterTheInterval()
    {
        var state = new WatcherPathsState();
        Assert.True(state.Begin(force: false, At(0)));
        Assert.False(state.Begin(force: false, At(0))); // still fetching
        Assert.True(state.Finish(["C:\\a"], At(0)));
        Assert.False(state.Begin(force: false, At(29)));
        Assert.True(state.Begin(force: true, At(29)));
        Assert.False(state.Finish(["c:\\A"], At(29)));
        Assert.False(state.Begin(force: false, At(58)));
        Assert.True(state.Begin(force: false, At(59)));
        // An agent installed in the meantime.
        Assert.True(state.Finish(["C:\\a", "C:\\b"], At(59)));
    }

    [Fact]
    public void TestFailureIsRetriedAndKeepsKnownPaths()
    {
        var state = new WatcherPathsState();
        Assert.True(state.Begin(force: false, At(0)));
        Assert.False(state.Finish(null, At(0)));
        Assert.True(state.Begin(force: false, At(0)));
        Assert.True(state.Finish(["C:\\a"], At(0)));
        Assert.True(state.Begin(force: false, At(30)));
        Assert.False(state.Finish(null, At(30)));
        Assert.True(state.Begin(force: false, At(30)));
        Assert.False(state.Finish(["C:\\a"], At(30)));
        // The clock was set back.
        Assert.True(state.Begin(force: false, At(-500)));
    }
}
