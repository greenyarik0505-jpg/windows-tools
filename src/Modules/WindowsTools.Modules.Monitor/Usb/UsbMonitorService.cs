using System.Runtime.InteropServices;
using Windows.Devices.Enumeration;
using WindowsTools.Core.Activities;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Monitor.Usb;

/// <summary>Event source notifying when external USB devices attach or detach.</summary>
public interface IUsbDeviceSource : IAsyncDisposable
{
    /// <summary>Raised when a tracked external USB device is connected or updated.</summary>
    event EventHandler<UsbDeviceEntry>? DeviceConnected;

    /// <summary>Raised when a tracked USB device is disconnected (passes Windows device ID).</summary>
    event EventHandler<string>? DeviceDisconnected;

    /// <summary>Raised when initial USB enumeration finishes.</summary>
    event EventHandler? InitialEnumerationCompleted;

    /// <summary>Starts event-driven device watching.</summary>
    Task StartAsync(CancellationToken ct);

    /// <summary>Stops watching and detaches Windows handlers.</summary>
    Task StopAsync(CancellationToken ct);
}

/// <summary>WinRT <see cref="DeviceWatcher"/> monitoring present PnP USB devices with zero polling.</summary>
internal sealed class WindowsUsbDeviceSource : IUsbDeviceSource
{
    private const string _instanceIdProp = "System.Devices.DeviceInstanceId";
    private const string _manufacturerProp = "System.Devices.Manufacturer";
    private const string _selector =
        "System.Devices.InterfaceClassGuid:=\"{A5DCBF10-6530-11D2-901F-00C04FB951ED}\" " +
        "AND System.Devices.InterfaceEnabled:=System.StructuredQueryType.Boolean#True";
    private static readonly string[] _props = [_instanceIdProp, _manufacturerProp];

    private readonly object _sync = new();
    private readonly Dictionary<string, UsbDeviceEntry> _known = new(StringComparer.Ordinal);
    private DeviceWatcher? _watcher;
    private bool _started;
    private bool _disposed;

    public event EventHandler<UsbDeviceEntry>? DeviceConnected;
    public event EventHandler<string>? DeviceDisconnected;
    public event EventHandler? InitialEnumerationCompleted;

    public Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_sync)
        {
            if (_disposed || _started) { return Task.CompletedTask; }
            _started = true;
            try
            {
                var w = DeviceInformation.CreateWatcher(_selector, _props);
                w.Added += OnAdded;
                w.Removed += OnRemoved;
                w.EnumerationCompleted += OnEnumerationCompleted;
                w.Start();
                _watcher = w;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or PlatformNotSupportedException or ArgumentException)
            {
                TearDownLocked();
            }
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        lock (_sync)
        {
            _started = false;
            TearDownLocked();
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
            TearDownLocked();
            _known.Clear();
        }

        return ValueTask.CompletedTask;
    }

    private void OnAdded(DeviceWatcher sender, DeviceInformation info)
    {
        UsbDeviceEntry? entry;
        lock (_sync)
        {
            if (_disposed || !_started) { return; }
            var instanceId = info.Properties.TryGetValue(_instanceIdProp, out var rawId) && rawId is string id && !string.IsNullOrWhiteSpace(id)
                ? id
                : info.Id;
            if (!UsbDeviceClassifier.ShouldTrackDevice(instanceId, info.Name)) { return; }

            var mfg = info.Properties.TryGetValue(_manufacturerProp, out var rawMfg) ? rawMfg as string : null;
            entry = new UsbDeviceEntry(info.Id, instanceId!, info.Name.Trim(), string.IsNullOrWhiteSpace(mfg) ? null : mfg.Trim());
            _known[info.Id] = entry;
        }

        DeviceConnected?.Invoke(this, entry);
    }

    private void OnRemoved(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        bool removed;
        lock (_sync) { removed = !_disposed && _known.Remove(update.Id); }
        if (removed) { DeviceDisconnected?.Invoke(this, update.Id); }
    }

    private void OnEnumerationCompleted(DeviceWatcher sender, object args)
    {
        lock (_sync) { if (_disposed || !_started) { return; } }
        InitialEnumerationCompleted?.Invoke(this, EventArgs.Empty);
    }

    private void TearDownLocked()
    {
        if (_watcher is null) { return; }
        _watcher.Added -= OnAdded;
        _watcher.Removed -= OnRemoved;
        _watcher.EnumerationCompleted -= OnEnumerationCompleted;
        try
        {
            if (_watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted or DeviceWatcherStatus.Created)
            {
                _watcher.Stop();
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            // Ignore errors stopping an already-aborted watcher.
        }

        _watcher = null;
    }
}

/// <summary>Maintains external USB device list and emits attach/detach alerts cleanly.</summary>
public sealed class UsbMonitorService : IAsyncDisposable
{
    internal const string ActivityId = "usb";
    private static readonly TimeSpan _noticeDuration = TimeSpan.FromSeconds(6);

    private readonly IUsbDeviceSource _source;
    private readonly IActivityHub? _activityHub;
    private readonly ILocalizationService? _localization;
    private readonly TimeProvider _timeProvider;
    private readonly object _sync = new();
    private readonly Lock _hubSync = new();
    private readonly Dictionary<string, UsbDeviceEntry> _devices = new(StringComparer.Ordinal);

