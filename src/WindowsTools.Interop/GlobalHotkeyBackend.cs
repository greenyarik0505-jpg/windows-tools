using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;
using WindowsTools.Core.Hotkeys;

namespace WindowsTools.Interop;

/// <summary>
/// Win32 <c>RegisterHotKey</c>-based implementation of <see cref="IHotkeyBackend"/>
/// running on a dedicated message-only window thread.
/// </summary>
/// <remarks>
/// <c>RegisterHotKey</c> and <c>UnregisterHotKey</c> must run on the thread that owns the window,
/// so every call is marshalled to the message thread (or run inline when already on it).
/// </remarks>
public sealed partial class GlobalHotkeyBackend : IHotkeyBackend
{
    private const uint _wmExecuteAction = PInvoke.WM_APP + 1;
    private const int _errorHotkeyAlreadyRegistered = 1409;

    private static readonly TimeSpan _callTimeout = TimeSpan.FromSeconds(5);
    private static readonly WNDPROC _wndProcDelegate = WndProc;

    private readonly ConcurrentQueue<Action> _pendingActions = new();
    private readonly ManualResetEventSlim _ready = new();
    private readonly Thread _messageThread;
    private readonly ILogger<GlobalHotkeyBackend> _logger;

    // Only touched on the message thread.
    private readonly HashSet<int> _registeredIds = [];
    private HWND _hwnd;
    private volatile bool _disposed;

    /// <inheritdoc />
    public event Action<int>? HotkeyPressed;

    /// <summary>
    /// Initializes a new instance of <see cref="GlobalHotkeyBackend"/> and starts its message loop.
    /// </summary>
    /// <param name="logger">Optional logger for Win32 failures.</param>
    public GlobalHotkeyBackend(ILogger<GlobalHotkeyBackend>? logger = null)
    {
        _logger = logger ?? NullLogger<GlobalHotkeyBackend>.Instance;
        _messageThread = new Thread(MessageLoop)
        {
            IsBackground = true,
            Name = "WindowsTools.GlobalHotkeyLoop",
        };
        _messageThread.Start();
        if (!_ready.Wait(_callTimeout))
        {
            throw new TimeoutException("The global hotkey message loop did not start.");
        }

        if (_hwnd.IsNull)
        {
            throw new InvalidOperationException("The global hotkey message window could not be created.");
        }
    }

    /// <inheritdoc />
    public bool Register(int id, HotkeyModifiers modifiers, int virtualKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return RunOnMessageThread(() =>
        {
            var winModifiers = (HOT_KEY_MODIFIERS)modifiers | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
            if (PInvoke.RegisterHotKey(_hwnd, id, winModifiers, (uint)virtualKey))
            {
                _registeredIds.Add(id);
                return true;
            }

            // Read the error right after the call, on the same thread.
            var error = Marshal.GetLastWin32Error();
            if (error == _errorHotkeyAlreadyRegistered)
            {
                LogAlreadyRegistered(_logger, modifiers, virtualKey);
            }
            else
            {
                LogRegisterFailed(_logger, modifiers, virtualKey, error);
            }

            return false;
        });
    }

    /// <inheritdoc />
    public bool Unregister(int id)
    {
        if (_disposed)
        {
            return false;
        }

        return RunOnMessageThread(() => UnregisterOnMessageThread(id));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!_hwnd.IsNull)
        {
            // WM_CLOSE runs on the message thread, which unregisters the remaining hotkeys
            // before the window is destroyed.
            PInvoke.PostMessage(_hwnd, PInvoke.WM_CLOSE, 0, 0);
            _messageThread.Join(TimeSpan.FromSeconds(2));
        }

