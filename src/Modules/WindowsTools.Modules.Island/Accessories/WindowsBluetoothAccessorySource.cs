using System.Runtime.InteropServices;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace WindowsTools.Modules.Island.Accessories;

/// <summary>Event source notifying when wireless accessories connect, update battery, or disconnect.</summary>
public interface IAccessorySource : IAsyncDisposable
{
    /// <summary>Raised when an accessory is discovered, connects, disconnects, or updates its battery level.</summary>
    event EventHandler<AccessoryDeviceInfo>? AccessoryUpdated;

    /// <summary>Raised when a paired accessory is removed from Windows.</summary>
    event EventHandler<string>? AccessoryRemoved;

    /// <summary>Raised once initial paired devices have finished enumerating.</summary>
    event EventHandler? InitialEnumerationCompleted;

    /// <summary>Starts event-driven device watching.</summary>
    Task StartAsync(CancellationToken ct);

    /// <summary>Stops device watching and detaches all Windows callbacks.</summary>
    Task StopAsync(CancellationToken ct);
}

/// <summary>
/// Event-driven <see cref="DeviceWatcher"/> reader monitoring classic Bluetooth and Bluetooth LE devices
/// along with the Windows PnP battery percentage property.
/// </summary>
internal sealed class WindowsBluetoothAccessorySource : IAccessorySource
{
    private const string _isConnectedProp = "System.Devices.Aep.IsConnected";
    private const string _categoryProp = "System.Devices.Aep.Category";
    private const string _batteryPercentProp = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    private static readonly string[] _requestedProps = [_isConnectedProp, _batteryPercentProp, _categoryProp];

    private readonly object _sync = new();
    private readonly Dictionary<string, DeviceState> _known = new(StringComparer.Ordinal);
    private DeviceWatcher? _classicWatcher;
    private DeviceWatcher? _bleWatcher;
    private int _completedWatchers;
    private bool _enumerationRaised;
    private bool _started;
    private bool _disposed;

    public event EventHandler<AccessoryDeviceInfo>? AccessoryUpdated;
    public event EventHandler<string>? AccessoryRemoved;
    public event EventHandler? InitialEnumerationCompleted;

    public Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_sync)
        {
            if (_disposed || _started) { return Task.CompletedTask; }
            _started = true;
            _completedWatchers = 0;
            _enumerationRaised = false;

            try
            {
                _classicWatcher = CreateAndStartWatcher(BluetoothDevice.GetDeviceSelectorFromPairingState(true));
                _bleWatcher = CreateAndStartWatcher(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or PlatformNotSupportedException)
            {
                TearDownWatchersLocked();
            }
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        lock (_sync)
        {
            _started = false;
            TearDownWatchersLocked();
            _known.Clear();
        }

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed) { return ValueTask.CompletedTask; }
            _disposed = true;
            _started = false;
            TearDownWatchersLocked();
            _known.Clear();
        }

        return ValueTask.CompletedTask;
    }

    private DeviceWatcher CreateAndStartWatcher(string aqsFilter)
    {
        var watcher = DeviceInformation.CreateWatcher(aqsFilter, _requestedProps, DeviceInformationKind.AssociationEndpoint);
        watcher.Added += OnAdded;
        watcher.Updated += OnUpdated;
        watcher.Removed += OnRemoved;
        watcher.EnumerationCompleted += OnEnumerationCompleted;
        watcher.Start();
        return watcher;
    }

    private void OnAdded(DeviceWatcher sender, DeviceInformation info)
    {
        AccessoryDeviceInfo? snapshot;
        lock (_sync)
        {
            if (_disposed || !_started) { return; }
            var name = string.IsNullOrWhiteSpace(info.Name) ? "Bluetooth Device" : info.Name;
            var connected = info.Properties.TryGetValue(_isConnectedProp, out var rawConn) && rawConn is true;
            var battery = info.Properties.TryGetValue(_batteryPercentProp, out var rawBat)
                ? AccessoryClassifier.ParseBatteryPercent(rawBat)
                : null;
            var kind = AccessoryClassifier.ClassifyKind(
                name,
                info.Properties.TryGetValue(_categoryProp, out var rawCat) ? rawCat : null);

            snapshot = new AccessoryDeviceInfo(info.Id, name, connected, battery, kind);
            _known[info.Id] = new DeviceState(snapshot);
        }

        AccessoryUpdated?.Invoke(this, snapshot);
    }

    private void OnUpdated(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        AccessoryDeviceInfo? updated = null;
        lock (_sync)
        {
            if (_disposed || !_started || !_known.TryGetValue(update.Id, out var state)) { return; }

            var current = state.Info;
            var connected = update.Properties.TryGetValue(_isConnectedProp, out var rawConn) && rawConn is bool b
                ? b
                : current.IsConnected;

            var battery = current.BatteryPercent;
            if (update.Properties.TryGetValue(_batteryPercentProp, out var rawBat))
            {
                battery = AccessoryClassifier.ParseBatteryPercent(rawBat);
            }

            if (!connected)
            {
                battery = null;
            }

            if (connected != current.IsConnected || battery != current.BatteryPercent)
            {
                updated = current with { IsConnected = connected, BatteryPercent = battery };
                _known[update.Id] = new DeviceState(updated);
            }
        }

        if (updated is not null) { AccessoryUpdated?.Invoke(this, updated); }
    }

    private void OnRemoved(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        bool removed;
        lock (_sync) { removed = !_disposed && _known.Remove(update.Id); }
        if (removed) { AccessoryRemoved?.Invoke(this, update.Id); }
    }

    private void OnEnumerationCompleted(DeviceWatcher sender, object args)
    {
        var raise = false;
        lock (_sync)
        {
            if (_disposed || !_started) { return; }
            _completedWatchers++;
            var expected = (_classicWatcher is not null ? 1 : 0) + (_bleWatcher is not null ? 1 : 0);
            if (!_enumerationRaised && _completedWatchers >= expected)
            {
                _enumerationRaised = true;
                raise = true;
            }
        }

        if (raise) { InitialEnumerationCompleted?.Invoke(this, EventArgs.Empty); }
    }

    private void TearDownWatchersLocked()
    {
        StopWatcher(_classicWatcher);
        _classicWatcher = null;
        StopWatcher(_bleWatcher);
        _bleWatcher = null;
    }

    private void StopWatcher(DeviceWatcher? watcher)
    {
        if (watcher is null) { return; }
        watcher.Added -= OnAdded;
        watcher.Updated -= OnUpdated;
        watcher.Removed -= OnRemoved;
        watcher.EnumerationCompleted -= OnEnumerationCompleted;
        try
        {
            if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted or DeviceWatcherStatus.Created)
            {
                watcher.Stop();
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            // Ignore errors stopping an already-aborted watcher.
        }
    }

    private sealed class DeviceState(AccessoryDeviceInfo info)
    {
        public AccessoryDeviceInfo Info { get; } = info;
    }
}
