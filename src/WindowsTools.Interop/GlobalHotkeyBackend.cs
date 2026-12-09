using System.Collections.Concurrent;
using System.Runtime.InteropServices;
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
public sealed class GlobalHotkeyBackend : IHotkeyBackend
{
    private const uint _wmExecuteAction = PInvoke.WM_APP + 1;

    private static readonly WNDPROC _wndProcDelegate = WndProc;

    private readonly ConcurrentQueue<Action> _pendingActions = new();
    private readonly ManualResetEventSlim _ready = new();
    private readonly Thread _messageThread;
    private HWND _hwnd;
    private bool _disposed;

    /// <inheritdoc />
    public event Action<int>? HotkeyPressed;

    /// <summary>
    /// Initializes a new instance of <see cref="GlobalHotkeyBackend"/> and starts its message loop.
    /// </summary>
    public GlobalHotkeyBackend()
    {
        _messageThread = new Thread(MessageLoop)
        {
            IsBackground = true,
            Name = "WindowsTools.GlobalHotkeyLoop",
        };
        _messageThread.Start();
        if (!_ready.Wait(TimeSpan.FromSeconds(5)))
        {
            throw new TimeoutException("The global hotkey message loop did not start.");
        }
    }

    /// <inheritdoc />
    public bool Register(int id, HotkeyModifiers modifiers, int virtualKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(() =>
        {
            var winModifiers = (HOT_KEY_MODIFIERS)modifiers | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
            var ok = PInvoke.RegisterHotKey(_hwnd, id, winModifiers, (uint)virtualKey);
            tcs.TrySetResult(ok);
        });

        return tcs.Task.GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public bool Unregister(int id)
    {
        if (_disposed || _hwnd.IsNull)
        {
            return false;
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(() =>
        {
            var ok = PInvoke.UnregisterHotKey(_hwnd, id);
            tcs.TrySetResult(ok);
        });

        return tcs.Task.GetAwaiter().GetResult();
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
            PInvoke.PostMessage(_hwnd, PInvoke.WM_CLOSE, 0, 0);
            _messageThread.Join(TimeSpan.FromSeconds(2));
        }

        _ready.Dispose();
    }

    private void Enqueue(Action action)
    {
        _pendingActions.Enqueue(action);
        PInvoke.PostMessage(_hwnd, _wmExecuteAction, 0, 0);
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
                (void*)GCHandle.ToIntPtr(GCHandle.Alloc(this)));
        }

        _ready.Set();

        while (PInvoke.GetMessage(out var msg, HWND.Null, 0, 0))
        {
            PInvoke.TranslateMessage(msg);
            PInvoke.DispatchMessage(msg);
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
                host.HotkeyPressed?.Invoke((int)wParam.Value);
                return (LRESULT)0;

            case _wmExecuteAction:
                while (host._pendingActions.TryDequeue(out var action))
                {
                    action();
                }

                return (LRESULT)0;

            case PInvoke.WM_CLOSE:
                PInvoke.DestroyWindow(hwnd);
                return (LRESULT)0;

            case PInvoke.WM_DESTROY:
                PInvoke.PostQuitMessage(0);
                handle.Free();
                return (LRESULT)0;
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }
}
