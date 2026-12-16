using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>Tests pure easing curves, spring overshoot behavior, and size clamping in <see cref="IslandMotion"/>.</summary>
public sealed class IslandMotionTests
{
    /// <summary>Verifies spring curves start at 0, overshoot above 1 mid-transition, and settle back at 1.</summary>
    [Fact]
    public void SpringCurvesStartAtZeroOvershootAndSettleAtOne()
    {
        Assert.Equal(0, IslandMotion.SpringOut(0), precision: 5);
        Assert.Equal(1, IslandMotion.SpringOut(1), precision: 5);
        Assert.Equal(0, IslandMotion.SpringReturn(0), precision: 5);
        Assert.Equal(1, IslandMotion.SpringReturn(1), precision: 5);

        var maxOut = 0d;
        var maxReturn = 0d;
        for (var i = 1; i < 40; i++)
        {
            var t = i / 40.0;
            maxOut = Math.Max(maxOut, IslandMotion.SpringOut(t));
            maxReturn = Math.Max(maxReturn, IslandMotion.SpringReturn(t));
        }

        Assert.True(maxOut > 1.02, $"Expected SpringOut peak > 1.02, got {maxOut:F4}");
        Assert.True(maxOut < 1.2, $"Expected SpringOut peak < 1.2, got {maxOut:F4}");
        Assert.True(maxReturn > 1.0, $"Expected SpringReturn peak > 1.0, got {maxReturn:F4}");
        Assert.True(maxReturn < maxOut, "SpringReturn should have a gentler overshoot than SpringOut.");
    }

    /// <summary>Verifies Decelerate and EasyEase remain monotonic within [0, 1].</summary>
    [Fact]
    public void FluentCurvesStayWithinUnitInterval()
    {
        var prevDecelerate = 0d;
        var prevEasy = 0d;
        for (var i = 0; i <= 20; i++)
        {
            var t = i / 20.0;
            var d = IslandMotion.Decelerate(t);
            var e = IslandMotion.EasyEase(t);

            Assert.InRange(d, prevDecelerate - 1e-6, 1.0);
            Assert.InRange(e, prevEasy - 1e-6, 1.0);
            prevDecelerate = d;
            prevEasy = e;
        }
    }

    /// <summary>Verifies pixel clamping protects overshooting animations against invalid bounds.</summary>
    [Fact]
    public void ClampPixelBoundsOutOfRangeValues()
    {
        Assert.Equal(1, IslandMotion.ClampPixel(-20, 1, 500));
        Assert.Equal(500, IslandMotion.ClampPixel(640, 1, 500));
        Assert.Equal(240, IslandMotion.ClampPixel(240, 1, 500));
        Assert.True(IslandMotion.SpringExpandDuration > IslandMotion.ExpandDuration);
    }

    /// <summary>Verifies staggered entrance delays grow linearly and cap at MaxStaggeredItems.</summary>
    [Fact]
    public void StaggerDelayScalesAndCapsForLongLists()
    {
        var baseDelay = TimeSpan.FromMilliseconds(50);
        Assert.Equal(baseDelay, IslandMotion.StaggerDelay(0, baseDelay));
        Assert.Equal(baseDelay + IslandMotion.StaggerStep, IslandMotion.StaggerDelay(1, baseDelay));
        Assert.Equal(
            IslandMotion.StaggerDelay(IslandMotion.MaxStaggeredItems, baseDelay),
            IslandMotion.StaggerDelay(IslandMotion.MaxStaggeredItems + 10, baseDelay));
    }

    /// <summary>Verifies ResolveEasing and ResolveDuration select spring vs fluent curves per animation style.</summary>
    [Fact]
    public void ResolveEasingAndDurationRespectAnimationStyle()
    {
        Assert.Equal(TimeSpan.Zero, IslandMotion.ResolveDuration(IslandAnimationStyle.Off, growing: true, fullModeTransition: true));
        Assert.Equal(IslandMotion.ExpandDuration, IslandMotion.ResolveDuration(IslandAnimationStyle.Gentle, growing: true, fullModeTransition: true));
        Assert.Equal(IslandMotion.SpringExpandDuration, IslandMotion.ResolveDuration(IslandAnimationStyle.Dynamic, growing: true, fullModeTransition: true));
        Assert.Equal(IslandMotion.CollapseDuration, IslandMotion.ResolveDuration(IslandAnimationStyle.Dynamic, growing: false, fullModeTransition: true));

        var dynamicMid = IslandMotion.ResolveEasing(IslandAnimationStyle.Dynamic, growing: true, fullModeTransition: true)(0.45);
        var gentleMid = IslandMotion.ResolveEasing(IslandAnimationStyle.Gentle, growing: true, fullModeTransition: true)(0.45);
        Assert.True(dynamicMid > 1.0, $"Expected dynamic spring curve to overshoot above 1.0 at t=0.45, got {dynamicMid:F4}");
        Assert.InRange(gentleMid, 0.0, 1.0);
    }
}
