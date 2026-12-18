using System.Collections.Immutable;

namespace Serve100.Protocol;

public sealed record LocalGoldExpansionDto(byte Stage,ImmutableArray<byte> Opaque);
public static class LocalGoldExpansionPackets
{
    public const ushort Opcode=972,StateOpcode=938;
    public static LocalGoldExpansionDto Read(ReadOnlySpan<byte> body)
    {
        // RVA0312E490 appends all fourteen bytes; the inner thirteen-byte prefix
        // is not the outer TCP header and its meaning remains uninterpreted.
        if(body.Length!=14)throw new ProtocolException("Gold expansion requires the complete native14-byte body");
        return new(body[13],ImmutableArray.CreateRange(body[..13].ToArray()));
    }
    public static byte[] Accepted(byte stage)=>new PacketWriter(6).U8(1).U8(stage).U32(0).Bytes();
    public static byte[] Rejected(byte stage,uint error=4)
        =>new PacketWriter(8).U8(0).U16(4).U8(stage).U32(error).Bytes();
    public static byte[] State(byte stage)=>[stage];
}
