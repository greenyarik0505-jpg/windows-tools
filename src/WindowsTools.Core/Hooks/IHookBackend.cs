namespace WindowsTools.Core.Hooks;

/// <summary>
/// Low-level platform backend for installing and receiving global hooks.
/// </summary>
public interface IHookBackend : IDisposable
{
    /// <summary>
    /// Raised on the hook thread when a keyboard event is observed.
    /// </summary>
    event Action<KeyboardHookEvent>? KeyboardEvent;

    /// <summary>
    /// Raised on the hook thread when a mouse event is observed.
    /// </summary>
    event Action<MouseHookEvent>? MouseEvent;

    /// <summary>
    /// Raised on the hook thread when a WinEvent is observed.
    /// </summary>
    event Action<WinEventHookEvent>? WinEvent;

    /// <summary>
    /// Installs the global low-level keyboard hook.
    /// </summary>
    void InstallKeyboardHook();

    /// <summary>
    /// Uninstalls the global low-level keyboard hook.
    /// </summary>
    void UninstallKeyboardHook();

    /// <summary>
    /// Installs the global low-level mouse hook.
    /// </summary>
    void InstallMouseHook();

    /// <summary>
    /// Uninstalls the global low-level mouse hook.
    /// </summary>
    void UninstallMouseHook();

    /// <summary>
    /// Installs the global WinEvent hook.
    /// </summary>
    void InstallWinEventHook();

    /// <summary>
    /// Uninstalls the global WinEvent hook.
    /// </summary>
    void UninstallWinEventHook();
}
