using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WindowsTools.Interop;

/// <summary>
/// Modifier keys used with <see cref="GlobalHotkeyHost"/>.
/// </summary>
[Flags]
public enum HotkeyModifiers : uint
{
    /// <inheritdoc/>
    None = 0,
    /// <inheritdoc/>
    Alt = 0x0001,
    /// <inheritdoc/>
    Control = 0x0002,
    /// <inheritdoc/>
    Shift = 0x0004,
    /// <inheritdoc/>
    Windows = 0x0008,
    /// <inheritdoc/>
    NoRepeat = 0x4000
}

/// <summary>
/// Abstraction for registering and unregistering system-wide hotkeys without leaving hooks when stopped.
/// </summary>
public interface IGlobalHotkeyHost : IDisposable
{
    /// <summary>
    /// Attempts to register a global hotkey combination and invoke <paramref name="callback"/> when pressed.
    /// </summary>
    /// <returns>A registration handle whose disposal unregisters the hotkey, or <c>null</c> if unavailable.</returns>
    IDisposable? TryRegister(HotkeyModifiers modifiers, uint virtualKey, Action callback);
}

/// <summary>
/// Win32 message-only window host backed by CsWin32 <c>RegisterHotKey</c> / <c>UnregisterHotKey</c>.
/// Must be constructed and disposed on the same UI thread owning its message loop.
/// </summary>
public sealed unsafe class GlobalHotkeyHost : IGlobalHotkeyHost
{
    private const uint _wmHotKey = 0x0312;

    private readonly string _windowClassName;
    private readonly WNDPROC _wndProcDelegate;
    private readonly Dictionary<int, Action> _callbacks = [];

    private HWND _hwnd;
    private int _nextId = 1;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="GlobalHotkeyHost"/> class.
    /// </summary>
    public GlobalHotkeyHost()
    {
        _windowClassName = $"WindowsTools.Hotkeys.{Guid.NewGuid():N}";
        _wndProcDelegate = WindowProc;
        CreateMessageWindow();
    }

    /// <inheritdoc />
    public IDisposable? TryRegister(HotkeyModifiers modifiers, uint virtualKey, Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (_disposed || _hwnd.IsNull)
        {
            return null;
        }

        var id = _nextId++;
        if (!PInvoke.RegisterHotKey(_hwnd, id, (HOT_KEY_MODIFIERS)modifiers, virtualKey))
        {
            return null;
        }

        _callbacks[id] = callback;
        return new HotkeyRegistration(this, id);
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
            foreach (var id in _callbacks.Keys.ToArray())
            {
                _ = PInvoke.UnregisterHotKey(_hwnd, id);
            }

            _callbacks.Clear();
            PInvoke.DestroyWindow(_hwnd);
            _hwnd = default;
        }
        else
        {
            _callbacks.Clear();
        }

        fixed (char* classNamePtr = _windowClassName)
        {
            PInvoke.UnregisterClass(classNamePtr, HINSTANCE.Null);
        }
    }

    private void Unregister(int id)
    {
        if (!_callbacks.Remove(id))
        {
            return;
        }

        if (!_disposed && !_hwnd.IsNull)
        {
            _ = PInvoke.UnregisterHotKey(_hwnd, id);
        }
    }

    private void CreateMessageWindow()
    {
        fixed (char* classNamePtr = _windowClassName)
        {
            var wndClass = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = _wndProcDelegate,
                lpszClassName = classNamePtr
            };

            if (PInvoke.RegisterClassEx(in wndClass) == 0)
            {
                throw new InvalidOperationException("Failed to register hotkey host window class.");
            }

            _hwnd = PInvoke.CreateWindowEx(
                0,
                classNamePtr,
                classNamePtr,
                WINDOW_STYLE.WS_OVERLAPPED,
                0,
                0,
                0,
                0,
                HWND.Null,
                HMENU.Null,
                HINSTANCE.Null,
                null);

            if (_hwnd.IsNull)
            {
                throw new InvalidOperationException("Failed to create hotkey host window.");
            }
        }
    }

    private LRESULT WindowProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg == _wmHotKey && _callbacks.TryGetValue((int)wParam.Value, out var callback))
        {
            callback();
            return default;
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private sealed class HotkeyRegistration(GlobalHotkeyHost owner, int id) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            owner.Unregister(id);
        }
    }
}
