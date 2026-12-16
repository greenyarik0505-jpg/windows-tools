using WindowsTools.Interop;

namespace WindowsTools.Modules.Display.Brightness;

/// <summary>
/// Reads and changes brightness and power of every connected monitor.
/// </summary>
/// <remarks>
/// DDC/CI and WMI are slow and do not like concurrent requests, so every call runs on the thread pool and one at a
/// time. Nothing here keeps threads or handles between calls, which keeps the module free while it is idle.
/// </remarks>
public sealed class MonitorBrightnessService : IDisposable
{
    /// <summary>MCCS VCP code for luminance.</summary>
    internal const byte BrightnessVcpCode = 0x10;

    /// <summary>MCCS VCP code for the display power mode.</summary>
    internal const byte PowerModeVcpCode = 0xD6;

    /// <summary>VCP <c>0xD6</c> value for "on".</summary>
    internal const uint PowerOn = 1;

    /// <summary>VCP <c>0xD6</c> value for "off (DPM)": the monitor stays reachable over DDC/CI so it can be woken.</summary>
    internal const uint PowerOffDpm = 4;

    private readonly IDisplayMonitorInterop _monitors;
    private readonly IInternalPanelBrightnessInterop _internalPanel;
    private readonly SemaphoreSlim _io = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="MonitorBrightnessService"/> class.
    /// </summary>
    public MonitorBrightnessService(IDisplayMonitorInterop monitors, IInternalPanelBrightnessInterop internalPanel)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        ArgumentNullException.ThrowIfNull(internalPanel);
        _monitors = monitors;
        _internalPanel = internalPanel;
    }

    /// <summary>
    /// Converts a raw DDC/CI value into percent.
    /// </summary>
    public static int ToPercent(uint raw, uint maximum) =>
        maximum == 0 ? 0 : (int)Math.Clamp(Math.Round(raw * 100.0 / maximum, MidpointRounding.AwayFromZero), 0, 100);

    /// <summary>
    /// Converts percent into a raw DDC/CI value for a monitor with the given maximum.
    /// </summary>
    public static uint FromPercent(int percent, uint maximum) =>
        (uint)Math.Round(Math.Clamp(percent, 0, 100) * maximum / 100.0, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Lists the monitors and reads their brightness and power state.
    /// </summary>
    public Task<IReadOnlyList<MonitorBrightnessState>> GetMonitorsAsync(CancellationToken ct = default) =>
        RunAsync<IReadOnlyList<MonitorBrightnessState>>(() =>
        {
            var result = new List<MonitorBrightnessState>();
            foreach (var device in _monitors.GetMonitors())
            {
                ct.ThrowIfCancellationRequested();
                result.Add(ReadState(device));
            }

            return result;
        }, ct);

    /// <summary>
    /// Sets the brightness of one monitor.
    /// </summary>
    /// <returns><c>true</c> if the monitor accepted the value.</returns>
    public Task<bool> SetBrightnessAsync(MonitorBrightnessState monitor, int percent, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        return RunAsync(() => monitor.Control switch
        {
            BrightnessControl.InternalPanel => _internalPanel.TrySetBrightness(percent),
            BrightnessControl.Ddc => _monitors.TrySetVcpFeature(
                monitor.Device,
                BrightnessVcpCode,
                FromPercent(percent, monitor.RawMaximum)),
            _ => false,
        }, ct);
    }

    /// <summary>
    /// Turns an external monitor off (DPM) or back on through DDC/CI.
    /// </summary>
    /// <returns><c>true</c> if the monitor accepted the command.</returns>
    public Task<bool> SetPowerAsync(MonitorBrightnessState monitor, bool isOn, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        if (!monitor.SupportsPower)
        {
            return Task.FromResult(false);
        }

        return RunAsync(
            () => _monitors.TrySetVcpFeature(monitor.Device, PowerModeVcpCode, isOn ? PowerOn : PowerOffDpm),
            ct);
    }

    /// <summary>
    /// Changes the brightness of every controllable monitor by <paramref name="deltaPercent"/>; used by brightness hotkeys.
    /// </summary>
    /// <returns>The number of monitors that accepted the change.</returns>
    public async Task<int> StepAllAsync(int deltaPercent, CancellationToken ct = default)
    {
        var monitors = await GetMonitorsAsync(ct).ConfigureAwait(false);
        var changed = 0;
        foreach (var monitor in monitors)
        {
            if (monitor.BrightnessPercent is not { } current)
            {
                continue;
            }

            if (await SetBrightnessAsync(monitor, Math.Clamp(current + deltaPercent, 0, 100), ct).ConfigureAwait(false))
            {
                changed++;
            }
        }

        return changed;
    }

    /// <inheritdoc />
    public void Dispose() => _io.Dispose();

    private MonitorBrightnessState ReadState(DisplayMonitorDevice device)
    {
        if (device.IsInternal)
        {
            // Built-in panels do not speak DDC/CI; WMI is the supported path.
            return _internalPanel.TryGetBrightness() is { } panelBrightness
                ? new MonitorBrightnessState(device, BrightnessControl.InternalPanel, Math.Clamp(panelBrightness, 0, 100), 100, false, true)
                : new MonitorBrightnessState(device, BrightnessControl.Unsupported, null, 0, false, true);
        }

        var hasBrightness = _monitors.TryGetVcpFeature(device, BrightnessVcpCode, out var current, out var maximum) && maximum > 0;
        var hasPower = _monitors.TryGetVcpFeature(device, PowerModeVcpCode, out var power, out _);
        var isOn = !hasPower || power == PowerOn;

        return hasBrightness
            ? new MonitorBrightnessState(device, BrightnessControl.Ddc, ToPercent(current, maximum), maximum, hasPower, isOn)
            : new MonitorBrightnessState(device, BrightnessControl.Unsupported, null, 0, hasPower, isOn);
    }

    private async Task<T> RunAsync<T>(Func<T> work, CancellationToken ct)
    {
        await _io.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(work, ct).ConfigureAwait(false);
        }
        finally
        {
            _io.Release();
        }
    }
}
