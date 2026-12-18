using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalPartyP2pRegisterRequest(
    byte NatType,uint InnerAddress,uint OuterAddress,ushort Port,uint Mtu,byte[] Identity);

public readonly record struct LocalPartyP2pPeerView(
    ushort Uid,uint InnerAddress,uint OuterAddress,ushort Port,uint PeerKey,byte NatType,uint Mtu,byte Condition);

/// <summary>Matching100 ordinary-party transport notifications; IPv4 fields retain their four raw wire octets.</summary>
public static class LocalPartyP2pPackets
{
    // This is a bounded server input policy, not a claim about the native
    // identity's business meaning. The identity remains opaque and untrusted.
    public const int MaximumIdentityBytes=256;

    // C2/049365F0 ->0C853AB0..0C853C48. Native inner is inet_addr's raw
    // IPv4. IdentifyReply's reversed IPv4/LE port pass through htonl/ntohs
    // into raw IPv4/network port before this writer emits their bytes.
    // 04FB29E0 always adds a U32 byte length and exactly that many bytes.
    public static LocalPartyP2pRegisterRequest ReadRegister(ReadOnlySpan<byte> body)
    {
        if(body.Length<19||body.Length>19+MaximumIdentityBytes)
            throw new ProtocolException("Party endpoint registration requires a complete bounded native body");
        var reader=new PacketReader(body);
        byte nat=reader.U8();uint inner=reader.U32();uint outer=reader.U32();
        ushort port=BinaryPrimitives.ReverseEndianness(reader.U16());uint mtu=reader.U32();byte[] identity=reader.Block(MaximumIdentityBytes).ToArray();
        reader.End();return new(nat,inner,outer,port,mtu,identity);
    }

    // CNRDUdpIdentify:04936E2E..04936E51 sends a one-byte1 probe;
    // 04935A44..04935A9D applies htonl/ntohs to response[1..7]. Reversed
    // IPv4 and a LE logical port produce native inet_addr/network values.
    public static bool IsIdentifyRequest(ReadOnlySpan<byte> datagram)
        =>datagram.Length==1&&datagram[0]==1;

    public static byte[] IdentifyReply(uint observedAddress,ushort observedPort)
    {
        if(observedPort==0)throw new ProtocolException("NAT identify requires an observed source port");
        return new PacketWriter(7).U8(2).U32(BinaryPrimitives.ReverseEndianness(observedAddress))
            .U16(observedPort).Bytes();
    }

    // N11/03434E80..03434EF0 consumes count followed by exactly22B per
    // row. 03434F25 converts the port from network order. PeerKey is the
    // peer's ACK1 transport identity, not a client-supplied account/actor UID.
    public static byte[] Peers(IReadOnlyList<LocalPartyP2pPeerView> peers,bool client110UnknownForest=false)
    {
        if(peers is null||peers.Count>(client110UnknownForest?6:4))throw new ProtocolException("Party endpoints exceed their channel capacity");
        var ids=new HashSet<ushort>();var keys=new HashSet<uint>();
        var writer=new PacketWriter(1+22*peers.Count).U8((byte)peers.Count);
        foreach(var peer in peers)
        {
            if(peer.Uid==0||!ids.Add(peer.Uid)||peer.PeerKey==0||!keys.Add(peer.PeerKey))
                throw new ProtocolException("Party endpoints require distinct nonzero identities");
            if(peer.Port==0&&peer.NatType!=5)
                throw new ProtocolException("Only NAT type 5 can report an unmapped UDP port");
            writer.U16(peer.Uid).U32(peer.InnerAddress).U32(peer.OuterAddress)
                .U8((byte)(peer.Port>>8)).U8((byte)peer.Port).U32(peer.PeerKey)
                .U8(peer.NatType).U32(peer.Mtu).U8(peer.Condition);
        }
        return writer.Bytes();
    }

    // ACK2/0338E270 uses only the common result/error envelope.
    public static byte[] RegisterReply(bool accepted,ushort error=0)
        =>accepted?[1]:new PacketWriter(3).U8(0).U16(error).Bytes();

    // N26/03417D60 reads one U8 stable host slot, independently of leader
    // ordinal and UID; no conditional tail is consumed.
    public static byte[] Host(byte slot,bool client110UnknownForest=false)
    {
        if(slot>(client110UnknownForest?5:3))throw new ProtocolException("Party host slot exceeds its channel capacity");
        return [slot];
    }
}
