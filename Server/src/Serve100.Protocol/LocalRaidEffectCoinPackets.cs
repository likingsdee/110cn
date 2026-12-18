namespace Serve100.Protocol;

public static class LocalRaidEffectCoinPackets
{
    // 03B2FAD8: item U32 then source U16. ACK251 (033CA50D) reads source U16 and the shared-use flag.
    public static (uint Item,ushort Slot) Read(ReadOnlySpan<byte> body)
    {var reader=new PacketReader(body);uint item=reader.U32();ushort slot=reader.U16();reader.End();return(item,slot);}
    public static byte[] Accepted(ushort slot)=>new PacketWriter(4).U8(1).U16(slot).U8(0).Bytes();
    public static byte[] Rejected()=>[0,1,0];
    // 0341A812..0341A830, then 0341A989 compares the selected byte with the PVF animation row.
    public static byte[] Shared(ushort character,uint item,byte effect)=>new PacketWriter(7).U16(character).U32(item).U8(effect).Bytes();
}
