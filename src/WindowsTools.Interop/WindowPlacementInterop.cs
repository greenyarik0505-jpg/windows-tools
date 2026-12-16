using System.Drawing;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WindowsTools.Interop;

/// <summary>
/// Represents the work area bounds and DPI of a target monitor in physical pixels.
/// </summary>
public readonly record struct MonitorWorkArea(int Left, int Top, int Right, int Bottom);

/// <summary>
/// Provides managed Win32 helpers for monitor work-area queries and window foreground activation.
/// </summary>
public static class WindowPlacementInterop
{
    /// <summary>
    /// Gets the current pointer position in physical screen coordinates.
    /// </summary>
    public static (int X, int Y) GetCursorPosition()
    {
        return PInvoke.GetCursorPos(out var point)
            ? (point.X, point.Y)
            : (0, 0);
    }

    /// <summary>
    /// Gets the work area in physical pixels for the monitor nearest to the specified point.
    /// </summary>
    public static MonitorWorkArea GetMonitorWorkArea(int pointX, int pointY)
    {
        var monitor = PInvoke.MonitorFromPoint(new Point(pointX, pointY), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO
        {
            cbSize = (uint)Marshal.SizeOf<MONITORINFO>()
        };

        if (!PInvoke.GetMonitorInfo(monitor, ref info))
        {
            return new MonitorWorkArea(0, 0, 1920, 1080);
        }

        return new MonitorWorkArea(info.rcWork.left, info.rcWork.top, info.rcWork.right, info.rcWork.bottom);
    }

    /// <summary>
    /// Gets the DPI for the specified window handle, defaulting to 96 on failure.
    /// </summary>
    public static uint GetWindowDpi(nint hwnd)
    {
        if (hwnd == 0)
        {
            return 96;
        }

        var dpi = PInvoke.GetDpiForWindow((HWND)hwnd);
        return dpi == 0 ? 96u : dpi;
    }

    /// <summary>
    /// Brings the specified window to the foreground so focus-loss dismissal behaves reliably.
    /// </summary>
    public static bool BringToForeground(nint hwnd)
    {
        return hwnd != 0 && PInvoke.SetForegroundWindow((HWND)hwnd);
    }

    /// <summary>
    /// Restores the specified window if it is minimized and then asks Windows to bring it to the foreground.
    /// </summary>
    /// <remarks>
    /// <c>SetForegroundWindow</c> is subject to the foreground lock: Windows only honours it when the calling
    /// process is the foreground process, received the last input event, or was otherwise allowed to set the
    /// foreground window. Otherwise the call fails and the taskbar button flashes instead, so callers should
    /// invoke this directly in response to user input.
    /// </remarks>
    /// <param name="hwnd">The top-level window to restore and activate.</param>
    /// <returns><see langword="true"/> when the window was brought to the foreground.</returns>
    public static bool RestoreAndActivate(nint hwnd)
    {
        if (hwnd == 0)
        {
            return false;
        }

        var handle = (HWND)hwnd;
        if (PInvoke.IsIconic(handle))
        {
            // ShowWindow returns the previous visibility state, not success, so its result is ignored.
            _ = PInvoke.ShowWindow(handle, SHOW_WINDOW_CMD.SW_RESTORE);
        }

        return PInvoke.SetForegroundWindow(handle);
    }

    /// <summary>
    /// Marks a window handle as a tool window so it stays hidden from the taskbar and Alt+Tab switcher.
    /// </summary>
    public static void ConfigureToolWindow(nint hwnd)
    {
        if (hwnd == 0)
        {
            return;
        }

        var handle = (HWND)hwnd;
        var currentStyle = PInvoke.GetWindowLongPtr(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        var updatedStyle = currentStyle | (nint)WINDOW_EX_STYLE.WS_EX_TOOLWINDOW;
        _ = PInvoke.SetWindowLongPtr(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, updatedStyle);
    }

    /// <summary>
    /// Requests Windows 11 DWM rounded window corners (<c>DWMWCP_ROUND</c>) on the target handle,
    /// including tool windows and custom-chrome windows that DWM would otherwise leave square.
    /// </summary>
    /// <param name="hwnd">Target top-level window handle.</param>
    /// <returns><see langword="true"/> when DWM accepted the corner preference.</returns>
    public static unsafe bool SetRoundedCorners(nint hwnd)
    {
        if (hwnd == 0)
        {
            return false;
        }

        var preference = (uint)DWM_WINDOW_CORNER_PREFERENCE.DWMWCP_ROUND;
        return PInvoke.DwmSetWindowAttribute(
            (HWND)hwnd,
            DWMWINDOWATTRIBUTE.DWMWA_WINDOW_CORNER_PREFERENCE,
            &preference,
            sizeof(uint)).Succeeded;
    }
}
