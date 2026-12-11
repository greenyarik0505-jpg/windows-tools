using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace WindowsTools.Interop;

/// <summary>
/// Owns a Win32 kernel-object handle and releases it with <c>CloseHandle</c>.
/// </summary>
public sealed class SafeKernelHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly Func<IntPtr, bool> _release;

    private SafeKernelHandle(IntPtr handle, Func<IntPtr, bool> release)
        : base(ownsHandle: true)
    {
        SetHandle(handle);
        _release = release;
    }

    /// <summary>
    /// Takes ownership of a valid kernel-object handle.
    /// </summary>
    /// <param name="handle">A handle returned by an API that specifies <c>CloseHandle</c> as its release function.</param>
    /// <returns>An owning safe handle.</returns>
    /// <exception cref="ArgumentException">The handle is null or invalid.</exception>
    public static SafeKernelHandle FromOwnedHandle(IntPtr handle)
    {
        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
        {
            throw new ArgumentException("The native handle must be valid.", nameof(handle));
        }

        return new SafeKernelHandle(handle, CloseNativeHandle);
    }

    internal static SafeKernelHandle CreateForTesting(IntPtr handle, Func<IntPtr, bool> release) => new(handle, release);

    internal static unsafe IntPtr DuplicateCurrentProcessHandleForTesting()
    {
        var process = PInvoke.GetCurrentProcess();
        HANDLE duplicated;
        if (PInvoke.DuplicateHandle(
                process,
                process,
                process,
                &duplicated,
                0,
                false,
                DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS) == 0)
        {
            throw new InvalidOperationException("Failed to duplicate current process handle for test.");
        }

        return (IntPtr)duplicated.Value;
    }

    // Closing a stale raw value is unsafe in a test run: another thread may already have been given the
    // same value for a different object. Comparing kernel objects never touches someone else's handle.
    internal static bool RefersToSameObjectForTesting(IntPtr handle, IntPtr reference) =>
        PInvoke.CompareObjectHandles(new HANDLE(handle), new HANDLE(reference)) != 0;

    internal static void CloseRawHandleForTesting(IntPtr handle) => PInvoke.CloseHandle(new HANDLE(handle));

    /// <inheritdoc />
    protected override bool ReleaseHandle() => _release(handle);

    private static bool CloseNativeHandle(IntPtr handle) => PInvoke.CloseHandle(new HANDLE(handle)) != 0;
}
