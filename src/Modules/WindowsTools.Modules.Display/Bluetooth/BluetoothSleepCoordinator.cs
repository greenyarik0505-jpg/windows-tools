using WindowsTools.Interop;

namespace WindowsTools.Modules.Display.Bluetooth;

/// <summary>
/// Turns Bluetooth off when the PC goes to sleep and back on after it wakes, but only if this class turned it off.
/// </summary>
/// <remarks>
/// If Bluetooth was already off before sleep, it stays off after wake: the coordinator only restores what it changed.
/// </remarks>
public sealed class BluetoothSleepCoordinator : IDisposable
{
    /// <summary>How long the suspend handler may wait; Windows gives about two seconds before it sleeps anyway.</summary>
    internal static readonly TimeSpan SuspendBudget = TimeSpan.FromMilliseconds(1500);

    private const int _resumeAttempts = 3;

    private readonly IBluetoothRadioInterop _radio;
    private readonly TimeSpan _resumeRetryDelay;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="BluetoothSleepCoordinator"/> class.
    /// </summary>
    /// <param name="radio">Bluetooth radio access.</param>
    /// <param name="resumeRetryDelay">
    /// Pause between attempts to turn Bluetooth back on; right after wake the radio driver is sometimes not ready yet.
    /// </param>
    public BluetoothSleepCoordinator(IBluetoothRadioInterop radio, TimeSpan? resumeRetryDelay = null)
    {
        ArgumentNullException.ThrowIfNull(radio);
        _radio = radio;
        _resumeRetryDelay = resumeRetryDelay ?? TimeSpan.FromSeconds(2);
    }

    /// <summary>
    /// Gets whether Bluetooth is currently off because of the last sleep and must be turned back on at wake.
    /// </summary>
    public bool TurnedOffForSleep { get; private set; }

    /// <summary>
    /// Handles the system going to sleep.
    /// </summary>
    public async Task OnSuspendingAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (TurnedOffForSleep)
            {
                return;
            }

            if (await _radio.GetIsOnAsync(ct).ConfigureAwait(false) == true &&
                await _radio.SetIsOnAsync(false, ct).ConfigureAwait(false))
            {
                TurnedOffForSleep = true;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Handles the system waking up. Windows sends two wake notifications; the second one does nothing.
    /// </summary>
    /// <returns><c>true</c> if Bluetooth was turned back on.</returns>
    public async Task<bool> OnResumedAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!TurnedOffForSleep)
            {
                return false;
            }

            TurnedOffForSleep = false;
            for (var attempt = 1; attempt <= _resumeAttempts; attempt++)
            {
                if (await _radio.SetIsOnAsync(true, ct).ConfigureAwait(false))
                {
                    return true;
                }

                if (attempt < _resumeAttempts)
                {
                    await Task.Delay(_resumeRetryDelay, ct).ConfigureAwait(false);
                }
            }

            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Bridges a system power notification (delivered on a system thread) to the async handlers.
    /// </summary>
    /// <remarks>
    /// Suspend waits up to <see cref="SuspendBudget"/> so the radio is off before the PC sleeps; resume returns at
    /// once and turns the radio on in the background.
    /// </remarks>
    public void HandleTransition(PowerTransition transition)
    {
        if (transition == PowerTransition.Suspending)
        {
            using var budget = new CancellationTokenSource(SuspendBudget);
            try
            {
                OnSuspendingAsync(budget.Token).Wait(budget.Token);
            }
            catch (OperationCanceledException)
            {
                // Out of time: Windows sleeps anyway, and Bluetooth simply stays as it was.
            }
            catch (AggregateException)
            {
                // The radio call failed; nothing was changed, so there is nothing to restore later.
            }
        }
        else
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await OnResumedAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Best effort: the user can turn Bluetooth on in Quick Settings.
                }
            });
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();
}
