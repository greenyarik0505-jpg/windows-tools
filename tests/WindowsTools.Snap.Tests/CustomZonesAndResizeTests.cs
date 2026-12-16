using WindowsTools.Modules.Snap;
using Xunit;

namespace WindowsTools.Snap.Tests;

/// <summary>
/// Tests for CustomZonesAndResize.
/// </summary>
public sealed class CustomZonesAndResizeTests
{
    /// <summary>
    /// Verifies: Custom zone layout resolves normalized zones without gaps.
    /// </summary>
    [Fact]
    public void CustomZoneLayoutResolvesNormalizedZonesWithoutGaps()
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

    /// <summary>
    /// Verifies: Resize horizontal pair clamps to minimum widths.
    /// </summary>
    [Fact]
    public void ResizeHorizontalPairClampsToMinimumWidths()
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

    /// <summary>
    /// Verifies: Resize vertical pair clamps to minimum heights.
    /// </summary>
    [Fact]
    public void ResizeVerticalPairClampsToMinimumHeights()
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
