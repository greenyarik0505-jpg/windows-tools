using WindowsTools.Interop;

namespace WindowsTools.Modules.Snap;

/// <summary>
/// Adapts <see cref="SnapWindowInterop"/> to <see cref="ISnapWindowBackend"/>.
/// </summary>
public sealed class Win32SnapWindowBackend : ISnapWindowBackend
{
    /// <inheritdoc />
    public nint GetForegroundWindow() => SnapWindowInterop.GetForegroundWindow();

    /// <inheritdoc />
    public bool IsWindow(nint hwnd) => SnapWindowInterop.IsWindow(hwnd);

    /// <inheritdoc />
    public bool TryGetWindowBounds(nint hwnd, out SnapRect windowRect, out SnapRect extendedFrameRect)
    {
        var ok = SnapWindowInterop.TryGetWindowBounds(hwnd, out var window, out var frame);
        windowRect = ToSnapRect(window);
        extendedFrameRect = ToSnapRect(frame);
        return ok;
    }

    /// <inheritdoc />
    public bool TryGetMonitorWorkArea(nint hwnd, out SnapRect workArea)
    {
        var ok = SnapWindowInterop.TryGetMonitorWorkArea(hwnd, out var area);
        workArea = ToSnapRect(area);
        return ok;
    }

    /// <inheritdoc />
    public IReadOnlyList<nint> GetVisibleTopLevelWindows() => SnapWindowInterop.GetVisibleTopLevelWindows();

    /// <inheritdoc />
    public bool TryGetMonitorAtCursor(out SnapRect monitorBounds, out SnapRect workArea, out int dpi)
    {
        var ok = SnapWindowInterop.TryGetMonitorInfoAtCursor(out var monitor, out var work, out var value);
        monitorBounds = ToSnapRect(monitor);
        workArea = ToSnapRect(work);
        dpi = value;
        return ok;
    }

    /// <inheritdoc />
    public bool TryGetNextMonitorWorkArea(nint hwnd, int direction, out SnapRect workArea)
    {
        var ok = SnapWindowInterop.TryGetNextMonitorWorkArea(hwnd, direction, out var area);
        workArea = ToSnapRect(area);
        return ok;
    }

    /// <inheritdoc />
    public void MoveWindow(nint hwnd, SnapRect targetRect) =>
        SnapWindowInterop.MoveWindow(hwnd, (targetRect.Left, targetRect.Top, targetRect.Width, targetRect.Height));

    /// <inheritdoc />
    public bool TryGetCursorPosition(out int x, out int y) => SnapWindowInterop.TryGetCursorPosition(out x, out y);

    private static SnapRect ToSnapRect((int Left, int Top, int Width, int Height) rect) =>
        new(rect.Left, rect.Top, rect.Width, rect.Height);
}
