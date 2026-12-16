using WindowsTools.Modules.Island.Gestures;
using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>Unit tests for Island scroll and horizontal swipe gesture evaluation, toggles, and debouncing.</summary>
public sealed class IslandGesturesTests
{
    /// <summary>Verifies vertical wheel opens downward, closes upward, and respects individual disable toggles.</summary>
    [Fact]
    public void VerticalScrollExpandsCollapsesAndRespectsToggle()
    {
        var evaluator = new IslandGestureEvaluator();

        Assert.Equal(IslandGestureAction.Expand, evaluator.EvaluateWheel(-120, isHorizontal: false));
        Assert.Equal(IslandGestureAction.Collapse, evaluator.EvaluateWheel(120, isHorizontal: false));
        Assert.Equal(IslandGestureAction.None, evaluator.EvaluateWheel(0, isHorizontal: false));

        evaluator.Settings = new IslandGestureSettings { ScrollToToggleEnabled = false, SwipeTracksEnabled = true };
        Assert.Equal(IslandGestureAction.None, evaluator.EvaluateWheel(-120, isHorizontal: false));
        Assert.Equal(IslandGestureAction.NextTrack, evaluator.EvaluateWheel(120, isHorizontal: true));
    }

    /// <summary>Verifies horizontal swipe and wheel skip tracks with cooldown debouncing and respect toggles.</summary>
    [Fact]
    public void HorizontalSwipeAndWheelSwitchTracksWithCooldown()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
        var evaluator = new IslandGestureEvaluator(timeProvider: clock, cooldown: TimeSpan.FromMilliseconds(350));

        // Vertical drag shouldn't count as horizontal swipe.
        Assert.Equal(IslandGestureAction.None, evaluator.EvaluateHorizontalSwipe(20, 60));

        // Swipe left -> NextTrack; rapid repeat inside cooldown is ignored cleanly.
        Assert.Equal(IslandGestureAction.NextTrack, evaluator.EvaluateHorizontalSwipe(-48, 4));
        Assert.Equal(IslandGestureAction.None, evaluator.EvaluateHorizontalSwipe(48, 2));

        clock.Advance(TimeSpan.FromMilliseconds(400));
        Assert.Equal(IslandGestureAction.PreviousTrack, evaluator.EvaluateHorizontalSwipe(48, 2));

        evaluator.Settings = new IslandGestureSettings { ScrollToToggleEnabled = true, SwipeTracksEnabled = false };
        clock.Advance(TimeSpan.FromMilliseconds(400));
        Assert.Equal(IslandGestureAction.None, evaluator.EvaluateHorizontalSwipe(-60, 0));
        Assert.Equal(IslandGestureAction.None, evaluator.EvaluateWheel(120, isHorizontal: true));
        Assert.Equal(IslandGestureAction.Expand, evaluator.EvaluateWheel(-120, isHorizontal: false));
    }

    private sealed class FakeClock(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow += delta;
    }
}
