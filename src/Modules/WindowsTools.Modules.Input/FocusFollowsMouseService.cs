using WindowsTools.Core.Hooks;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Input;

/// <summary>
/// Focuses the top-level window under the cursor after it has been hovered briefly (#82).
/// Subscribes to the shared mouse hook only while enabled.
/// </summary>
public sealed class FocusFollowsMouseService : IDisposable
{
    private const int _wmMouseMove = 0x0200;

    private readonly IHookService _hooks;
    private readonly FocusFollowsMouseTracker _tracker;

    private IDisposable? _subscription;

    /// <summary>
    /// Initializes a new instance of the <see cref="FocusFollowsMouseService"/> class.
    /// </summary>
    /// <param name="hooks">Shared global hooks.</param>
    /// <param name="timeProvider">Clock; tests replace it.</param>
    public FocusFollowsMouseService(IHookService hooks, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        _hooks = hooks;
        _tracker = new FocusFollowsMouseTracker(TimeSpan.FromMilliseconds(200), timeProvider);
    }

    /// <summary>
    /// Gets a value indicating whether the mouse hook is currently subscribed.
    /// </summary>
    public bool IsRunning => _subscription is not null;

    /// <summary>
    /// Starts following the mouse; does nothing if already running.
    /// </summary>
    public void Start()
    {
        _subscription ??= _hooks.SubscribeMouse(OnMouseEvent);
    }

    /// <summary>
    /// Stops following the mouse and unsubscribes from the shared hook.
    /// </summary>
    public void Stop()
    {
        _subscription?.Dispose();
        _subscription = null;
        _tracker.Reset();
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    private void OnMouseEvent(MouseHookEvent args)
    {
        if (args.Message != _wmMouseMove)
        {
            return;
        }

        var window = PointerInterop.GetWindowUnderCursor();
        if (window == 0 || PointerInterop.IsOwnedByCurrentProcess(window))
        {
            _ = _tracker.OnCursorOverWindow(0);
            return;
        }

        if (_tracker.OnCursorOverWindow(window) is { } target)
        {
            WindowPlacementInterop.BringToForeground(target);
        }
    }
}
