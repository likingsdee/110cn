namespace Serve100.Protocol;

public sealed record LocalOculusCreateRequest(byte TitleStyleRaw,byte HeaderRaw,byte[] TitleBytes,
    byte ModeDerivedRaw,uint DungeonIndex,byte Difficulty,ushort DetailRaw6,byte DetailRaw8,
    byte SemiRaidType,ushort SemiRaidMode,byte OptionsRaw);
public readonly record struct LocalOculusRoomView(byte StateRaw,uint MonsterIndex,byte FlagRaw);

// The names below identify native storage offsets, not inferred gameplay rules.
// No raw field has an implicit default: the caller must supply its chosen projection.
public readonly record struct LocalOculusPartyHeaderRaw(byte Raw2,byte Raw4,byte Raw5);
public readonly record struct LocalOculusPartyDetailRaw(byte Raw0,byte Raw5A,byte Raw3,ushort Raw6,
    byte Raw8,byte Raw64,byte Raw6D,byte Raw6E,byte Raw77,uint Raw7C,byte Raw228,byte Raw22C,
    byte Raw230,byte Raw239,byte Raw78);
public readonly record struct LocalOculusPartyMemberRaw(byte RawC5,byte RawBySlotB8,
    byte RawByOrdinalC0,byte RawA7,byte RawBySlotA0,byte Raw90,uint RawU32);
public readonly record struct LocalOculusPartyPostRaw(byte Raw5A,byte Raw50,byte ResetDungeonFlag,
    byte Raw64,byte Raw6D,byte Raw6E,byte Raw77,byte Raw239,byte Raw78);

/// <summary>
/// The frozen N9 branch contains one known self member at slot0. ChannelGroup and
/// ChannelIndex must be the current native N1 field7/field8 identity; SelfUid must
/// already identify the local member. A foreign identity requires a different,
/// variable actor-metadata branch and cannot use this projection.
/// </summary>
public sealed record LocalOculusPartySelfView(ushort HeaderWordRaw,ushort PartyIndex,
    byte ChannelGroup,byte ChannelIndex,byte SelfSlot,ushort SelfUid,uint DungeonIndex,
    byte Difficulty,byte TitleStyleRaw,byte SemiRaidType,ushort SemiRaidMode,
    LocalOculusPartyHeaderRaw HeaderRaw,LocalOculusPartyDetailRaw DetailRaw,
    LocalOculusPartyMemberRaw MemberRaw,LocalOculusPartyPostRaw PostRaw)
{
    // Native encoded bytes, not UTF-16 storage or server-transcoded UTF-8.
    public ReadOnlyMemory<byte> TitleBytes {get;init;}
}

/// <summary>
/// Matching-client decoded bodies, without frame headers or cipher padding.
/// Static sender/consumer evidence does not establish an observed client UI result.
/// </summary>
public static class LocalOculusPackets
{
    public const byte RequestClass=1,NotificationClass=0;
    public const ushort CreateOpcode=12,FailOpcode=1735,StartOpcode=1736,
        CountersOpcode=1769,RoomsOpcode=1770,StateOpcode=1771,PartyOpcode=9;
    public const int CreateFixedBytes=19,MaximumCreateTitleBytes=WireRules.MaximumFrameBytes-CreateFixedBytes,
        CounterModes=7,CountersBytes=22,RoomColumns=10,RoomRows=6,RoomsBytes=360,
        StateBytes=15,PartySelfBytes=70;

    // Native022B0DA8..022B0E92: U8/U8/U32-byte-length/title followed by the
    // complete thirteen-byte tail. Retain encoded title bytes and unknown fields;
    // character decoding and supported Oculus settings belong to the caller.
    public static LocalOculusCreateRequest ReadCreate(ReadOnlySpan<byte> body)
    {
        if(body.Length<CreateFixedBytes || body.Length>WireRules.MaximumFrameBytes)
            throw new ProtocolException("Oculus12 requires a complete bounded 19+N byte body");
        var reader=new PacketReader(body);
        byte style=reader.U8(),header=reader.U8();
        byte[] title=reader.Block(MaximumCreateTitleBytes).ToArray();
        var result=new LocalOculusCreateRequest(style,header,title,reader.U8(),reader.U32(),
            reader.U8(),reader.U16(),reader.U8(),reader.U8(),reader.U16(),reader.U8());
        reader.End();return result;
    }

    // Native007834F0..00783505 and025D46A6..025D46BB immediately send the
    // newly built command; neither sender appends an application-body field.
    public static void ReadFail(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("Oculus1735 has an empty decoded body");}
    public static void ReadStart(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("Oculus1736 has an empty decoded body");}

