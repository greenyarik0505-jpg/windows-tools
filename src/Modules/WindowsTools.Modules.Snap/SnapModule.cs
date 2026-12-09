using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WindowsTools.Core.Hooks;
using WindowsTools.Core.Hotkeys;
using WindowsTools.Core.Modules;

namespace WindowsTools.Modules.Snap;

/// <summary>
/// Abstraction over Win32 window queries and placement for <see cref="SnapModule"/>.
/// </summary>
public interface ISnapWindowBackend
{
    nint GetForegroundWindow();
    bool TryGetWindowBounds(nint hwnd, out SnapRect windowRect, out SnapRect extendedFrameRect);
    bool TryGetMonitorWorkArea(nint hwnd, out SnapRect workArea);
    bool TryGetNextMonitorWorkArea(nint hwnd, int direction, out SnapRect workArea);
    void MoveWindow(nint hwnd, SnapRect targetRect);
    bool TryGetCursorPosition(out int x, out int y);
}

/// <summary>
/// Window snapping module supporting hotkey presets, cycling, multi-monitor moves,
/// edge snapping, and size restoration on drag.
/// </summary>
public sealed class SnapModule(
    IHotkeyService hotkeyService,
    IHookService hookService,
    ISnapWindowBackend windowBackend,
    ILogger<SnapModule> logger) : IModule
{
    private const uint EventSystemMoveSizeStart = 0x000A;
    private const uint EventSystemMoveSizeEnd = 0x000B;
    private const int EdgeThresholdPx = 12;

    private readonly Dictionary<nint, SnapState> _snappedWindows = [];
    private readonly Lock _gate = new();
    private IDisposable? _winEventSubscription;

    /// <inheritdoc />
    public string Id => "snap";

    /// <inheritdoc />
    public ModuleMetadata Metadata { get; } = new(
        Id: "snap",
        DisplayName: "Window Snap",
        Description: "Snap windows to halves, thirds, quarters, center, or across monitors.");

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken ct)
    {
        RegisterSnapHotkey("snap-left", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x25, () => SnapForeground(SnapPreset.LeftHalf));
        RegisterSnapHotkey("snap-right", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x27, () => SnapForeground(SnapPreset.RightHalf));
        RegisterSnapHotkey("snap-top", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x26, () => SnapForeground(SnapPreset.TopHalf));
        RegisterSnapHotkey("snap-bottom", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x28, () => SnapForeground(SnapPreset.BottomHalf));
        RegisterSnapHotkey("snap-center", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x43, () => SnapForeground(SnapPreset.Center));
        RegisterSnapHotkey("snap-max", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x46, () => SnapForeground(SnapPreset.Maximize));
        RegisterSnapHotkey("snap-next-monitor", HotkeyModifiers.Win | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x27, () => MoveToMonitor(1));
        RegisterSnapHotkey("snap-prev-monitor", HotkeyModifiers.Win | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x25, () => MoveToMonitor(-1));

        _winEventSubscription = hookService.SubscribeWinEvent(OnWinEvent);
        logger.LogInformation("Snap module started.");
        return Task.CompletedTask;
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
        }

        logger.LogInformation("Snap module stopped.");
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

    private void RegisterSnapHotkey(string actionId, HotkeyModifiers modifiers, int vk, Action callback)
    {
        var result = hotkeyService.Register(Id, actionId, new HotkeyGesture(modifiers, vk), callback);
        if (!result.Success)
        {
            logger.LogWarning("Could not register snap hotkey {ActionId}: {Error}", actionId, result.ErrorMessage);
        }
    }

    private void OnWinEvent(WinEventHookEventArgs args)
    {
        if (args.Hwnd == 0)
        {
            return;
        }

        if (args.EventType == EventSystemMoveSizeStart)
        {
            SnapState? restored = null;
            lock (_gate)
            {
                if (_snappedWindows.Remove(args.Hwnd, out var state))
                {
                    restored = state;
                }
            }

            if (restored is not null)
            {
                windowBackend.MoveWindow(args.Hwnd, restored.OriginalBounds);
            }
        }
        else if (args.EventType == EventSystemMoveSizeEnd)
        {
            TryEdgeSnap(args.Hwnd);
        }
    }

    private void TryEdgeSnap(nint hwnd)
    {
        if (!windowBackend.TryGetCursorPosition(out var x, out var y) ||
            !windowBackend.TryGetMonitorWorkArea(hwnd, out var workArea))
        {
            return;
        }

        SnapPreset? edgePreset = null;
        if (x <= workArea.Left + EdgeThresholdPx)
        {
            edgePreset = SnapPreset.LeftHalf;
        }
        else if (x >= workArea.Right - EdgeThresholdPx)
        {
            edgePreset = SnapPreset.RightHalf;
        }
        else if (y <= workArea.Top + EdgeThresholdPx)
        {
            edgePreset = SnapPreset.Maximize;
        }

        if (edgePreset is { } preset &&
            windowBackend.TryGetWindowBounds(hwnd, out var windowRect, out var extendedFrameRect))
        {
            lock (_gate)
            {
                _snappedWindows[hwnd] = new SnapState(windowRect, preset);
            }

            var targetVisual = SnapZoneCalculator.Calculate(workArea, preset);
            var compensated = SnapZoneCalculator.CompensateFrameMargins(targetVisual, windowRect, extendedFrameRect);
            windowBackend.MoveWindow(hwnd, compensated);
        }
    }

    private sealed record SnapState(SnapRect OriginalBounds, SnapPreset CurrentPreset);
}
