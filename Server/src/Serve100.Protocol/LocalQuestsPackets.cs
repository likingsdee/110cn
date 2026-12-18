using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalQuestTriggerDto(ushort Id,byte Trigger,byte Increment)
{ public bool HasExplicitTrigger {get;init;} }
public sealed record LocalQuestCompleteDto(ushort Id,ushort Selection,ushort Multiplier,ushort Tail);
public sealed record LocalActiveQuestWire(ushort Id,uint Remaining);
public sealed record LocalQuestAcceptItemWire(ushort Slot,uint Template,uint Count);
public static class LocalQuestsPackets
{
    public static ushort ReadId(ReadOnlySpan<byte> body,ushort opcode)
    {
        if(body.Length==2)return BinaryPrimitives.ReadUInt16LittleEndian(body);
        if(body.Length==4&&BinaryPrimitives.ReadUInt16LittleEndian(body)==opcode)return BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
        throw new ProtocolException("Quest identity request boundary mismatch");
    }
    public static LocalQuestTriggerDto ReadTrigger(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (6 or 7)||BinaryPrimitives.ReadUInt16LittleEndian(body)!=33)throw new ProtocolException("Quest trigger boundary mismatch");
        if(body[^1]!=0)throw new ProtocolException("Quest trigger tail must be zero");
        // The native writer omits its internal FF trigger sentinel. A six-byte
        // callback therefore contains increment then tail, not trigger then increment.
        return body.Length==6
            ?new(BinaryPrimitives.ReadUInt16LittleEndian(body[2..]),0,body[4])
            :new(BinaryPrimitives.ReadUInt16LittleEndian(body[2..]),body[4],body[5]){HasExplicitTrigger=true};
    }
    public static LocalQuestCompleteDto ReadComplete(ReadOnlySpan<byte> body)
    {
        if(body.Length!=10||BinaryPrimitives.ReadUInt16LittleEndian(body)!=34)throw new ProtocolException("Quest completion boundary mismatch");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body[2..]),BinaryPrimitives.ReadUInt16LittleEndian(body[4..]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[6..]),BinaryPrimitives.ReadUInt16LittleEndian(body[8..]));
    }
    public static byte[] Accepted(ushort id,uint remaining,IReadOnlyList<LocalQuestAcceptItemWire>? items=null)
    {
        items??=[];
        if(items.Count>56||items.Any(i=>i.Slot is <177 or >232||i.Template==0||i.Count==0)
            ||items.Select(i=>i.Slot).Distinct().Count()!=items.Count)throw new ProtocolException("Invalid quest acceptance item rows");
        var writer=new PacketWriter(8+items.Count*10).U8(1).U16(id).U32(remaining).U8((byte)items.Count);
        foreach(var item in items)writer.U16(item.Slot).U32(item.Template).U32(item.Count);
        return writer.Bytes();
    }
    public static byte[] Abandoned(ushort id)=>new PacketWriter(3).U8(1).U16(id).Bytes();
    public static byte[] Triggered(ushort id,uint remaining)=>new PacketWriter(7).U8(1).U16(id).U32(remaining).Bytes();
    public static byte[] Completed(ushort id,uint experience)=>new PacketWriter(11).U8(1).U16(id).U8(0).U32(experience).U8(0).U8(0).U8(0).Bytes();
    public static byte[] TrainingCompleted(ushort id,uint experience)=>new PacketWriter(10).U8(1).U16(id).U8(0).U32(experience).U8(0).U8(29).Bytes();
    public static byte[] AwakeningCompleted(ushort id,uint experience,byte stage,IReadOnlyList<LocalSkillWireRow> skills)
    {
        if(stage is <1 or >3||skills.Count>255||skills.Any(row=>row.Slot>254||row.Id==0||row.Level==0)
            ||skills.Select(row=>row.Id).Distinct().Count()!=skills.Count||skills.Select(row=>row.Slot).Distinct().Count()!=skills.Count)
            throw new ProtocolException("Invalid awakening completion projection");
        // Quest reward type [awakening type] is native kind2 for every stage.
        // Kind20 is [expert job], not a second-awakening discriminator.
        var writer=new PacketWriter(13+skills.Count*8).U8(1).U16(id).U8(0).U32(experience).U8(0).U8(2).U8(stage);
        for(int preset=0;preset<2;preset++)
        {
            writer.U8((byte)skills.Count);
            foreach(var row in skills.OrderBy(row=>row.Id))writer.U8((byte)row.Slot).U16(row.Id).U8(row.Level);
        }
        return writer.Bytes();
    }
    public static byte[] Rejected(ushort error=7)=>new PacketWriter(3).U8(0).U16(error).Bytes();
    public static byte[] Active(IReadOnlyList<LocalActiveQuestWire> rows)
    {
        if(rows.Count>20 || rows.Any(r=>r.Id is 0 or >=30000) || rows.Select(r=>r.Id).Distinct().Count()!=rows.Count)throw new ProtocolException("Quest active projection exceeds native bounds");
        var w=new PacketWriter(4+rows.Count*6).U32((uint)rows.Count);foreach(var row in rows.OrderBy(r=>r.Id))w.U16(row.Id).U32(row.Remaining);return w.Bytes();
    }
    public static byte[] Available(byte level,IReadOnlyList<ushort> ids)
    {
        if(level==0 || ids.Any(id=>id is 0 or >=30000) || ids.Distinct().Count()!=ids.Count)throw new ProtocolException("Invalid quest manual projection");
        var p=new LocalGameplayProto().UInt(1,21).UInt(2,level);foreach(ushort id in ids.Order())p.UInt(4,id);byte[] body=p.Bytes();
        return new PacketWriter(body.Length+4).U32((uint)body.Length).Raw(body).Bytes();
    }
    public static byte[] Cleared(IReadOnlyDictionary<ushort,byte> rows)
    {
        var flags=new byte[30000];foreach(var row in rows){if(row.Key is 0 or >=30000 || row.Value==0)throw new ProtocolException("Invalid cleared quest flag");flags[row.Key]=row.Value;}
        return Compression.Compress(new PacketWriter(30004).U32(30000).Raw(flags).Bytes());
    }
}
