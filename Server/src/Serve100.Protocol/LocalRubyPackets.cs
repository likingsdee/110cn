namespace Serve100.Protocol;

public static class LocalRubyPackets
{
    // AF2E45/AF2E61 register class0 consumers1736/1737. AF4520 reads
    // twelve bytes; AF4550 reads U8/U32/U8, then derives the next floor.
    public static byte[] Progress(byte cleared)
    {
        if(cleared>60)throw new ProtocolException("Ruby progress exceeds native floor count");
        return new PacketWriter(12).U32(cleared).U32(0).U32(0).Bytes();
    }
    public static byte[] Floor(uint dungeon,byte cleared,bool hidden=false)
    {
        if(dungeon==0||cleared>60)throw new ProtocolException("Ruby floor identity is invalid");
        return new PacketWriter(6).U8(hidden?(byte)1:(byte)0).U32(dungeon).U8(cleared).Bytes();
    }
    public static int[] ReadCompound(ReadOnlySpan<byte> body)
    {
        if(body.Length!=24)throw new ProtocolException("Ruby compound requires24 decoded bytes");
        uint count=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body);
        if(count>5)throw new ProtocolException("Ruby compound exceeds five boxes");
        var values=new int[5];for(int i=0;i<5;i++)values[i]=System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4+4*i));
        if(values.Take((int)count).Any(slot=>slot is <0 or >=100)||values.Skip((int)count).Any(slot=>slot!=-1)
            ||values.Take((int)count).Distinct().Count()!=count)throw new ProtocolException("Ruby selection has invalid or repeated source slots");
        return values.Take((int)count).ToArray();
    }
    public static int[] ReadSelection(ReadOnlySpan<byte> body)
    {
        // AF82C6..AF82DD sends exactly five I32 source indices, without a count.
        if(body.Length!=20)throw new ProtocolException("Ruby selection requires20 decoded bytes");
        var values=new int[5];
        for(int i=0;i<5;i++)values[i]=System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4*i));
        if(values.Any(slot=>slot is < -1 or >=100)||values.Where(slot=>slot>=0).Distinct().Count()!=values.Count(slot=>slot>=0))
            throw new ProtocolException("Ruby selection has invalid or repeated source slots");
        return values.Where(slot=>slot>=0).ToArray();
    }
    public static byte[] Treasury(IReadOnlyList<uint> boxes,byte claimed=0)
    {
        if(boxes.Count>100||claimed>5||boxes.Any(id=>id==0))throw new ProtocolException("Ruby treasure list exceeds native bounds");
        // AF3DE0 selects activeCount-1 as the composition result index. The
        // native list must therefore be dense, with the appended product last.
        var visible=boxes.Where(id=>id!=uint.MaxValue).ToArray();
        var writer=new PacketWriter(14+4*visible.Length).U32((uint)visible.Length);
        foreach(uint box in visible)writer.U32(box);
        return writer.U32(0).U8(0).U8(claimed).U32(0).Bytes();
    }
    public static byte[] SelectionResult(bool success)=>success?[1]:[0,0,0];
}
