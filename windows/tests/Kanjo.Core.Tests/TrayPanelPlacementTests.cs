using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

public sealed class TrayPanelPlacementTests
{
    // 1920x1080 primary screen, panel 340x440 DIP, 12 DIP margin.
    private static readonly ScreenRect Primary = new(0, 0, 1920, 1080);
    private const double PanelW = 340;
    private const double PanelH = 440;

    [Fact]
    public void TaskbarAtBottom_PlacesPanelBottomRight()
    {
        var work = new ScreenRect(0, 0, 1920, 1040);
        Assert.Equal(TaskbarEdge.Bottom, TrayPanelPlacement.TaskbarEdgeOf(Primary, work));
        Assert.Equal((1568, 588), TrayPanelPlacement.Place(Primary, work, PanelW, PanelH, 1.0));
    }

    [Fact]
    public void TaskbarAtTop_PlacesPanelTopRight()
    {
        var work = new ScreenRect(0, 40, 1920, 1040);
        Assert.Equal(TaskbarEdge.Top, TrayPanelPlacement.TaskbarEdgeOf(Primary, work));
        Assert.Equal((1568, 52), TrayPanelPlacement.Place(Primary, work, PanelW, PanelH, 1.0));
    }

    [Fact]
    public void TaskbarAtLeft_PlacesPanelBottomLeft()
    {
        var work = new ScreenRect(60, 0, 1860, 1080);
        Assert.Equal(TaskbarEdge.Left, TrayPanelPlacement.TaskbarEdgeOf(Primary, work));
        Assert.Equal((72, 628), TrayPanelPlacement.Place(Primary, work, PanelW, PanelH, 1.0));
    }

    [Fact]
    public void TaskbarAtRight_PlacesPanelBottomRightOfWorkArea()
    {
        var work = new ScreenRect(0, 0, 1860, 1080);
        Assert.Equal(TaskbarEdge.Right, TrayPanelPlacement.TaskbarEdgeOf(Primary, work));
        Assert.Equal((1508, 628), TrayPanelPlacement.Place(Primary, work, PanelW, PanelH, 1.0));
    }

    [Fact]
    public void AutoHiddenTaskbar_WorkAreaEqualsBounds_PlacesPanelBottomRight()
    {
        var work = Primary;
        Assert.Equal(TaskbarEdge.None, TrayPanelPlacement.TaskbarEdgeOf(Primary, work));
        Assert.Equal((1568, 628), TrayPanelPlacement.Place(Primary, work, PanelW, PanelH, 1.0));
    }

    [Fact]
    public void SecondaryMonitorWithNegativeCoordinates_At150Percent_TaskbarTop_PlacesTopRight()
    {
        // Secondary monitor to the left of the primary, 2560x1440 physical, 48 px taskbar on top.
        var bounds = new ScreenRect(-2560, -300, 2560, 1440);
        var work = new ScreenRect(-2560, -252, 2560, 1392);
        Assert.Equal(TaskbarEdge.Top, TrayPanelPlacement.TaskbarEdgeOf(bounds, work));
        // 340x440 DIP at 1.5 = 510x660 px; margin 18 px. Right edge of work area is x = 0.
        Assert.Equal((-528, -234), TrayPanelPlacement.Place(bounds, work, PanelW, PanelH, 1.5));
    }

    [Fact]
    public void SecondaryMonitorWithNegativeCoordinates_At150Percent_TaskbarBottom_PlacesBottomRight()
    {
        var bounds = new ScreenRect(-2560, -300, 2560, 1440);
        var work = new ScreenRect(-2560, -300, 2560, 1392);
        Assert.Equal(TaskbarEdge.Bottom, TrayPanelPlacement.TaskbarEdgeOf(bounds, work));
        // Work bottom = 1092; y = 1092 - 660 - 18 = 414.
        Assert.Equal((-528, 414), TrayPanelPlacement.Place(bounds, work, PanelW, PanelH, 1.5));
    }

    [Fact]
    public void SecondaryMonitorWithNegativeCoordinates_At150Percent_TaskbarLeft_PlacesBottomLeft()
    {
        var bounds = new ScreenRect(-2560, 0, 2560, 1440);
        var work = new ScreenRect(-2488, 0, 2488, 1440);
        Assert.Equal(TaskbarEdge.Left, TrayPanelPlacement.TaskbarEdgeOf(bounds, work));
        // x = -2488 + 18 = -2470; y = 1440 - 660 - 18 = 762.
        Assert.Equal((-2470, 762), TrayPanelPlacement.Place(bounds, work, PanelW, PanelH, 1.5));
    }

    [Fact]
    public void PanelNeverLeavesWorkArea_OnSmallScreen()
    {
        var bounds = new ScreenRect(0, 0, 800, 600);
        var work = new ScreenRect(0, 0, 800, 560);
        var (x, y) = TrayPanelPlacement.Place(bounds, work, 900, 900, 1.0);
        Assert.Equal(0, x);
        Assert.Equal(0, y);
    }
}
