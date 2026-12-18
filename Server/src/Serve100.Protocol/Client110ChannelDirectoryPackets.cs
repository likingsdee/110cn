using System.Globalization;
using System.Text;

namespace Serve100.Protocol;

/// <summary>
/// Plaintext of the 110CN channel opcode18 reply, before AES+zlib channel protection.
/// 110CN uses 32-byte IPv4 address slots (instead of 100-era 16-byte slots) and skips
/// auto-selecting channels advertised at 127.0.0.1.
/// </summary>
public static class Client110ChannelDirectoryPackets
{
    public const uint DefaultServerGroup = 1;
    public const int AddressWidth = 32;

    public static byte[] Directory(IReadOnlyList<ChannelDirectoryView> channels, string advertisedAddress = "127.0.0.2", uint serverGroup = DefaultServerGroup)
    {
        byte[] published = ChannelDirectoryPackets.AddressBytes(advertisedAddress);
        if (channels.Count is < 1 or > 32)
            throw new ProtocolException("Invalid 110CN channel directory count");
        if (serverGroup > 1)
            throw new ProtocolException("Invalid 110CN channel server group");

        var writer = new PacketWriter(checked(20 + 64 * channels.Count))
            .U32(2)
            .U32(serverGroup)
            .U32(checked((uint)channels.Count));

        var ids = new HashSet<ushort>();
        foreach (var channel in channels)
        {
            if (channel.Id == 0 || !ids.Add(channel.Id) || channel.Port is < 1 or > 65535 || channel.Load > channel.Capacity)
                throw new ProtocolException("Invalid 110CN channel directory entry");
            var name = new byte[20];
            Encoding.ASCII.GetBytes("#ch." + channel.Id.ToString(CultureInfo.InvariantCulture)).CopyTo(name, 0);
            var address = new byte[AddressWidth];
            published.CopyTo(address, 0);
            writer.Raw(name).U32(channel.Capacity).U32(channel.Load).Raw(address).U32(channel.Port);
        }

        return writer.U32(1 - serverGroup).U32(0).Bytes();
    }
}
