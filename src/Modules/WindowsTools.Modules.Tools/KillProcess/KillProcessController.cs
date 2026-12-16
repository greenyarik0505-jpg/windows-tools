using System.Globalization;

namespace WindowsTools.Modules.Tools.KillProcess;

/// <summary>
/// Coordinates process search, critical-process protection, and termination actions.
/// </summary>
public sealed class KillProcessController
{
    private static readonly HashSet<string> _criticalProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle",
        "System",
        "Registry",
        "Memory Compression",
        "smss",
        "csrss",
        "wininit",
        "services",
        "lsass",
        "winlogon",
        "svchost",
        "dwm",
        "fontdrvhost",
        "sihost"
    };

    private readonly IProcessService _processService;

    /// <summary>
    /// Initializes a new instance of <see cref="KillProcessController"/>.
    /// </summary>
    public KillProcessController(IProcessService processService)
    {
        ArgumentNullException.ThrowIfNull(processService);
        _processService = processService;
    }

    /// <summary>
    /// Determines whether a process is protected from termination.
    /// </summary>
    public static bool IsProtectedProcess(int processId, string processName)
    {
        if (processId <= 4 || processId == Environment.ProcessId)
        {
            return true;
        }

        return _criticalProcessNames.Contains(processName);
    }

    /// <summary>
    /// Searches running processes by name, window title, or PID.
    /// </summary>
    public async Task<IReadOnlyList<ProcessEntry>> SearchAsync(string? query, CancellationToken ct = default)
    {
        var all = await _processService.GetProcessesAsync(ct).ConfigureAwait(false);
        return Filter(all, query);
    }

    /// <summary>
    /// Filters an existing list of processes by name, window title, or PID.
    /// </summary>
    public static IReadOnlyList<ProcessEntry> Filter(IReadOnlyList<ProcessEntry> processes, string? query)
    {
        ArgumentNullException.ThrowIfNull(processes);

        if (string.IsNullOrWhiteSpace(query))
        {
            return processes;
        }

        var trimmed = query.Trim();
        return processes
            .Where(p =>
                p.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                (p.MainWindowTitle?.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ?? false) ||
                p.Id.ToString(CultureInfo.InvariantCulture).Contains(trimmed, StringComparison.Ordinal))
            .ToList();
    }

    /// <summary>
    /// Forcefully terminates the specified process if it is not protected.
    /// </summary>
    public Task<ProcessActionResult> KillAsync(ProcessEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.IsProtected || IsProtectedProcess(entry.Id, entry.Name))
        {
            return Task.FromResult(new ProcessActionResult(false, "Protected system process cannot be terminated."));
        }

        return _processService.KillAsync(entry.Id, ct);
    }

    /// <summary>
    /// Forcefully terminates the specified process and its child tree if it is not protected.
    /// </summary>
    public Task<ProcessActionResult> KillTreeAsync(ProcessEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.IsProtected || IsProtectedProcess(entry.Id, entry.Name))
        {
            return Task.FromResult(new ProcessActionResult(false, "Protected system process cannot be terminated."));
        }

        return _processService.KillTreeAsync(entry.Id, ct);
    }

    /// <summary>
    /// Forcefully terminates and restarts the specified process if it is not protected.
    /// </summary>
    public Task<ProcessActionResult> RestartAsync(ProcessEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.IsProtected || IsProtectedProcess(entry.Id, entry.Name))
        {
            return Task.FromResult(new ProcessActionResult(false, "Protected system process cannot be restarted."));
        }

        return _processService.RestartAsync(entry.Id, ct);
    }
}
