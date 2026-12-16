using System.Globalization;
using WindowsTools.Core.Activities;

namespace WindowsTools.Modules.Island.Accessories;

/// <summary>
/// Tracks wireless accessory connections and publishes once-per-discharge-cycle low-battery alerts (at &lt;= 20%) to Island.
/// </summary>
public sealed class AccessoryMonitorService : IAsyncDisposable
{
    internal const string ActivityId = "accessories";
    internal const string ModuleId = "island";
    internal const int LowBatteryThresholdPercent = 20;
    internal const int ResetWarningThresholdPercent = 25;

    private static readonly TimeSpan _defaultConnectBannerDuration = TimeSpan.FromSeconds(8);

    private readonly IActivityHub _activityHub;
    private readonly IAccessorySource _source;
    private readonly Func<AccessoryMonitorService, object>? _expandedContentFactory;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _connectBannerDuration;
    private readonly object _sync = new();
    private readonly Lock _hubSync = new();
    private readonly Dictionary<string, AccessoryDeviceInfo> _devices = new(StringComparer.Ordinal);
    private readonly HashSet<string> _warnedLowBatteryIds = new(StringComparer.Ordinal);

    private ITimer? _connectDismissTimer;
    private IDisposable? _registration;
    private AccessoryBannerState? _activeBanner;
    private bool _initialEnumerationComplete;
    private bool _running;
    private bool _disposed;

    /// <inheritdoc/>
    public AccessoryMonitorService(
        IActivityHub activityHub,
        IAccessorySource source,
        Func<AccessoryMonitorService, object>? expandedContentFactory = null,
        TimeProvider? timeProvider = null,
        TimeSpan? connectBannerDuration = null)
    {
        ArgumentNullException.ThrowIfNull(activityHub);
        ArgumentNullException.ThrowIfNull(source);
        _activityHub = activityHub;
        _source = source;
        _expandedContentFactory = expandedContentFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _connectBannerDuration = connectBannerDuration ?? _defaultConnectBannerDuration;

        _source.AccessoryUpdated += OnAccessoryUpdated;
        _source.AccessoryRemoved += OnAccessoryRemoved;
        _source.InitialEnumerationCompleted += OnInitialEnumerationCompleted;
    }

    /// <summary>Occurs when connected devices or the active Island banner change.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Gets the active Island accessory banner, if any.</summary>
    public AccessoryBannerState? ActiveBanner { get { lock (_sync) { return _activeBanner; } } }

