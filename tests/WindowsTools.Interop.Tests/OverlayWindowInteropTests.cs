using Xunit;

namespace WindowsTools.Interop.Tests;

/// <summary>
/// Verifies topmost configuration and safe zero-handle guards on <see cref="OverlayWindowInterop"/>.
/// </summary>
public sealed class OverlayWindowInteropTests
{
    /// <summary>Ensures zero-handle calls return safe defaults without throwing.</summary>
    [Fact]
    public void ZeroHandleGuardsAreSafe()
    {
        Assert.False(OverlayWindowInterop.ConfigureNoActivateToolOverlay(0));
        Assert.False(OverlayWindowInterop.SetTopMostBoundsNoActivate(0, 0, 0, 100, 40));
        Assert.False(OverlayWindowInterop.SetRoundedRegion(0, 100, 40, 20));
        Assert.False(OverlayWindowInterop.SetRoundedRegion(1, 0, 40, 20));
        Assert.False(OverlayWindowInterop.ClearRoundedRegion(0));
        Assert.False(OverlayWindowInterop.IsTopMost(0));
        OverlayWindowInterop.RemoveTopMostGuard(0);
    }

    /// <summary>
    /// Ensures QUNS_BUSY (Focus Assist / toast suppression) does not hide the overlay,
    /// while D3D exclusive fullscreen and presentation mode do.
    /// </summary>
    [Fact]
    public void ShouldHideForNotificationStateIgnoresBusyAndHonorsFullscreenStates()
    {
        Assert.False(OverlayWindowInterop.ShouldHideForNotificationState(1)); // QUNS_NOT_PRESENT
        Assert.False(OverlayWindowInterop.ShouldHideForNotificationState(2)); // QUNS_BUSY
        Assert.True(OverlayWindowInterop.ShouldHideForNotificationState(3));  // QUNS_RUNNING_D3D_FULL_SCREEN
        Assert.True(OverlayWindowInterop.ShouldHideForNotificationState(4));  // QUNS_PRESENTATION_MODE
        Assert.False(OverlayWindowInterop.ShouldHideForNotificationState(5)); // QUNS_ACCEPTS_NOTIFICATIONS
    }

    /// <summary>Ensures configuring a Win32 overlay window applies and preserves WS_EX_TOPMOST.</summary>
    [Fact]
    public void ConfigureAndRepositionKeepTopMostExtendedStyle()
    {
        var hwnd = OverlayWindowInterop.CreateTestOverlayWindow();
        if (hwnd == 0)
        {
            return;
        }

        try
        {
            Assert.True(OverlayWindowInterop.ConfigureNoActivateToolOverlay(hwnd));
            Assert.True(OverlayWindowInterop.IsTopMost(hwnd));

            Assert.True(OverlayWindowInterop.SetTopMostBoundsNoActivate(hwnd, 10, 10, 220, 38));
            Assert.True(OverlayWindowInterop.SetRoundedRegion(hwnd, 220, 38, 19));
            Assert.True(OverlayWindowInterop.ClearRoundedRegion(hwnd));
            Assert.True(OverlayWindowInterop.IsTopMost(hwnd));

            // Guard must block attempts (e.g. from OverlappedPresenter) to demote the overlay out of topmost.
            _ = OverlayWindowInterop.TryDemoteWindowForTesting(hwnd);
            Assert.True(OverlayWindowInterop.IsTopMost(hwnd));

            // Removing the guard restores normal Win32 Z-order behavior cleanly on module shutdown.
            OverlayWindowInterop.RemoveTopMostGuard(hwnd);
            _ = OverlayWindowInterop.TryDemoteWindowForTesting(hwnd);
            Assert.False(OverlayWindowInterop.IsTopMost(hwnd));
        }
        finally
        {
            OverlayWindowInterop.RemoveTopMostGuard(hwnd);
            OverlayWindowInterop.DestroyTestWindow(hwnd);
        }
    }
}
