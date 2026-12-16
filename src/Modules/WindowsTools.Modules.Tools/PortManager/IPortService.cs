namespace WindowsTools.Modules.Tools.PortManager;

/// <summary>
/// Represents an active listening or connected network port.
/// </summary>
public sealed record PortEntry(
    string Protocol,
    string LocalAddress,
    int Port,
    string StateResourceKey,
    int? ProcessId,
    string? ProcessName);

/// <summary>
/// Abstracts querying active network ports.
/// </summary>
public interface IPortService
{
    /// <summary>
    /// Returns a snapshot of active TCP and UDP ports.
    /// </summary>
    Task<IReadOnlyList<PortEntry>> GetActivePortsAsync(CancellationToken ct = default);
}
