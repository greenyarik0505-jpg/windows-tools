using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WindowsTools.Interop;

/// <summary>
/// Win32 window queries and placement used by the Snap module.
/// </summary>
public static class SnapWindowInterop
{
    /// <summary>
    /// Gets the current foreground window, or <see cref="nint.Zero"/>.
    /// </summary>
    public static unsafe nint GetForegroundWindow() => (nint)PInvoke.GetForegroundWindow().Value;

    /// <summary>
    /// Returns <see langword="true"/> while <paramref name="hwnd"/> identifies an existing window.
    /// </summary>
    public static unsafe bool IsWindow(nint hwnd) => hwnd != 0 && PInvoke.IsWindow((HWND)hwnd);

    /// <summary>
    /// Gets the window rectangle and the DWM extended frame rectangle.
    /// </summary>
    public static unsafe bool TryGetWindowBounds(
        nint hwnd,
        out (int Left, int Top, int Width, int Height) windowRect,
        out (int Left, int Top, int Width, int Height) extendedFrameRect)
    {
        windowRect = default;
        extendedFrameRect = default;
        if (hwnd == 0)
        {
            return false;
        }

        var handle = (HWND)hwnd;
        if (!PInvoke.GetWindowRect(handle, out var rect))
        {
            return false;
        }

        windowRect = ToTuple(rect);

        var frame = rect;
        if (PInvoke.DwmGetWindowAttribute(
                handle,
                DWMWINDOWATTRIBUTE.DWMWA_EXTENDED_FRAME_BOUNDS,
                &frame,
                (uint)Marshal.SizeOf<RECT>()).Failed)
        {
            frame = rect;
        }

        extendedFrameRect = ToTuple(frame);
        return true;
    }

    /// <summary>
    /// Gets the work area of the monitor that contains the window.
    /// </summary>
    public static bool TryGetMonitorWorkArea(nint hwnd, out (int Left, int Top, int Width, int Height) workArea)
    {
        workArea = default;
        if (hwnd == 0)
        {
            return false;
        }

        var monitor = PInvoke.MonitorFromWindow((HWND)hwnd, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!PInvoke.GetMonitorInfo(monitor, ref info))
        {
            return false;
        }

        workArea = ToTuple(info.rcWork);
        return true;
    }

    /// <summary>
    /// Gets the monitor under the cursor: full bounds, work area and effective DPI.
    /// </summary>
    public static bool TryGetMonitorInfoAtCursor(
        out (int Left, int Top, int Width, int Height) monitorBounds,
        out (int Left, int Top, int Width, int Height) workArea,
        out int dpi)
    {
        monitorBounds = default;
        workArea = default;
        dpi = 96;
        if (!PInvoke.GetCursorPos(out var point))
        {
            return false;
        }

        var monitor = PInvoke.MonitorFromPoint(point, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!PInvoke.GetMonitorInfo(monitor, ref info))
        {
            return false;
        }

        monitorBounds = ToTuple(info.rcMonitor);
        workArea = ToTuple(info.rcWork);
        if (PInvoke.GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpiX, out _).Succeeded)
        {
            dpi = (int)dpiX;
        }

        return true;
    }

    /// <summary>
    /// Gets the work area of the next (<c>1</c>) or previous (<c>-1</c>) monitor, ordered left to right then top to bottom.
    /// </summary>
    public static bool TryGetNextMonitorWorkArea(
        nint hwnd,
        int direction,
        out (int Left, int Top, int Width, int Height) workArea)
    {
        workArea = default;
        if (hwnd == 0 || direction == 0 || !TryGetMonitors(out var monitors) || monitors.Count == 0)
        {
            return false;
        }

        var monitor = PInvoke.MonitorFromWindow((HWND)hwnd, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        var current = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!PInvoke.GetMonitorInfo(monitor, ref current))
        {
            return false;
        }

        monitors.Sort(static (a, b) => a.Monitor.left != b.Monitor.left
            ? a.Monitor.left.CompareTo(b.Monitor.left)
            : a.Monitor.top.CompareTo(b.Monitor.top));

        var index = monitors.FindIndex(m =>
            m.Monitor.left == current.rcMonitor.left && m.Monitor.top == current.rcMonitor.top);
        if (index < 0)
        {
            index = 0;
        }

        var next = (index + Math.Sign(direction) + monitors.Count) % monitors.Count;
        workArea = ToTuple(monitors[next].Work);
        return true;
    }

    /// <summary>
    /// Moves and resizes the window without changing its z-order or activating it.
    /// </summary>
    public static void MoveWindow(nint hwnd, (int Left, int Top, int Width, int Height) rect)
    {
        if (hwnd == 0)
        {
            return;
        }

        _ = PInvoke.SetWindowPos(
            (HWND)hwnd,
            HWND.Null,
            rect.Left,
            rect.Top,
            rect.Width,
            rect.Height,
            SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Gets the cursor position in screen pixels.
    /// </summary>
    public static bool TryGetCursorPosition(out int x, out int y)
    {
        if (PInvoke.GetCursorPos(out var point))
        {
            x = point.X;
            y = point.Y;
            return true;
        }

        x = 0;
        y = 0;
        return false;
    }

    /// <summary>
    /// Returns the handles of visible, non-minimized top-level windows.
    /// </summary>
    public static unsafe IReadOnlyList<nint> GetVisibleTopLevelWindows()
    {
        var windows = new List<nint>();
        WNDENUMPROC callback = (hwnd, _) =>
        {
            if (PInvoke.IsWindowVisible(hwnd) &&
                !PInvoke.IsIconic(hwnd) &&
                (PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE) & (nint)WINDOW_EX_STYLE.WS_EX_TOOLWINDOW) == 0 &&
                PInvoke.GetWindowRect(hwnd, out var rect) &&
                rect.right > rect.left && rect.bottom > rect.top)
            {
                windows.Add((nint)hwnd.Value);
            }

            return true;
        };

        _ = PInvoke.EnumWindows(callback, 0);
        GC.KeepAlive(callback);
        return windows;
    }

    private static (int Left, int Top, int Width, int Height) ToTuple(RECT rect) =>
        (rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top);

    private static unsafe bool TryGetMonitors(out List<(RECT Monitor, RECT Work)> monitors)
    {
        var found = new List<(RECT Monitor, RECT Work)>();
        MONITORENUMPROC callback = (hMonitor, _, _, _) =>
        {
            var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            if (PInvoke.GetMonitorInfo(hMonitor, ref info))
            {
                found.Add((info.rcMonitor, info.rcWork));
            }

            return true;
        };

        var ok = PInvoke.EnumDisplayMonitors(HDC.Null, null, callback, 0);
        GC.KeepAlive(callback);
        monitors = found;
        return ok;
    }
}
