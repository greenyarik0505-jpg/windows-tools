using WindowsTools.Modules.Switcher;
using Xunit;

namespace WindowsTools.Switcher.Tests;

/// <summary>
/// Tests for <see cref="RecentlyClosedService"/>, covering the circular buffer and restore logic.
/// </summary>
public sealed class RecentlyClosedServiceTests
{
    /// <summary>
    /// Verifies that adding windows stores them newest-first.
    /// </summary>
    [Fact]
    public void GetRecentReturnsWindowsNewestFirst()
    {
        var service = new RecentlyClosedService();

        service.Add((nint)1, "Window1", "proc1", 1u);
        service.Add((nint)2, "Window2", "proc2", 2u);
        service.Add((nint)3, "Window3", "proc3", 3u);

        var recent = service.GetRecent();

        Assert.Equal(3, recent.Count);
        Assert.Equal(3u, recent[0].ProcessId);
        Assert.Equal(2u, recent[1].ProcessId);
        Assert.Equal(1u, recent[2].ProcessId);
    }

    /// <summary>
    /// Verifies that the buffer is limited to MaxEntries (5 by default).
    /// </summary>
    [Fact]
    public void BufferLimitedToMaxEntries()
    {
        var service = new RecentlyClosedService(maxEntries: 3);

        service.Add((nint)1, "W1", "p1", 1u);
        service.Add((nint)2, "W2", "p2", 2u);
        service.Add((nint)3, "W3", "p3", 3u);
        service.Add((nint)4, "W4", "p4", 4u);

        var recent = service.GetRecent();

        Assert.Equal(3, recent.Count);
        Assert.Equal(4u, recent[0].ProcessId);
        Assert.Equal(3u, recent[1].ProcessId);
        Assert.Equal(2u, recent[2].ProcessId);
    }

    /// <summary>
    /// Verifies that GetRecent returns empty when nothing has been added.
    /// </summary>
    [Fact]
    public void GetRecentEmptyWhenNoWindowsAdded()
    {
        var service = new RecentlyClosedService();

        var recent = service.GetRecent();

        Assert.Empty(recent);
    }

    /// <summary>
    /// Verifies that CanRestore returns false for out-of-range index.
    /// </summary>
    [Fact]
    public void CanRestoreReturnsFalseForOutOfRangeIndex()
    {
        var service = new RecentlyClosedService();

        Assert.False(service.CanRestore(-1));
        Assert.False(service.CanRestore(0));
        Assert.False(service.CanRestore(5));
    }

    /// <summary>
    /// Verifies that GetHwnd returns zero for out-of-range index.
    /// </summary>
    [Fact]
    public void GetHwndReturnsZeroForOutOfRangeIndex()
    {
        var service = new RecentlyClosedService();

        Assert.Equal((nint)0, service.GetHwnd(-1));
        Assert.Equal((nint)0, service.GetHwnd(0));
    }

    /// <summary>
    /// Verifies that GetHwnd returns the correct handle for a valid index.
    /// </summary>
    [Fact]
    public void GetHwndReturnsCorrectHandle()
    {
        var service = new RecentlyClosedService();

        service.Add((nint)100, "W1", "p1", 1u);
        service.Add((nint)200, "W2", "p2", 2u);

        Assert.Equal((nint)200, service.GetHwnd(0));
        Assert.Equal((nint)100, service.GetHwnd(1));
    }
}
