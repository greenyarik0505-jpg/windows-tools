using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Tray;
using WindowsTools.Interop;
using WindowsTools.Modules.Monitor.Power;
using Xunit;

namespace WindowsTools.Modules.Monitor.Tests;

/// <summary>
/// Unit tests for battery/power monitoring logic, lifecycle, and localization parity.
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

    [Fact]
    public async Task HidesBatteryDetailsOnDesktopWithoutBatteryAndSkipsBatteryReaderAsync()
    {
        var interop = new FakePowerStatusInterop(
            new SystemPowerSnapshot(
                HasBattery: false,
                IsOnAcPower: true,
                IsCharging: false,
                IsEnergySaverOn: false,
                ChargePercent: null,
                TimeRemaining: null,
                PowerPlan: PowerPlanKind.Balanced));
        var reader = new CountingBatteryReportReader();
        using var service = new PowerMonitorService(interop, reader);

        var snapshot = await service.RefreshAsync();

        Assert.False(snapshot.ShouldShowBatteryDetails);
        Assert.Equal(PowerPlanKind.Balanced, snapshot.System.PowerPlan);
        Assert.Equal(0, reader.CallCount);
    }

    [Fact]
    public async Task ChangesPowerPlanAndRefreshesSnapshotAsync()
    {
        var interop = new FakePowerStatusInterop(
            new SystemPowerSnapshot(
                HasBattery: true,
                IsOnAcPower: false,
                IsCharging: false,
                IsEnergySaverOn: false,
                ChargePercent: 64,
                TimeRemaining: TimeSpan.FromHours(3),
                PowerPlan: PowerPlanKind.Balanced));
        var reader = new CountingBatteryReportReader();
        using var service = new PowerMonitorService(interop, reader);

        var applied = await service.SetPowerPlanAsync(PowerPlanKind.PowerSaver);

        Assert.True(applied);
        Assert.Equal(PowerPlanKind.PowerSaver, service.LatestSnapshot.System.PowerPlan);
        Assert.True(service.LatestSnapshot.ShouldShowBatteryDetails);
        Assert.Equal(1, reader.CallCount);
    }

    [Fact]
    public async Task MonitorModuleRegistersAndUnregistersTraySectionCleanlyAsync()
    {
        var interop = new FakePowerStatusInterop(
            new SystemPowerSnapshot(
                HasBattery: true,
                IsOnAcPower: true,
                IsCharging: true,
                IsEnergySaverOn: false,
                ChargePercent: 80,
                TimeRemaining: null,
                PowerPlan: PowerPlanKind.Balanced));
        var trayHost = new FakeTrayHost();
        var localization = new FakeLocalizationService();

        var services = new ServiceCollection();
        services.AddSingleton<ITrayHost>(trayHost);
        services.AddSingleton<ILocalizationService>(localization);
        services.AddSingleton<IPowerStatusInterop>(interop);
        services.AddSingleton<IBatteryReportReader>(new CountingBatteryReportReader());

        using var module = new MonitorModule();
        module.ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        module.AttachServices(provider);

        await module.StartAsync(CancellationToken.None);
        Assert.Single(trayHost.Sections);
        Assert.Equal(MonitorModule.ModuleId, trayHost.Sections[0].ModuleId);

        await module.StopAsync(CancellationToken.None);
        Assert.Empty(trayHost.Sections);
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

        Assert.True(File.Exists(enPath), $"Missing en-US resource file at {enPath}");
        Assert.True(File.Exists(ukPath), $"Missing uk-UA resource file at {ukPath}");

        static HashSet<string> ReadKeys(string path) =>
            XDocument.Load(path)
                .Root!
                .Elements("data")
                .Select(static e => (string?)e.Attribute("name") ?? string.Empty)
                .ToHashSet(StringComparer.Ordinal);

        var enKeys = ReadKeys(enPath);
        var ukKeys = ReadKeys(ukPath);

        Assert.Equal(enKeys.OrderBy(static k => k, StringComparer.Ordinal), ukKeys.OrderBy(static k => k, StringComparer.Ordinal));
    }

    private sealed class FakePowerStatusInterop(SystemPowerSnapshot initial) : IPowerStatusInterop
    {
        private SystemPowerSnapshot _current = initial;

        public SystemPowerSnapshot GetSystemPowerStatus() => _current;

        public bool TrySetPowerPlan(PowerPlanKind plan)
        {
            _current = _current with { PowerPlan = plan };
            return true;
        }
    }

    private sealed class CountingBatteryReportReader : IBatteryReportReader
    {
        public int CallCount { get; private set; }

        public Task<BatteryDetailsSnapshot> ReadBatteryDetailsAsync(CancellationToken ct)
        {
            CallCount++;
            return Task.FromResult(BatteryDetailsSnapshot.FromMeasurements(
                chargeRateMw: 15_000,
                designCapacityMwh: 50_000,
                fullChargeCapacityMwh: 47_500,
                remainingCapacityMwh: 38_000));
        }
    }

    private sealed class FakeTrayHost : ITrayHost
    {
        public event EventHandler? SectionsChanged;
        public event EventHandler? SettingsRequested;

        public List<TraySectionDescriptor> Sections { get; } = [];

        IReadOnlyList<TraySectionDescriptor> ITrayHost.Sections => Sections;

        public IDisposable RegisterSection(TraySectionDescriptor section)
        {
            Sections.Add(section);
            SectionsChanged?.Invoke(this, EventArgs.Empty);
            return new ActionDisposable(() =>
            {
                Sections.Remove(section);
                SectionsChanged?.Invoke(this, EventArgs.Empty);
            });
        }

        public void RequestSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);
        public void NotifySectionUpdated(string moduleId) => SectionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class ActionDisposable(Action onDispose) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            onDispose();
        }
    }

    private sealed class FakeLocalizationService : ILocalizationService
    {
        public AppLanguage CurrentLanguage => default;
        public string EffectiveCultureName => "en-US";
        public event EventHandler? LanguageChanged { add { } remove { } }
        public void RegisterProvider(IStringResourceProvider provider) { }
        public string GetString(string scope, string key, params object[] args) => key;
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task SetLanguageAsync(AppLanguage language, CancellationToken ct = default) => Task.CompletedTask;
    }
}
