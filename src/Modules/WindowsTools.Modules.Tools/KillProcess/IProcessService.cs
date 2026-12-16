namespace WindowsTools.Modules.Tools.KillProcess;

/// <summary>
/// Represents a running process visible to the Kill Process utility.
/// </summary>
public sealed record ProcessEntry(
    int Id,
    string Name,
    string? MainWindowTitle,
    string? ExecutablePath,
    bool IsProtected);

/// <summary>
/// Result of a process termination or restart operation.
/// </summary>
public sealed record ProcessActionResult(bool Success, string? ErrorMessage = null);

/// <summary>
/// Abstracts process enumeration and lifecycle operations for testability.
/// </summary>
public interface IProcessService
{
    /// <summary>
    /// Returns a snapshot of currently running processes.
    /// </summary>
    Task<IReadOnlyList<ProcessEntry>> GetProcessesAsync(CancellationToken ct = default);

    /// <summary>
    /// Forcefully terminates a single process.
    /// </summary>
    Task<ProcessActionResult> KillAsync(int processId, CancellationToken ct = default);

    /// <summary>
    /// Forcefully terminates a process and its entire child process tree.
    /// </summary>
    Task<ProcessActionResult> KillTreeAsync(int processId, CancellationToken ct = default);

    /// <summary>
    /// Forcefully terminates a process and starts a new instance from its executable path.
    /// </summary>
    Task<ProcessActionResult> RestartAsync(int processId, CancellationToken ct = default);
}
