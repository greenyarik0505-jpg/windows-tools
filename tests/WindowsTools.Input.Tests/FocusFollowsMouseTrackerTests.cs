using WindowsTools.Modules.Input;
using Xunit;

namespace WindowsTools.Input.Tests;

/// <summary>
/// Tests for <see cref="FocusFollowsMouseTracker"/>.
/// </summary>
public sealed class FocusFollowsMouseTrackerTests
{
    /// <summary>
    /// Verifies that a window is focused only after the cursor stayed over it for the delay.
    /// </summary>
    [Fact]
    public void FocusesWindowOnlyAfterDelay()
    {
        var clock = new FakeTimeProvider();
        var tracker = new FocusFollowsMouseTracker(TimeSpan.FromMilliseconds(200), clock);

        Assert.Null(tracker.OnCursorOverWindow(10));
        clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Null(tracker.OnCursorOverWindow(10));

        clock.Advance(TimeSpan.FromMilliseconds(150));
        Assert.Equal(10, tracker.OnCursorOverWindow(10));
        Assert.Null(tracker.OnCursorOverWindow(10));
    }

    /// <summary>
    /// Verifies that moving to another window restarts the delay.
    /// </summary>
    [Fact]
    public void MovingToAnotherWindowRestartsDelay()
    {
        var clock = new FakeTimeProvider();
        var tracker = new FocusFollowsMouseTracker(TimeSpan.FromMilliseconds(200), clock);

        _ = tracker.OnCursorOverWindow(10);
        clock.Advance(TimeSpan.FromMilliseconds(250));
        Assert.Null(tracker.OnCursorOverWindow(20));

        clock.Advance(TimeSpan.FromMilliseconds(150));
        Assert.Null(tracker.OnCursorOverWindow(20));

        clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Equal(20, tracker.OnCursorOverWindow(20));
    }

    /// <summary>
    /// Verifies that no window under the cursor cancels the pending focus.
    /// </summary>
    [Fact]
    public void NoWindowCancelsPendingFocus()
    {
        var clock = new FakeTimeProvider();
        var tracker = new FocusFollowsMouseTracker(TimeSpan.FromMilliseconds(200), clock);

        _ = tracker.OnCursorOverWindow(10);
        clock.Advance(TimeSpan.FromMilliseconds(250));
        Assert.Null(tracker.OnCursorOverWindow(0));
        clock.Advance(TimeSpan.FromMilliseconds(250));
        Assert.Null(tracker.OnCursorOverWindow(10));
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestamp;

        public void Advance(TimeSpan by) => _timestamp += by.Ticks;
    }
}
