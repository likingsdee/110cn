namespace Serve100.Protocol;

public sealed record LocalPotionUseRequest(ushort Slot,byte List,uint NativeReference,uint TemplateId,uint Reserved);
public static class LocalPotionPackets
{
    public static LocalPotionUseRequest Read(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);
        var value=new LocalPotionUseRequest(reader.U16(),reader.U8(),reader.U32(),reader.U32(),reader.U32());reader.End();
        // Failure also queries the native inventory by list. Never echo an unknown list.
        // 110CN 实测(frames.jsonl 15:18:26 & DNF.exe 0x144694d5f..0x144694ddc)：
        // 切图/退本瞬间客户端可能发送 NativeReference=0，且尾部 4B(edi) 在特定消耗品场景下可非 0，不应抛 ProtocolException。
        if(value.List is not (0 or 7)||value.List==7&&value.Slot is <216 or >271
            ||value.TemplateId is 0 or >int.MaxValue)
            throw new ProtocolException("Potion request has an unsupported inventory, native reference, template or reserved tail");
        return value;
    }
    public static byte[] Accepted(LocalPotionUseRequest use)=>new PacketWriter(12).U8(1).U16(use.Slot).U8(use.List)
        .U32(use.NativeReference).U32(use.TemplateId).Bytes();
    // ACK44 failure has no slot. The callback unconditionally reads list/ref/template after the common error prefix.
    public static byte[] Rejected(LocalPotionUseRequest use)=>new PacketWriter(12).U8(0).U16(0).U8(use.List)
        .U32(use.NativeReference).U32(use.TemplateId).Bytes();
}
