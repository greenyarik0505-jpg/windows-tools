using System.Globalization;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Tray;
using WindowsTools.Modules.Monitor.Power;
using Xunit;

namespace WindowsTools.Modules.Monitor.Tests;

/// <summary>
/// Unit tests for battery/power monitoring logic, event-driven lifecycle, flag parsing, and localization parity.
/// </summary>
public sealed class MonitorPowerTests
{
    [Fact]
    public void ComputesBatteryHealthWearAndChargingEstimateFromMeasurements()
    {
        var details = BatteryDetailsSnapshot.FromMeasurements(
            chargeRateMw: 20_000,
            designCapacityMwh: 50_000,
            fullChargeCapacityMwh: 45_000,
            remainingCapacityMwh: 25_000);

        Assert.True(details.IsAvailable);
        Assert.Equal(20.0, details.PowerWatts);
        Assert.Equal(90.0, details.HealthPercent);
        Assert.Equal(10.0, details.WearPercent);
        Assert.Equal(TimeSpan.FromHours(1), details.TimeToFullCharge);
        Assert.Null(details.EstimatedDischargeTime);
    }

    [Fact]
    public void ComputesDischargeEstimateWhenDischarging()
    {
        var details = BatteryDetailsSnapshot.FromMeasurements(
            chargeRateMw: -10_000,
            designCapacityMwh: 50_000,
            fullChargeCapacityMwh: 45_000,
            remainingCapacityMwh: 20_000);

        Assert.Equal(-10.0, details.PowerWatts);
        Assert.Null(details.TimeToFullCharge);
        Assert.Equal(TimeSpan.FromHours(2), details.EstimatedDischargeTime);
    }

    [Theory]
    [InlineData(false, true, false, false, 100, 3600, false, false, PowerEfficiencyMode.Standard)]
    [InlineData(true, false, false, true, 120, -1, true, true, PowerEfficiencyMode.EnergySaver)]
    [InlineData(true, true, true, false, 50, 10800, true, false, PowerEfficiencyMode.Standard)]
    public void ParsesSystemPowerFlagsAndClampsBounds(
        bool hasBattery,
        bool isOnAc,
        bool isCharging,
        bool isEnergySaver,
        int chargePct,
        int remainingSec,
        bool expectedBattery,
        bool expectedEnergySaver,
        PowerEfficiencyMode expectedMode)
    {
        var rawTime = remainingSec >= 0 ? TimeSpan.FromSeconds(remainingSec) : TimeSpan.MaxValue;
        var parsed = SystemPowerSnapshot.FromStatusFlags(
            hasBattery,
            isOnAc,
            isCharging,
            isEnergySaver,
            chargePct,
            rawTime);

        Assert.Equal(expectedBattery, parsed.HasBattery);
        Assert.Equal(expectedEnergySaver, parsed.IsEnergySaverOn);
        Assert.Equal(expectedMode, parsed.PowerMode);
        if (!hasBattery)
        {
            Assert.Null(parsed.ChargePercent);
            Assert.Null(parsed.TimeRemaining);
        }
        else
        {
            Assert.InRange(parsed.ChargePercent!.Value, 0, 100);
        }
    }

    [Fact]
    public async Task HidesBatteryDetailsOnDesktopWithoutBatteryAsync()
    {
        using var source = new FakePowerTelemetrySource(
            new PowerStatusSnapshot(
                SystemPowerSnapshot.FromStatusFlags(false, true, false, false, null, null),
                BatteryDetailsSnapshot.Empty));
        using var service = new PowerMonitorService(source);

        var snapshot = await service.RefreshAsync();

        Assert.False(snapshot.ShouldShowBatteryDetails);
        Assert.Equal(PowerEfficiencyMode.Standard, snapshot.System.PowerMode);
    }

