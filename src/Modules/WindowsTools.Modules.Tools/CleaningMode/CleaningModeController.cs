namespace WindowsTools.Modules.Tools.CleaningMode;

/// <summary>
/// Manages Cleaning Mode state, countdown timer, and safe unlock.
/// </summary>
public sealed class CleaningModeController : IDisposable
{
    private readonly Lock _gate = new();
    private CancellationTokenSource? _timerCts;

    /// <summary>
    /// Raised when <see cref="IsActive"/> changes.
    /// </summary>
    public event EventHandler<bool>? StateChanged;

    /// <summary>
    /// Whether Cleaning Mode is currently active.
    /// </summary>
    public bool IsActive { get; private set; }

    /// <summary>
    /// Activates Cleaning Mode for the specified duration.
    /// </summary>
    public void Enable(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), "Duration must be positive.");
        }

        lock (_gate)
        {
            _timerCts?.Cancel();
            _timerCts?.Dispose();
            _timerCts = new CancellationTokenSource();
            IsActive = true;

            var ct = _timerCts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(duration, ct).ConfigureAwait(false);
                    Disable();
                }
                catch (OperationCanceledException)
                {
                    // Cancelled by manual disable or module stop.
                }
            }, ct);
        }

        StateChanged?.Invoke(this, true);
    }

    /// <summary>
    /// Deactivates Cleaning Mode and cancels any active timer.
    /// </summary>
    public void Disable()
    {
        bool changed;
        lock (_gate)
        {
            changed = IsActive;
            IsActive = false;
            _timerCts?.Cancel();
            _timerCts?.Dispose();
            _timerCts = null;
        }

        if (changed)
        {
            StateChanged?.Invoke(this, false);
        }
    }

    /// <inheritdoc />
    public void Dispose() => Disable();
}
