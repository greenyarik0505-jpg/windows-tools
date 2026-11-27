using System.Diagnostics;
using System.Globalization;

namespace WindowsTools.Modules.Tools.ProcessManager;

/// <summary>
/// Lightweight snapshot of a running Windows process.
/// </summary>
public sealed record RunningProcessInfo(int ProcessId, string Name, long WorkingSetBytes, bool IsProtected);

/// <summary>
/// Result of a process termination or restart request.
/// </summary>
public sealed record ProcessActionResult(bool Succeeded, string? ErrorReason = null);

/// <summary>
/// Searches running processes and safely terminates or restarts non-critical processes.
/// </summary>
public sealed class ProcessManagerService
{
    private static readonly HashSet<string> _criticalProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "services", "lsass", "winlogon", "svchost"
    };

    /// <summary>
    /// Determines whether a process name is protected from termination.
    /// </summary>
    public static bool IsCriticalSystemProcess(string processName) =>
        !string.IsNullOrWhiteSpace(processName) && _criticalProcessNames.Contains(processName);

    /// <summary>
    /// Lists running processes optionally filtered by name or PID.
    /// </summary>
    public static IReadOnlyList<RunningProcessInfo> ListProcesses(string? filter = null)
    {
        var trimmed = filter?.Trim() ?? string.Empty;
        var results = new List<RunningProcessInfo>();

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var name = process.ProcessName;
                if (trimmed.Length > 0 &&
                    !name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) &&
                    !process.Id.ToString(CultureInfo.InvariantCulture).Contains(trimmed, StringComparison.Ordinal))
                {
                    continue;
                }

                results.Add(new RunningProcessInfo(
                    process.Id,
                    name,
                    process.WorkingSet64,
                    IsCriticalSystemProcess(name)));
            }
            catch (Exception)
            {
                // Ignore processes that exit mid-enumeration or deny metadata access.
            }
            finally
            {
                process.Dispose();
            }
        }

        return results.OrderBy(static p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// Terminates a process (and optionally its process tree) after checking critical process protection.
    /// </summary>
    public static ProcessActionResult KillProcess(int processId, bool entireProcessTree = false, bool confirmedTree = false)
    {
        if (entireProcessTree && !confirmedTree)
        {
            return new ProcessActionResult(false, "TreeTerminationRequiresConfirmation");
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            if (IsCriticalSystemProcess(process.ProcessName))
            {
                return new ProcessActionResult(false, "CriticalSystemProcessProtected");
            }

            process.Kill(entireProcessTree);
            return new ProcessActionResult(true);
        }
        catch (Exception ex)
        {
            return new ProcessActionResult(false, ex.Message);
        }
    }
}