    // Native kind3 UI514 close:038AE513..038AE538 ->02B563B0.
    // Builder02B563CB..02B563EF writes exactly one U8(1). No native ACK
    // consumer is required; the next server notification is the result entry.
    public static void ReadMovieCompleted(ReadOnlySpan<byte> body)
    {if(body.Length!=1||body[0]!=1)throw new ProtocolException("Oculus1645 requires the native movie-close byte1");}

    // Native class1 registrations03393262/03393279 bind1736/1735.
    // Their consumers take only the common result/error envelope;1735 also
    // clears the native send-once lock even when the result is a rejection.
    public static byte[] CommandAccepted()=>[1];
    public static byte[] CommandRejected(ushort error=0)=>new PacketWriter(3).U8(0).U16(error).Bytes();

    // Native025CADA0 copies all22 bytes. Daily/weekly getters sign-extend
    // the first two groups. Group2's gameplay meaning remains unproved.
    public static byte[] Counters(ReadOnlySpan<sbyte> dailyUsed,ReadOnlySpan<sbyte> weeklyUsed,
        ReadOnlySpan<sbyte> rawCounterGroup2,byte qualificationRaw)
    {
        if(dailyUsed.Length!=CounterModes || weeklyUsed.Length!=CounterModes || rawCounterGroup2.Length!=CounterModes)
            throw new ProtocolException("Oculus1769 requires three groups of seven signed bytes");
        var writer=new PacketWriter(CountersBytes);
        foreach(sbyte value in dailyUsed)writer.U8(unchecked((byte)value));
        foreach(sbyte value in weeklyUsed)writer.U8(unchecked((byte)value));
        foreach(sbyte value in rawCounterGroup2)writer.U8(unchecked((byte)value));
        return writer.U8(qualificationRaw).Bytes();
    }

    // Native025CABF0 reads all60 cells in row-major order (Y0..5,X0..9).
    // Each cell is U8 stateRaw/U32 monsterIndex/U8 flagRaw, without counts.
    public static byte[] Rooms(IReadOnlyList<LocalOculusRoomView> rooms)
    {
        if(rooms is null || rooms.Count!=RoomColumns*RoomRows)
            throw new ProtocolException("Oculus1770 requires a complete 10x6 room snapshot");
        var writer=new PacketWriter(RoomsBytes);
        foreach(var room in rooms)writer.U8(room.StateRaw).U32(room.MonsterIndex).U8(room.FlagRaw);
        return writer.Bytes();
    }

    // Native025CAE70: byte8 is prayer progress, not floor. Result value's
    // unit and full semantics remain unknown and are deliberately kept raw.
    public static byte[] State(uint state,uint resultSubtypeRaw,byte prayerProgress,
        byte totalReviveCoins,byte usedReviveCoins,uint resultValueRaw)
        =>new PacketWriter(StateBytes).U32(state).U32(resultSubtypeRaw).U8(prayerProgress)
            .U8(totalReviveCoins).U8(usedReviveCoins).U32(resultValueRaw).Bytes();

    // Native03407020's same-identity, updateKind0, one-self branch.
    // Style0 calls04FB41D0, which always reads a U32 byte length before
    // selecting the localized fallback for an empty title. Other styles skip it.
    public static byte[] PartySelf(LocalOculusPartySelfView view)
    {
        if(view is null || view.SelfSlot!=0 || view.SemiRaidType!=6)
            throw new ProtocolException("Oculus9 requires the frozen slot0 self-member and semiRaidType6 branch");
        return LocalPartyPackets.Self(view);
    }

    // The paired SceneCompatSites suppresses 27 native bytes without consuming
    // the wire. Its034083D0 shim retains the already decoded Oculus type6.
    // Keep the complete native builder above distinct from this actual profile.
    public static byte[] PartySelfLauncher(LocalOculusPartySelfView view)
    {
        byte[] native=PartySelf(view);
        int titlePrefix=view.TitleStyleRaw==0?4+view.TitleBytes.Length:0;
        foreach(var (offset,length) in new[]{(10,2),(27+titlePrefix,13),(58+titlePrefix,4),(63+titlePrefix,2)})
            if(native.AsSpan(offset,length).IndexOfAnyExcept((byte)0)>=0)
                throw new ProtocolException("Paired Oculus9 cannot represent nonzero skipped extension fields");
        return new PacketWriter(43+titlePrefix).Raw(native.AsSpan(0,10)).Raw(native.AsSpan(12,15+titlePrefix))
            .Raw(native.AsSpan(40+titlePrefix,14)).Raw(native.AsSpan(55+titlePrefix,3))
            .Raw(native.AsSpan(69+titlePrefix,1)).Bytes();
    }
}
