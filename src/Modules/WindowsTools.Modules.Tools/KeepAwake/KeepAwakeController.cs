using WindowsTools.Interop;

namespace WindowsTools.Modules.Tools.KeepAwake;

/// <summary>
/// Controls keep-awake execution state and optional expiration timer.
/// </summary>
public sealed class KeepAwakeController : IDisposable
{
    private readonly IPowerExecutionInterop _powerInterop;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();

    private ITimer? _timer;
    private DateTimeOffset? _expiresAt;

    /// <summary>
    /// Initializes a new instance of the <see cref="KeepAwakeController"/> class.
    /// </summary>
    /// <param name="powerInterop">Power execution interop.</param>
    /// <param name="timeProvider">Optional time provider for deterministic testing.</param>
    public KeepAwakeController(IPowerExecutionInterop powerInterop, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(powerInterop);
        _powerInterop = powerInterop;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Occurs when keep-awake active state or options change.
    /// </summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// Gets whether keep-awake is currently active.
    /// </summary>
    public bool IsActive { get; private set; }

    /// <summary>
    /// Gets whether the display is also kept awake.
    /// </summary>
    public bool KeepDisplayOn { get; private set; }

    /// <summary>
    /// Gets the active duration preset.
    /// </summary>
    public KeepAwakeDuration Duration { get; private set; }

    /// <summary>
    /// Gets whether an expiration timer is currently allocated.
    /// </summary>
    public bool HasActiveTimer
    {
        get
        {
            lock (_gate)
            {
                return _timer is not null;
            }
        }
    }

    /// <summary>
    /// Gets the remaining duration before automatic deactivation, or <c>null</c> for indefinite mode.
    /// </summary>
    public TimeSpan? RemainingTime
    {
        get
        {
            lock (_gate)
            {
                if (!IsActive || _expiresAt is null)
                {
                    return null;
                }

                var remaining = _expiresAt.Value - _timeProvider.GetUtcNow();
                return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
            }
        }
    }

    /// <summary>
    /// Converts a <see cref="KeepAwakeDuration"/> preset into a <see cref="TimeSpan"/>, or <c>null</c> if indefinite.
    /// </summary>
    public static TimeSpan? ResolveDuration(KeepAwakeDuration duration) =>
        duration switch
        {
            KeepAwakeDuration.ThirtyMinutes => TimeSpan.FromMinutes(30),
            KeepAwakeDuration.OneHour => TimeSpan.FromHours(1),
            KeepAwakeDuration.TwoHours => TimeSpan.FromHours(2),
            _ => null
        };

    /// <summary>
    /// Enables keep-awake with the specified options.
    /// </summary>
    public void Enable(bool keepDisplayOn, KeepAwakeDuration duration)
    {
        lock (_gate)
        {
            DisposeTimerLocked();

            _powerInterop.PreventSleep(keepDisplayOn);
            IsActive = true;
            KeepDisplayOn = keepDisplayOn;
            Duration = duration;

            var span = ResolveDuration(duration);
            if (span is { } timeout)
            {
                _expiresAt = _timeProvider.GetUtcNow() + timeout;
                _timer = _timeProvider.CreateTimer(
                    static state => ((KeepAwakeController)state!).OnTimeoutElapsed(),
                    this,
                    timeout,
                    Timeout.InfiniteTimeSpan);
            }
            else
            {
                _expiresAt = null;
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Disables keep-awake, disposes any timer, and restores default power execution state.
    /// </summary>
    public void Disable()
    {
        bool wasActive;
        lock (_gate)
        {
            wasActive = IsActive || _timer is not null;
            DisposeTimerLocked();
            _expiresAt = null;
            IsActive = false;

            if (wasActive)
            {
                _powerInterop.RestoreDefault();
            }
        }

        if (wasActive)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Toggles keep-awake active state.
    /// </summary>
    public void Toggle(bool keepDisplayOn, KeepAwakeDuration duration)
    {
        if (IsActive)
        {
            Disable();
        }
        else
        {
            Enable(keepDisplayOn, duration);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Disable();
    }

    private void OnTimeoutElapsed() => Disable();

    private void DisposeTimerLocked()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
