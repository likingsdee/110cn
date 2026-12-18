using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalAradConquestMemberView(uint Server,uint Character,uint Mercenary);
public sealed record LocalAradConquestRequest(int Zone,int Dungeon,LocalAradConquestMemberView[] Members);
public sealed record LocalAradConquestStageView(int Dungeon,int Scene,int Clears,int Status,int Score,
    int Start,int End,IReadOnlyList<byte> Attributes,IReadOnlyList<LocalAradConquestMemberView> Members,
    IReadOnlyList<KeyValuePair<int,int>> Rewards);
public sealed record LocalAradConquestZoneView(int Id,IReadOnlyList<LocalAradConquestStageView> Stages);
public sealed record LocalAradConquestView(int SelectedZone,int Now,IReadOnlyList<LocalAradConquestZoneView> Zones);
public static class LocalAradConquestPackets
{
    public static LocalAradConquestRequest Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        int size=opcode switch {1833=>104,1834 or 1835=>8,_=>throw new ProtocolException("Unknown conquest command")};
        if(body.Length!=size&&(opcode!=1834||body.Length!=16||body[size..].IndexOfAnyExcept((byte)0)>=0))
            throw new ProtocolException("Invalid conquest body length or padding");
        var reader=new PacketReader(body[..size]);
        int zone=unchecked((int)reader.U32()),dungeon=unchecked((int)reader.U32());
        var members=new LocalAradConquestMemberView[opcode==1833?8:0];
        for(int i=0;i<members.Length;i++)
        {
            uint mercenary=reader.U32(),server=reader.U32(),character=reader.U32();
            members[i]=new(server,character,mercenary);
        }
        reader.End();return new(zone,dungeon,members);
    }
    public static byte[] State(LocalAradConquestView view,bool client110=false)
    {
        const int zoneBytes=4008;
        int zoneCount=client110?3:2;
        var bytes=new byte[4+zoneBytes*zoneCount];
        void Put(int offset,int value)=>BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset),value);
        Put(0,view.SelectedZone);
        foreach(var zone in view.Zones)
        {
            if(zone.Id<1||zone.Id>zoneCount||zone.Stages.Count>10)throw new ProtocolException("Invalid conquest zone");
            int root=4+(zone.Id-1)*zoneBytes;Put(root,zone.Id);
            for(int i=0;i<zone.Stages.Count;i++)
            {
                var stage=zone.Stages[i];int slot=root+8+200*i,extra=root+2008+76*i;
                if(stage.Attributes.Count>5||stage.Members.Count>8||stage.Rewards.Count>8||stage.Status is <0 or >2)
                    throw new ProtocolException("Invalid conquest slot");
                Put(slot,zone.Id);Put(slot+8,stage.Dungeon);Put(slot+28,stage.Scene);Put(slot+32,stage.Score);
                Put(slot+40,stage.Clears);Put(slot+68,stage.Status);
                Put(extra,zone.Id);Put(extra+8,stage.Dungeon);
                for(int j=0;j<stage.Attributes.Count;j++)Put(slot+48+4*j,stage.Attributes[j]);
                if(stage.Status==1){Put(slot+12,stage.Start);Put(slot+16,stage.End);Put(slot+24,view.Now);}
                if(stage.Status!=0)
                    for(int j=0;j<stage.Members.Count;j++)
                    {
                        var m=stage.Members[j];int at=slot+72+12*j;
                        Put(at,checked((int)m.Mercenary));Put(at+4,checked((int)m.Server));Put(at+8,checked((int)m.Character));
                    }
                if(stage.Status==2)
                    for(int j=0;j<stage.Rewards.Count;j++)
                    {
                        var (id,count)=stage.Rewards[j];
                        Put(j<3?slot+176+4*j:extra+12+4*(j-3),id);
                        Put(j<3?slot+188+4*j:extra+32+4*(j-3),count);
                    }
            }
        }
        return bytes;
    }
    public static byte[] Counts(IReadOnlyList<(int Group,int Claims)> counts)
    {
        if(counts.Count>256)throw new ProtocolException("Conquest limit table is too large");
        var bytes=new byte[2048];
        for(int i=0;i<counts.Count;i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8*i),counts[i].Group);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8*i+4),counts[i].Claims);
        }
        return bytes;
    }
}
