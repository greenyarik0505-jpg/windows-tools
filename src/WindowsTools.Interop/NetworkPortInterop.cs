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

    private static void AppendTcpV4(List<OwnedPortEndpoint> list)
    {
        if (!TryQueryBuffer(
                (buffer, size) => PInvoke.GetExtendedTcpTable(
                    buffer,
                    &size,
                    true,
                    (uint)ADDRESS_FAMILY.AF_INET,
                    TCP_TABLE_CLASS.TCP_TABLE_OWNER_PID_ALL,
                    0),
                out var table))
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

    private static void AppendTcpV6(List<OwnedPortEndpoint> list)
    {
        if (!TryQueryBuffer(
                (buffer, size) => PInvoke.GetExtendedTcpTable(
                    buffer,
                    &size,
                    true,
                    (uint)ADDRESS_FAMILY.AF_INET6,
                    TCP_TABLE_CLASS.TCP_TABLE_OWNER_PID_ALL,
                    0),
                out var table))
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
                    ToIpv6Address(row),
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

    private static void AppendUdpV4(List<OwnedPortEndpoint> list)
    {
        if (!TryQueryBuffer(
                (buffer, size) => PInvoke.GetExtendedUdpTable(
                    buffer,
                    &size,
                    true,
                    (uint)ADDRESS_FAMILY.AF_INET,
                    UDP_TABLE_CLASS.UDP_TABLE_OWNER_PID,
                    0),
                out var table))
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

    private static void AppendUdpV6(List<OwnedPortEndpoint> list)
    {
        if (!TryQueryBuffer(
                (buffer, size) => PInvoke.GetExtendedUdpTable(
                    buffer,
                    &size,
                    true,
                    (uint)ADDRESS_FAMILY.AF_INET6,
                    UDP_TABLE_CLASS.UDP_TABLE_OWNER_PID,
                    0),
                out var table))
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
                    ToIpv6Address(row),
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

    private static unsafe bool TryQueryBuffer(
        delegate*<void*, uint*, WIN32_ERROR> query,
        out IntPtr buffer)
    {
        buffer = IntPtr.Zero;
        uint size = 0;
        var error = query(null, &size);
        if (error != WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER && error != WIN32_ERROR.NO_ERROR)
        {
            return false;
        }

        buffer = Marshal.AllocHGlobal((int)size);
        error = query((void*)buffer, &size);
        return error == WIN32_ERROR.NO_ERROR;
    }

    private static unsafe IPAddress ToIpv6Address(in MIB_TCP6ROW_OWNER_PID row)
    {
        var bytes = new byte[16];
        fixed (__byte_16* src = &Unsafe.AsRef(in row.ucLocalAddr))
        fixed (byte* dest = bytes)
        {
            Buffer.MemoryCopy(src, dest, 16, 16);
        }

        return new IPAddress(bytes, row.dwLocalScope);
    }

    private static unsafe IPAddress ToIpv6Address(in MIB_UDP6ROW_OWNER_PID row)
    {
        var bytes = new byte[16];
        fixed (__byte_16* src = &Unsafe.AsRef(in row.ucLocalAddr))
        fixed (byte* dest = bytes)
        {
            Buffer.MemoryCopy(src, dest, 16, 16);
        }

        return new IPAddress(bytes, row.dwLocalScope);
    }

    private static ushort NetworkToHostPort(uint port) =>
        (ushort)(((port & 0xFF) << 8) | ((port >> 8) & 0xFF));
}
