using Xunit;

namespace WindowsTools.Interop.Tests;

/// <summary>
/// Verifies defensive handle guards on <see cref="WindowPlacementInterop"/>.
/// </summary>
public sealed class WindowPlacementInteropTests
{
    /// <summary>Ensures zero-handle calls fail safely without throwing.</summary>
    [Fact]
    public void ZeroHandleGuardsDoNotThrow()
    {
        Assert.False(WindowPlacementInterop.BringToForeground(0));
        Assert.False(WindowPlacementInterop.RestoreAndActivate(0));
        Assert.Equal(96u, WindowPlacementInterop.GetWindowDpi(0));
        Assert.False(WindowPlacementInterop.SetRoundedCorners(0));
        WindowPlacementInterop.ConfigureToolWindow(0);
    }
}
