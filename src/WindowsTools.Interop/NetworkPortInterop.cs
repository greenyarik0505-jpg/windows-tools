using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Networking.WinSock;
using Windows.Win32.NetworkManagement.IpHelper;

namespace WindowsTools.Interop;

/// <summary>
/// A single TCP or UDP endpoint row returned from the extended IP helper tables.
/// </summary>
public readonly record struct OwnedPortEndpoint(
    bool IsTcp,
    IPAddress LocalAddress,
    ushort LocalPort,
    int? TcpState,
    uint OwningProcessId);

/// <summary>
/// Queries process-owned TCP and UDP endpoints via <c>GetExtendedTcpTable</c> and <c>GetExtendedUdpTable</c>.
/// </summary>
public interface INetworkPortInterop
{
    /// <summary>
    /// Returns IPv4 and IPv6 endpoints that include an owning process identifier.
    /// </summary>
    IReadOnlyList<OwnedPortEndpoint> QueryOwnedEndpoints();
}

/// <summary>
/// CsWin32-backed implementation of <see cref="INetworkPortInterop"/>.
/// </summary>
public sealed class NetworkPortInterop : INetworkPortInterop
{
    private const uint _errorSuccess = 0;
    private const uint _errorInsufficientBuffer = 122;
    /// <inheritdoc />
    public IReadOnlyList<OwnedPortEndpoint> QueryOwnedEndpoints()
    {
        var list = new List<OwnedPortEndpoint>();
        AppendTcpV4(list);
        AppendTcpV6(list);
        AppendUdpV4(list);
        AppendUdpV6(list);
        return list;
    }

    private static unsafe void AppendTcpV4(List<OwnedPortEndpoint> list)
    {
        if (!TryGetTcpTable(ADDRESS_FAMILY.AF_INET, out var table))
        {
            return;
        }

        try
        {
            var count = (uint)Marshal.ReadInt32(table);
            var rowPtr = table + Marshal.OffsetOf<MIB_TCPTABLE_OWNER_PID>(nameof(MIB_TCPTABLE_OWNER_PID.table));
            var rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();
            for (uint i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(rowPtr);
                list.Add(new OwnedPortEndpoint(
                    true,
                    new IPAddress(row.dwLocalAddr),
                    NetworkToHostPort(row.dwLocalPort),
                    (int)row.dwState,
                    row.dwOwningPid));
                rowPtr += rowSize;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(table);
        }
    }

    private static unsafe void AppendTcpV6(List<OwnedPortEndpoint> list)
    {
        if (!TryGetTcpTable(ADDRESS_FAMILY.AF_INET6, out var table))
        {
            return;
        }

        try
        {
            var count = (uint)Marshal.ReadInt32(table);
            var rowPtr = table + Marshal.OffsetOf<MIB_TCP6TABLE_OWNER_PID>(nameof(MIB_TCP6TABLE_OWNER_PID.table));
            var rowSize = Marshal.SizeOf<MIB_TCP6ROW_OWNER_PID>();
            for (uint i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MIB_TCP6ROW_OWNER_PID>(rowPtr);
                list.Add(new OwnedPortEndpoint(
                    true,
                    ToIpv6Address(in row.ucLocalAddr),
                    NetworkToHostPort(row.dwLocalPort),
                    (int)row.dwState,
                    row.dwOwningPid));
                rowPtr += rowSize;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(table);
        }
    }

    private static unsafe void AppendUdpV4(List<OwnedPortEndpoint> list)
    {
        if (!TryGetUdpTable(ADDRESS_FAMILY.AF_INET, out var table))
        {
            return;
        }

        try
        {
            var count = (uint)Marshal.ReadInt32(table);
            var rowPtr = table + Marshal.OffsetOf<MIB_UDPTABLE_OWNER_PID>(nameof(MIB_UDPTABLE_OWNER_PID.table));
            var rowSize = Marshal.SizeOf<MIB_UDPROW_OWNER_PID>();
            for (uint i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MIB_UDPROW_OWNER_PID>(rowPtr);
                list.Add(new OwnedPortEndpoint(
                    false,
                    new IPAddress(row.dwLocalAddr),
                    NetworkToHostPort(row.dwLocalPort),
                    null,
                    row.dwOwningPid));
                rowPtr += rowSize;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(table);
        }
    }

    private static unsafe void AppendUdpV6(List<OwnedPortEndpoint> list)
    {
        if (!TryGetUdpTable(ADDRESS_FAMILY.AF_INET6, out var table))
        {
            return;
        }

        try
        {
            var count = (uint)Marshal.ReadInt32(table);
            var rowPtr = table + Marshal.OffsetOf<MIB_UDP6TABLE_OWNER_PID>(nameof(MIB_UDP6TABLE_OWNER_PID.table));
            var rowSize = Marshal.SizeOf<MIB_UDP6ROW_OWNER_PID>();
            for (uint i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MIB_UDP6ROW_OWNER_PID>(rowPtr);
                list.Add(new OwnedPortEndpoint(
                    false,
                    ToIpv6Address(in row.ucLocalAddr),
                    NetworkToHostPort(row.dwLocalPort),
                    null,
                    row.dwOwningPid));
                rowPtr += rowSize;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(table);
        }
    }

    private static unsafe bool TryGetTcpTable(ADDRESS_FAMILY family, out IntPtr table)
    {
        table = IntPtr.Zero;
        uint size = 0;
        var error = PInvoke.GetExtendedTcpTable(
            null,
            &size,
            true,
            (uint)family,
            TCP_TABLE_CLASS.TCP_TABLE_OWNER_PID_ALL,
            0);
        if (error != _errorInsufficientBuffer && error != _errorSuccess)
        {
            return false;
        }

        table = Marshal.AllocHGlobal((int)size);
        error = PInvoke.GetExtendedTcpTable(
            (void*)table,
            &size,
            true,
            (uint)family,
            TCP_TABLE_CLASS.TCP_TABLE_OWNER_PID_ALL,
            0);
        return error == _errorSuccess;
    }

    private static unsafe bool TryGetUdpTable(ADDRESS_FAMILY family, out IntPtr table)
    {
        table = IntPtr.Zero;
        uint size = 0;
        var error = PInvoke.GetExtendedUdpTable(
            null,
            &size,
            true,
            (uint)family,
            UDP_TABLE_CLASS.UDP_TABLE_OWNER_PID,
            0);
        if (error != _errorInsufficientBuffer && error != _errorSuccess)
        {
            return false;
        }

        table = Marshal.AllocHGlobal((int)size);
        error = PInvoke.GetExtendedUdpTable(
            (void*)table,
            &size,
            true,
            (uint)family,
            UDP_TABLE_CLASS.UDP_TABLE_OWNER_PID,
            0);
        return error == _errorSuccess;
    }

    private static unsafe IPAddress ToIpv6Address(in __byte_16 ucLocalAddr)
    {
        var bytes = new byte[16];
        fixed (__byte_16* src = &Unsafe.AsRef(in ucLocalAddr))
        fixed (byte* dest = bytes)
        {
            Buffer.MemoryCopy(src, dest, 16, 16);
        }

        return new IPAddress(bytes);
    }

    private static ushort NetworkToHostPort(uint port) =>
        (ushort)(((port & 0xFF) << 8) | ((port >> 8) & 0xFF));
}
