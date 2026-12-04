using Xunit;

namespace WindowsTools.Interop.Tests;

/// <summary>
/// Verifies that keep-awake execution state is owned by one dedicated thread.
/// </summary>
public sealed class PowerExecutionInteropTests
{
    /// <summary>Enable and disable from different threads, as the UI and timer callbacks do, and the owner thread ends.</summary>
    [Fact]
    public async Task PreventAndRestoreFromDifferentThreadsUseOneOwnerThread()
    {
        using var interop = new PowerExecutionInterop();

        Assert.True(await Task.Run(() => interop.PreventSleep(keepDisplayOn: false)));
        Assert.True(interop.IsOwnerThreadRunning);

        Assert.True(await Task.Run(() => interop.PreventSleep(keepDisplayOn: true)));
        Assert.True(await Task.Run(interop.RestoreDefault));
        Assert.False(interop.IsOwnerThreadRunning);
    }

    /// <summary>Restoring when nothing is active and disposing twice are safe.</summary>
    [Fact]
    public void RestoreWithoutPreventAndDoubleDisposeAreSafe()
    {
        var interop = new PowerExecutionInterop();

        Assert.True(interop.RestoreDefault());
        Assert.False(interop.IsOwnerThreadRunning);

        interop.Dispose();
        interop.Dispose();
    }
}
