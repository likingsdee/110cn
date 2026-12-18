namespace Serve100.Protocol;

public sealed record LocalEpicExchangeRequest(ushort Slot,uint SourceTemplateId,uint TargetTemplateId,uint Mode);

public static class LocalEpicExchangePackets
{
    public const ushort Opcode=1561;
    // Matched C1B772 sender01007D90 writes four U32 fields: black-soul3 or Ozma5.
    public static LocalEpicExchangeRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=16)throw new ProtocolException("Invalid soul exchange request length");
        var r=new PacketReader(body);uint slot=r.U32(),source=r.U32(),target=r.U32(),mode=r.U32();
        if(slot>=0x8000||source is 0 or >int.MaxValue||target is 0 or >int.MaxValue||mode is not (3 or 5))
            throw new ProtocolException("Invalid soul exchange source target or mode");
        return new(checked((ushort)slot),source,target,mode);
    }
    // Consumer033A9650 reads U32 mode even on rejection, after the common status/error.
    public static byte[] Succeeded()=>Succeeded(3);
    public static byte[] Succeeded(uint mode)
    {
        if(mode is not (3 or 5))throw new ProtocolException("Unsupported soul exchange result mode");
        return new PacketWriter(5).U8(1).U32(mode).Bytes();
    }
    public static byte[] Rejected(ushort error,uint mode=3)=>new PacketWriter(7).U8(0).U16(error).U32(mode).Bytes();
}
