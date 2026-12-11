using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Display.Hdr;

/// <summary>
/// HDR state of the displays and whether the extra brightness boost can be offered.
/// </summary>
/// <param name="Displays">HDR state of every active display.</param>
/// <param name="CanBoost">
/// <c>true</c> only when there is at least one display and HDR is on for all of them: the boost affects the whole
/// desktop, and on an SDR display it would only wash out the picture.
/// </param>
public sealed record HdrAvailability(IReadOnlyList<HdrDisplayStatus> Displays, bool CanBoost);

/// <summary>
/// Turns the "extra brightness on HDR displays" boost on and off and makes sure it never stays on by accident:
/// it is reset when the display setup changes, HDR is turned off, the PC goes to sleep, or the module stops.
/// </summary>
/// <remarks>
/// While the boost is off nothing runs: no timer and no sleep subscription. While it is on, a timer checks the
/// display setup every <see cref="WatchInterval"/>.
/// </remarks>
public sealed partial class HdrBoostController : IDisposable
{
    /// <summary>Boost level that means "no change".</summary>
    public const int MinimumPercent = 100;

    /// <summary>Highest boost level offered; beyond it HDR highlights clip too much.</summary>
    public const int MaximumPercent = 200;

    /// <summary>Boost level used until the user picks another one.</summary>
    public const int DefaultPercent = 130;

    /// <summary>How often the display setup is checked while the boost is on.</summary>
    public static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(2);

    private readonly IHdrDisplayInterop _displays;
    private readonly IScreenColorGainInterop _gain;
    private readonly ISuspendResumeNotifier _suspendResume;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();

    private int _percent = DefaultPercent;
    private bool _isActive;
    private string? _activeSignature;
    private ITimer? _watchTimer;
    private IDisposable? _sleepSubscription;

    /// <summary>
    /// Initializes a new instance of the <see cref="HdrBoostController"/> class.
    /// </summary>
    public HdrBoostController(
        IHdrDisplayInterop displays,
        IScreenColorGainInterop gain,
        ISuspendResumeNotifier suspendResume,
        TimeProvider? time = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(displays);
        ArgumentNullException.ThrowIfNull(gain);
        ArgumentNullException.ThrowIfNull(suspendResume);

        _displays = displays;
        _gain = gain;
        _suspendResume = suspendResume;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>
    /// Raised on a background thread when the boost was turned off automatically (display change, HDR off, sleep).
    /// </summary>
    public event EventHandler? AutomaticallyStopped;

    /// <summary>Gets whether the boost is currently applied.</summary>
    public bool IsActive
    {
        get
        {
            lock (_gate)
            {
                return _isActive;
            }
        }
    }

    /// <summary>Gets the selected boost level in percent of the SDR white level.</summary>
    public int Percent
    {
        get
        {
            lock (_gate)
            {
                return _percent;
            }
        }
    }

    /// <summary>Gets whether the display watch timer is running (only while the boost is on).</summary>
    public bool IsWatching
    {
        get
        {
            lock (_gate)
            {
                return _watchTimer is not null;
            }
        }
    }

    /// <summary>
    /// Reads the HDR state of the displays. Talks to the display driver, so call it off the UI thread.
    /// </summary>
    public HdrAvailability GetAvailability()
    {
        IReadOnlyList<HdrDisplayStatus> displays;
        try
        {
            displays = _displays.GetDisplays();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogReadFailed(_logger, ex);
            displays = [];
        }

        return new HdrAvailability(displays, displays.Count > 0 && displays.All(d => d.IsHdrActive));
    }

    /// <summary>
    /// Turns the boost on at <paramref name="percent"/>, or changes its level when it is already on.
    /// </summary>
    /// <returns><c>false</c> if HDR is not on for every display or Windows refused the colour effect.</returns>
    public bool TryStart(int percent)
    {
        var clamped = Math.Clamp(percent, MinimumPercent, MaximumPercent);
        var availability = GetAvailability();
        IDisposable? released;

        lock (_gate)
        {
            _percent = clamped;
            if (availability.CanBoost && TryApply(clamped))
            {
                if (_isActive)
                {
                    return true;
                }

                try
                {
                    _sleepSubscription = _suspendResume.Subscribe(OnPowerTransition);
                    _isActive = true;
                    _activeSignature = Signature(availability.Displays);
                    _watchTimer = _time.CreateTimer(_ => CheckDisplays(), null, WatchInterval, WatchInterval);
                    return true;
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    // Without sleep notifications the boost could survive sleep; refuse rather than risk that.
                    LogSleepSubscriptionFailed(_logger, ex);
                }
            }

            released = StopCore();
        }

        released?.Dispose();
        return false;
    }

    /// <summary>
    /// Changes the boost level. Applies it at once when the boost is on; otherwise only remembers it.
    /// </summary>
    /// <returns><c>false</c> if the boost is on and Windows refused the new level (the boost is then turned off).</returns>
    public bool TrySetPercent(int percent)
    {
        var clamped = Math.Clamp(percent, MinimumPercent, MaximumPercent);
        IDisposable? released;
        lock (_gate)
        {
            _percent = clamped;
            if (!_isActive || TryApply(clamped))
            {
                return true;
            }

            released = StopCore();
        }

        released?.Dispose();
        return false;
    }

    /// <summary>
    /// Turns the boost off and restores the original colours. Safe to call at any time and repeatedly.
    /// </summary>
    public void Stop()
    {
        IDisposable? released;
        lock (_gate)
        {
            released = StopCore();
        }

        released?.Dispose();
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    /// <summary>
    /// Re-checks the display setup; turns the boost off if a display was added, removed, or left HDR.
    /// </summary>
    internal void CheckDisplays()
    {
        string? expected;
        lock (_gate)
        {
            if (!_isActive)
            {
                return;
            }

            expected = _activeSignature;
        }

        var availability = GetAvailability();
        if (availability.CanBoost && Signature(availability.Displays) == expected)
        {
            return;
        }

        StopAutomatically();
    }

    private void OnPowerTransition(PowerTransition transition)
    {
        if (transition == PowerTransition.Suspending)
        {
            StopAutomatically();
        }
    }

    private void StopAutomatically()
    {
        bool wasActive;
        IDisposable? released;
        lock (_gate)
        {
            wasActive = _isActive;
            released = StopCore();
        }

        released?.Dispose();
        if (wasActive)
        {
            AutomaticallyStopped?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool TryApply(int percent)
    {
        try
        {
            return _gain.TryApplyGain(percent / 100f);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogApplyFailed(_logger, ex);
            return false;
        }
    }

    // Must be called under _gate. Returns the sleep subscription, which the caller disposes after leaving the lock:
    // unregistering can wait for a running sleep callback, and that callback needs the lock.
    private IDisposable? StopCore()
    {
        _watchTimer?.Dispose();
        _watchTimer = null;
        var subscription = _sleepSubscription;
        _sleepSubscription = null;
        _activeSignature = null;
        _isActive = false;

        try
        {
            _gain.Reset();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogResetFailed(_logger, ex);
        }

        return subscription;
    }

    private static string Signature(IReadOnlyList<HdrDisplayStatus> displays) =>
        string.Join('|', displays.Select(d => d.Id).Order(StringComparer.OrdinalIgnoreCase));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the HDR state of the displays.")]
    private static partial void LogReadFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not apply the HDR brightness boost.")]
    private static partial void LogApplyFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not reset the HDR brightness boost.")]
    private static partial void LogResetFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not subscribe to sleep notifications; the HDR boost stays off.")]
    private static partial void LogSleepSubscriptionFailed(ILogger logger, Exception exception);
}
