namespace Serve100.Protocol;

public sealed record LocalAbsoluteAvatarInputView(ushort Slot,uint TemplateId);
public sealed record LocalAbsoluteAvatarRequest(ushort Source,uint Product,ushort Ability,LocalAbsoluteAvatarInputView[] Inputs);
public static class LocalAbsoluteAvatarPackets
{
    // C1B772 native 02A0A1D7..02A0A2E5 copies an entire 144B stack structure.
    // Only offsets13..(24+count*6) are initialized fields. Never interpret/echo its opaque prefix or tail.
    public static LocalAbsoluteAvatarRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=144)throw new ProtocolException("Absolute compound requires the matched 144B request");
        var r=new PacketReader(body[13..]);ushort source=r.U16();byte flag=r.U8();uint product=r.U32();ushort ability=r.U16(),count=r.U16();
        if(flag!=0||count is <1 or >8||ability>=255||product is 0 or uint.MaxValue)throw new ProtocolException("Invalid absolute compound fields");
        var inputs=new LocalAbsoluteAvatarInputView[count];
        for(int i=0;i<count;i++){inputs[i]=new(r.U16(),r.U32());if(inputs[i].Slot>479||inputs[i].TemplateId is 0 or uint.MaxValue)throw new ProtocolException("Invalid absolute compound input");}
        if(inputs.Select(x=>x.Slot).Distinct().Count()!=count)throw new ProtocolException("Absolute compound repeats an input slot");
        return new(source,product,ability,inputs);
    }
    // Live registration maps ACK1113 to02A061B0. Success reads exactly54B, then02A09D30 consumes eight signed slots.
    public static byte[] Accepted(LocalAbsoluteAvatarRequest request,ushort outputSlot)
    {
        if(outputSlot>479||request.Inputs.Length is <1 or >8)throw new ProtocolException("Invalid absolute compound result");
        // The U16 at payload12 and final24B are not consumed by this callback; zero is an explicit local reserved-field policy.
        var w=new PacketWriter(55).U8(1).U32(0).U16(outputSlot).U32(request.Product).U16(request.Ability).U16(0);
        for(int i=0;i<8;i++)w.U16(i<request.Inputs.Length?request.Inputs[i].Slot:ushort.MaxValue);
        return w.Raw(new byte[24]).Bytes();
    }
    public static byte[] Rejected()=>[0,0,0];
}
