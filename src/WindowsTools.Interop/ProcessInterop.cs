using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.System.Diagnostics.ToolHelp;
using Windows.Win32.System.Threading;

namespace WindowsTools.Interop;

/// <summary>
/// Provides managed wrappers around generated Win32 APIs.
/// </summary>
public static class ProcessInterop
{
    private static readonly IntPtr _invalidHandleValue = new(-1);

    /// <summary>
    /// Gets the process identifier of the calling process.
    /// </summary>
    public static uint GetCurrentProcessId() => PInvoke.GetCurrentProcessId();

    /// <summary>
    /// Looks up the parent process identifier recorded for a process using a Toolhelp32 process snapshot.
    /// </summary>
    /// <remarks>
    /// Windows records the parent PID at creation time and never updates it. The parent may have exited
    /// and its PID may have been reused by an unrelated process. Callers that act on the parent should
    /// compare creation times with <see cref="TryGetProcessCreationTime"/> and reject a "parent" that
    /// started after the child.
    /// </remarks>
    /// <param name="processId">The process whose parent should be found.</param>
    /// <param name="parentProcessId">The recorded parent PID, or 0 when the lookup fails.</param>
    /// <returns><see langword="true"/> when the process was found in the snapshot.</returns>
    public static bool TryGetParentProcessId(int processId, out int parentProcessId)
    {
        parentProcessId = 0;
        if (processId < 0)
        {
            return false;
        }

        // CreateToolhelp32Snapshot signals failure with INVALID_HANDLE_VALUE (-1), not null.
        IntPtr rawSnapshot = PInvoke.CreateToolhelp32Snapshot(CREATE_TOOLHELP_SNAPSHOT_FLAGS.TH32CS_SNAPPROCESS, 0);
        if (rawSnapshot == IntPtr.Zero || rawSnapshot == _invalidHandleValue)
        {
            return false;
        }

        using var snapshot = SafeKernelHandle.FromOwnedHandle(rawSnapshot);
        var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
        if (!PInvoke.Process32FirstW(snapshot, ref entry))
        {
            return false;
        }

        do
        {
            if (entry.th32ProcessID == (uint)processId)
            {
                parentProcessId = (int)entry.th32ParentProcessID;
                return true;
            }
        }
        while (PInvoke.Process32NextW(snapshot, ref entry));

        return false;
    }

    /// <summary>
    /// Gets the creation time of a running process.
    /// </summary>
    /// <remarks>
    /// Opens the process with <c>PROCESS_QUERY_LIMITED_INFORMATION</c>, which works for most processes
    /// without elevation. Protected or higher-integrity processes may still refuse access.
    /// </remarks>
    /// <param name="processId">The process to query.</param>
    /// <param name="creationTimeUtc">The creation time in UTC, or <see cref="DateTime.MinValue"/> on failure.</param>
    /// <returns><see langword="true"/> when the creation time was read.</returns>
    public static bool TryGetProcessCreationTime(int processId, out DateTime creationTimeUtc)
    {
        creationTimeUtc = DateTime.MinValue;
        if (processId <= 0)
        {
            return false;
        }

        IntPtr rawProcess = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)processId);
        if (rawProcess == IntPtr.Zero)
        {
            return false;
        }

        using var process = SafeKernelHandle.FromOwnedHandle(rawProcess);
        if (!PInvoke.GetProcessTimes(process, out var creation, out _, out _, out _))
        {
            return false;
        }

        var fileTime = ((long)(uint)creation.dwHighDateTime << 32) | (uint)creation.dwLowDateTime;
        creationTimeUtc = DateTime.FromFileTimeUtc(fileTime);
        return true;
    }
}
