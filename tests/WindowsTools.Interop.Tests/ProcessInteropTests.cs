using System.Diagnostics;
using Xunit;

namespace WindowsTools.Interop.Tests;

/// <summary>
/// Verifies parent-process and creation-time lookups on <see cref="ProcessInterop"/>.
/// </summary>
public sealed class ProcessInteropTests
{
    /// <summary>Ensures the test host's recorded parent is a real process that started before it.</summary>
    [Fact]
    public void ParentOfCurrentProcessIsRunningAndOlder()
    {
        var currentId = Environment.ProcessId;

        Assert.True(ProcessInterop.TryGetParentProcessId(currentId, out var parentId));
        Assert.True(parentId > 0);
        Assert.NotEqual(currentId, parentId);

        using var parent = Process.GetProcessById(parentId);
        Assert.False(parent.HasExited);

        Assert.True(ProcessInterop.TryGetProcessCreationTime(currentId, out var childCreated));
        Assert.True(ProcessInterop.TryGetProcessCreationTime(parentId, out var parentCreated));
        Assert.True(parentCreated <= childCreated);
    }

    /// <summary>Ensures unknown process identifiers fail without throwing.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void InvalidProcessIdReturnsFalse(int processId)
    {
        Assert.False(ProcessInterop.TryGetParentProcessId(processId, out var parentId));
        Assert.Equal(0, parentId);
        Assert.False(ProcessInterop.TryGetProcessCreationTime(processId, out var created));
        Assert.Equal(DateTime.MinValue, created);
    }

    /// <summary>Ensures the creation time of the current process matches the managed process API.</summary>
    [Fact]
    public void CreationTimeOfCurrentProcessMatchesProcessStartTime()
    {
        Assert.True(ProcessInterop.TryGetProcessCreationTime(Environment.ProcessId, out var created));

        using var current = Process.GetCurrentProcess();
        Assert.Equal(current.StartTime.ToUniversalTime(), created);
    }
}
