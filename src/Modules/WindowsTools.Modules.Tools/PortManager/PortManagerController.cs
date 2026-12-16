using System.Globalization;

namespace WindowsTools.Modules.Tools.PortManager;

/// <summary>
/// Coordinates querying and filtering active network ports.
/// </summary>
public sealed class PortManagerController
{
    private readonly IPortService _portService;

    /// <summary>
    /// Initializes a new instance of <see cref="PortManagerController"/>.
    /// </summary>
    public PortManagerController(IPortService portService)
    {
        ArgumentNullException.ThrowIfNull(portService);
        _portService = portService;
    }

    /// <summary>
    /// Queries active ports and filters by port number, protocol, address, or process name.
    /// </summary>
    public async Task<IReadOnlyList<PortEntry>> SearchAsync(string? query, CancellationToken ct = default)
    {
        var all = await _portService.GetActivePortsAsync(ct).ConfigureAwait(false);
        return Filter(all, query);
    }

    /// <summary>
    /// Filters an existing list of port entries.
    /// </summary>
    public static IReadOnlyList<PortEntry> Filter(IReadOnlyList<PortEntry> ports, string? query)
    {
        ArgumentNullException.ThrowIfNull(ports);

        if (string.IsNullOrWhiteSpace(query))
        {
            return ports;
        }

        var trimmed = query.Trim();
        return ports
            .Where(p =>
                p.Port.ToString(CultureInfo.InvariantCulture).Contains(trimmed, StringComparison.Ordinal) ||
                p.Protocol.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                p.LocalAddress.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                (p.ProcessName?.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ?? false))
            .ToList();
    }
}
