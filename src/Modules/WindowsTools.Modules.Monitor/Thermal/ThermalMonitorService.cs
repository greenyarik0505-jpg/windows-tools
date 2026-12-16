using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Telemetry;
using WindowsTools.Core.Tray;
using WindowsTools.Modules.Monitor.Power;

namespace WindowsTools.Modules.Monitor.Thermal;

/// <summary>Metric shown inside the numeric taskbar tray icon badge.</summary>
public enum TrayBadgeMetric
{
    /// <summary>Do not render a number over the tray icon.</summary>
    None = 0,
    /// <summary>Display current battery percentage.</summary>
    BatteryPercent = 1,
    /// <summary>Display hottest CPU/GPU sensor temperature in °C when available.</summary>
    TemperatureC = 2
}

/// <summary>Persisted tray badge and thermal refresh preferences.</summary>
public sealed class ThermalBadgeSettings
{
    /// <summary>Gets or sets which numeric metric appears on the tray icon.</summary>
    public TrayBadgeMetric BadgeMetric { get; set; } = TrayBadgeMetric.None;
}

/// <summary>Coordinates non-elevated thermal telemetry reads and optional tray numeric badge updates.</summary>
public sealed class ThermalMonitorService : IAsyncDisposable
{
    internal const string SettingsSectionId = "monitor.thermal";

    private readonly ISystemThermalSource _thermalSource;
    private readonly PowerMonitorService _powerService;
    private readonly ITrayHost? _trayHost;
    private readonly ISettingsStore? _settingsStore;
    private readonly TimeProvider _timeProvider;

    private ThermalBadgeSettings _settings = new();
    private SystemThermalSnapshot _snapshot = SystemThermalSnapshot.Unavailable;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private bool _flyoutVisible;

    /// <summary>Initializes a new instance of the <see cref="ThermalMonitorService"/> class.</summary>
    public ThermalMonitorService(
        ISystemThermalSource thermalSource,
        PowerMonitorService powerService,
        ITrayHost? trayHost = null,
        ISettingsStore? settingsStore = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(thermalSource);
        ArgumentNullException.ThrowIfNull(powerService);
        _thermalSource = thermalSource;
        _powerService = powerService;
        _trayHost = trayHost;
        _settingsStore = settingsStore;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Raised when thermal readings or badge settings change.</summary>
    public event EventHandler? Updated;

    /// <summary>Gets latest thermal snapshot.</summary>
    public SystemThermalSnapshot LatestSnapshot => Volatile.Read(ref _snapshot);

    /// <summary>Gets current tray badge setting.</summary>
    public TrayBadgeMetric BadgeMetric => _settings.BadgeMetric;

    /// <summary>Loads preferences and begins demand-driven thermal polling.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_settingsStore is not null)
        {
            _settings = await _settingsStore.LoadAsync(SettingsSectionId, new ThermalBadgeSettings(), ct).ConfigureAwait(false);
        }

        _powerService.SnapshotChanged += OnPowerChanged;
        _loopCts = new CancellationTokenSource();
        UpdateTrayBadge();
        await RefreshOnceAsync(ct).ConfigureAwait(false);
        _loopTask = PollLoopAsync(_loopCts.Token);
    }

    /// <summary>Stops polling, detaches listeners, and clears any tray badge.</summary>
    public async Task StopAsync()
    {
        _powerService.SnapshotChanged -= OnPowerChanged;
        if (Interlocked.Exchange(ref _loopCts, null) is { } cts)
        {
            await cts.CancelAsync().ConfigureAwait(false);
            cts.Dispose();
        }

        if (_loopTask is not null)
        {
            try { await _loopTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { /* Expected when stopping module. */ }
            _loopTask = null;
        }

        _trayHost?.SetBadgeText(MonitorModule.ModuleId, null);
    }

    /// <summary>Marks whether the flyout is currently open to control polling cadence.</summary>
    public async Task SetFlyoutVisibleAsync(bool visible, CancellationToken ct = default)
    {
        _flyoutVisible = visible;
        if (visible)
        {
            await RefreshOnceAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>Updates which metric appears as the tray numeric badge.</summary>
    public async Task SetBadgeMetricAsync(TrayBadgeMetric metric, CancellationToken ct = default)
    {
        _settings = new ThermalBadgeSettings { BadgeMetric = metric };
        if (_settingsStore is not null)
        {
            await _settingsStore.SaveAsync(SettingsSectionId, _settings, ct).ConfigureAwait(false);
        }

        UpdateTrayBadge();
        if (metric == TrayBadgeMetric.TemperatureC)
        {
            await RefreshOnceAsync(ct).ConfigureAwait(false);
        }

        Updated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Reads one thermal snapshot from the elevated helper pipe.</summary>
    public async Task RefreshOnceAsync(CancellationToken ct = default)
    {
        var snap = await _thermalSource.ReadSnapshotAsync(ct).ConfigureAwait(false);
        Volatile.Write(ref _snapshot, snap);
        UpdateTrayBadge();
        Updated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Builds command-line arguments binding the helper lifetime and pipe ACL to the caller process.</summary>
    public static string BuildHelperLaunchArguments(int parentPid, string? clientSid)
    {
        var args = string.Create(CultureInfo.InvariantCulture, $"--parent-pid {parentPid}");
        if (!string.IsNullOrWhiteSpace(clientSid))
        {
            args += $" --client-sid \"{clientSid.Trim()}\"";
        }

        return args;
    }

    /// <summary>Returns whether the thermal helper executable is installed next to the app.</summary>
    public static bool IsHelperInstalled() =>
        File.Exists(Path.Combine(AppContext.BaseDirectory, "WindowsTools.ThermalHelper.exe"));

    /// <summary>Prompts UAC only when the user explicitly requests launching the elevated sensor helper.</summary>
    public static bool TryLaunchElevatedHelper()
    {
        var helperPath = Path.Combine(AppContext.BaseDirectory, "WindowsTools.ThermalHelper.exe");
        if (!File.Exists(helperPath))
        {
            return false;
        }

        try
        {
            var currentSid = WindowsIdentity.GetCurrent().User?.Value;
            Process.Start(new ProcessStartInfo
            {
                FileName = helperPath,
                Arguments = BuildHelperLaunchArguments(Environment.ProcessId, currentSid),
                UseShellExecute = true,
                Verb = "runas"
            });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Stops polling and disposes resources.</summary>
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private void OnPowerChanged(object? sender, EventArgs e) => UpdateTrayBadge();

    private void UpdateTrayBadge()
    {
        if (_trayHost is null)
        {
            return;
        }

        string? badge = _settings.BadgeMetric switch
        {
            TrayBadgeMetric.BatteryPercent when _powerService.LatestSnapshot.System.ChargePercent is int pct =>
                string.Create(CultureInfo.InvariantCulture, $"{pct}%"),
            TrayBadgeMetric.TemperatureC when LatestSnapshot.HelperAvailable =>
                LatestSnapshot.Readings
                    .Where(r => r.Kind is ThermalSensorKind.Cpu or ThermalSensorKind.Gpu)
                    .OrderByDescending(r => r.Value)
                    .Select(r => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(r.Value):0}"))
                    .FirstOrDefault(),
            _ => null
        };

        _trayHost.SetBadgeText(MonitorModule.ModuleId, badge);
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2), _timeProvider);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            if (_flyoutVisible || _settings.BadgeMetric == TrayBadgeMetric.TemperatureC)
            {
                await RefreshOnceAsync(ct).ConfigureAwait(false);
            }
        }
    }
}
