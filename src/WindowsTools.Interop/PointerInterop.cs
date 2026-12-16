using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WindowsTools.Interop;

/// <summary>
/// Win32 helpers for pointer acceleration settings and for finding the window under the cursor.
/// </summary>
public static class PointerInterop
{
    /// <summary>
    /// Reads the current mouse acceleration parameters (two speed thresholds and acceleration).
    /// </summary>
    public static unsafe (int Threshold1, int Threshold2, int Acceleration) GetAcceleration()
    {
        var values = stackalloc int[3];
        return PInvoke.SystemParametersInfo(SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETMOUSE, 0, values, 0)
            ? (values[0], values[1], values[2])
            : (0, 0, 0);
    }

    /// <summary>
    /// Applies mouse acceleration parameters. An acceleration of <c>0</c> turns acceleration off.
    /// </summary>
    public static unsafe bool SetAcceleration(int threshold1, int threshold2, int acceleration)
    {
        var values = stackalloc int[3] { threshold1, threshold2, acceleration };
        return PInvoke.SystemParametersInfo(
            SYSTEM_PARAMETERS_INFO_ACTION.SPI_SETMOUSE,
            0,
            values,
            SYSTEM_PARAMETERS_INFO_UPDATE_FLAGS.SPIF_UPDATEINIFILE |
            SYSTEM_PARAMETERS_INFO_UPDATE_FLAGS.SPIF_SENDCHANGE);
    }

    /// <summary>
    /// Gets the top-level window currently under the pointer, or <see cref="nint.Zero"/>.
    /// </summary>
    public static unsafe nint GetWindowUnderCursor()
    {
        if (!PInvoke.GetCursorPos(out var point))
        {
            return 0;
        }

        var window = PInvoke.WindowFromPoint(point);
        if (window.IsNull)
        {
            return 0;
        }

        return (nint)PInvoke.GetAncestor(window, GET_ANCESTOR_FLAGS.GA_ROOT).Value;
    }

    /// <summary>
    /// Returns <see langword="true"/> while the key is held down.
    /// </summary>
    public static bool IsKeyDown(int virtualKey) => PInvoke.GetKeyState(virtualKey) < 0;

    /// <summary>
    /// Gets the current foreground window, or <see cref="nint.Zero"/>.
    /// </summary>
    public static unsafe nint GetForegroundWindow() => (nint)PInvoke.GetForegroundWindow().Value;

    /// <summary>
    /// Returns <see langword="true"/> when the window belongs to the current process.
    /// </summary>
    public static unsafe bool IsOwnedByCurrentProcess(nint hwnd)
    {
        if (hwnd == 0)
        {
            return false;
        }

        PInvoke.GetWindowThreadProcessId((HWND)hwnd, out var processId);
        return processId == (uint)Environment.ProcessId;
    }
}
