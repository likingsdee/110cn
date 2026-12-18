using System.Collections.Immutable;

namespace Serve100.Protocol;

public sealed record LocalClassChangeDto(byte Grow,ImmutableArray<byte> Opaque);
public sealed record LocalClassReplacementDto(byte Grow,byte Mode,ImmutableArray<byte> Opaque);
public static class LocalClassChangePackets
{
    public const ushort TicketOpcode=494;
    public static (ushort Slot,byte Grow,byte Mode) ReadTicket(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);
        var result=(reader.U16(),reader.U8(),reader.U8());reader.End();return result;
    }
    public const ushort Opcode=1880;
    public const ushort ReplacementOpcode=777;
    public static LocalClassReplacementDto ReadReplacement(ReadOnlySpan<byte> body)
    {
        if(body.Length!=15)throw new ProtocolException("Class replacement requires its complete native15-byte body");
        return new(body[13],body[14],ImmutableArray.CreateRange(body[..13].ToArray()));
    }
    public static LocalClassChangeDto Read(ReadOnlySpan<byte> body)
    {
        // Native01F5A350 appends this entire14-byte payload after the outer
        // transport header. The first13 bytes remain uninterpreted.
        if(body.Length!=14)throw new ProtocolException("First class-change request requires its complete native14-byte body");
        return new(body[13],ImmutableArray.CreateRange(body[..13].ToArray()));
    }
    public static byte[] Accepted()=>[1];
    public static byte[] ReplacementResult(int result,byte count)
    {
        if(count>127)throw new ProtocolException("Class replacement count exceeds native signed byte");
        return new PacketWriter(6).U8(1).I32(result).U8(count).Bytes();
    }
    public static byte[] ReplacementState(byte count,int eligibilityMarker)
    {
        if(count>127)throw new ProtocolException("Class replacement count exceeds native signed byte");
        return new PacketWriter(6).U8(count).I32(eligibilityMarker).U8(0).Bytes();
    }
    public static byte[] Rejected(ushort error=7)=>LocalSkillsPackets.Rejected(error);
}
