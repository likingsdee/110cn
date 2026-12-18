using System.Text;

namespace Serve100.Protocol;

public readonly record struct LocalAradWireMember(uint Server,uint Character,uint Mercenary);
public sealed record LocalAradWirePreset(string Name,IReadOnlyList<LocalAradWireMember> Members);

public static partial class LocalAdventurePackets
{
    public const ushort AradAbility=1795,AradEditPreset=1798,AradRenamePreset=1799,AradAbilitiesNotice=1878,AradPresetsNotice=1879;

    public static (uint Index,uint Rank) ReadAradAbility(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);
        var value=(reader.U32(),reader.U32());
        EndRequest(ref reader,8,16);
        return value;
    }

    public static (uint Slot,LocalAradWireMember[] Members) ReadAradPreset(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);
        uint slot=reader.U32();
        reader.Raw(21); // The client sends the displayed name here. Only C1799 changes it.
        var members=new LocalAradWireMember[4];
        for(int i=0;i<members.Length;i++)
        {
            uint mercenary=reader.U32();
            members[i]=new(reader.U32(),reader.U32(),mercenary);
        }
        EndRequest(ref reader,73,8);
        return (slot,members);
    }

    public static (uint Slot,string Name) ReadAradPresetName(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);
        uint slot=reader.U32();
        var bytes=reader.Block(20);
        EndRequest(ref reader,8+bytes.Length,8);
        string name;
        try{name=Text.GetString(bytes);}
        catch(DecoderFallbackException){throw new ProtocolException("Invalid Arad preset name encoding");}
        if(name.Length is 0 or >9||name.Any(char.IsControl))throw new ProtocolException("Invalid Arad preset name");
        return (slot,name);
    }

    public static byte[] AradAbilities(uint remaining,IReadOnlyList<ushort> ranks)
    {
        if(ranks.Count!=4)throw new ProtocolException("Arad abilities require four ranks");
        var writer=new PacketWriter().U32(remaining);
        foreach(ushort rank in ranks)writer.U16(rank);
        return writer.Bytes();
    }

    public static byte[] AradPresets(IReadOnlyList<LocalAradWirePreset> rows)
    {
        if(rows.Count>10)throw new ProtocolException("Too many Arad presets");
        var writer=new PacketWriter().U32((uint)rows.Count);
        for(int i=0;i<rows.Count;i++)
        {
            var row=rows[i];
            var name=new byte[21];
            if(row.Members.Count!=4||Text.GetByteCount(row.Name)>20)throw new ProtocolException("Invalid Arad preset row");
            Text.GetBytes(row.Name,name);
            writer.U32((uint)i).Raw(name);
            foreach(var member in row.Members)writer.U32(member.Mercenary).U32(member.Server).U32(member.Character);
        }
        return writer.Bytes();
    }
}
