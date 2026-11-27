namespace WindowsTools.Modules.Tools.CleaningMode;

/// <summary>
/// Controls keyboard/mouse cleaning lock mode with hold-to-exit and automatic timeout.
/// </summary>
public sealed class CleaningModeController : IDisposable
{
    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();

    private ITimer? _timeoutTimer;
    private DateTimeOffset? _expiresAt;

    /// <summary>
    /// Initializes a new instance of the <see cref="CleaningModeController"/> class.
    /// </summary>
    public CleaningModeController(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Occurs when cleaning mode is entered or exited.
    /// </summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// Gets whether cleaning mode is currently active.
    /// </summary>
    public bool IsActive { get; private set; }

    /// <summary>
    /// Gets whether an automatic exit timer is currently active.
    /// </summary>
    public bool HasActiveTimer
    {
        get
        {
            lock (_gate)
            {
                return _timeoutTimer is not null;
            }
        }
    }

    /// <summary>
    /// Gets the remaining time before automatic exit, or <c>null</c> when inactive.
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
    /// Enters cleaning mode with the specified auto-exit timeout.
    /// </summary>
    public void Enter(TimeSpan timeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);

        lock (_gate)
        {
            DisposeTimerLocked();
            IsActive = true;
            _expiresAt = _timeProvider.GetUtcNow() + timeout;
            _timeoutTimer = _timeProvider.CreateTimer(
                static state => ((CleaningModeController)state!).Exit(),
                this,
                timeout,
                Timeout.InfiniteTimeSpan);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Exits cleaning mode and disposes any active timer.
    /// </summary>
    public void Exit()
    {
        bool wasActive;
        lock (_gate)
        {
            wasActive = IsActive || _timeoutTimer is not null;
            DisposeTimerLocked();
            _expiresAt = null;
            IsActive = false;
        }

        if (wasActive)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <inheritdoc />
    public void Dispose() => Exit();

    private void DisposeTimerLocked()
    {
        _timeoutTimer?.Dispose();
        _timeoutTimer = null;
    }
}
