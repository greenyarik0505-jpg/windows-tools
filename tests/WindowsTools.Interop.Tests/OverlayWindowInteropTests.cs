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
        Assert.False(OverlayWindowInterop.IsTopMost(0));
        OverlayWindowInterop.RemoveTopMostGuard(0);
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
