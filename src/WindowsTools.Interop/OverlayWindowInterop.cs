using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WindowsTools.Interop;

/// <summary>
/// Represents the full physical pixel bounds of a display monitor.
/// </summary>
public readonly record struct MonitorBounds(int Left, int Top, int Right, int Bottom);

/// <summary>
/// Provides managed Win32 helpers for non-activating topmost overlays, monitor queries, and fullscreen detection.
/// </summary>
public static class OverlayWindowInterop
{
    private const nuint _topMostSubclassId = 0x5754_4953; // "WTIS"
    private const uint _dwmColorNone = 0xFFFFFFFE;
    private static readonly SUBCLASSPROC _topMostSubclassProc = OnTopMostSubclassMessage;

    /// <summary>
    /// Configures a window handle as a non-activating topmost tool overlay without borders or frames that never steals focus or appears in Alt+Tab.
    /// </summary>
    public static unsafe bool ConfigureNoActivateToolOverlay(nint hwnd)
    {
        if (hwnd == 0)
        {
            return false;
        }

        var handle = (HWND)hwnd;

        var style = PInvoke.GetWindowLongPtr(handle, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
        const nint chromeBits = (nint)(WINDOW_STYLE.WS_CAPTION
            | WINDOW_STYLE.WS_THICKFRAME
            | WINDOW_STYLE.WS_BORDER
            | WINDOW_STYLE.WS_DLGFRAME);
        _ = PInvoke.SetWindowLongPtr(handle, WINDOW_LONG_PTR_INDEX.GWL_STYLE, style & ~chromeBits);

        var currentExStyle = PInvoke.GetWindowLongPtr(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        const nint edgeBits = (nint)(WINDOW_EX_STYLE.WS_EX_WINDOWEDGE | WINDOW_EX_STYLE.WS_EX_CLIENTEDGE);
        var updatedExStyle = (currentExStyle & ~edgeBits)
            | (nint)WINDOW_EX_STYLE.WS_EX_NOACTIVATE
            | (nint)WINDOW_EX_STYLE.WS_EX_TOOLWINDOW;

        _ = PInvoke.SetWindowLongPtr(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, updatedExStyle);

        // Suppress the Windows 11 1px DWM window border around borderless popups.
        var noBorder = _dwmColorNone;
        _ = PInvoke.DwmSetWindowAttribute(handle, DWMWINDOWATTRIBUTE.DWMWA_BORDER_COLOR, &noBorder, sizeof(uint));

        // Guard Z-order in WM_WINDOWPOSCHANGING so WinUI OverlappedPresenter cannot strip HWND_TOPMOST.
        _ = PInvoke.SetWindowSubclass(handle, _topMostSubclassProc, _topMostSubclassId, 0);

        return PInvoke.SetWindowPos(
            handle,
            new HWND(-1), // HWND_TOPMOST
            0,
            0,
            0,
            0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE
            | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
            | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
            | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
    }

    /// <summary>
    /// Clips a window handle to a rounded pill/card region so opaque corners outside rounded XAML content are never shown.
    /// </summary>
    public static bool SetRoundedRegion(nint hwnd, int widthPx, int heightPx, int cornerRadiusPx)
    {
        if (hwnd == 0 || widthPx <= 0 || heightPx <= 0)
        {
            return false;
        }

        var diameter = Math.Max(0, cornerRadiusPx * 2);
        var region = PInvoke.CreateRoundRectRgn(0, 0, widthPx, heightPx, diameter, diameter);
        if (region.IsNull)
        {
            return false;
        }

        if (PInvoke.SetWindowRgn((HWND)hwnd, region, true) == 0)
        {
            _ = PInvoke.DeleteObject(region);
            return false;
        }

        // Ownership of `region` transfers to Windows on a non-zero SetWindowRgn result.
        return true;
    }

    /// <summary>
    /// Clears any custom GDI window region so Windows 11 DWM hardware rounded corners can render smoothly.
    /// </summary>
    public static bool ClearRoundedRegion(nint hwnd)
    {
        return hwnd != 0 && PInvoke.SetWindowRgn((HWND)hwnd, HRGN.Null, true) != 0;
    }

    /// <summary>
    /// Detaches the topmost subclass guard installed by <see cref="ConfigureNoActivateToolOverlay"/>.
    /// </summary>
    public static void RemoveTopMostGuard(nint hwnd)
    {
        if (hwnd == 0)
        {
            return;
        }

        _ = PInvoke.RemoveWindowSubclass((HWND)hwnd, _topMostSubclassProc, _topMostSubclassId);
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
    /// Moves and resizes a topmost overlay without activating or focusing it.
    /// </summary>
    public static bool SetTopMostBoundsNoActivate(nint hwnd, int x, int y, int width, int height)
    {
        if (hwnd == 0)
        {
            return false;
        }

        return PInvoke.SetWindowPos(
            (HWND)hwnd,
            new HWND(-1), // HWND_TOPMOST
            x,
            y,
            width,
            height,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Returns <c>true</c> when <paramref name="hwnd"/> currently has the <c>WS_EX_TOPMOST</c> extended style.
    /// </summary>
    public static bool IsTopMost(nint hwnd)
    {
        if (hwnd == 0)
        {
            return false;
        }

        var exStyle = PInvoke.GetWindowLongPtr((HWND)hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        return (exStyle & (nint)WINDOW_EX_STYLE.WS_EX_TOPMOST) != 0;
    }

    /// <summary>
    /// Gets the full monitor bounds in physical pixels for the primary display or the monitor containing <paramref name="hwnd"/>.
    /// </summary>
    public static MonitorBounds GetMonitorBounds(nint hwnd)
    {
        var monitor = hwnd != 0
            ? PInvoke.MonitorFromWindow((HWND)hwnd, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTOPRIMARY)
            : PInvoke.MonitorFromPoint(default, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTOPRIMARY);

        var info = new MONITORINFO
        {
            cbSize = (uint)Marshal.SizeOf<MONITORINFO>()
        };

        if (!PInvoke.GetMonitorInfo(monitor, ref info))
        {
            return new MonitorBounds(0, 0, 1920, 1080);
        }

        return new MonitorBounds(info.rcMonitor.left, info.rcMonitor.top, info.rcMonitor.right, info.rcMonitor.bottom);
    }

    /// <summary>
    /// Returns <c>true</c> when a fullscreen game, presentation, or borderless fullscreen application occupies the overlay's monitor.
    /// </summary>
    public static unsafe bool IsFullscreenApplicationActive(nint overlayHwnd)
    {
        if (PInvoke.SHQueryUserNotificationState(out var state).Succeeded &&
            ShouldHideForNotificationState(state))
        {
            return true;
        }

        var foreground = PInvoke.GetForegroundWindow();
        if (foreground.IsNull || foreground == (HWND)overlayHwnd)
        {
            return false;
        }

        // Maximized windows with standard chrome are not true fullscreen applications.
        if (PInvoke.IsZoomed(foreground))
        {
            return false;
        }

        var style = (uint)PInvoke.GetWindowLongPtr(foreground, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
        const uint captionAndFrame = (uint)(WINDOW_STYLE.WS_CAPTION | WINDOW_STYLE.WS_THICKFRAME);
        if ((style & captionAndFrame) == captionAndFrame)
        {
            return false;
        }

        var classBuffer = stackalloc char[64];
        var classLength = PInvoke.GetClassName(foreground, classBuffer, 64);
        if (classLength > 0)
        {
            var className = new ReadOnlySpan<char>(classBuffer, classLength);
            if (className.Equals("Progman", StringComparison.Ordinal) ||
                className.Equals("WorkerW", StringComparison.Ordinal) ||
                className.Equals("Shell_TrayWnd", StringComparison.Ordinal) ||
                className.Equals("Shell_SecondaryTrayWnd", StringComparison.Ordinal))
            {
                return false;
            }
        }

        var fgMonitor = PInvoke.MonitorFromWindow(foreground, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        if (overlayHwnd != 0)
        {
            var overlayMonitor = PInvoke.MonitorFromWindow((HWND)overlayHwnd, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTOPRIMARY);
            if (fgMonitor != overlayMonitor)
            {
                return false;
            }
        }

        RECT windowRect;
        if (PInvoke.DwmGetWindowAttribute(
                foreground,
                DWMWINDOWATTRIBUTE.DWMWA_EXTENDED_FRAME_BOUNDS,
                &windowRect,
                (uint)Marshal.SizeOf<RECT>()).Failed &&
            !PInvoke.GetWindowRect(foreground, out windowRect))
        {
            return false;
        }

        var info = new MONITORINFO
        {
            cbSize = (uint)Marshal.SizeOf<MONITORINFO>()
        };

        if (!PInvoke.GetMonitorInfo(fgMonitor, ref info))
        {
            return false;
        }

        return windowRect.left == info.rcMonitor.left
            && windowRect.top == info.rcMonitor.top
            && windowRect.right == info.rcMonitor.right
            && windowRect.bottom == info.rcMonitor.bottom;
    }

    // QUNS_BUSY fires on Windows 11 Focus Assist / Do Not Disturb and normal desktop sessions;
    // only exclusive D3D fullscreen and presentation mode should hide the overlay unconditionally.
    internal static bool ShouldHideForNotificationState(int state) =>
        (QUERY_USER_NOTIFICATION_STATE)state is QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
            or QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE;

    private static bool ShouldHideForNotificationState(QUERY_USER_NOTIFICATION_STATE state) =>
        ShouldHideForNotificationState((int)state);

    internal static unsafe nint CreateTestOverlayWindow()
    {
        var handle = PInvoke.CreateWindowEx(
            0,
            "STATIC",
            "WindowsToolsOverlayTest",
            WINDOW_STYLE.WS_POPUP,
            0,
            0,
            100,
            32,
            HWND.Null,
            null,
            null,
            null);

        return (nint)handle.Value;
    }

    internal static void DestroyTestWindow(nint hwnd)
    {
        if (hwnd != 0)
        {
            _ = PInvoke.DestroyWindow((HWND)hwnd);
        }
    }

    internal static bool TryDemoteWindowForTesting(nint hwnd)
    {
        if (hwnd == 0)
        {
            return false;
        }

        return PInvoke.SetWindowPos(
            (HWND)hwnd,
            new HWND(-2), // HWND_NOTOPMOST
            0,
            0,
            0,
            0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE
            | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
            | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    private static unsafe LRESULT OnTopMostSubclassMessage(
        HWND hWnd,
        uint uMsg,
        WPARAM wParam,
        LPARAM lParam,
        nuint uIdSubclass,
        nuint dwRefData)
    {
        if (uMsg == PInvoke.WM_NCDESTROY)
        {
            _ = PInvoke.RemoveWindowSubclass(hWnd, _topMostSubclassProc, uIdSubclass);
            return PInvoke.DefSubclassProc(hWnd, uMsg, wParam, lParam);
        }

        if (uMsg == PInvoke.WM_WINDOWPOSCHANGING && lParam.Value != 0)
        {
            var wp = (WINDOWPOS*)lParam.Value;
            var hiding = (wp->flags & SET_WINDOW_POS_FLAGS.SWP_HIDEWINDOW) != 0;
            var requestedInsertAfter = wp->hwndInsertAfter;
            var requestedNoZOrder = (wp->flags & SET_WINDOW_POS_FLAGS.SWP_NOZORDER) != 0;

            var result = PInvoke.DefSubclassProc(hWnd, uMsg, wParam, lParam);

            if (!hiding &&
                (!requestedNoZOrder ||
                 (wp->flags & SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW) != 0 ||
                 requestedInsertAfter == new HWND(-1)))
            {
                // Re-assert HWND_TOPMOST after WinUI's DefSubclassProc so Z-order changes or Show cannot drop WS_EX_TOPMOST.
                wp->hwndInsertAfter = new HWND(-1);
                wp->flags &= ~SET_WINDOW_POS_FLAGS.SWP_NOZORDER;
            }

            return result;
        }

        return PInvoke.DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }
}
