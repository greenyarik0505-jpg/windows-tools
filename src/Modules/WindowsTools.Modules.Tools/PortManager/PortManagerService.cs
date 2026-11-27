using System.Globalization;
using System.Net.NetworkInformation;

namespace WindowsTools.Modules.Tools.PortManager;

/// <summary>
/// Transport protocol for a listening port entry.
/// </summary>
public enum PortProtocol
{
    /// <summary>TCP listener.</summary>
    Tcp = 0,

    /// <summary>UDP listener.</summary>
    Udp = 1
}

/// <summary>
/// Represents a listening network port and optional owning process metadata.
/// </summary>
public sealed record ListeningPortInfo(
    PortProtocol Protocol,
    string LocalAddress,
    int Port,
    int? ProcessId,
    string ProcessName);

/// <summary>
/// Queries and filters active listening TCP and UDP ports.
/// </summary>
public sealed class PortManagerService
{
    /// <summary>
    /// Lists listening TCP and UDP endpoints, optionally filtered by port number or process name.
    /// </summary>
    public static IReadOnlyList<ListeningPortInfo> GetListeningPorts(string? filter = null)
    {
        var properties = IPGlobalProperties.GetIPGlobalProperties();
        var entries = new List<ListeningPortInfo>();

        foreach (var ep in properties.GetActiveTcpListeners())
        {
            entries.Add(new ListeningPortInfo(PortProtocol.Tcp, ep.Address.ToString(), ep.Port, null, string.Empty));
        }

        foreach (var ep in properties.GetActiveUdpListeners())
        {
            entries.Add(new ListeningPortInfo(PortProtocol.Udp, ep.Address.ToString(), ep.Port, null, string.Empty));
        }

        return FilterPorts(entries, filter);
    }

    /// <summary>
    /// Filters port entries by port number, address, or owning process name.
    /// </summary>
    public static IReadOnlyList<ListeningPortInfo> FilterPorts(
        IEnumerable<ListeningPortInfo> entries,
        string? filter)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var trimmed = filter?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return entries.OrderBy(static e => e.Port).ToList();
        }

        return entries
            .Where(e =>
                e.Port.ToString(CultureInfo.InvariantCulture).Contains(trimmed, StringComparison.Ordinal) ||
                e.ProcessName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                e.LocalAddress.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            .OrderBy(static e => e.Port)
            .ToList();
    }
}
