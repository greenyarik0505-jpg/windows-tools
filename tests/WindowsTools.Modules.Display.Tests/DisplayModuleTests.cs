using System.Globalization;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Tray;
using WindowsTools.Interop;
using Xunit;

namespace WindowsTools.Modules.Display.Tests;

public sealed class DisplayModuleTests
{
    private LocalizationService? _localization;

    [Fact]
    public async Task StartAddsTraySectionAndStopRemovesItAsync()
    {
        var (module, trayHost, notifier, _) = await CreateAsync();
        using (module)
        {
            await module.StartAsync(CancellationToken.None);
            var section = Assert.Single(trayHost.Sections);
            Assert.Equal("Displays", section.Title);
            Assert.Equal(DisplayModule.ModuleId, section.ModuleId);

            await module.StopAsync(CancellationToken.None);
            Assert.Empty(trayHost.Sections);
            Assert.Equal(0, notifier.ActiveSubscriptions);
        }
    }

    [Fact]
    public async Task SleepIsNotWatchedUntilTheOptionIsTurnedOnAsync()
    {
        var (module, _, notifier, store) = await CreateAsync();
        using (module)
        {
            await module.StartAsync(CancellationToken.None);
            Assert.False(module.IsListeningForSleep);
            Assert.Equal(0, notifier.ActiveSubscriptions);

            await module.SetTurnOffBluetoothDuringSleepAsync(true);
            Assert.True(module.IsListeningForSleep);
            Assert.Equal(1, notifier.ActiveSubscriptions);
            var saved = await store.LoadAsync("display", new DisplaySettings());
            Assert.True(saved.TurnOffBluetoothDuringSleep);

            await module.SetTurnOffBluetoothDuringSleepAsync(false);
            Assert.False(module.IsListeningForSleep);
            Assert.Equal(0, notifier.ActiveSubscriptions);
        }
    }

    [Fact]
    public async Task SavedOptionIsRestoredOnStartAndReleasedOnStopAsync()
    {
        var (module, _, notifier, store) = await CreateAsync();
        await store.SaveAsync("display", new DisplaySettings { TurnOffBluetoothDuringSleep = true });
        using (module)
        {
            await module.StartAsync(CancellationToken.None);
            Assert.Equal(1, notifier.ActiveSubscriptions);

            await module.StopAsync(CancellationToken.None);
            Assert.Equal(0, notifier.ActiveSubscriptions);
            Assert.False(module.IsListeningForSleep);
        }
    }

    [Fact]
    public async Task TurningTheOptionOnWhileStoppedDoesNotSubscribeAsync()
    {
        var (module, _, notifier, _) = await CreateAsync();
        using (module)
        {
            await module.SetTurnOffBluetoothDuringSleepAsync(true);

            Assert.Equal(0, notifier.ActiveSubscriptions);
        }
    }

    [Fact]
    public async Task SleepNotificationDrivesTheRadioAsync()
    {
        var radio = new FakeRadio { IsOn = true };
        var (module, _, notifier, _) = await CreateAsync(radio);
        using (module)
        {
            await module.StartAsync(CancellationToken.None);
            await module.SetTurnOffBluetoothDuringSleepAsync(true);

            notifier.Handler!(PowerTransition.Suspending);

            Assert.False(radio.IsOn);
        }
    }

    [Fact]
    public async Task ModuleNameFollowsTheLanguageAsync()
    {
        var (module, trayHost, _, _) = await CreateAsync();
        using (module)
        {
            Assert.Equal("Displays", module.Metadata.Name);
            await module.StartAsync(CancellationToken.None);

            await _localization!.SetLanguageAsync(AppLanguage.UkUa);

            Assert.Equal("Дисплеї", module.Metadata.Name);
            Assert.Equal("Дисплеї", Assert.Single(trayHost.Sections).Title);
            await module.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task StoppedModuleDoesNotReactToLanguageChangesAsync()
    {
        var (module, trayHost, _, _) = await CreateAsync();
        using (module)
        {
            await module.StartAsync(CancellationToken.None);
            await module.StopAsync(CancellationToken.None);

            await _localization!.SetLanguageAsync(AppLanguage.UkUa);

            Assert.Empty(trayHost.Sections);
        }
    }

    [Fact]
    public async Task StoppingTheModuleResetsTheHdrBoostAsync()
    {
        var gain = new FakeScreenGain();
        var time = new ManualTimeProvider();
        var (module, _, _, _) = await CreateAsync(gain: gain, time: time);
        using (module)
        {
            await module.StartAsync(CancellationToken.None);
            Assert.False(module.HdrBoost.IsActive);
            Assert.True(module.HdrBoost.TryStart(150));
            Assert.Equal(1.5f, gain.CurrentGain);

            await module.StopAsync(CancellationToken.None);

            Assert.False(module.HdrBoost.IsActive);
            Assert.Equal(1f, gain.CurrentGain);
            Assert.Equal(0, time.ActiveTimers);
        }
    }

    private async Task<(DisplayModule Module, TrayHost TrayHost, FakeNotifier Notifier, InMemorySettingsStore Store)> CreateAsync(
        FakeRadio? radio = null,
        FakeScreenGain? gain = null,
        ManualTimeProvider? time = null)
    {
        _localization = new LocalizationService(new InMemorySettingsStore(), () => CultureInfo.GetCultureInfo("en-US"));
        await _localization.InitializeAsync();
        var trayHost = new TrayHost();
        var notifier = new FakeNotifier();
        var store = new InMemorySettingsStore();
        var hdrDisplays = new FakeHdrDisplays();
        hdrDisplays.Displays.Add(FakeHdrDisplays.Hdr("hdr"));
        var module = new DisplayModule(
            _localization,
            trayHost,
            store,
            new FakeMonitors(),
            new FakePanel(),
            notifier,
            radio ?? new FakeRadio(),
            hdrDisplays,
            gain ?? new FakeScreenGain(),
            time: time ?? new ManualTimeProvider());
        return (module, trayHost, notifier, store);
    }
}
