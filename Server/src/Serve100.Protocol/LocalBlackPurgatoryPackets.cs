namespace Serve100.Protocol;

// Raw suffixes identify native manager offsets, not inferred gameplay meanings.
public readonly record struct LocalBlackPurgatoryStateView(byte StateRaw,byte ResultSubtypeRaw,
    int HeaderRaw,int RemainingSeconds,int Raw60,int Raw5C,int Raw58,int Raw50,int Raw54,
    int ResultValueRaw,byte Raw40,int Raw44);
public readonly record struct LocalBlackPurgatoryRawPair(int KeyRaw,int ValueRaw);
public sealed record LocalBlackPurgatoryApcEnterView(IReadOnlyList<LocalBlackPurgatoryRawPair> FirstRawEntries,
    IReadOnlyList<LocalBlackPurgatoryRawPair> SecondRawEntries);
public readonly record struct LocalBlackPurgatoryApcEntry(ushort UidRaw,int ApcIndexRaw,int UsedRaw,int TotalRaw);
public sealed record LocalBlackPurgatoryApcView(int ActiveApcIndexRaw,ushort ActiveUidRaw,
    IReadOnlyList<LocalBlackPurgatoryApcEntry> Entries);

/// <summary>Matching-client decoded bodies; static consumers do not prove a live UI result.</summary>
public static class LocalBlackPurgatoryPackets
{
    public const byte RequestClass=1,NotificationClass=0,SemiRaidType=8;
    public const ushort StartOpcode=1851,FailOpcode=1735,StateOpcode=2002,MonsterBreakinOpcode=2003,
        ApcEnterOpcode=2004,ObtainApcOpcode=2005;
    public const int StateBytes=39,MonsterBreakinBytes=5,ApcPairBytes=8,ObtainApcHeaderBytes=10,ApcEntryBytes=14;

    // Native006F1391..006F13A6 immediately sends C1851 with no body writer.
    public static void ReadStart(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("BlackPurgatory1851 has an empty decoded body");}
    public static void ReadFail(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("SemiRaid1735 has an empty decoded body");}

    // N2002:006EB970..006EBB37. HeaderRaw is read but unused in this consumer.
    // RemainingSeconds is multiplied by1000. No variable or conditional tail exists.
    public static byte[] State(LocalBlackPurgatoryStateView view)
        =>new PacketWriter(StateBytes).U8(view.StateRaw).U8(view.ResultSubtypeRaw)
            .I32(view.HeaderRaw).I32(view.RemainingSeconds).I32(view.Raw60).I32(view.Raw5C)
            .I32(view.Raw58).I32(view.Raw50).I32(view.Raw54).I32(view.ResultValueRaw)
            .U8(view.Raw40).I32(view.Raw44).Bytes();

    public static LocalBlackPurgatoryStateView ReadState(ReadOnlySpan<byte> body)
    {
        if(body.Length!=StateBytes)throw new ProtocolException("BlackPurgatory2002 requires exactly39 bytes");
        var reader=new PacketReader(body);
        return new(reader.U8(),reader.U8(),reader.I32(),reader.I32(),reader.I32(),reader.I32(),
            reader.I32(),reader.I32(),reader.I32(),reader.I32(),reader.U8(),reader.I32());
    }

    // N2003:006EBB40..006EBC6D reads exactly five U8 values. The temporary
    // bool vector is then destroyed, so preserve raw values without naming flags.
    public static byte[] MonsterBreakin(ReadOnlySpan<byte> flagsRaw)
    {
        if(flagsRaw.Length!=MonsterBreakinBytes)
            throw new ProtocolException("BlackPurgatory2003 requires exactly five raw bytes");
        return flagsRaw.ToArray();
    }
    public static byte[] ReadMonsterBreakin(ReadOnlySpan<byte> body)=>MonsterBreakin(body);

