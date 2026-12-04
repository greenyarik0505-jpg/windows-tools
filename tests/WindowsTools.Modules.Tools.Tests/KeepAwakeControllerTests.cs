using WindowsTools.Interop;
using WindowsTools.Modules.Tools.KeepAwake;
using Xunit;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class KeepAwakeControllerTests
{
    [Fact]
    public void EnableIndefinitePreventsSleepWithoutTimerAndRestoresOnDisable()
    {
        var power = new FakePowerInterop();
        using var controller = new KeepAwakeController(power);

        controller.Enable(keepDisplayOn: true, KeepAwakeDuration.Indefinite);

        Assert.True(controller.IsActive);
        Assert.True(controller.KeepDisplayOn);
        Assert.False(controller.HasActiveTimer);
        Assert.Null(controller.RemainingTime);
        Assert.Equal([true], power.PreventCalls);
        Assert.Equal(0, power.RestoreCount);

        controller.Disable();

        Assert.False(controller.IsActive);
        Assert.False(controller.HasActiveTimer);
        Assert.Equal(1, power.RestoreCount);
    }

    [Fact]
    public void EnableWithDurationExpiresAndRestoresPowerState()
    {
        var power = new FakePowerInterop();
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        using var controller = new KeepAwakeController(power, time);

        controller.Enable(keepDisplayOn: false, KeepAwakeDuration.ThirtyMinutes);

        Assert.True(controller.IsActive);
        Assert.True(controller.HasActiveTimer);
        Assert.Equal(TimeSpan.FromMinutes(30), controller.RemainingTime);

        time.Advance(TimeSpan.FromMinutes(29));
        Assert.True(controller.IsActive);
        Assert.Equal(TimeSpan.FromMinutes(1), controller.RemainingTime);

        time.Advance(TimeSpan.FromMinutes(1));
        Assert.False(controller.IsActive);
        Assert.False(controller.HasActiveTimer);
        Assert.Equal(1, power.RestoreCount);
    }

    [Fact]
    public void ResolveDurationReturnsExpectedSpans()
    {
        Assert.Null(KeepAwakeController.ResolveDuration(KeepAwakeDuration.Indefinite));
        Assert.Equal(TimeSpan.FromMinutes(30), KeepAwakeController.ResolveDuration(KeepAwakeDuration.ThirtyMinutes));
        Assert.Equal(TimeSpan.FromHours(1), KeepAwakeController.ResolveDuration(KeepAwakeDuration.OneHour));
        Assert.Equal(TimeSpan.FromHours(2), KeepAwakeController.ResolveDuration(KeepAwakeDuration.TwoHours));
    }

    private sealed class FakePowerInterop : IPowerExecutionInterop
    {
        public List<bool> PreventCalls { get; } = [];
        public int RestoreCount { get; private set; }

        public bool PreventSleep(bool keepDisplayOn)
        {
            PreventCalls.Add(keepDisplayOn);
            return true;
        }

        public bool RestoreDefault()
        {
            RestoreCount++;
            return true;
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = startUtc;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta)
        {
            _now += delta;
            foreach (var timer in _timers.ToArray())
            {
                timer.CheckAndFire(_now);
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state, _now + dueTime);
            _timers.Add(timer);
            return timer;
        }

        private void Remove(ManualTimer timer) => _timers.Remove(timer);

        private sealed class ManualTimer(
            ManualTimeProvider owner,
            TimerCallback callback,
            object? state,
            DateTimeOffset fireAt) : ITimer
        {
            private bool _disposed;

            public void CheckAndFire(DateTimeOffset now)
            {
                if (!_disposed && now >= fireAt)
                {
                    _disposed = true;
                    owner.Remove(this);
                    callback(state);
                }
            }

            public bool Change(TimeSpan dueTime, TimeSpan period) => false;

            public void Dispose()
            {
                _disposed = true;
                owner.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
