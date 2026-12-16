using WindowsTools.Interop;
using WindowsTools.Modules.Display.Bluetooth;
using Xunit;

namespace WindowsTools.Modules.Display.Tests;

public sealed class BluetoothSleepCoordinatorTests
{
    [Fact]
    public async Task BluetoothThatWasOnIsTurnedOffForSleepAndBackOnAfterWakeAsync()
    {
        var radio = new FakeRadio { IsOn = true };
        using var coordinator = new BluetoothSleepCoordinator(radio, TimeSpan.Zero);

        await coordinator.OnSuspendingAsync();
        Assert.False(radio.IsOn);
        Assert.True(coordinator.TurnedOffForSleep);

        Assert.True(await coordinator.OnResumedAsync());
        Assert.True(radio.IsOn);
        Assert.False(coordinator.TurnedOffForSleep);
    }

    [Fact]
    public async Task BluetoothThatWasOffBeforeSleepStaysOffAfterWakeAsync()
    {
        var radio = new FakeRadio { IsOn = false };
        using var coordinator = new BluetoothSleepCoordinator(radio, TimeSpan.Zero);

        await coordinator.OnSuspendingAsync();
        Assert.False(await coordinator.OnResumedAsync());

        Assert.False(radio.IsOn);
        Assert.Empty(radio.Sets);
    }

    [Fact]
    public async Task SecondWakeNotificationDoesNothingAsync()
    {
        var radio = new FakeRadio { IsOn = true };
        using var coordinator = new BluetoothSleepCoordinator(radio, TimeSpan.Zero);

        await coordinator.OnSuspendingAsync();
        await coordinator.OnResumedAsync();
        await coordinator.OnResumedAsync();

        Assert.Equal([false, true], radio.Sets);
    }

    [Fact]
    public async Task PcWithoutBluetoothIsLeftAloneAsync()
    {
        var radio = new FakeRadio { IsOn = null };
        using var coordinator = new BluetoothSleepCoordinator(radio, TimeSpan.Zero);

        await coordinator.OnSuspendingAsync();
        await coordinator.OnResumedAsync();

        Assert.Empty(radio.Sets);
        Assert.False(coordinator.TurnedOffForSleep);
    }

    [Fact]
    public async Task DeniedTurnOffIsNotRestoredLaterAsync()
    {
        var radio = new FakeRadio { IsOn = true, FailNextSets = 1 };
        using var coordinator = new BluetoothSleepCoordinator(radio, TimeSpan.Zero);

        await coordinator.OnSuspendingAsync();
        Assert.False(coordinator.TurnedOffForSleep);

        await coordinator.OnResumedAsync();
        Assert.Equal([false], radio.Sets);
        Assert.True(radio.IsOn);
    }

    [Fact]
    public async Task WakeRetriesWhileTheRadioIsNotReadyAsync()
    {
        var radio = new FakeRadio { IsOn = true };
        using var coordinator = new BluetoothSleepCoordinator(radio, TimeSpan.Zero);

        await coordinator.OnSuspendingAsync();
        radio.FailNextSets = 2;

        Assert.True(await coordinator.OnResumedAsync());
        Assert.Equal([false, true, true, true], radio.Sets);
        Assert.True(radio.IsOn);
    }

    [Fact]
    public void SuspendNotificationTurnsBluetoothOffBeforeReturning()
    {
        var radio = new FakeRadio { IsOn = true };
        using var coordinator = new BluetoothSleepCoordinator(radio, TimeSpan.Zero);

        coordinator.HandleTransition(PowerTransition.Suspending);

        Assert.False(radio.IsOn);
        Assert.True(coordinator.TurnedOffForSleep);
    }
}
