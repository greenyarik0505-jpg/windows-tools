using WindowsTools.Core.Hotkeys;
using WindowsTools.Modules.Input;

namespace WindowsTools.Input.Tests;

public sealed class InputGuardsTests
{
    [Fact]
    public void DebounceFilter_BlocksRapidDuplicate_AndAllowsAfterInterval()
    {
        var time = new FakeTimeProvider();
        var filter = new InputDebounceFilter(TimeSpan.FromMilliseconds(50), time);

        Assert.True(filter.ShouldAllow(0x41));
        time.Advance(TimeSpan.FromMilliseconds(20));
        Assert.False(filter.ShouldAllow(0x41));
        time.Advance(TimeSpan.FromMilliseconds(40));
        Assert.True(filter.ShouldAllow(0x41));
    }

    [Fact]
    public void CloseProtectionGuard_RequiresDoublePressWithinWindow()
    {
        var time = new FakeTimeProvider();
        var guard = new CloseProtectionGuard(TimeSpan.FromSeconds(2), time);

        Assert.False(guard.ShouldAllowClose());
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(guard.ShouldAllowClose());
    }

    [Fact]
    public void SuperKeyAndTouchpad_BehaveAsExpected()
    {
        Assert.Equal(
            HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.Win,
            SuperKeyMapper.SuperModifiers);
        Assert.True(TouchpadThreeFingerMapper.IsThreeFingerTap(3));
        Assert.False(TouchpadThreeFingerMapper.IsThreeFingerTap(2));
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }
}
