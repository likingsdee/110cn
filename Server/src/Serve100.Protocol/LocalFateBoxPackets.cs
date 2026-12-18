using System.Collections.Immutable;

namespace Serve100.Protocol;

public sealed record LocalFateBoxRequest(ushort Slot,uint Count,ImmutableArray<byte> CompleteBody);

public static class LocalFateBoxPackets
{
    // Native40954E0 single-use6 and40953A0 quantity8. The two extra bytes
    // are fixed zero, not a response mode or a permanent request identity.
    public static LocalFateBoxRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (6 or 8))throw new ProtocolException("Invalid native activity box width");
        var reader=new PacketReader(body);ushort slot=reader.U16();uint count=reader.U32();
        if(body.Length==8 && (reader.U8()!=0 || reader.U8()!=0))throw new ProtocolException("Invalid activity box quantity tail");
        reader.End();return new(slot,count,body.ToArray().ToImmutableArray());
    }
    public static byte[] Rejected()=>[0,0,0];
    // Matched ACK160 reader33C8060:18+10*N. Reference951DED writer
    // selects detail0/mode0/count echo. The row is one plain account-bound
    // material: attach argument0 and attach type5, confirmed from its ctor.
    // mode0 is the local reference policy, not the unique original-server mode.
    public static byte[] OpenedAccountMaterial(uint source,ushort slot,uint consumed,uint reward,uint count)
        =>OpenedStackable(source,slot,consumed,reward,count,5);
    // AF044 attach parser52F46C2/46C5 ->52F493D ->52F4949
    // stores trade1 atTemplate+0C. Account's branch52F4916 stores5.
    // Both are default new stackables, retaining the independently proved
    // flagA0; neither value belongs in Raw119's equipment Binding field.
    public static byte[] OpenedStackable(uint source,ushort slot,uint consumed,uint reward,uint count,byte attachType)
    {
        if(source is 0 or uint.MaxValue || reward is 0 or uint.MaxValue || slot is not (>=3 and <=8 or >=65 and <=120)
            || consumed is 0 or >int.MaxValue || count is 0 or >int.MaxValue || attachType is not (1 or 5))
            throw new ProtocolException("Invalid activity default stackable result");
        return new PacketWriter(28).U8(1).U8(0).U32(source).U16(slot).U32(consumed).U32(0).U16(1)
            .U32(reward).U32(count).U8(0).U8(attachType).Bytes();
    }
}
