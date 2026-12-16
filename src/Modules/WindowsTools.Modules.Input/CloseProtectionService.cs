using WindowsTools.Core.Hooks;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Input;

/// <summary>
/// Protects against accidental window/app closure (#84): the first Alt+F4, Ctrl+W or Ctrl+Q is
/// swallowed, a second one within the confirmation window gets through.
/// </summary>
/// <remarks>
/// Uses the synchronous keyboard interception of the shared hook, so the event never reaches
/// the focused application. Modifier keys themselves always pass through untouched.
/// </remarks>
public sealed class CloseProtectionService : IDisposable
{
    private const int _vkShift = 0x10;
    private const int _vkControl = 0x11;
    private const int _vkMenu = 0x12;
    private const int _vkLWin = 0x5B;
    private const int _vkRWin = 0x5C;
    private const int _vkF4 = 0x73;
    private const int _vkQ = 0x51;
    private const int _vkW = 0x57;

    private readonly IHookService _hooks;
    private readonly CloseProtectionGuard _guard;
    private readonly HashSet<int> _pressed = [];
    private readonly HashSet<int> _swallowed = [];

    private IDisposable? _subscription;

    /// <summary>
    /// Initializes a new instance of the <see cref="CloseProtectionService"/> class.
    /// </summary>
    /// <param name="hooks">Shared global hooks.</param>
    /// <param name="timeProvider">Clock; tests replace it.</param>
    public CloseProtectionService(IHookService hooks, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        _hooks = hooks;
        _guard = new CloseProtectionGuard(TimeSpan.FromSeconds(2), timeProvider);
    }

    /// <summary>
    /// Gets a value indicating whether the keyboard interception is currently subscribed.
    /// </summary>
    public bool IsRunning => _subscription is not null;

    /// <summary>
    /// Starts intercepting close shortcuts; does nothing if already running.
    /// </summary>
    public void Start() => _subscription ??= _hooks.SubscribeKeyboardInterception(OnKey);

    /// <summary>
    /// Stops intercepting and forgets the pressed keys.
    /// </summary>
    public void Stop()
    {
        _subscription?.Dispose();
        _subscription = null;
        _pressed.Clear();
        _swallowed.Clear();
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    private bool OnKey(KeyboardHookEvent args)
    {
        // Synthetic keys (for example from a remapped mouse button) must not be swallowed.
        if (args.IsInjected)
        {
            return false;
        }

        if (IsModifier(args.VirtualKey))
        {
            if (args.IsKeyDown)
            {
                _pressed.Add(args.VirtualKey);
            }
            else
            {
                _pressed.Remove(args.VirtualKey);
            }

            return false;
        }

        if (!args.IsKeyDown)
        {
            // Swallow the release of a key whose press was swallowed, so the app never sees an unmatched up.
            return _swallowed.Remove(args.VirtualKey);
        }

        var isCloseShortcut =
            (IsAltDown() && args.VirtualKey == _vkF4) ||
            (IsCtrlDown() && args.VirtualKey is _vkQ or _vkW);

        if (!isCloseShortcut)
        {
            return false;
        }

        var target = PointerInterop.GetForegroundWindow();
        if (target == 0 || _guard.ShouldAllowClose(target))
        {
            return false;
        }

        _swallowed.Add(args.VirtualKey);
        return true;
    }

    private bool IsAltDown() => _pressed.Any(static key => key is 0x12 or 0xA4 or 0xA5);

    private bool IsCtrlDown() => _pressed.Any(static key => key is 0x11 or 0xA2 or 0xA3);

    private static bool IsModifier(int virtualKey) => virtualKey is
        _vkShift or 0xA0 or 0xA1 or
        _vkControl or 0xA2 or 0xA3 or
        _vkMenu or 0xA4 or 0xA5 or
        _vkLWin or _vkRWin;
}
