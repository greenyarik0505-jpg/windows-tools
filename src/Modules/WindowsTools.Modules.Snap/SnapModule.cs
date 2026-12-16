using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Hooks;
using WindowsTools.Core.Hotkeys;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Snap;

/// <summary>
/// Abstraction over Win32 window queries and placement for <see cref="SnapModule"/>.
/// </summary>
public interface ISnapWindowBackend
{
    /// <summary>Returns the current foreground window, or zero.</summary>
    nint GetForegroundWindow();

    /// <summary>Returns <see langword="true"/> while <paramref name="hwnd"/> still identifies an existing window.</summary>
    bool IsWindow(nint hwnd);

    /// <summary>Gets the window rectangle and the DWM extended frame rectangle.</summary>
    bool TryGetWindowBounds(nint hwnd, out SnapRect windowRect, out SnapRect extendedFrameRect);

    /// <summary>Gets the work area of the monitor that contains the window.</summary>
    bool TryGetMonitorWorkArea(nint hwnd, out SnapRect workArea);

    /// <summary>Gets the work area of the next (<c>1</c>) or previous (<c>-1</c>) monitor.</summary>
    bool TryGetNextMonitorWorkArea(nint hwnd, int direction, out SnapRect workArea);

    /// <summary>Gets the monitor under the cursor: full bounds, work area and effective DPI.</summary>
    bool TryGetMonitorAtCursor(out SnapRect monitorBounds, out SnapRect workArea, out int dpi);

    /// <summary>Moves and resizes the window to <paramref name="targetRect"/>.</summary>
    void MoveWindow(nint hwnd, SnapRect targetRect);

    /// <summary>Gets the cursor position in screen pixels.</summary>
    bool TryGetCursorPosition(out int x, out int y);

    /// <summary>Returns the handles of visible, non-minimized top-level windows.</summary>
    IReadOnlyList<nint> GetVisibleTopLevelWindows();
}