        _ready.Dispose();
    }

    private bool UnregisterOnMessageThread(int id)
    {
        if (!_registeredIds.Remove(id))
        {
            return false;
        }

        if (PInvoke.UnregisterHotKey(_hwnd, id))
        {
            return true;
        }

        LogUnregisterFailed(_logger, id, Marshal.GetLastWin32Error());
        return false;
    }

    private bool RunOnMessageThread(Func<bool> action)
    {
        if (_hwnd.IsNull)
        {
            return false;
        }

        // A hotkey callback that runs on the message thread (no UI context) may call back into us;
        // waiting for ourselves would deadlock.
        if (Environment.CurrentManagedThreadId == _messageThread.ManagedThreadId)
        {
            return action();
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingActions.Enqueue(() =>
        {
            try
            {
                tcs.TrySetResult(action());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        if (!PInvoke.PostMessage(_hwnd, _wmExecuteAction, 0, 0))
        {
            LogPostFailed(_logger, Marshal.GetLastWin32Error());
            return false;
        }

        if (!tcs.Task.Wait(_callTimeout))
        {
            LogCallTimedOut(_logger);
            return false;
        }

        return tcs.Task.GetAwaiter().GetResult();
    }

    private unsafe void MessageLoop()
    {
        var className = $"WindowsTools_HotkeyHost_{Environment.ProcessId}";
        fixed (char* pClassName = className)
        {
            var wndClass = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = _wndProcDelegate,
                lpszClassName = pClassName,
            };

            PInvoke.RegisterClassEx(wndClass);
            var selfHandle = GCHandle.Alloc(this);
            _hwnd = PInvoke.CreateWindowEx(
                0,
                pClassName,
                null,
                0,
                0,
                0,
                0,
                0,
                HWND.HWND_MESSAGE,
                HMENU.Null,
                HINSTANCE.Null,
                (void*)GCHandle.ToIntPtr(selfHandle));

            if (_hwnd.IsNull)
            {
                LogCreateWindowFailed(_logger, Marshal.GetLastWin32Error());
                selfHandle.Free();
                _ready.Set();
                return;
            }
        }

        _ready.Set();

        while (PInvoke.GetMessage(out var msg, HWND.Null, 0, 0))
        {
            PInvoke.TranslateMessage(msg);
            PInvoke.DispatchMessage(msg);
        }
    }

    private void OnClose()
    {
        foreach (var id in _registeredIds.ToArray())
        {
            UnregisterOnMessageThread(id);
        }
    }

    private static unsafe LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg == PInvoke.WM_NCCREATE)
        {
            var createStruct = (CREATESTRUCTW*)lParam.Value;
            PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWLP_USERDATA, (nint)createStruct->lpCreateParams);
            return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
        }

        var ptr = PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWLP_USERDATA);
        if (ptr == 0)
        {
            return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
        }

        var handle = GCHandle.FromIntPtr(ptr);
        if (handle.Target is not GlobalHotkeyBackend host)
        {
            return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
        }

        switch (msg)
        {
            case PInvoke.WM_HOTKEY:
                try
                {
                    host.HotkeyPressed?.Invoke((int)wParam.Value);
                }
                catch (Exception ex)
                {
                    // An exception must not escape into the native window procedure.
                    LogHotkeyHandlerFailed(host._logger, ex);
                }

                return (LRESULT)0;

            case _wmExecuteAction:
                while (host._pendingActions.TryDequeue(out var action))
                {
                    action();
                }

                return (LRESULT)0;

            case PInvoke.WM_CLOSE:
                host.OnClose();
                PInvoke.DestroyWindow(hwnd);
                return (LRESULT)0;

            case PInvoke.WM_DESTROY:
                PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWLP_USERDATA, 0);
                PInvoke.PostQuitMessage(0);
                handle.Free();
                return (LRESULT)0;
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Hotkey {Modifiers}+0x{VirtualKey:X2} is already registered by another application.")]
    private static partial void LogAlreadyRegistered(ILogger logger, HotkeyModifiers modifiers, int virtualKey);

    [LoggerMessage(Level = LogLevel.Warning, Message = "RegisterHotKey failed for {Modifiers}+0x{VirtualKey:X2} with Win32 error {Error}.")]
    private static partial void LogRegisterFailed(ILogger logger, HotkeyModifiers modifiers, int virtualKey, int error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "UnregisterHotKey failed for id {Id} with Win32 error {Error}.")]
    private static partial void LogUnregisterFailed(ILogger logger, int id, int error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not post to the hotkey message thread (Win32 error {Error}).")]
    private static partial void LogPostFailed(ILogger logger, int error);

    [LoggerMessage(Level = LogLevel.Error, Message = "The hotkey message thread did not answer in time.")]
    private static partial void LogCallTimedOut(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not create the hotkey message window (Win32 error {Error}).")]
    private static partial void LogCreateWindowFailed(ILogger logger, int error);

    [LoggerMessage(Level = LogLevel.Error, Message = "A HotkeyPressed handler threw an exception.")]
    private static partial void LogHotkeyHandlerFailed(ILogger logger, Exception exception);
}
