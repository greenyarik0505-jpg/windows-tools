using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;
using WindowsTools.Core.Hooks;

namespace WindowsTools.Interop;

/// <summary>
/// Win32 <c>SetWindowsHookEx</c> / <c>SetWinEventHook</c> implementation of <see cref="IHookBackend"/>
/// running on a dedicated message-loop thread.
/// </summary>
public sealed class GlobalHookBackend : IHookBackend
{
    private const uint _wmExecuteAction = PInvoke.WM_APP + 2;
    private const uint _llkhfExtended = 0x01;
    private const uint _llkhfInjected = 0x10;
    private const uint _llmhfInjected = 0x01;

    private readonly ConcurrentQueue<Action> _pendingActions = new();
    private readonly ManualResetEventSlim _ready = new();
    private readonly Thread _messageThread;
    private readonly HOOKPROC _keyboardProc;
    private readonly HOOKPROC _mouseProc;
    private readonly WINEVENTPROC _winEventProc;
    private readonly uint _winEventMin;
    private readonly uint _winEventMax;
    private readonly uint _winEventFlags;

    private uint _threadId;
    private UnhookWindowsHookExSafeHandle? _keyboardHook;
    private UnhookWindowsHookExSafeHandle? _mouseHook;
    private HWINEVENTHOOK _winEventHook;
    private bool _disposed;

    /// <inheritdoc />
    public event Action<KeyboardHookEvent>? KeyboardEvent;

    /// <inheritdoc />
    public event Action<MouseHookEvent>? MouseEvent;

    /// <inheritdoc />
    public event Action<WinEventHookEvent>? WinEvent;

    /// <summary>
    /// Initializes a new instance of <see cref="GlobalHookBackend"/> and starts its message loop.
    /// </summary>
    /// <param name="winEventMin">
    /// Lowest WinEvent constant to receive. Defaults to <c>EVENT_SYSTEM_FOREGROUND</c>.
    /// </param>
    /// <param name="winEventMax">
    /// Highest WinEvent constant to receive. Defaults to <c>EVENT_SYSTEM_MINIMIZEEND</c>.
    /// </param>
    /// <param name="skipOwnProcess">
    /// When <see langword="true"/>, WinEvents raised by this process are not delivered (<c>WINEVENT_SKIPOWNPROCESS</c>).
    /// </param>
    /// <remarks>
    /// The default range covers the system events (foreground, move/size, minimize) that modules use.
    /// <c>EVENT_MIN..EVENT_MAX</c> would also deliver the very frequent <c>EVENT_OBJECT_*</c> events
    /// (location and name changes) to our hook thread for nothing.
    /// </remarks>
    public GlobalHookBackend(
        uint winEventMin = PInvoke.EVENT_SYSTEM_FOREGROUND,
        uint winEventMax = PInvoke.EVENT_SYSTEM_MINIMIZEEND,
        bool skipOwnProcess = false)
    {
        if (winEventMin > winEventMax)
        {
            throw new ArgumentOutOfRangeException(nameof(winEventMin), "The WinEvent range minimum must not exceed the maximum.");
        }

        _winEventMin = winEventMin;
        _winEventMax = winEventMax;
        _winEventFlags = PInvoke.WINEVENT_OUTOFCONTEXT | (skipOwnProcess ? PInvoke.WINEVENT_SKIPOWNPROCESS : 0);
        _keyboardProc = KeyboardHookCallback;
        _mouseProc = MouseHookCallback;
        _winEventProc = WinEventCallback;

        _messageThread = new Thread(MessageLoop)
        {
            IsBackground = true,
            Name = "WindowsTools.GlobalHookLoop",
        };
        _messageThread.Start();
        if (!_ready.Wait(TimeSpan.FromSeconds(5)))
        {
            throw new TimeoutException("The global hook message loop did not start.");
        }
    }

