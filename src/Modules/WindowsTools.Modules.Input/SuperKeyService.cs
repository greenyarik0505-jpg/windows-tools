using WindowsTools.Core.Hooks;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Input;

/// <summary>
/// Turns a single key (Caps Lock) into a held modifier combination (#83).
/// Modifiers are injected while the key is held and released when it goes up or the module stops.
/// </summary>
public sealed class SuperKeyService : IDisposable
{
    private const int _superVirtualKey = 0x14; // VK_CAPITAL

    private readonly IHookService _hooks;

    private IDisposable? _subscription;
    private bool _active;

    /// <summary>
    /// Initializes a new instance of the <see cref="SuperKeyService"/> class.
    /// </summary>
    /// <param name="hooks">Shared global hooks.</param>
    public SuperKeyService(IHookService hooks)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        _hooks = hooks;
    }

    /// <summary>
    /// Gets a value indicating whether the keyboard interception is currently subscribed.
    /// </summary>
    public bool IsRunning => _subscription is not null;

    /// <summary>
    /// Starts intercepting the Super key; does nothing if already running.
    /// </summary>
    public void Start() => _subscription ??= _hooks.SubscribeKeyboardInterception(OnKey);

    /// <summary>
    /// Stops intercepting and releases any modifiers still held.
    /// </summary>
    public void Stop()
    {
        _subscription?.Dispose();
        _subscription = null;
        ReleaseModifiers();
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    private bool OnKey(KeyboardHookEvent args)
    {
        if (args.IsInjected || args.VirtualKey != _superVirtualKey)
        {
            return false;
        }

        if (args.IsKeyDown)
        {
            if (_active)
            {
                // Auto-repeat while held: modifiers are already down.
                return true;
            }

            _active = true;
            foreach (var key in SuperKeyMapper.ToVirtualKeys())
            {
                _ = InputInjectionInterop.SendKey(key, down: true);
            }
        }
        else
        {
            ReleaseModifiers();
        }

        // The Super key itself never reaches the application, so Caps Lock does not toggle.
        return true;
    }

    private void ReleaseModifiers()
    {
        if (!_active)
        {
            return;
        }

        _active = false;
        var keys = SuperKeyMapper.ToVirtualKeys();
        for (var i = keys.Count - 1; i >= 0; i--)
        {
            _ = InputInjectionInterop.SendKey(keys[i], down: false);
        }
    }
}