    [Fact]
    public async Task PropagatesPowerEventsWhileStartedAndDetachesOnStopAsync()
    {
        var initial = new PowerStatusSnapshot(
            SystemPowerSnapshot.FromStatusFlags(true, false, false, false, 64, TimeSpan.FromHours(3)),
            BatteryDetailsSnapshot.FromMeasurements(-12_000, 50_000, 47_500, 30_000));
        using var source = new FakePowerTelemetrySource(initial);
        using var service = new PowerMonitorService(source);

        await service.StartAsync();
        Assert.True(source.IsStarted);
        Assert.Equal(64, service.LatestSnapshot.System.ChargePercent);

        var updatedEvent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.SnapshotChanged += (_, _) => updatedEvent.TrySetResult();

        source.PushUpdate(
            new PowerStatusSnapshot(
                SystemPowerSnapshot.FromStatusFlags(true, false, false, true, 60, TimeSpan.FromHours(2.5)),
                BatteryDetailsSnapshot.FromMeasurements(-10_000, 50_000, 47_500, 28_000)));

        await updatedEvent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(60, service.LatestSnapshot.System.ChargePercent);
        Assert.True(service.LatestSnapshot.System.IsEnergySaverOn);

        service.Stop();
        Assert.False(source.IsStarted);
    }

    [Fact]
    public async Task MonitorModuleRegistersUnregistersAndUpdatesLanguageCleanlyAsync()
    {
        using var source = new FakePowerTelemetrySource(
            new PowerStatusSnapshot(
                SystemPowerSnapshot.FromStatusFlags(true, true, true, false, 80, null),
                BatteryDetailsSnapshot.FromMeasurements(15_000, 50_000, 47_500, 38_000)));
        var trayHost = new TrayHost();
        var localization = new LocalizationService(
            new InMemorySettingsStore(),
            () => CultureInfo.GetCultureInfo("en-US"));
        await localization.InitializeAsync();

        var services = new ServiceCollection();
        services.AddSingleton<ITrayHost>(trayHost);
        services.AddSingleton<ILocalizationService>(localization);
        services.AddSingleton<IPowerTelemetrySource>(source);

        using var module = new MonitorModule();
        module.ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        module.AttachServices(provider);

        await module.StartAsync(CancellationToken.None);
        Assert.True(source.IsStarted);
        Assert.Single(trayHost.Sections);
        Assert.Equal("Power & Battery", trayHost.Sections[0].Title);

        await localization.SetLanguageAsync(AppLanguage.UkUa);
        Assert.Single(trayHost.Sections);
        Assert.Equal("Живлення й батарея", trayHost.Sections[0].Title);

        await module.StopAsync(CancellationToken.None);
        Assert.Empty(trayHost.Sections);
        Assert.False(source.IsStarted);
    }

    [Fact]
    public void LocalizationResourceKeysMatchBetweenEnglishAndUkrainian()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WindowsTools.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var enPath = Path.Combine(dir.FullName, "src", "Modules", "WindowsTools.Modules.Monitor", "Strings", "en-US", "Resources.resw");
        var ukPath = Path.Combine(dir.FullName, "src", "Modules", "WindowsTools.Modules.Monitor", "Strings", "uk-UA", "Resources.resw");

        static HashSet<string> ReadKeys(string path) =>
            XDocument.Load(path)
                .Root!
                .Elements("data")
                .Select(static e => (string?)e.Attribute("name") ?? string.Empty)
                .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(
            ReadKeys(enPath).OrderBy(static k => k, StringComparer.Ordinal),
            ReadKeys(ukPath).OrderBy(static k => k, StringComparer.Ordinal));
    }

    private sealed class FakePowerTelemetrySource(PowerStatusSnapshot initial) : IPowerTelemetrySource
    {
        private PowerStatusSnapshot _current = initial;

        public event EventHandler? TelemetryChanged;

        public bool IsStarted { get; private set; }

        public void StartObserving() => IsStarted = true;

        public void StopObserving() => IsStarted = false;

        public Task<PowerStatusSnapshot> ReadSnapshotAsync(CancellationToken ct) => Task.FromResult(_current);

        public void PushUpdate(PowerStatusSnapshot next)
        {
            _current = next;
            TelemetryChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose() => IsStarted = false;
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        private readonly Dictionary<string, object> _sections = new(StringComparer.Ordinal);

        public event EventHandler<SettingsChangedEventArgs>? SettingsChanged;

        public Task<T> LoadAsync<T>(string sectionId, T defaultValue, CancellationToken ct = default)
            where T : class
        {
            if (_sections.TryGetValue(sectionId, out var value) && value is T typed)
            {
                return Task.FromResult(typed);
            }

            return Task.FromResult(defaultValue);
        }

        public Task SaveAsync<T>(string sectionId, T value, CancellationToken ct = default)
            where T : class
        {
            _sections[sectionId] = value;
            SettingsChanged?.Invoke(this, new SettingsChangedEventArgs(sectionId));
            return Task.CompletedTask;
        }
    }
}