    private ITimer? _noticeTimer;
    private IDisposable? _registration;
    private UsbDeviceChangeNotice? _lastNotice;
    private bool _initialComplete;
    private bool _running;
    private bool _disposed;

    /// <inheritdoc/>
    public UsbMonitorService(
        IUsbDeviceSource source,
        IActivityHub? activityHub = null,
        ILocalizationService? localization = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _activityHub = activityHub;
        _localization = localization;
        _timeProvider = timeProvider ?? TimeProvider.System;

        _source.DeviceConnected += OnDeviceConnected;
        _source.DeviceDisconnected += OnDeviceDisconnected;
        _source.InitialEnumerationCompleted += OnInitialEnumerationCompleted;
    }

    /// <summary>Occurs when connected USB devices or recent attach/detach notice change.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Gets the most recent connect/disconnect notification, if active.</summary>
    public UsbDeviceChangeNotice? LastNotice { get { lock (_sync) { return _lastNotice; } } }

    /// <summary>Gets all currently connected external USB devices ordered by name.</summary>
    public IReadOnlyList<UsbDeviceEntry> GetDevices()
    {
        lock (_sync)
        {
            return [.. _devices.Values.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)];
        }
    }

    /// <summary>Starts listening for USB connect and disconnect events.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            if (_disposed || _running) { return; }
            _running = true;
            _initialComplete = false;
        }

        await _source.StartAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Stops watching and clears devices, timers, and notifications.</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            if (!_running) { return; }
            _running = false;
            _initialComplete = false;
            _lastNotice = null;
            _devices.Clear();
            _noticeTimer?.Dispose();
            _noticeTimer = null;
        }

        await _source.StopAsync(ct).ConfigureAwait(false);
        ClearHub();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed) { return; }
            _disposed = true;
            _running = false;
            _lastNotice = null;
            _devices.Clear();
            _noticeTimer?.Dispose();
            _noticeTimer = null;
        }

        _source.DeviceConnected -= OnDeviceConnected;
        _source.DeviceDisconnected -= OnDeviceDisconnected;
        _source.InitialEnumerationCompleted -= OnInitialEnumerationCompleted;
        await _source.DisposeAsync().ConfigureAwait(false);
        ClearHub();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnInitialEnumerationCompleted(object? sender, EventArgs e)
    {
        lock (_sync) { _initialComplete = true; }
    }

    private void OnDeviceConnected(object? sender, UsbDeviceEntry entry)
    {
        lock (_sync)
        {
            if (_disposed || !_running) { return; }
            _devices[entry.Id] = entry;
            if (_initialComplete)
            {
                SetNoticeLocked(new UsbDeviceChangeNotice(entry, IsConnected: true, _timeProvider.GetUtcNow()));
            }
        }

        PublishAndNotify();
    }

    private void OnDeviceDisconnected(object? sender, string deviceId)
    {
        lock (_sync)
        {
            if (_disposed || !_running || !_devices.Remove(deviceId, out var removed)) { return; }
            if (_initialComplete)
            {
                SetNoticeLocked(new UsbDeviceChangeNotice(removed, IsConnected: false, _timeProvider.GetUtcNow()));
            }
        }

        PublishAndNotify();
    }

    private void SetNoticeLocked(UsbDeviceChangeNotice notice)
    {
        _lastNotice = notice;
        _noticeTimer?.Dispose();
        _noticeTimer = _timeProvider.CreateTimer(static s => ((UsbMonitorService)s!).ClearNotice(), this, _noticeDuration, Timeout.InfiniteTimeSpan);
    }

    private void ClearNotice()
    {
        var changed = false;
        lock (_sync)
        {
            if (_lastNotice is not null)
            {
                _lastNotice = null;
                _noticeTimer?.Dispose();
                _noticeTimer = null;
                changed = true;
            }
        }

        if (changed) { PublishAndNotify(); }
    }

    private void PublishAndNotify()
    {
        if (_activityHub is not null)
        {
            lock (_hubSync)
            {
                UsbDeviceChangeNotice? notice;
                bool active;
                lock (_sync) { active = !_disposed && _running; notice = _lastNotice; }

                if (!active || notice is null)
                {
                    ClearHubLocked();
                }
                else
                {
                    var title = notice.Device.Name;
                    var sub = notice.IsConnected
                        ? (_localization?.GetString(MonitorModule.ModuleId, "Usb_ConnectedNotice") ?? "USB connected")
                        : (_localization?.GetString(MonitorModule.ModuleId, "Usb_DisconnectedNotice") ?? "USB disconnected");
                    var descriptor = new ActivityDescriptor(
                        ActivityId,
                        MonitorModule.ModuleId,
                        title,
                        sub,
                        "\uE88E",
                        ActivityPriority.Low,
                        notice.IsConnected ? ActivityState.Active : ActivityState.Completed);

                    if (_registration is null || !_activityHub.TryUpdate(descriptor))
                    {
                        _registration?.Dispose();
                        _registration = _activityHub.Publish(descriptor);
                    }
                }
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearHub()
    {
        lock (_hubSync) { ClearHubLocked(); }
    }

    private void ClearHubLocked()
    {
        _registration?.Dispose();
        _registration = null;
        _activityHub?.Remove(MonitorModule.ModuleId, ActivityId);
    }
}
