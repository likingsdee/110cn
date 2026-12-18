using System.Buffers.Binary;

namespace Serve100.Protocol;

public static class LocalAradEconomyPackets
{
    public static (byte Server,uint Character,uint Mercenary,uint Amount) Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        int length=opcode switch {1801=>4,1802=>13,1836=>9,_=>throw new ProtocolException("Unknown Arad economy request")};
        if(body.Length!=length&&(body.Length!=16||body[length..].IndexOfAnyExcept((byte)0)>=0))throw new ProtocolException("Invalid Arad economy request padding");
        var reader=new PacketReader(body[..length]);
        return opcode==1801?((byte)0,0u,0u,reader.U32()):(reader.U8(),reader.U32(),reader.U32(),opcode==1802?reader.U32():0u);
    }

    public static byte[] Recruit(IReadOnlyList<(uint Id,byte Grade,byte Job,byte Grow,bool Duplicate)> rows)
    {
        var writer=new PacketWriter().U8(1).U32(checked((uint)rows.Count));
        foreach(var row in rows)writer.U32(row.Id).U32(row.Grade).U32(row.Job).U32(row.Grow).U8(row.Duplicate?(byte)1:(byte)0);
        return writer.Bytes();
    }

    public static byte[] Item(ushort slot,uint item,uint count)
    {
        var row=new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(row,slot);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2),item);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6),count);
        row[93]=byte.MaxValue;
        return row;
    }
    public static byte[] Gold(long amount)=>new PacketWriter().U8(0).U16(1).Raw(Item(0,0,checked((uint)Math.Min(amount,int.MaxValue)))).Bytes();
}
