using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>面板旁边详情卡的摆放规则（对应 Mac 的 SideCardPlacement，这里 y 向下）。</summary>
public sealed class SideCardPlacementTests
{
    private static readonly HoverRect Screen = new(0, 0, 1920, 1080);
    private static readonly HoverSize Card = new(SideCardPlacement.CardWidth, 200);

    [Fact]
    public void PrefersTheLeftOfThePanelAndAlignsWithTheRow()
    {
        var frame = SideCardPlacement.Place(
            new HoverRect(510, 300, 360, 40), new HoverRect(500, 100, 380, 600), Card, Screen);

        Assert.True(frame.OnLeft);
        Assert.Equal(500 - SideCardPlacement.Gap - SideCardPlacement.CardWidth, frame.X);
        Assert.Equal(300, frame.Y);
        Assert.Equal(200, frame.Height);
        Assert.False(frame.NeedsScroll);
    }

    [Fact]
    public void GoesRightWhenThereIsNoRoomOnTheLeft()
    {
        var frame = SideCardPlacement.Place(
            new HoverRect(10, 300, 360, 40), new HoverRect(0, 100, 380, 600), Card, Screen);

        Assert.False(frame.OnLeft);
        Assert.Equal(380 + SideCardPlacement.Gap, frame.X);
    }

    [Fact]
    public void ClampsIntoTheScreenWhenNeitherSideFits()
    {
        var screen = new HoverRect(0, 0, 700, 800);
        var frame = SideCardPlacement.Place(
            new HoverRect(170, 100, 360, 40), new HoverRect(160, 0, 380, 600), Card, screen);

        Assert.True(frame.OnLeft);
        Assert.Equal(0, frame.X);
    }

    [Fact]
    public void TallCardIsLimitedToTheScreenAndScrolls()
    {
        var frame = SideCardPlacement.Place(
            new HoverRect(510, 300, 360, 40), new HoverRect(500, 100, 380, 600),
            new HoverSize(SideCardPlacement.CardWidth, 2000), Screen);

        Assert.True(frame.NeedsScroll);
        Assert.Equal(1080, frame.Height);
        Assert.Equal(0, frame.Y);
    }

    [Fact]
    public void KeepsTheBottomOfTheCardOnScreen()
    {
        var frame = SideCardPlacement.Place(
            new HoverRect(510, 1000, 360, 40), new HoverRect(500, 500, 380, 560), Card, Screen);

        Assert.Equal(1080 - 200, frame.Y);
    }
}