    /// <inheritdoc />
    public void InstallKeyboardHook() => RunOnHookThread(() =>
    {
        if (_keyboardHook is null || _keyboardHook.IsInvalid)
        {
            _keyboardHook?.Dispose();
            var module = PInvoke.GetModuleHandle((string?)null);
            var hook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, _keyboardProc, module, 0);
            if (hook.IsInvalid)
            {
                // Read the error on this thread, right after the call, before anything can overwrite it.
                var error = Marshal.GetLastWin32Error();
                hook.Dispose();
                _keyboardHook = null;
                throw new Win32Exception(error, $"SetWindowsHookEx(WH_KEYBOARD_LL) failed with error {error}.");
            }

            _keyboardHook = hook;
        }
    });

    /// <inheritdoc />
    public void UninstallKeyboardHook() => RunOnHookThread(() =>
    {
        _keyboardHook?.Dispose();
        _keyboardHook = null;
    });

    /// <inheritdoc />
    public void InstallMouseHook() => RunOnHookThread(() =>
    {
        if (_mouseHook is null || _mouseHook.IsInvalid)
        {
            _mouseHook?.Dispose();
            var module = PInvoke.GetModuleHandle((string?)null);
            var hook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_MOUSE_LL, _mouseProc, module, 0);
            if (hook.IsInvalid)
            {
                // Read the error on this thread, right after the call, before anything can overwrite it.
                var error = Marshal.GetLastWin32Error();
                hook.Dispose();
                _mouseHook = null;
                throw new Win32Exception(error, $"SetWindowsHookEx(WH_MOUSE_LL) failed with error {error}.");
            }

            _mouseHook = hook;
        }
    });

    /// <inheritdoc />
    public void UninstallMouseHook() => RunOnHookThread(() =>
    {
        _mouseHook?.Dispose();
        _mouseHook = null;
    });

    /// <inheritdoc />
    public void InstallWinEventHook() => RunOnHookThread(() =>
    {
        if (_winEventHook.IsNull)
        {
            var hook = PInvoke.SetWinEventHook(
                _winEventMin,
                _winEventMax,
                HMODULE.Null,
                _winEventProc,
                0,
                0,
                _winEventFlags);
            if (hook.IsNull)
            {
                // SetWinEventHook does not document GetLastError; zero is the only failure signal.
                throw new InvalidOperationException(
                    $"SetWinEventHook(0x{_winEventMin:X4}..0x{_winEventMax:X4}) failed.");
            }

            _winEventHook = hook;
        }
    });

    /// <inheritdoc />
    public void UninstallWinEventHook() => RunOnHookThread(() =>
    {
        if (!_winEventHook.IsNull)
        {
            PInvoke.UnhookWinEvent(_winEventHook);
            _winEventHook = default;
        }
    });

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_threadId != 0)
        {
            PInvoke.PostThreadMessage(_threadId, PInvoke.WM_QUIT, 0, 0);
            _messageThread.Join(TimeSpan.FromSeconds(2));
        }

        _ready.Dispose();
    }

    private void RunOnHookThread(Action action)
    {
        if (_disposed || _threadId == 0)
        {
            return;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingActions.Enqueue(() =>
        {
            try
            {
                action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        PInvoke.PostThreadMessage(_threadId, _wmExecuteAction, 0, 0);
        tcs.Task.GetAwaiter().GetResult();
    }

    private void MessageLoop()
    {
        _threadId = PInvoke.GetCurrentThreadId();
        // Force message queue creation before signaling ready.
        PInvoke.PeekMessage(out _, HWND.Null, 0, 0, PEEK_MESSAGE_REMOVE_TYPE.PM_NOREMOVE);
        _ready.Set();

        while (PInvoke.GetMessage(out var msg, HWND.Null, 0, 0))
        {
            if (msg.message == _wmExecuteAction)
            {
                while (_pendingActions.TryDequeue(out var action))
                {
                    action();
                }

                continue;
            }

            PInvoke.TranslateMessage(msg);
            PInvoke.DispatchMessage(msg);
        }
    }

    private unsafe LRESULT KeyboardHookCallback(int nCode, WPARAM wParam, LPARAM lParam)
    {
        if (nCode >= 0)
        {
            var info = (KBDLLHOOKSTRUCT*)lParam.Value;
            var msg = (uint)wParam.Value;
            var isKeyDown = msg is PInvoke.WM_KEYDOWN or PInvoke.WM_SYSKEYDOWN;
            var flags = (uint)info->flags;
            var args = new KeyboardHookEvent(
                (int)info->vkCode,
                (int)info->scanCode,
                isKeyDown,
                (flags & _llkhfExtended) != 0,
                (flags & _llkhfInjected) != 0);
            KeyboardEvent?.Invoke(args);
            if (args.Handled)
            {
                return (LRESULT)1;
            }
        }

        return PInvoke.CallNextHookEx(HHOOK.Null, nCode, wParam, lParam);
    }

    private unsafe LRESULT MouseHookCallback(int nCode, WPARAM wParam, LPARAM lParam)
    {
        if (nCode >= 0)
        {
            var info = (MSLLHOOKSTRUCT*)lParam.Value;
            var args = new MouseHookEvent(
                (int)wParam.Value,
                info->pt.X,
                info->pt.Y,
                (int)info->mouseData,
                (info->flags & _llmhfInjected) != 0);
            MouseEvent?.Invoke(args);
            if (args.Handled)
            {
                return (LRESULT)1;
            }
        }

        return PInvoke.CallNextHookEx(HHOOK.Null, nCode, wParam, lParam);
    }

    private unsafe void WinEventCallback(
        HWINEVENTHOOK hWinEventHook,
        uint eventType,
        HWND hwnd,
        int idObject,
        int idChild,
        uint idEventThread,
        uint dwmsEventTime)
    {
        WinEvent?.Invoke(new WinEventHookEvent(
            eventType,
            (nint)hwnd.Value,
            idObject,
            idChild,
            idEventThread,
            dwmsEventTime));
    }
}
