using Xunit;

namespace WindowsTools.Interop.Tests;

/// <summary>
/// Tests ownership and invalid-handle behavior of <see cref="SafeKernelHandle"/>.
/// </summary>
public sealed class SafeKernelHandleTests
{
    /// <summary>Checks that disposal releases an owned handle once, even when called repeatedly.</summary>
    [Fact]
    public void DisposeClosesOwnedHandleExactlyOnce()
    {
        var releaseCount = 0;
        using var handle = SafeKernelHandle.CreateForTesting(new IntPtr(42), _ =>
        {
            releaseCount++;
            return true;
        });

        handle.Dispose();
        handle.Dispose();

        Assert.Equal(1, releaseCount);
        Assert.True(handle.IsClosed);
    }

    /// <summary>Checks that invalid Win32 handle values cannot be wrapped as owned handles.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void FromOwnedHandleRejectsInvalidValues(int value)
    {
        Assert.Throws<ArgumentException>(() => SafeKernelHandle.FromOwnedHandle(new IntPtr(value)));
    }

    /// <summary>Checks that disposing an owned kernel handle actually closes it via CloseHandle.</summary>
    [Fact]
    public void FromOwnedHandleClosesDuplicatedProcessHandleViaWin32()
    {
        var rawHandle = SafeKernelHandle.DuplicateCurrentProcessHandleForTesting();
        using var owned = SafeKernelHandle.FromOwnedHandle(rawHandle);

        // Kept open for the whole test so the freed value cannot be handed back to another
        // duplicate of this process and make the closed handle look alive.
        var reference = SafeKernelHandle.DuplicateCurrentProcessHandleForTesting();
        try
        {
            Assert.True(SafeKernelHandle.RefersToSameObjectForTesting(rawHandle, reference));

            owned.Dispose();

            Assert.True(owned.IsClosed);
            Assert.False(SafeKernelHandle.RefersToSameObjectForTesting(rawHandle, reference));
        }
        finally
        {
            SafeKernelHandle.CloseRawHandleForTesting(reference);
        }
    }
}