    // N2004:006EB580..006EB965 reads both counted I32/I32 lists, then installs
    // their combined map at manager+108. The two wire list roles remain unknown.
    public static byte[] ApcEnter(IReadOnlyList<LocalBlackPurgatoryRawPair> firstRawEntries,
        IReadOnlyList<LocalBlackPurgatoryRawPair> secondRawEntries)
    {
        if(firstRawEntries is null || secondRawEntries is null ||
            (long)firstRawEntries.Count+secondRawEntries.Count>(WireRules.MaximumFrameBytes-8)/ApcPairBytes)
            throw new ProtocolException("BlackPurgatory2004 requires two bounded complete lists");
        var writer=new PacketWriter(8+ApcPairBytes*(firstRawEntries.Count+secondRawEntries.Count));
        WritePairs(writer,firstRawEntries);WritePairs(writer,secondRawEntries);return writer.Bytes();
    }
    public static LocalBlackPurgatoryApcEnterView ReadApcEnter(ReadOnlySpan<byte> body)
    {
        if(body.Length<8 || body.Length>WireRules.MaximumFrameBytes)
            throw new ProtocolException("BlackPurgatory2004 requires two bounded complete lists");
        var reader=new PacketReader(body);
        var first=ReadPairs(ref reader,4);var second=ReadPairs(ref reader,0);
        reader.End();return new(first,second);
    }

    // N2005:006EBC80..006EC0BD reads I32/U16/U32 and U16/I32/I32/I32 rows.
    // Native stores TotalRaw-UsedRaw; accepting a packet never grants APC state.
    public static byte[] ObtainApc(LocalBlackPurgatoryApcView view)
    {
        if(view is null || view.Entries is null ||
            view.Entries.Count>(WireRules.MaximumFrameBytes-ObtainApcHeaderBytes)/ApcEntryBytes)
            throw new ProtocolException("BlackPurgatory2005 requires a bounded complete APC list");
        var writer=new PacketWriter(ObtainApcHeaderBytes+ApcEntryBytes*view.Entries.Count)
            .I32(view.ActiveApcIndexRaw).U16(view.ActiveUidRaw).U32((uint)view.Entries.Count);
        foreach(var row in view.Entries)
            writer.U16(row.UidRaw).I32(row.ApcIndexRaw).I32(row.UsedRaw).I32(row.TotalRaw);
        return writer.Bytes();
    }
    public static LocalBlackPurgatoryApcView ReadObtainApc(ReadOnlySpan<byte> body)
    {
        if(body.Length<ObtainApcHeaderBytes || body.Length>WireRules.MaximumFrameBytes)
            throw new ProtocolException("BlackPurgatory2005 requires a bounded complete APC list");
        var reader=new PacketReader(body);
        int active=reader.I32();ushort uid=reader.U16();uint count=reader.U32();
        if(count!=(uint)(reader.Remaining/ApcEntryBytes) || reader.Remaining%ApcEntryBytes!=0)
            throw new ProtocolException("BlackPurgatory2005 APC count does not match its complete body");
        var rows=new LocalBlackPurgatoryApcEntry[(int)count];
        for(int i=0;i<rows.Length;i++)rows[i]=new(reader.U16(),reader.I32(),reader.I32(),reader.I32());
        reader.End();return new(active,uid,rows);
    }

    private static void WritePairs(PacketWriter writer,IReadOnlyList<LocalBlackPurgatoryRawPair> rows)
    {
        writer.U32((uint)rows.Count);
        foreach(var row in rows)writer.I32(row.KeyRaw).I32(row.ValueRaw);
    }
    private static LocalBlackPurgatoryRawPair[] ReadPairs(ref PacketReader reader,int reservedTail)
    {
        uint count=reader.U32();
        if(reader.Remaining<reservedTail || count>(uint)((reader.Remaining-reservedTail)/ApcPairBytes))
            throw new ProtocolException("BlackPurgatory2004 list count exceeds the complete body");
        var rows=new LocalBlackPurgatoryRawPair[(int)count];
        for(int i=0;i<rows.Length;i++)rows[i]=new(reader.I32(),reader.I32());
        return rows;
    }
}