    /// <summary>Returns all currently connected accessories sorted by name.</summary>
    public IReadOnlyList<AccessoryDeviceInfo> GetConnectedDevices()
    {
        lock (_sync)
        {
            return [.. _devices.Values.Where(d => d.IsConnected).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)];
        }
    }

    /// <summary>Starts listening for Bluetooth accessory connections and battery changes.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            if (_disposed || _running) { return; }
            _running = true;
            _initialEnumerationComplete = false;
        }

        await _source.StartAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Stops listening and clears all accessory timers and Island activities.</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            if (!_running) { return; }
            _running = false;
            ClearRuntimeLocked();
        }

        await _source.StopAsync(ct).ConfigureAwait(false);
        ClearHubActivity();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Refreshes localized Island text (for example after changing application language).</summary>
    public void RefreshLocalization() => PublishAndNotify();

    /// <summary>Dismisses the current accessory banner cleanly.</summary>
    public void DismissBanner()
    {
        var changed = false;
        lock (_sync)
        {
            if (_activeBanner is not null)
            {
                _activeBanner = null;
                CancelConnectTimerLocked();
                changed = true;
            }
        }

        if (changed) { PublishAndNotify(); }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed) { return; }
            _disposed = true;
            _running = false;
            ClearRuntimeLocked();
        }

        _source.AccessoryUpdated -= OnAccessoryUpdated;
        _source.AccessoryRemoved -= OnAccessoryRemoved;
        _source.InitialEnumerationCompleted -= OnInitialEnumerationCompleted;
        await _source.DisposeAsync().ConfigureAwait(false);
        ClearHubActivity();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnInitialEnumerationCompleted(object? sender, EventArgs e)
    {
        lock (_sync) { _initialEnumerationComplete = true; }
    }

    private void OnAccessoryRemoved(object? sender, string id)
    {
        var changed = false;
        lock (_sync)
        {
            if (_disposed || !_running) { return; }
            changed |= _devices.Remove(id);
            if (_activeBanner is not null && string.Equals(_activeBanner.Device.Id, id, StringComparison.Ordinal))
            {
                _activeBanner = null;
                CancelConnectTimerLocked();
                changed = true;
            }
        }

        if (changed) { PublishAndNotify(); }
    }

    private void OnAccessoryUpdated(object? sender, AccessoryDeviceInfo device)
    {
        var now = _timeProvider.GetUtcNow();
        var shouldPublish = false;

        lock (_sync)
        {
            if (_disposed || !_running) { return; }

            _devices.TryGetValue(device.Id, out var previous);
            _devices[device.Id] = device;
            shouldPublish = previous != device;

            if (device.BatteryPercent is int pct)
            {
                if (pct >= ResetWarningThresholdPercent)
                {
                    _warnedLowBatteryIds.Remove(device.Id);
                }

                if (device.IsConnected && pct <= LowBatteryThresholdPercent && _warnedLowBatteryIds.Add(device.Id))
                {
                    _activeBanner = new AccessoryBannerState(device, AccessoryAlertKind.LowBattery, now);
                    CancelConnectTimerLocked();
                    shouldPublish = true;
                }
            }

            if (device.IsConnected && _initialEnumerationComplete && previous is { IsConnected: false } ||
                device.IsConnected && _initialEnumerationComplete && previous is null)
            {
                // Avoid overwriting an active low-battery warning for the same or another device with a transient connect toast.
                if (_activeBanner?.AlertKind != AccessoryAlertKind.LowBattery)
                {
                    _activeBanner = new AccessoryBannerState(device, AccessoryAlertKind.Connected, now);
                    ScheduleConnectDismissLocked();
                    shouldPublish = true;
                }
            }
            else if (!device.IsConnected && _activeBanner is not null && string.Equals(_activeBanner.Device.Id, device.Id, StringComparison.Ordinal))
            {
                _activeBanner = null;
                CancelConnectTimerLocked();
                shouldPublish = true;
            }
            else if (_activeBanner is not null && string.Equals(_activeBanner.Device.Id, device.Id, StringComparison.Ordinal))
            {
                _activeBanner = _activeBanner with { Device = device };
            }
        }

        if (shouldPublish) { PublishAndNotify(); }
    }

    private void ScheduleConnectDismissLocked()
    {
        CancelConnectTimerLocked();
        _connectDismissTimer = _timeProvider.CreateTimer(
            static s => ((AccessoryMonitorService)s!).ExpireConnectBanner(),
            this,
            _connectBannerDuration,
            Timeout.InfiniteTimeSpan);
    }

    private void ExpireConnectBanner()
    {
        var changed = false;
        lock (_sync)
        {
            if (_activeBanner?.AlertKind == AccessoryAlertKind.Connected)
            {
                _activeBanner = null;
                CancelConnectTimerLocked();
                changed = true;
            }
        }

        if (changed) { PublishAndNotify(); }
    }

    private void CancelConnectTimerLocked()
    {
        _connectDismissTimer?.Dispose();
        _connectDismissTimer = null;
    }

    private void ClearRuntimeLocked()
    {
        CancelConnectTimerLocked();
        _activeBanner = null;
        _devices.Clear();
        _warnedLowBatteryIds.Clear();
    }

    private void PublishAndNotify()
    {
        AccessoryBannerState? banner;
        bool active;
        lock (_sync)
        {
            active = !_disposed && _running;
            banner = _activeBanner;
        }

        var cleared = false;
        lock (_hubSync)
        {
            lock (_sync)
            {
                if (!active || _disposed || _activeBanner is null)
                {
                    ClearHubActivityLocked();
                    cleared = true;
                    banner = null;
                }
                else
                {
                    banner = _activeBanner;
                }
            }

            if (!cleared && banner is not null)
            {
                var descriptor = BuildDescriptor(banner);
                if (_registration is null || !_activityHub.TryUpdate(descriptor))
                {
                    _registration?.Dispose();
                    _registration = _activityHub.Publish(descriptor);
                }
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearHubActivity()
    {
        lock (_hubSync) { ClearHubActivityLocked(); }
    }

    private void ClearHubActivityLocked()
    {
        _registration?.Dispose();
        _registration = null;
        _activityHub.Remove(ModuleId, ActivityId);
    }

    private ActivityDescriptor BuildDescriptor(AccessoryBannerState banner)
    {
        var dev = banner.Device;
        var isLow = banner.AlertKind == AccessoryAlertKind.LowBattery;
        string subtitle;

        if (isLow && dev.BatteryPercent is int lowPct)
        {
            subtitle = IslandStrings
                .Get("Island_Accessory_LowBattery", "Low battery: {0}%")
                .Replace("{0}", lowPct.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
        else if (dev.BatteryPercent is int pct)
        {
            var connected = IslandStrings.Get("Island_Accessory_Connected", "Connected");
            subtitle = $"{connected} · {pct.ToString(CultureInfo.InvariantCulture)}%";
        }
        else
        {
            subtitle = IslandStrings.Get("Island_Accessory_Connected", "Connected");
        }

        return new ActivityDescriptor(
            Id: ActivityId,
            ModuleId: ModuleId,
            Title: dev.Name,
            Subtitle: subtitle,
            IconGlyph: AccessoryClassifier.GetGlyph(dev.Kind),
            Priority: isLow ? ActivityPriority.High : ActivityPriority.Normal,
            State: isLow ? ActivityState.WaitingForUser : ActivityState.Active,
            Progress: dev.BatteryPercent is int progressPct ? progressPct / 100.0 : null,
            CreateExpandedContent: _expandedContentFactory is null ? null : () => _expandedContentFactory(this),
            OnPrimaryAction: DismissBanner);
    }
}
