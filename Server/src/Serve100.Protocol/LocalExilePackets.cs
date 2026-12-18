namespace Serve100.Protocol;

public readonly record struct LocalExileDungeonView(int DungeonIndex,byte RawA,byte RawB,byte RawC);
public sealed record LocalExileStateView(byte StateRaw,byte ResultSubtypeRaw,int RemainingSeconds,
    int ResultValueRaw,IReadOnlyList<LocalExileDungeonView> Dungeons);

/// <summary>Matching-client decoded bodies. Raw fields do not imply gameplay authority.</summary>
public static class LocalExilePackets
{
    public const byte RequestClass=1,NotificationClass=0,SemiRaidType=7;
    public const ushort StartOpcode=1816,FailOpcode=1735,CountersOpcode=1947,StateOpcode=1948;
    public const int CountersBytes=3,StateHeaderBytes=14,DungeonBytes=7;

    // Native009813DC..009813F1 constructs C1816 and sends without a writer.
    // C1735 is the shared SemiRaidManager sender007834F0..00783505.
    public static void ReadStart(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("Exile1816 has an empty decoded body");}
    public static void ReadFail(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("SemiRaid1735 has an empty decoded body");}

    // ACK1816 registration00004EEE ->0097CAA0 consumes only common success/error.
    public static byte[] CommandAccepted()=>[1];
    public static byte[] CommandRejected(ushort error=0)=>new PacketWriter(3).U8(0).U16(error).Bytes();

    // N1947:0097CAE0..0097CB79. The first two values are used counters:
    //0097EB61 and0097EE81 subtract them from resource limits. Third remains raw.
    public static byte[] Counters(byte dailyUsed,byte weeklyUsed,byte counterGroup2Raw)
        =>new PacketWriter(CountersBytes).U8(dailyUsed).U8(weeklyUsed).U8(counterGroup2Raw).Bytes();

    // N1948:0097CB80..0097D04C. Full snapshot; rows replace the previous list.
    // The I32 before row count also feeds shared result metadata; its unit is unknown.
    public static byte[] State(LocalExileStateView view)
    {
        if(view is null || view.Dungeons is null ||
            view.Dungeons.Count>(WireRules.MaximumFrameBytes-StateHeaderBytes)/DungeonBytes)
            throw new ProtocolException("Exile1948 requires a bounded complete dungeon snapshot");
        var writer=new PacketWriter(StateHeaderBytes+DungeonBytes*view.Dungeons.Count)
            .U8(view.StateRaw).U8(view.ResultSubtypeRaw).I32(view.RemainingSeconds)
            .I32(view.ResultValueRaw).I32(view.Dungeons.Count);
        foreach(var row in view.Dungeons)
            writer.I32(row.DungeonIndex).U8(row.RawA).U8(row.RawB).U8(row.RawC);
        return writer.Bytes();
    }

    public static LocalExileStateView ReadState(ReadOnlySpan<byte> body)
    {
        if(body.Length<StateHeaderBytes || body.Length>WireRules.MaximumFrameBytes)
            throw new ProtocolException("Exile1948 requires a bounded complete dungeon snapshot");
        var reader=new PacketReader(body);
        byte state=reader.U8(),subtype=reader.U8();
        int remaining=reader.I32(),result=reader.I32(),count=reader.I32();
        if(count<0 || count!=reader.Remaining/DungeonBytes || reader.Remaining%DungeonBytes!=0)
            throw new ProtocolException("Exile1948 dungeon count does not match its complete body");
        var rows=new LocalExileDungeonView[count];
        for(int i=0;i<count;i++)rows[i]=new(reader.I32(),reader.U8(),reader.U8(),reader.U8());
        reader.End();return new(state,subtype,remaining,result,rows);
    }
}
