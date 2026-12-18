using System.Collections.Immutable;
using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalSkillTrainingRow(ushort Id,byte Levels,bool Refund);
public sealed record LocalSkillTrainingDto(byte Tree,byte Mode,LocalSkillTrainingRow[] Entries,byte[] Suffix);
public sealed record LocalSkillSlotDto(byte Tree,byte Source,byte Destination,int ContextIndex,byte Mode,uint Checksum)
{
    public void Deconstruct(out byte tree,out byte source,out byte destination)
        =>(tree,source,destination)=(Tree,Source,Destination);
}
public sealed record LocalSkillWireRow(ushort Slot,ushort Id,byte Level,ImmutableArray<byte> Extras=default);
public sealed record LocalSkillCommandEntry(ushort Id,byte[] Keys);
public sealed record LocalSkillResetDto(byte Tree,byte Action);
public static class LocalSkillsPackets
{
    public static byte[] ReadCommandLocks(ReadOnlySpan<byte> body)
    {
        if(body.Length!=516 || BinaryPrimitives.ReadUInt32LittleEndian(body)!=512)
            throw new ProtocolException("Native skill command lock configuration requires a 512-byte length-prefixed block");
        return body[4..].ToArray();
    }
    public static byte[] CommandLocks(ReadOnlySpan<byte> configuration)
    {
        if(configuration.Length!=512)throw new ProtocolException("Invalid skill command lock projection");
        return new PacketWriter(516).U32(512).Raw(configuration).Bytes();
    }
    // Configuration words 0/1 are the native per-style attack conversion.
    // FF/unknown words remain opaque; only explicit physical/magical overrides
    // need reapplication after the compatibility actor header resets them.
    public static bool HasAttackTypeOverride(ReadOnlySpan<byte> configuration)
    {
        if(configuration.Length is not (512 or 1024))throw new ProtocolException("Invalid skill configuration");
        return BinaryPrimitives.ReadUInt16LittleEndian(configuration) is 1 or 2
            || BinaryPrimitives.ReadUInt16LittleEndian(configuration[2..]) is 1 or 2;
    }
    public static LocalSkillCommandEntry[] ReadCommands(ReadOnlySpan<byte> body)
    {
        if(body.Length<1||body[0]>64)throw new ProtocolException("Skill command list is truncated or exceeds its bound");
        var entries=new LocalSkillCommandEntry[body[0]];int at=1;
        for(int i=0;i<body[0];i++)
        {
            if(at+3>body.Length)throw new ProtocolException("Skill command row is truncated");
            ushort id=BinaryPrimitives.ReadUInt16LittleEndian(body[at..]);
            int count=body[at+2];at+=3;
            if(id==0||count>8||at+count>body.Length)throw new ProtocolException("Skill command row is invalid");
            entries[i]=new(id,body.Slice(at,count).ToArray());at+=count;
        }
        if(at!=body.Length)throw new ProtocolException("Skill command list has trailing bytes");
        return entries;
    }
    public static byte[] Commands(IReadOnlyList<LocalSkillCommandEntry> entries)
    {
        if(entries.Count is <1 or >64||entries.Any(e=>e.Id==0||e.Keys.Length>8))
            throw new ProtocolException("Invalid skill command projection");
        var writer=new PacketWriter(1+entries.Sum(e=>3+e.Keys.Length)).U8((byte)entries.Count);
        foreach(var entry in entries)
        {
            writer.U16(entry.Id).U8((byte)entry.Keys.Length);
            foreach(byte key in entry.Keys)writer.U8(key);
        }
        return writer.Bytes();
    }
    public static LocalSkillResetDto ReadReset(ReadOnlySpan<byte> body)
    {
        if(body.Length!=2)throw new ProtocolException("Native skill reset body must contain two bytes");
        return new(body[0],body[1]);
    }
    public static byte[] ResetAccepted(byte tree,bool automatic)
    {
        if(tree>1)throw new ProtocolException("Invalid reset skill style");
        return [1,tree,automatic?(byte)1:(byte)0];
    }
    public static LocalSkillTrainingDto ReadTraining(ReadOnlySpan<byte> body)
    {
        if(body.Length<3)throw new ProtocolException("Skill training header is truncated");
        int count=body[1],length=3+4*count;
        if(count==0 || body.Length!=length && body.Length!=length+4)throw new ProtocolException("Skill training row boundary mismatch");
        if(body[0] is not (0 or 1 or 255))throw new ProtocolException("Alternate skill tree is unsupported");
        var rows=new LocalSkillTrainingRow[count];
        for(int i=0;i<count;i++)
        {
            int at=2+4*i;ushort id=BinaryPrimitives.ReadUInt16LittleEndian(body[at..]);byte refund=body[at+2],levels=body[at+3];
            if(id==0 || refund>1 || levels==0)throw new ProtocolException("Invalid skill training row");rows[i]=new(id,levels,refund==1);
        }
        byte mode=body[length-1];if(mode is not (0 or 1 or 3) || rows.Select(r=>r.Id).Distinct().Count()!=count)throw new ProtocolException("Unsupported skill mode or duplicate rows");
        return new(body[0],mode,rows,body[length..].ToArray());
    }
    public static LocalSkillSlotDto ReadSlot(ReadOnlySpan<byte> body)
    {
        if(body.Length!=12)throw new ProtocolException("Native active-skill slot body must contain 12 bytes");
        // Mode and target context are business eligibility, not malformed framing.
        // Preserve the native check tail; it does not grant target-player permissions.
        return new(body[0],body[1],body[2],BinaryPrimitives.ReadInt32LittleEndian(body[3..]),body[7],
            BinaryPrimitives.ReadUInt32LittleEndian(body[8..]));
    }
    public static byte[] TrainingAccepted(byte tree,ushort sp,ushort tp,IReadOnlyList<LocalSkillWireRow> changed,byte mode=0)
    {
        if(changed.Count>255 || tree is not (0 or 1 or 255) || mode is not (0 or 1 or 3) || changed.Any(r=>r.Slot>254 || r.Id==0))throw new ProtocolException("Invalid skill ACK projection");
        var w=new PacketWriter(9+changed.Count*5).U8(1).U8(tree).U16(sp).U16(tp).U8((byte)changed.Count);
        foreach(var row in changed)w.U8((byte)row.Slot).U16(row.Id).U8(row.Level).U8(0);
        return w.U8(mode).Bytes();
    }
    public static byte[] Rejected(ushort code=7)=>new PacketWriter(3).U8(0).U16(code==0?(ushort)7:code).Bytes();
    public static byte[] SlotAccepted(byte tree,byte source,byte destination)=>new PacketWriter(4).U8(1).U8(tree).U8(source).U8(destination).Bytes();
    public static byte[] Skills(ushort sp,ushort tp,IReadOnlyList<LocalSkillWireRow> rows,bool preserveRowOrder=false)
        =>Skills(sp,tp,rows,sp,tp,rows,preserveRowOrder);
    public static byte[] Skills(ushort sp,ushort tp,IReadOnlyList<LocalSkillWireRow> rows,
        ushort otherSp,ushort otherTp,IReadOnlyList<LocalSkillWireRow> otherRows,bool preserveRowOrder=false)
    {
        byte[] normal=Tree(sp,tp,rows,preserveRowOrder),other=Tree(otherSp,otherTp,otherRows,preserveRowOrder);
        byte[] payload=new LocalGameplayProto().UInt(1,19).Message(2,normal).Message(2,other).Bytes();
        return new PacketWriter(payload.Length+4).U32(checked((uint)payload.Length)).Raw(payload).Bytes();
    }
    private static byte[] Tree(ushort sp,ushort tp,IReadOnlyList<LocalSkillWireRow> rows,bool preserveRowOrder)
    {
        if(rows.Count>255 || rows.Any(r=>r.Slot>254 || r.Id==0 || r.Level==0) || rows.Select(r=>r.Id).Distinct().Count()!=rows.Count
            || rows.Select(r=>r.Slot).Distinct().Count()!=rows.Count)throw new ProtocolException("Invalid learned skill projection");
        var tree=new LocalGameplayProto().UInt(1,sp).UInt(2,tp);
        IEnumerable<LocalSkillWireRow> ordered=preserveRowOrder?rows:rows.OrderBy(r=>r.Id);
        foreach(var row in ordered)
        {
            // Each native skill row is slot/id/level plus the customized command key
            // codes as an additional int list (field4). Characters without custom
            // commands keep the original three-field row, i.e. an empty list.
            var item=new LocalGameplayProto().UInt(1,row.Slot).UInt(2,row.Id).UInt(3,row.Level);
            if(!row.Extras.IsDefaultOrEmpty)item.Message(4,LocalGameplayProto.PackedVarints(row.Extras.AsSpan()));
            tree.Message(3,item.Bytes());
        }
        return tree.Bytes();
    }
}
// Small bounded protobuf encoder for the verified native100 gameplay messages.
internal sealed class LocalGameplayProto
{
    private readonly List<byte> _bytes=[];
    private void Var(ulong value){do{byte b=(byte)(value&127);value>>=7;_bytes.Add(value==0?b:(byte)(b|128));}while(value!=0);if(_bytes.Count>1024*1024)throw new ProtocolException("Gameplay protobuf exceeds its bound");}
    public LocalGameplayProto UInt(int field,ulong value){if(field<=0)throw new ArgumentOutOfRangeException(nameof(field));Var((ulong)field<<3);Var(value);return this;}
    public LocalGameplayProto Message(int field,byte[] value){Var(((ulong)field<<3)|2);Var((ulong)value.Length);_bytes.AddRange(value);return this;}
    public byte[] Bytes()=>_bytes.ToArray();
    // Packed repeated int32 payload: each key code as a base-128 varint. Callers
    // omit the field for an empty list so characters without custom commands keep
    // the original three-field skill row.
    internal static byte[] PackedVarints(ReadOnlySpan<byte> values)
    {
        var packed=new List<byte>(values.Length*2);
        foreach(byte value in values)
        {
            ulong remaining=value;
            do{byte b=(byte)(remaining&127);remaining>>=7;packed.Add(remaining==0?b:(byte)(b|128));}while(remaining!=0);
        }
        return packed.ToArray();
    }
}
