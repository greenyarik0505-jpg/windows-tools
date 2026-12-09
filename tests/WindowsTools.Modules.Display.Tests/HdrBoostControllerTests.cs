using WindowsTools.Interop;
using WindowsTools.Modules.Display.Hdr;
using Xunit;

namespace WindowsTools.Modules.Display.Tests;

public sealed class HdrBoostControllerTests
{
    private readonly FakeHdrDisplays _displays = new();
    private readonly FakeScreenGain _gain = new();
    private readonly FakeNotifier _notifier = new();
    private readonly ManualTimeProvider _time = new();

    [Fact]
    public void BoostIsOffAndCostsNothingByDefault()
    {
        _displays.Displays.Add(FakeHdrDisplays.Hdr("a"));
        using var boost = Create();

        Assert.False(boost.IsActive);
        Assert.False(boost.IsWatching);
        Assert.Equal(HdrBoostController.DefaultPercent, boost.Percent);
        Assert.Empty(_gain.Applied);
        Assert.Empty(_time.Timers);
        Assert.Equal(0, _notifier.ActiveSubscriptions);
    }

    [Fact]
    public void BoostIsOfferedOnlyWhenHdrIsOnForEveryDisplay()
    {
        using var boost = Create();
        Assert.False(boost.GetAvailability().CanBoost);

        _displays.Displays.Add(FakeHdrDisplays.Hdr("a"));
        Assert.True(boost.GetAvailability().CanBoost);

        _displays.Displays.Add(FakeHdrDisplays.Hdr("b", isActive: false));
        Assert.False(boost.GetAvailability().CanBoost);
        Assert.False(boost.TryStart(150));
        Assert.Empty(_gain.Applied);
        Assert.False(boost.IsActive);
    }

    [Fact]
    public void StartAppliesGainAndWatchesUntilStopped()
    {
        _displays.Displays.Add(FakeHdrDisplays.Hdr("a"));
        using var boost = Create();

        Assert.True(boost.TryStart(150));
        Assert.True(boost.IsActive);
        Assert.Equal(1.5f, _gain.CurrentGain);
        Assert.Equal(1, _time.ActiveTimers);
        Assert.Equal(1, _notifier.ActiveSubscriptions);

        boost.Stop();
        Assert.False(boost.IsActive);
        Assert.Equal(1f, _gain.CurrentGain);
        Assert.Equal(0, _time.ActiveTimers);
        Assert.Equal(0, _notifier.ActiveSubscriptions);
    }

    [Theory]
    [InlineData(50, 1f)]
    [InlineData(500, 2f)]
    public void LevelIsClampedToTheSafeRange(int requested, float expectedGain)
    {
        _displays.Displays.Add(FakeHdrDisplays.Hdr("a"));
        using var boost = Create();

        Assert.True(boost.TryStart(requested));
        Assert.Equal(expectedGain, _gain.CurrentGain);
    }

    [Fact]
    public void ChangingLevelWhileOffOnlyRemembersIt()
    {
        _displays.Displays.Add(FakeHdrDisplays.Hdr("a"));
        using var boost = Create();

        Assert.True(boost.TrySetPercent(170));
        Assert.Empty(_gain.Applied);
        Assert.Equal(170, boost.Percent);

        Assert.True(boost.TryStart(boost.Percent));
        Assert.True(boost.TrySetPercent(120));
        Assert.Equal(1.2f, _gain.CurrentGain, precision: 4);
    }

    [Fact]
    public void RefusedEffectLeavesBoostOff()
    {
        _displays.Displays.Add(FakeHdrDisplays.Hdr("a"));
        _gain.Accept = false;
        using var boost = Create();

        Assert.False(boost.TryStart(150));
        Assert.False(boost.IsActive);
        Assert.Equal(0, _time.ActiveTimers);
        Assert.Equal(0, _notifier.ActiveSubscriptions);
    }

    [Fact]
    public void SleepResetsTheBoost()
    {
        _displays.Displays.Add(FakeHdrDisplays.Hdr("a"));
        using var boost = Create();
        var stopped = 0;
        boost.AutomaticallyStopped += (_, _) => stopped++;
        Assert.True(boost.TryStart(150));

        _notifier.Handler!(PowerTransition.Suspending);

        Assert.False(boost.IsActive);
        Assert.Equal(1f, _gain.CurrentGain);
        Assert.Equal(1, stopped);
        Assert.Equal(0, _time.ActiveTimers);
    }

    [Fact]
    public void AddedDisplayResetsTheBoost()
    {
        _displays.Displays.Add(FakeHdrDisplays.Hdr("a"));
        using var boost = Create();
        var stopped = 0;
        boost.AutomaticallyStopped += (_, _) => stopped++;
        Assert.True(boost.TryStart(150));

        _time.Fire();
        Assert.True(boost.IsActive);

        _displays.Displays.Add(FakeHdrDisplays.Hdr("b"));
        _time.Fire();

        Assert.False(boost.IsActive);
        Assert.Equal(1f, _gain.CurrentGain);
        Assert.Equal(1, stopped);
    }

    [Fact]
    public void TurningHdrOffResetsTheBoost()
    {
        _displays.Displays.Add(FakeHdrDisplays.Hdr("a"));
        using var boost = Create();
        Assert.True(boost.TryStart(150));

        _displays.Displays[0] = FakeHdrDisplays.Hdr("a", isActive: false);
        _time.Fire();

        Assert.False(boost.IsActive);
        Assert.Equal(1f, _gain.CurrentGain);
    }

    [Fact]
    public void DisposeResetsTheBoost()
    {
        _displays.Displays.Add(FakeHdrDisplays.Hdr("a"));
        var boost = Create();
        Assert.True(boost.TryStart(150));

        boost.Dispose();

        Assert.Equal(1f, _gain.CurrentGain);
        Assert.Equal(0, _time.ActiveTimers);
    }

    private HdrBoostController Create() => new(_displays, _gain, _notifier, _time);
}