/// <summary>
/// Window snapping module supporting hotkey presets, cycling, multi-monitor moves,
/// edge snapping, and size restoration on drag.
/// </summary>
/// <param name="hotkeyService">Global hotkey service.</param>
/// <param name="hookService">Shared hook service used for move/size WinEvents.</param>
/// <param name="windowBackend">Win32 window queries and placement.</param>
/// <param name="logger">Logger instance.</param>
/// <param name="localization">Optional localization service for UI strings.</param>
/// <param name="settingsStore">Optional store for custom zone layouts.</param>
public sealed partial class SnapModule(
    IHotkeyService hotkeyService,
    IHookService hookService,
    ISnapWindowBackend windowBackend,
    ILogger<SnapModule> logger,
    ILocalizationService? localization = null,
    ISettingsStore? settingsStore = null) : IModule, IModuleSettingsProvider
{
    /// <summary>
    /// Stable module identifier, also used as the localization scope.
    /// </summary>
    public const string ModuleId = "snap";

    // EVENT_SYSTEM_MOVESIZESTART / EVENT_SYSTEM_MOVESIZEEND (winuser.h).
    private const uint _eventSystemMoveSizeStart = 0x000A;
    private const uint _eventSystemMoveSizeEnd = 0x000B;
    private const int _edgeThresholdPx = 12;

    private readonly Dictionary<nint, SnapState> _snappedWindows = [];
    private readonly Dictionary<nint, SnapRect> _dragStartRects = [];
    private readonly Lock _gate = new();
    private IDisposable? _winEventSubscription;
    private bool _stringsRegistered;
    private CustomZoneStore? _zoneStore;
    private int _customZoneIndex = -1;

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public ModuleMetadata Metadata => new(
        GetString("Module_Name", "Window Snap"),
        GetString("Module_Description", "Snap windows to halves, thirds, quarters, center, or across monitors."));

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken ct)
    {
        if (settingsStore is not null)
        {
            _zoneStore = new CustomZoneStore(settingsStore);
            await _zoneStore.InitializeAsync(ct).ConfigureAwait(false);
        }

        RegisterSnapHotkey("snap-custom-next", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x5A, SnapToNextCustomZone);
        RegisterSnapHotkey("snap-left", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x25, () => SnapForeground(SnapPreset.LeftHalf));
        RegisterSnapHotkey("snap-right", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x27, () => SnapForeground(SnapPreset.RightHalf));
        RegisterSnapHotkey("snap-top", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x26, () => SnapForeground(SnapPreset.TopHalf));
        RegisterSnapHotkey("snap-bottom", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x28, () => SnapForeground(SnapPreset.BottomHalf));
        RegisterSnapHotkey("snap-center", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x43, () => SnapForeground(SnapPreset.Center));
        RegisterSnapHotkey("snap-max", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x46, () => SnapForeground(SnapPreset.Maximize));
        RegisterSnapHotkey("snap-next-monitor", HotkeyModifiers.Win | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x27, () => MoveToMonitor(1));
        RegisterSnapHotkey("snap-prev-monitor", HotkeyModifiers.Win | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x25, () => MoveToMonitor(-1));

        _winEventSubscription = hookService.SubscribeWinEvent(OnWinEvent);
        LogStarted(logger);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        _winEventSubscription?.Dispose();
        _winEventSubscription = null;
        hotkeyService.UnregisterModule(Id);

        lock (_gate)
        {
            _snappedWindows.Clear();
            _dragStartRects.Clear();
        }

        _customZoneIndex = -1;
        LogStopped(logger);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Snaps the current foreground window to the requested preset (cycling on repeated presses).
    /// </summary>
    public void SnapForeground(SnapPreset requestedPreset)
    {
        var hwnd = windowBackend.GetForegroundWindow();
        if (hwnd == 0 ||
            !windowBackend.TryGetMonitorWorkArea(hwnd, out var workArea) ||
            !windowBackend.TryGetWindowBounds(hwnd, out var windowRect, out var extendedFrameRect))
        {
            return;
        }

        SnapPreset effectivePreset;
        lock (_gate)
        {
            RemoveClosedWindows();
            if (_snappedWindows.TryGetValue(hwnd, out var state))
            {
                effectivePreset = SnapZoneCalculator.NextInCycle(state.CurrentPreset, requestedPreset);
                _snappedWindows[hwnd] = state with { CurrentPreset = effectivePreset };
            }
            else
            {
                effectivePreset = requestedPreset;
                _snappedWindows[hwnd] = new SnapState(windowRect, effectivePreset);
            }
        }

        var targetVisual = SnapZoneCalculator.Calculate(workArea, effectivePreset);
        var compensated = SnapZoneCalculator.CompensateFrameMargins(targetVisual, windowRect, extendedFrameRect);
        windowBackend.MoveWindow(hwnd, compensated);
    }

    /// <summary>
    /// Moves the foreground window to the next or previous monitor's work area.
    /// </summary>
    public void MoveToMonitor(int direction)
    {
        var hwnd = windowBackend.GetForegroundWindow();
        if (hwnd == 0 ||
            !windowBackend.TryGetNextMonitorWorkArea(hwnd, direction, out var nextWorkArea) ||
            !windowBackend.TryGetWindowBounds(hwnd, out var windowRect, out var extendedFrameRect))
        {
            return;
        }

        SnapPreset preset;
        lock (_gate)
        {
            preset = _snappedWindows.TryGetValue(hwnd, out var state)
                ? state.CurrentPreset
                : SnapPreset.Center;
        }

        var targetVisual = SnapZoneCalculator.Calculate(nextWorkArea, preset);
        var compensated = SnapZoneCalculator.CompensateFrameMargins(targetVisual, windowRect, extendedFrameRect);
        windowBackend.MoveWindow(hwnd, compensated);
    }

    /// <summary>
    /// Builds the persistence key for a monitor configuration.
    /// </summary>
    /// <param name="monitorBounds">Full monitor bounds in pixels.</param>
    /// <param name="workArea">Work area in pixels.</param>
    /// <param name="dpi">Effective DPI.</param>
    public static MonitorLayoutKey CreateMonitorKey(SnapRect monitorBounds, SnapRect workArea, int dpi) =>
        new(
            $"{monitorBounds.Left},{monitorBounds.Top},{monitorBounds.Width},{monitorBounds.Height}",
            workArea.Width,
            workArea.Height,
            dpi);

    /// <inheritdoc />
    public object CreateSettingsContent()
    {
        if (localization is null || _zoneStore is null)
        {
            return new TextBlock { Text = "Custom zones are unavailable." };
        }

        return new SnapSettingsView(_zoneStore, windowBackend, localization).Create();
    }

    /// <summary>
    /// Cycles the foreground window through the custom zones of the monitor under the cursor.
    /// </summary>
    public void SnapToNextCustomZone()
    {
        if (_zoneStore is null)
        {
            return;
        }

        var hwnd = windowBackend.GetForegroundWindow();
        if (hwnd == 0 ||
            !windowBackend.TryGetMonitorAtCursor(out var monitorBounds, out var workArea, out var dpi) ||
            !windowBackend.TryGetWindowBounds(hwnd, out var windowRect, out var extendedFrameRect))
        {
            return;
        }

        var key = CreateMonitorKey(monitorBounds, workArea, dpi);
        var zones = _zoneStore.GetZones(key);
        if (zones.Count == 0)
        {
            return;
        }

        _customZoneIndex = CustomZoneCycler.Next(_customZoneIndex, zones.Count);
        var targetVisual = zones[_customZoneIndex].ToPixelRect(workArea);
        var compensated = SnapZoneCalculator.CompensateFrameMargins(targetVisual, windowRect, extendedFrameRect);
        windowBackend.MoveWindow(hwnd, compensated);
    }

    private string GetString(string key, string fallback)
    {
        if (localization is null)
        {
            return fallback;
        }

        if (!_stringsRegistered)
        {
            localization.RegisterProvider(
                new ReswStringResourceProvider(ModuleId, typeof(SnapModule).Assembly, "WindowsTools.Modules.Snap"));
            _stringsRegistered = true;
        }

        var value = localization.GetString(ModuleId, key);
        return string.Equals(value, key, StringComparison.Ordinal) ? fallback : value;
    }

    private void RemoveClosedWindows()
    {
        // Called under _gate. Window handles are reused by the system, so entries for closed
        // windows must not survive and be applied to an unrelated new window.
        foreach (var hwnd in _snappedWindows.Keys.ToArray())
        {
            if (!windowBackend.IsWindow(hwnd))
            {
                _snappedWindows.Remove(hwnd);
            }
        }
    }

    private void RegisterSnapHotkey(string actionId, HotkeyModifiers modifiers, int vk, Action callback)
    {
        var result = hotkeyService.Register(Id, actionId, new HotkeyGesture(modifiers, vk), callback);
        if (!result.Success)
        {
            LogHotkeyNotRegistered(logger, actionId, result.ErrorMessage);
        }
    }

    private void OnWinEvent(WinEventHookEvent args)
    {
        if (args.Hwnd == 0)
        {
            return;
        }

        if (args.EventType == _eventSystemMoveSizeStart)
        {
            _customZoneIndex = -1;
            SnapState? restored = null;
            lock (_gate)
            {
                if (_snappedWindows.Remove(args.Hwnd, out var state))
                {
                    restored = state;
                }
            }

            // Restore only the pre-snap size and keep the window under the cursor; moving it back to
            // its old position would make it jump away from the mouse at the start of the drag.
            if (restored is not null &&
                windowBackend.TryGetWindowBounds(args.Hwnd, out var current, out _) &&
                windowBackend.TryGetCursorPosition(out var cursorX, out _))
            {
                var target = SnapZoneCalculator.RestoreSizeUnderCursor(current, restored.OriginalBounds, cursorX);
                windowBackend.MoveWindow(args.Hwnd, target);
            }

            // Remember where the drag began: the shared border is derived from how far the edge moved.
            if (windowBackend.TryGetWindowBounds(args.Hwnd, out var dragStart, out _))
            {
                lock (_gate)
                {
                    _dragStartRects[args.Hwnd] = dragStart;
                }
            }
        }
        else if (args.EventType == _eventSystemMoveSizeEnd)
        {
            if (!TryEdgeSnap(args.Hwnd))
            {
                TryResizeAdjacent(args.Hwnd);
            }
        }
    }

    private bool TryEdgeSnap(nint hwnd)
    {
        if (!windowBackend.TryGetCursorPosition(out var x, out var y) ||
            !windowBackend.TryGetMonitorWorkArea(hwnd, out var workArea))
        {
            return false;
        }

        SnapPreset? edgePreset = null;
        if (x <= workArea.Left + _edgeThresholdPx)
        {
            edgePreset = SnapPreset.LeftHalf;
        }
        else if (x >= workArea.Right - _edgeThresholdPx)
        {
            edgePreset = SnapPreset.RightHalf;
        }
        else if (y <= workArea.Top + _edgeThresholdPx)
        {
            edgePreset = SnapPreset.Maximize;
        }

        if (edgePreset is { } preset &&
            windowBackend.TryGetWindowBounds(hwnd, out var windowRect, out var extendedFrameRect))
        {
            lock (_gate)
            {
                RemoveClosedWindows();
                _snappedWindows[hwnd] = new SnapState(windowRect, preset);
            }

            var targetVisual = SnapZoneCalculator.Calculate(workArea, preset);
            var compensated = SnapZoneCalculator.CompensateFrameMargins(targetVisual, windowRect, extendedFrameRect);
            windowBackend.MoveWindow(hwnd, compensated);
            return true;
        }

        return false;
    }

    private void TryResizeAdjacent(nint hwnd)
    {
        SnapRect start;
        lock (_gate)
        {
            if (!_dragStartRects.Remove(hwnd, out start))
            {
                return;
            }
        }

        if (!windowBackend.TryGetWindowBounds(hwnd, out var current, out _))
        {
            return;
        }

        foreach (var other in windowBackend.GetVisibleTopLevelWindows())
        {
            if (other == hwnd || !windowBackend.TryGetWindowBounds(other, out var otherRect, out _))
            {
                continue;
            }

            if (IsAdjacent(otherRect.Right, start.Left) && current.Left != start.Left)
            {
                var (left, right) = AdjacentResizeCalculator.ResizeHorizontalPair(otherRect, current, current.Left - start.Left);
                windowBackend.MoveWindow(other, left);
                windowBackend.MoveWindow(hwnd, right);
                return;
            }

            if (IsAdjacent(otherRect.Left, start.Right) && current.Right != start.Right)
            {
                var (left, right) = AdjacentResizeCalculator.ResizeHorizontalPair(current, otherRect, current.Right - start.Right);
                windowBackend.MoveWindow(hwnd, left);
                windowBackend.MoveWindow(other, right);
                return;
            }

            if (IsAdjacent(otherRect.Bottom, start.Top) && current.Top != start.Top)
            {
                var (top, bottom) = AdjacentResizeCalculator.ResizeVerticalPair(otherRect, current, current.Top - start.Top);
                windowBackend.MoveWindow(other, top);
                windowBackend.MoveWindow(hwnd, bottom);
                return;
            }

            if (IsAdjacent(otherRect.Top, start.Bottom) && current.Bottom != start.Bottom)
            {
                var (top, bottom) = AdjacentResizeCalculator.ResizeVerticalPair(current, otherRect, current.Bottom - start.Bottom);
                windowBackend.MoveWindow(hwnd, top);
                windowBackend.MoveWindow(other, bottom);
                return;
            }
        }
    }

    private static bool IsAdjacent(int edge, int otherEdge) => Math.Abs(edge - otherEdge) <= _edgeThresholdPx;

    [LoggerMessage(Level = LogLevel.Information, Message = "Snap module started.")]
    private static partial void LogStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Snap module stopped.")]
    private static partial void LogStopped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not register snap hotkey {ActionId}: {Error}")]
    private static partial void LogHotkeyNotRegistered(ILogger logger, string actionId, string? error);

    private sealed record SnapState(SnapRect OriginalBounds, SnapPreset CurrentPreset);
}
