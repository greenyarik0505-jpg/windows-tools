using WindowsTools.Core.Hotkeys;
using WindowsTools.Modules.Input;
using Xunit;

namespace WindowsTools.Input.Tests;

/// <summary>
/// Tests for InputGuards.
/// </summary>
public sealed class InputGuardsTests
{
    /// <summary>
    /// Verifies: Debounce filter swallows fast release then press chatter including its release.
    /// </summary>
    [Fact]
    public void DebounceFilterSwallowsFastReleaseThenPressChatterIncludingItsRelease()
    {
        var time = new FakeTimeProvider();
        var filter = new InputDebounceFilter(TimeSpan.FromMilliseconds(50), time);

        Assert.True(filter.ShouldAllow(0x01, isDown: true));
        time.Advance(TimeSpan.FromMilliseconds(80));
        Assert.True(filter.ShouldAllow(0x01, isDown: false));

        time.Advance(TimeSpan.FromMilliseconds(10));
        Assert.False(filter.ShouldAllow(0x01, isDown: true));
        time.Advance(TimeSpan.FromMilliseconds(5));
        Assert.False(filter.ShouldAllow(0x01, isDown: false));
    }

    /// <summary>
    /// Verifies: Debounce filter allows press after interval since release.
    /// </summary>
    [Fact]
    public void DebounceFilterAllowsPressAfterIntervalSinceRelease()
    {
        var time = new FakeTimeProvider();
        var filter = new InputDebounceFilter(TimeSpan.FromMilliseconds(50), time);

        Assert.True(filter.ShouldAllow(0x41, isDown: true));
        Assert.True(filter.ShouldAllow(0x41, isDown: false));
        time.Advance(TimeSpan.FromMilliseconds(60));
        Assert.True(filter.ShouldAllow(0x41, isDown: true));
    }

    /// <summary>
    /// Verifies: Debounce filter does not eat keyboard auto repeat.
    /// </summary>
    [Fact]
    public void DebounceFilterDoesNotEatKeyboardAutoRepeat()
    {
        var time = new FakeTimeProvider();
        var filter = new InputDebounceFilter(TimeSpan.FromMilliseconds(50), time);

        Assert.True(filter.ShouldAllow(0x41, isDown: true));
        for (var i = 0; i < 10; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(33));
            Assert.True(filter.ShouldAllow(0x41, isDown: true));
        }

        Assert.True(filter.ShouldAllow(0x41, isDown: false));
    }

    /// <summary>
    /// Verifies: Debounce filter tracks each key separately.
    /// </summary>
    [Fact]
    public void DebounceFilterTracksEachKeySeparately()
    {
        var time = new FakeTimeProvider();
        var filter = new InputDebounceFilter(TimeSpan.FromMilliseconds(50), time);

        Assert.True(filter.ShouldAllow(0x41, isDown: true));
        Assert.True(filter.ShouldAllow(0x41, isDown: false));
        Assert.True(filter.ShouldAllow(0x42, isDown: true));
    }

    /// <summary>
    /// Verifies: Debounce filter ignores wall clock jumps.
    /// </summary>
    [Fact]
    public void DebounceFilterIgnoresWallClockJumps()
    {
        var time = new FakeTimeProvider();
        var filter = new InputDebounceFilter(TimeSpan.FromMilliseconds(50), time);

        Assert.True(filter.ShouldAllow(0x01, isDown: true));
        Assert.True(filter.ShouldAllow(0x01, isDown: false));
        time.JumpWallClock(TimeSpan.FromHours(1));
        Assert.False(filter.ShouldAllow(0x01, isDown: true));
    }

    /// <summary>
    /// Verifies: Close protection guard requires double press within window.
    /// </summary>
    [Fact]
    public void CloseProtectionGuardRequiresDoublePressWithinWindow()
    {
        var time = new FakeTimeProvider();
        var guard = new CloseProtectionGuard(TimeSpan.FromSeconds(2), time);

        Assert.False(guard.ShouldAllowClose(1));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(guard.ShouldAllowClose(1));
    }

    /// <summary>
    /// Verifies: Close protection guard does not confirm across windows.
    /// </summary>
    [Fact]
    public void CloseProtectionGuardDoesNotConfirmAcrossWindows()
    {
        var time = new FakeTimeProvider();
        var guard = new CloseProtectionGuard(TimeSpan.FromSeconds(2), time);

        Assert.False(guard.ShouldAllowClose(1));
        Assert.False(guard.ShouldAllowClose(2));
        Assert.True(guard.ShouldAllowClose(1));
    }

    /// <summary>
    /// Verifies: Close protection guard expires first press.
    /// </summary>
    [Fact]
    public void CloseProtectionGuardExpiresFirstPress()
    {
        var time = new FakeTimeProvider();
        var guard = new CloseProtectionGuard(TimeSpan.FromSeconds(2), time);

        Assert.False(guard.ShouldAllowClose(1));
        time.Advance(TimeSpan.FromSeconds(3));
        Assert.False(guard.ShouldAllowClose(1));
        Assert.True(guard.ShouldAllowClose(1));
    }

    /// <summary>
    /// Verifies: the Super key maps to Ctrl+Alt+Shift and never injects the Windows key.
    /// </summary>
    [Fact]
    public void SuperKeyMapsToCtrlAltShift()
    {
        Assert.Equal(
            HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift,
            SuperKeyMapper.SuperModifiers);
        Assert.Equal([0x11, 0x12, 0x10], SuperKeyMapper.ToVirtualKeys());
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _wallClock = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private long _timestamp = 1_000_000;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => _wallClock;

        public override long GetTimestamp() => _timestamp;

        public void Advance(TimeSpan delta)
        {
            _wallClock += delta;
            _timestamp += delta.Ticks;
        }

        public void JumpWallClock(TimeSpan delta) => _wallClock += delta;
    }
}
