using System.Collections.Concurrent;
using System.Diagnostics;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Tools.PortManager;

/// <summary>
/// Default <see cref="IPortService"/> backed by extended IP helper tables with process ownership.
/// </summary>
public sealed class SystemPortService : IPortService
{
    private readonly INetworkPortInterop _networkPortInterop;

    /// <summary>
    /// Initializes a new instance of <see cref="SystemPortService"/>.
    /// </summary>
    public SystemPortService(INetworkPortInterop networkPortInterop)
    {
        ArgumentNullException.ThrowIfNull(networkPortInterop);
        _networkPortInterop = networkPortInterop;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PortEntry>> GetActivePortsAsync(CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<PortEntry>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            var endpoints = _networkPortInterop.QueryOwnedEndpoints();
            var processNames = new ConcurrentDictionary<int, string?>();

            var list = new List<PortEntry>(endpoints.Count);
            foreach (var endpoint in endpoints)
            {
                ct.ThrowIfCancellationRequested();
                var protocol = endpoint.IsTcp ? "TCP" : "UDP";
                var stateKey = endpoint.IsTcp && endpoint.TcpState is { } tcpState
                    ? PortStateKeys.ForTcp((int)tcpState)
                    : PortStateKeys.UdpListen;

                var pid = (int)endpoint.OwningProcessId;
                string? processName = null;
                if (pid > 0)
                {
                    processName = processNames.GetOrAdd(pid, static id =>
                    {
                        try
                        {
                            using var proc = Process.GetProcessById(id);
                            return proc.ProcessName;
                        }
                        catch (ArgumentException)
                        {
                            return null;
                        }
                        catch (InvalidOperationException)
                        {
                            return null;
                        }
                    });
                }

                var address = endpoint.LocalAddress.ToString();
                if (endpoint.LocalAddress.IsIPv4MappedToIPv6)
                {
                    address = endpoint.LocalAddress.MapToIPv4().ToString();
                }

                list.Add(new PortEntry(
                    protocol,
                    address,
                    endpoint.LocalPort,
                    stateKey,
                    pid > 0 ? pid : null,
                    processName));
            }

            return list
                .OrderBy(p => p.Port)
                .ThenBy(p => p.Protocol, StringComparer.Ordinal)
                .ThenBy(p => p.LocalAddress, StringComparer.Ordinal)
                .ToList();
        }, ct);
    }
}
