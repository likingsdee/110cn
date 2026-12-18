using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalInventorySortRequest(uint List,uint Category,uint Order);

/// <summary>Native100 SORT_ITEM command20 and bounded native inventory acknowledgements.</summary>
public static class LocalInventorySortPackets
{
    public static LocalInventorySortRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length is <10 or >22 || BinaryPrimitives.ReadUInt32LittleEndian(body)!=body.Length-4)
            throw new ProtocolException("Inventory sort protobuf length is invalid");
        int at=4;
        uint list=Field(body,ref at,0x10),category=Field(body,ref at,0x18),order=Field(body,ref at,0x20);
        if(at!=body.Length)throw new ProtocolException("Inventory sort protobuf fields are unsupported");
        ValidateList(list);
        return new(list,category,order);
    }

    private static uint Field(ReadOnlySpan<byte> body,ref int at,byte tag)
    {
        if(at>=body.Length || body[at++]!=tag)throw new ProtocolException("Inventory sort protobuf field is invalid");
        uint value=0;
        for(int shift=0;shift<=28;shift+=7)
        {
            if(at>=body.Length)throw new ProtocolException("Inventory sort protobuf value is truncated");
            byte part=body[at++];
            if(shift==28 && part>15)throw new ProtocolException("Inventory sort protobuf value overflows UInt32");
            value|=(uint)(part&127)<<shift;
            if((part&128)==0)return value;
        }
        throw new ProtocolException("Inventory sort protobuf value is invalid");
    }

    public static byte[] Accepted()=>Accepted(0);
    public static byte[] Accepted(uint list)
    {
        ValidateList(list);byte[] payload=new LocalGameplayProto().UInt(1,list).UInt(2,0).Bytes();
        return new PacketWriter().U8(1).U32((uint)payload.Length).Raw(payload).Bytes();
    }

    public static byte[] Rejected()=>Rejected(0);
    public static byte[] Rejected(uint list)
    {
        // ACK20 always reads U32 length + protobuf, including on failure. Field1 selects
        // the inventory whose pending sort is released; field2=0 takes the generic rejection.
        ValidateList(list);byte[] payload=new LocalGameplayProto().UInt(1,list).UInt(2,0).Bytes();
        return new PacketWriter().U8(0).U16(0).U32((uint)payload.Length).Raw(payload).Bytes();
    }
    private static void ValidateList(uint list)
    {if(list is not (0 or 1 or 2 or 7 or 12 or 46))throw new ProtocolException("Unsupported sort inventory");}
}
