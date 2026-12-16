using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using WindowsTools.Core.Hooks;

namespace WindowsTools.Modules.Tools.CleaningMode;

/// <summary>
/// Manages Cleaning Mode state, input blocking through the shared hook service, countdown timer, and safe unlock.
/// </summary>
public sealed class CleaningModeController : IDisposable
{
    private static readonly int[] _unlockKeys = [0x11, 0x12, 0x10]; // Ctrl, Alt, Shift.

    private readonly IHookService? _hookService;
    private readonly Lock _gate = new();
    private readonly HashSet<int> _pressedKeys = [];

    private CancellationTokenSource? _timerCts;
    private CancellationTokenSource? _holdCts;
    private IDisposable? _keyboardSubscription;
    private IDisposable? _mouseSubscription;
    private DispatcherQueue? _dispatcherQueue;
    private bool _isActive;

    /// <summary>
    /// Initializes a new instance of the <see cref="CleaningModeController"/> class.
    /// </summary>
    /// <param name="hookService">Shared hook service used to swallow keyboard and mouse input while active.</param>
    /// <param name="timeProvider">Optional time provider for deterministic testing.</param>
    public CleaningModeController(IHookService? hookService = null, TimeProvider? timeProvider = null)
    {
        _hookService = hookService;
        _ = timeProvider;
    }

    /// <summary>
    /// Raised when <see cref="IsActive"/> changes. The event is marshaled to the UI thread when a dispatcher is available.
    /// </summary>
    public event EventHandler<bool>? StateChanged;

    /// <summary>
    /// Gets or sets how long the unlock key combination must be held.
    /// </summary>
    public TimeSpan UnlockHoldDuration { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Gets whether Cleaning Mode is currently active.
    /// </summary>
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

    /// <summary>
    /// Activates Cleaning Mode for the specified duration.
    /// </summary>
    public void Enable(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), "Duration must be positive.");
        }

        if (UnlockHoldDuration <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("Unlock hold duration must be positive.");
        }

        CancellationTokenSource autoCts;
        DispatcherQueue? dispatcher;

        lock (_gate)
        {
            CancelTimerLocked();
            CancelHoldLocked();
            _pressedKeys.Clear();
            _isActive = true;
            _dispatcherQueue = TryGetCurrentDispatcher();
            dispatcher = _dispatcherQueue;
            autoCts = new CancellationTokenSource();
            _timerCts = autoCts;

            if (_hookService is not null)
            {
                try
                {
                    _keyboardSubscription = _hookService.SubscribeKeyboardInterception(OnKeyboardIntercept);
                    _mouseSubscription = _hookService.SubscribeMouseInterception(OnMouseIntercept);
                }
                catch
                {
                    DisposeHooksLocked();
                    CancelTimerLocked();
                    _isActive = false;
                    _dispatcherQueue = null;
                    throw;
                }
            }
        }

        _ = RunAutoDisableAsync(duration, autoCts.Token);
        RaiseStateChanged(true, dispatcher);
    }

    /// <summary>
    /// Deactivates Cleaning Mode and releases all input hooks and timers.
    /// </summary>
    public void Disable()
    {
        bool changed;
        DispatcherQueue? dispatcher;
        IDisposable? keyboard;
        IDisposable? mouse;

        lock (_gate)
        {
            changed = _isActive;
            _isActive = false;
            CancelTimerLocked();
            CancelHoldLocked();
            _pressedKeys.Clear();
            keyboard = _keyboardSubscription;
            mouse = _mouseSubscription;
            _keyboardSubscription = null;
            _mouseSubscription = null;
            dispatcher = _dispatcherQueue;
            _dispatcherQueue = null;
        }

        keyboard?.Dispose();
        mouse?.Dispose();

        if (changed)
        {
            RaiseStateChanged(false, dispatcher);
        }
    }

    /// <inheritdoc />
    public void Dispose() => Disable();

    private static DispatcherQueue? TryGetCurrentDispatcher()
    {
        try
        {
            return DispatcherQueue.GetForCurrentThread();
        }
        catch (COMException)
        {
            // Unit tests and non-UI threads have no WinUI dispatcher.
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private bool OnKeyboardIntercept(KeyboardHookEvent e)
    {
        lock (_gate)
        {
            if (!_isActive)
            {
                return false;
            }

            if (e.IsKeyDown)
            {
                _pressedKeys.Add(e.VirtualKey);
            }
            else
            {
                _pressedKeys.Remove(e.VirtualKey);
            }

            UpdateHoldLocked();
            return true;
        }
    }

    private bool OnMouseIntercept(MouseHookEvent e)
    {
        _ = e;
        lock (_gate)
        {
            return _isActive;
        }
    }

    private void UpdateHoldLocked()
    {
        if (_unlockKeys.All(_pressedKeys.Contains))
        {
            if (_holdCts is not null)
            {
                return;
            }

            var cts = new CancellationTokenSource();
            _holdCts = cts;
            var holdDuration = UnlockHoldDuration;
            _ = CompleteHoldAsync(cts, holdDuration);
        }
        else
        {
            CancelHoldLocked();
        }
    }

    private async Task CompleteHoldAsync(CancellationTokenSource cts, TimeSpan holdDuration)
    {
        try
        {
            await Task.Delay(holdDuration, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        bool shouldDisable;
        lock (_gate)
        {
            shouldDisable = _isActive
                && ReferenceEquals(_holdCts, cts)
                && _unlockKeys.All(_pressedKeys.Contains);
        }

        if (shouldDisable)
        {
            Disable();
        }
    }

    private async Task RunAutoDisableAsync(TimeSpan duration, CancellationToken ct)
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
    }

    private void RaiseStateChanged(bool active, DispatcherQueue? dispatcher)
    {
        var handler = StateChanged;
        if (handler is null)
        {
            return;
        }

        if (dispatcher is not null && !dispatcher.HasThreadAccess)
        {
            _ = dispatcher.TryEnqueue(() => handler(this, active));
            return;
        }

        handler(this, active);
    }

    private void CancelTimerLocked()
    {
        _timerCts?.Cancel();
        _timerCts?.Dispose();
        _timerCts = null;
    }

    private void CancelHoldLocked()
    {
        _holdCts?.Cancel();
        _holdCts?.Dispose();
        _holdCts = null;
    }

    private void DisposeHooksLocked()
    {
        _keyboardSubscription?.Dispose();
        _keyboardSubscription = null;
        _mouseSubscription?.Dispose();
        _mouseSubscription = null;
    }
}
