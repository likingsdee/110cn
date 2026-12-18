namespace Serve100.Protocol;

/// <summary>Synthetic test contract. No claim of a DNF client opcode/field format.</summary>
public sealed record CounterRequest(uint CounterId, byte Action, ulong RequestId, ulong ExpectedRevision, int Delta);
public sealed record CounterReply(uint CounterId, ulong RequestId, byte Status, long Value, ulong Revision);
public static class CounterPackets
{
    public const byte Class=0xFE;
    public const ushort RequestOpcode=0xFF01, ReplyOpcode=0xFF02;
    public static CounterRequest ReadRequest(ReadOnlySpan<byte> bytes)
    {
        var r=new PacketReader(bytes);
        var dto=new CounterRequest(r.U32(),r.U8(),r.U64(),r.U64(),r.I32());r.End();return dto;
    }
    public static byte[] WriteRequest(CounterRequest dto) => new PacketWriter(25).U32(dto.CounterId).U8(dto.Action)
        .U64(dto.RequestId).U64(dto.ExpectedRevision).I32(dto.Delta).Bytes();
    public static byte[] WriteReply(CounterReply dto) => new PacketWriter(29).U32(dto.CounterId).U64(dto.RequestId)
        .U8(dto.Status).I64(dto.Value).U64(dto.Revision).Bytes();
    public static CounterReply ReadReply(ReadOnlySpan<byte> bytes)
    {
        var r=new PacketReader(bytes);
        var dto=new CounterReply(r.U32(),r.U64(),r.U8(),r.I64(),r.U64());r.End();return dto;
    }
}
