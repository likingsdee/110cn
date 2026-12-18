using System.Globalization;
using System.Text;

namespace Serve100.Protocol;

public sealed record ChannelDirectoryView(ushort Id,uint Port,uint Capacity=500,uint Load=0);

/// <summary>Plaintext of the local channel opcode18 reply, before channel protection.</summary>
public static class ChannelDirectoryPackets
{
    public const byte GuildCertificationRealm=1;

    internal static byte[] AddressBytes(string address)
    {
        if(!System.Net.IPAddress.TryParse(address,out var ip)||ip.GetAddressBytes().Length!=4
            ||ip.ToString()!=address||ip.Equals(System.Net.IPAddress.Any)||ip.Equals(System.Net.IPAddress.Broadcast)||ip.GetAddressBytes()[0] is 0 or >=224)
            throw new ProtocolException("Invalid advertised IPv4 address");
        return Encoding.ASCII.GetBytes(address);
    }
    public static byte[] Directory(IReadOnlyList<ChannelDirectoryView> channels,string advertisedAddress="127.0.0.1")
    {
        byte[] published=AddressBytes(advertisedAddress);
        if(channels.Count is <1 or >32)throw new ProtocolException("Invalid local channel directory count");
        var writer=new PacketWriter(checked(20+48*channels.Count)).U32(2).U32(0).U32(checked((uint)channels.Count));
        var ids=new HashSet<ushort>();
        foreach(var channel in channels)
        {
            if(channel.Id==0 || !ids.Add(channel.Id) || channel.Port is <1 or >65535 || channel.Load>channel.Capacity)
                throw new ProtocolException("Invalid local channel directory entry");
            var name=new byte[20];
            Encoding.ASCII.GetBytes("#ch."+channel.Id.ToString(CultureInfo.InvariantCulture)).CopyTo(name,0);
            var address=new byte[16];published.CopyTo(address,0);
            writer.Raw(name).U32(channel.Capacity).U32(channel.Load).Raw(address).U32(channel.Port);
        }
        // The client registers each realm before it reads its channel count. Guild
        // certification enumerates realms 1..249; gameplay endpoints belong to group 0.
        return writer.U32(GuildCertificationRealm).U32(0).Bytes();
    }
}
