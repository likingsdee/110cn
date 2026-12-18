using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalWeaponRentalRequest(uint Value,uint Argument)
{
    // Native caller bytes are opaque, not account identity or payment data.
    public ReadOnlyMemory<byte> NativePrefix {get;init;}
}
public static class LocalWeaponRentalPackets
{
    public static LocalWeaponRentalRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=21)throw new ProtocolException("Weapon rental requires a 13-byte native prefix and two U32 fields");
        return new(BinaryPrimitives.ReadUInt32LittleEndian(body[13..]),BinaryPrimitives.ReadUInt32LittleEndian(body[17..]))
            {NativePrefix=body[..13].ToArray()};
    }
    public static byte[] State(uint points,IReadOnlyList<(uint Template,uint Expires)> rentals)
    {
        if(points>400||rentals.Count>1024||rentals.Select(r=>r.Template).Distinct().Count()!=rentals.Count)
            throw new ProtocolException("Invalid rental snapshot");
        var body=new byte[8+rentals.Count*8];BinaryPrimitives.WriteUInt32LittleEndian(body,points);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4),rentals.Count);
        for(int i=0;i<rentals.Count;i++)
        {BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8+i*8),rentals[i].Template);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12+i*8),rentals[i].Expires);}
        return body;
    }
    public static byte[] Accepted(ushort opcode,uint points)
    {
        if(opcode==993)return [1,0,0,0,0];
        if(opcode!=994)throw new ProtocolException("Unknown rental acknowledgement");
        var body=new byte[13];body[0]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1),1);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5),1);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(9),points);return body;
    }
    public static byte[] Rejected()=>[0,0,0];
}
