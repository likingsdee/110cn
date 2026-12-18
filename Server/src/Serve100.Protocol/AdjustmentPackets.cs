namespace Serve100.Protocol;

/// <summary>TEST_ONLY wire contract, not an observed DNF packet.</summary>
public sealed record AdjustmentRequest(uint CounterId,ulong RequestId,ulong ExpectedRevision,int Delta);
public sealed record AdjustmentReply(uint CounterId,ulong RequestId,byte Status,long Value,ulong Revision,long TotalApplied,long Operations);
public static class AdjustmentPackets
{
    public const byte Class=0xFE;
    public const ushort RequestOpcode=0xFF03,ReplyOpcode=0xFF04;
    public static AdjustmentRequest ReadRequest(ReadOnlySpan<byte> bytes)
    {
        var r=new PacketReader(bytes);var dto=new AdjustmentRequest(r.U32(),r.U64(),r.U64(),r.I32());r.End();return dto;
    }
    public static byte[] WriteRequest(AdjustmentRequest dto)=>new PacketWriter(24).U32(dto.CounterId).U64(dto.RequestId).U64(dto.ExpectedRevision).I32(dto.Delta).Bytes();
    public static byte[] WriteReply(AdjustmentReply dto)=>new PacketWriter(45).U32(dto.CounterId).U64(dto.RequestId).U8(dto.Status)
        .I64(dto.Value).U64(dto.Revision).I64(dto.TotalApplied).I64(dto.Operations).Bytes();
    public static AdjustmentReply ReadReply(ReadOnlySpan<byte> bytes)
    {
        var r=new PacketReader(bytes);var dto=new AdjustmentReply(r.U32(),r.U64(),r.U8(),r.I64(),r.U64(),r.I64(),r.I64());r.End();return dto;
    }
}
