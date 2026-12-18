using System.Buffers.Binary;
using System.Net.Sockets;

namespace Serve100.Host;

// Reads kernel TCP min_rtt (fallback: smoothed rtt) on Linux via getsockopt(IPPROTO_TCP, TCP_INFO).
// Allows relay-vs-direct routing to avoid risky public hole-punching when relay RTT is already low (<30ms).
internal static class TcpRttProbe
{
    private const int LinuxTcpInfoOption = 11; // TCP_INFO
    private const int LinuxTcpInfoBufferBytes = 256;
    private const int LinuxTcpiRttOffset = 68;    // __u32 tcpi_rtt (microseconds)
    private const int LinuxTcpiMinRttOffset = 148; // __u32 tcpi_min_rtt (microseconds)

    public static int? TryGetMinRttMs(Socket? socket)
    {
        if (socket is null || !OperatingSystem.IsLinux()) return null;
        try
        {
            byte[] info = new byte[LinuxTcpInfoBufferBytes];
            socket.GetSocketOption(SocketOptionLevel.Tcp, (SocketOptionName)LinuxTcpInfoOption, info);
            uint minRttUs = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(LinuxTcpiMinRttOffset, 4));
            if (minRttUs is > 0 and < 30_000_000)
                return (int)((minRttUs + 500) / 1000);
            uint rttUs = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(LinuxTcpiRttOffset, 4));
            if (rttUs is > 0 and < 30_000_000)
                return (int)((rttUs + 500) / 1000);
            return null;
        }
        catch (SocketException) { return null; }
        catch (ObjectDisposedException) { return null; }
        catch (PlatformNotSupportedException) { return null; }
    }
}
