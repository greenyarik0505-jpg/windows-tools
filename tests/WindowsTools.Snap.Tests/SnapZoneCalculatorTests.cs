using WindowsTools.Modules.Snap;
using Xunit;

namespace WindowsTools.Snap.Tests;

/// <summary>
/// Tests for SnapZoneCalculator.
/// </summary>
public sealed class SnapZoneCalculatorTests
{
    /// <summary>
    /// Verifies: Halves cover work area without gaps or overlaps even for odd widths.
    /// </summary>
    [Fact]
    public void HalvesCoverWorkAreaWithoutGapsOrOverlapsEvenForOddWidths()
    {
        var workArea = new SnapRect(0, 0, 1921, 1033);

        var left = SnapZoneCalculator.Calculate(workArea, SnapPreset.LeftHalf);
        var right = SnapZoneCalculator.Calculate(workArea, SnapPreset.RightHalf);

        Assert.Equal(workArea.Left, left.Left);
        Assert.Equal(left.Right, right.Left);
        Assert.Equal(workArea.Right, right.Right);
        Assert.Equal(workArea.Width, left.Width + right.Width);
    }

    /// <summary>
    /// Verifies: Thirds cover work area without gaps or overlaps.
    /// </summary>
    [Fact]
    public void ThirdsCoverWorkAreaWithoutGapsOrOverlaps()
    {
        var workArea = new SnapRect(100, 50, 2560, 1400);

        var left = SnapZoneCalculator.Calculate(workArea, SnapPreset.LeftThird);
        var center = SnapZoneCalculator.Calculate(workArea, SnapPreset.CenterThird);
        var right = SnapZoneCalculator.Calculate(workArea, SnapPreset.RightThird);

        Assert.Equal(workArea.Left, left.Left);
        Assert.Equal(left.Right, center.Left);
        Assert.Equal(center.Right, right.Left);
        Assert.Equal(workArea.Right, right.Right);
    }

    /// <summary>
    /// Verifies: Next in cycle cycles left presets.
    /// </summary>
    [Fact]
    public void NextInCycleCyclesLeftPresets()
    {
        var first = SnapZoneCalculator.NextInCycle(null, SnapPreset.LeftHalf);
        var second = SnapZoneCalculator.NextInCycle(first, SnapPreset.LeftHalf);
        var third = SnapZoneCalculator.NextInCycle(second, SnapPreset.LeftHalf);
        var fourth = SnapZoneCalculator.NextInCycle(third, SnapPreset.LeftHalf);

        Assert.Equal(SnapPreset.LeftHalf, first);
        Assert.Equal(SnapPreset.LeftTwoThirds, second);
        Assert.Equal(SnapPreset.LeftThird, third);
        Assert.Equal(SnapPreset.LeftHalf, fourth);
    }

    /// <summary>
    /// Verifies: Compensate frame margins expands target by invisible dwm borders.
    /// </summary>
    [Fact]
    public void CompensateFrameMarginsExpandsTargetByInvisibleDwmBorders()
    {
        var target = new SnapRect(0, 0, 960, 1040);
        var windowRect = new SnapRect(100, 100, 800, 600);
        var extendedFrame = new SnapRect(107, 100, 786, 593);

        var compensated = SnapZoneCalculator.CompensateFrameMargins(target, windowRect, extendedFrame);

        Assert.Equal(-7, compensated.Left);
        Assert.Equal(0, compensated.Top);
        Assert.Equal(974, compensated.Width);
        Assert.Equal(1047, compensated.Height);
    }

    /// <summary>
    /// Verifies that starting a drag restores the pre-snap size while keeping the cursor at the same
    /// relative spot on the title bar instead of jumping back to the old position.
    /// </summary>
    [Fact]
    public void RestoreSizeUnderCursorKeepsCursorRelativePositionAndTopEdge()
    {
        var snapped = new SnapRect(0, 0, 960, 1040);
        var original = new SnapRect(1200, 300, 800, 600);

        var restored = SnapZoneCalculator.RestoreSizeUnderCursor(snapped, original, cursorX: 480);

        Assert.Equal(800, restored.Width);
        Assert.Equal(600, restored.Height);
        Assert.Equal(0, restored.Top);
        Assert.Equal(80, restored.Left);
        Assert.InRange(480, restored.Left, restored.Right);
    }
}
