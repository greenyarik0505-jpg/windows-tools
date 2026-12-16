using System.Net.NetworkInformation;

namespace WindowsTools.Modules.Tools.PortManager;

/// <summary>
/// Default <see cref="IPortService"/> backed by <see cref="IPGlobalProperties"/>.
/// </summary>
public sealed class SystemPortService : IPortService
{
    /// <inheritdoc />
    public Task<IReadOnlyList<PortEntry>> GetActivePortsAsync(CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<PortEntry>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            var props = IPGlobalProperties.GetIPGlobalProperties();
            var list = new List<PortEntry>();

            foreach (var ep in props.GetActiveTcpListeners())
            {
                list.Add(new PortEntry("TCP", ep.Address.ToString(), ep.Port, "Listen", null, null));
            }

            foreach (var conn in props.GetActiveTcpConnections())
            {
                list.Add(new PortEntry("TCP", conn.LocalEndPoint.Address.ToString(), conn.LocalEndPoint.Port, conn.State.ToString(), null, null));
            }

            foreach (var ep in props.GetActiveUdpListeners())
            {
                list.Add(new PortEntry("UDP", ep.Address.ToString(), ep.Port, "Listen", null, null));
            }

            return list
                .OrderBy(p => p.Port)
                .ThenBy(p => p.Protocol, StringComparer.Ordinal)
                .ToList();
        }, ct);
    }
}
