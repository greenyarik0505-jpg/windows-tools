using WindowsTools.Modules.Snap;

namespace WindowsTools.Snap.Tests;

public sealed class CustomZonesAndResizeTests
{
    [Fact]
    public void CustomZoneLayout_ResolvesNormalizedZonesWithoutGaps()
    {
        var workArea = new SnapRect(0, 0, 1920, 1040);
        var layout = new CustomZoneLayout(
            new MonitorLayoutKey("MON1", 1920, 1080, 96),
            [
                new NormalizedZone("left", 0.0, 0.0, 0.25, 1.0),
                new NormalizedZone("main", 0.25, 0.0, 0.75, 1.0),
            ]);

        var resolved = layout.ResolveZones(workArea);

        Assert.Equal(2, resolved.Count);
        Assert.Equal(0, resolved[0].Left);
        Assert.Equal(resolved[0].Right, resolved[1].Left);
        Assert.Equal(workArea.Right, resolved[1].Right);
    }

    [Fact]
    public void ResizeHorizontalPair_ClampsToMinimumWidths()
    {
        var left = new SnapRect(0, 0, 500, 1000);
        var right = new SnapRect(500, 0, 500, 1000);

        // Try to drag border 400px to the right, but right window has minWidth = 300.
        var (newLeft, newRight) = AdjacentResizeCalculator.ResizeHorizontalPair(
            left,
            right,
            deltaX: 400,
            minLeftWidth: 200,
            minRightWidth: 300);

        Assert.Equal(700, newLeft.Width);
        Assert.Equal(700, newRight.Left);
        Assert.Equal(300, newRight.Width);
    }

    [Fact]
    public void ResizeVerticalPair_ClampsToMinimumHeights()
    {
        var top = new SnapRect(0, 0, 800, 400);
        var bottom = new SnapRect(0, 400, 800, 400);

        var (newTop, newBottom) = AdjacentResizeCalculator.ResizeVerticalPair(
            top,
            bottom,
            deltaY: -300,
            minTopHeight: 200,
            minBottomHeight: 200);

        Assert.Equal(200, newTop.Height);
        Assert.Equal(200, newBottom.Top);
        Assert.Equal(600, newBottom.Height);
    }
}
