namespace Serve100.Protocol;

public sealed record LocalRaidCreateRequest(byte RaidType,byte[] TitleBytes,byte SingleRaw,byte HardRaw,
    byte SingleSubtypeRaw,byte RecruitRolesRaw);
public sealed record LocalRaidModifyRequest(byte RaidType,byte[] TitleBytes,byte OptionRaw);
public sealed record LocalRaidWaitingRequest(byte ActionRaw,byte RaidType);
public sealed record LocalRaidSelectRewardCardRequest(byte CardKindRaw,byte SlotRaw);
public sealed record LocalRaidManagerRequest(uint ActionRaw,uint MemberUidRaw,uint ValueRaw);
public sealed record LocalRaidSymbolRequest(uint KeyRaw,uint ValueRaw,byte ModeRaw);
public sealed record LocalRaidPreyTargetRequest(uint ActionRaw,uint PartySlotRaw,uint AreaKeyRaw);
public sealed record LocalRaidPairView(uint Key,uint Value);
public sealed record LocalRaidMemberPrefixView(sbyte Raw30,byte Raw34,byte Raw35,byte Raw36,uint Raw38,
    byte Raw3C,byte Raw3D,byte Raw40,uint Raw44,ushort Raw48,uint Raw4A,byte DiscardedRaw);
public sealed record LocalRaidMemberStatusView(byte Raw78,ushort Raw7A,uint Raw7C);
public sealed record LocalRaidMemberTailView(byte Raw98Bool,byte RawA8Bool,uint Raw9C,byte Raw99EqualsOne,
    ushort RawA0,byte RawA2,uint RawA4,byte RawB8,byte RawBC,byte RawC0,uint RawAC,uint RawB0,byte RawB4Bool);
public sealed record LocalRaidMemberView(ushort Id,byte MatchRaw04,byte[] NameBytes,LocalRaidMemberPrefixView Prefix,
    byte[] SecondaryNameBytes,LocalRaidMemberStatusView Status,IReadOnlyList<LocalRaidPairView> Pairs,LocalRaidMemberTailView Tail);
public sealed record LocalRaidMetadataFlagsView(byte SingleRaw,byte HardRaw,byte Raw13B,byte Raw13C,byte Raw13D,
    byte Raw13E,byte Raw13F,byte Raw141,byte RecruitRolesRaw,byte Raw145,byte Raw142,byte Raw146);
public sealed record LocalRaidMetadataView(uint Id,byte[] TitleBytes,byte RaidType,byte StateRaw,byte SubstateRaw,
    uint Raw40,LocalRaidMetadataFlagsView Flags,LocalRaidMemberView Leader);
public sealed record LocalRaidListRow(LocalRaidMetadataView Metadata,byte ListRaw110);
public sealed record LocalRaidSearchRequest(byte Kind,uint Offset,byte SortRaw,byte DirectionRaw,
    byte ChannelFilterRaw,byte RecruitingFilterRaw,byte Roles,byte[] Title);
public sealed record LocalRaidCostRow(ushort Key,byte ValueRawA,ushort ValueRawB);
public sealed record LocalRaidStatusTail(byte Raw110,byte Raw13C,byte Raw13D,byte Raw13E,byte Raw13F,
    byte Raw141,byte Raw142,byte Raw145);

/// <summary>Matching C1 native raid grammar. Raw fields do not grant gameplay or asset qualification.</summary>
public static class LocalRaidPackets
{
    public const ushort EntryCostOpcode=650,SelectRewardCardOpcode=652,SymbolRequestOpcode=654,CreateOpcode=656,LeaveOpcode=657,StartOpcode=658,
        WaitingOpcode=659,RejoinOpcode=660,ModifyRequestOpcode=662,StateOpcode=574,ListOpcode=577,ModifyOpcode=578,
        PrepareOpcode=581,CostInfoOpcode=585,ManagerOpcode=661,DisconnectInfoOpcode=823,SearchReadyOpcode=1220,
        SearchOpcode=825,SearchResultsOpcode=743,WaitingListOpcode=742,PreyNoticeOpcode=1583,PreyTargetOpcode=1634;
    public const int MemberFixedBytes=70,MetadataFixedBytes=97,MemberFixedBytes110=71,MetadataFixedBytes110=98,MaximumTextBytes=255,MaximumSecondaryNameBytes=16;

    // 0318E262..0318E303 writes type, length-prefixed encoded text and four U8 fields.
    // Preserve encoded bytes. The native conversion uses the current code page, not a fixed UTF8 contract.
    public static LocalRaidCreateRequest ReadCreate(ReadOnlySpan<byte> body)
    {
        if(body.Length<9||body.Length>WireRules.MaximumFrameBytes)throw new ProtocolException("Raid656 requires its complete bounded body");
        var reader=new PacketReader(body);byte type=reader.U8();var title=reader.Block(MaximumTextBytes).ToArray();
        var result=new LocalRaidCreateRequest(type,title,reader.U8(),reader.U8(),reader.U8(),reader.U8());
        reader.End();return result;
    }
    // Native 110CN C656 (0x3da19a2) appends one extra trailing U8 after RecruitRolesRaw (also tolerates 100-cap bodies without it).
    public static LocalRaidCreateRequest ReadCreate110(ReadOnlySpan<byte> body)
    {
        if(body.Length<9||body.Length>WireRules.MaximumFrameBytes)throw new ProtocolException("110CN Raid656 requires its complete bounded body");
        var reader=new PacketReader(body);byte type=reader.U8();var title=reader.Block(MaximumTextBytes).ToArray();
        var result=new LocalRaidCreateRequest(type,title,reader.U8(),reader.U8(),reader.U8(),reader.U8());
        if(reader.Remaining==1)_=reader.U8();
        reader.End();return result;
    }
    // 0318D12C..0318D18E: type / encoded title / one raw option.
    public static LocalRaidModifyRequest ReadModify(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);byte type=reader.U8();var title=reader.Block(MaximumTextBytes).ToArray();
        var result=new LocalRaidModifyRequest(type,title,reader.U8());reader.End();return result;
    }
    // Native 110CN C662 (0x3da0337) appends one extra trailing U8 after OptionRaw (also tolerates 100-cap bodies without it).
    public static LocalRaidModifyRequest ReadModify110(ReadOnlySpan<byte> body)
    {
        if(body.Length<6||body.Length>WireRules.MaximumFrameBytes)throw new ProtocolException("110CN Raid662 requires its complete bounded body");
        var reader=new PacketReader(body);byte type=reader.U8();var title=reader.Block(MaximumTextBytes).ToArray();
        var result=new LocalRaidModifyRequest(type,title,reader.U8());
        if(reader.Remaining==1)_=reader.U8();
        reader.End();return result;
    }
    public static ushort ReadLeave(ReadOnlySpan<byte> body)
    {var reader=new PacketReader(body);ushort uid=reader.U16();reader.End();return uid;}
    public static byte ReadEntryCost(ReadOnlySpan<byte> body)
    {var reader=new PacketReader(body);byte requestKindRaw=reader.U8();reader.End();return requestKindRaw;}
    public static LocalRaidWaitingRequest ReadWaiting(ReadOnlySpan<byte> body)
    {var reader=new PacketReader(body);var value=new LocalRaidWaitingRequest(reader.U8(),reader.U8());reader.End();return value;}
    public static LocalRaidManagerRequest ReadManager(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);var value=new LocalRaidManagerRequest(reader.U32(),reader.U32(),reader.U32());
        reader.End();return value;
    }
    // 02D537C0..02D5383F writes U32 key/U32 value/U8 mode and refuses
    // mode>=3. Preserve the full unsigned bits; the real owner separately
    // qualifies the key, operation and current run. This decoder applies none.
    public static LocalRaidSymbolRequest ReadSymbol(ReadOnlySpan<byte> body)
    {
        if(body.Length!=9)throw new ProtocolException("Raid654 requires exactly nine decoded bytes");
        var reader=new PacketReader(body);var value=new LocalRaidSymbolRequest(reader.U32(),reader.U32(),reader.U8());
        reader.End();
        if(value.ModeRaw>=3)throw new ProtocolException("Raid654 mode is outside the matching native sender enum");
        return value;
    }
    // 02D444F9..02D4451D sends the header directly, without application fields.
    public static void ReadStart(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("Raid658 has an empty decoded body");}
    // 01D4C62E..01D4C688 / 02B6C34E..02B6C3A8 writes U8 cardKindRaw + U8 slotRaw.
    public static LocalRaidSelectRewardCardRequest ReadSelectRewardCard(ReadOnlySpan<byte> body)
    {
        if(body.Length!=2)throw new ProtocolException("Raid652 requires exactly two decoded bytes");
        var reader=new PacketReader(body);var value=new LocalRaidSelectRewardCardRequest(reader.U8(),reader.U8());
        reader.End();return value;
    }
    // 033FAC13..033FAC28 / 03410131..03410146 writes U32 raidId.
    public static uint ReadRejoin(ReadOnlySpan<byte> body)
    {
        if(body.Length!=4)throw new ProtocolException("Raid660 requires its four-byte wire raid ID");
        var reader=new PacketReader(body);uint raidId=reader.U32();reader.End();return raidId;
    }
    // 0340FFA0..0340FFF2 reads U32 raidId + U8 raidType + U16 remainSeconds.
    public static byte[] DisconnectInfo(uint raidId,byte raidType,ushort remainSeconds)
        =>new PacketWriter(7).U32(raidId).U8(raidType).U16(remainSeconds).Bytes();
    // 02346B60..02346BD2 sends U32 action / U32 partySlot / U32 areaKey on class1 opcode 1634 (0x662).
    public static LocalRaidPreyTargetRequest ReadPreyTarget(ReadOnlySpan<byte> body)
    {
        if(body.Length!=12)throw new ProtocolException("Raid1634 requires exactly twelve decoded bytes");
        var reader=new PacketReader(body);var value=new LocalRaidPreyTargetRequest(reader.U32(),reader.U32(),reader.U32());
        reader.End();return value;
    }

    public static uint ComposeId(ushort index,byte channel,byte group)
        =>(uint)index|((uint)channel<<16)|((uint)group<<24);
    public static byte[] CreateAccepted(uint id)=>new PacketWriter(5).U8(1).U32(id).Bytes();
    public static byte[] LeaveAccepted(byte notificationRaw)=>new PacketWriter(2).U8(1).U8(notificationRaw).Bytes();
    public static byte[] Accepted()=>[1];
    public static byte[] Rejected(ushort error)=>new PacketWriter(3).U8(0).U16(error).Bytes();
    public static byte[] StartRejected(ushort error,IReadOnlyList<uint>? details=null)
    {
        var writer=new PacketWriter().U8(0).U16(error);
        if(error is 17 or 217)
        {
            if(details is null)throw new ProtocolException("Raid658 rejection requires its native detail array");
            writer.U32(checked((uint)details.Count));foreach(uint value in details)writer.U32(value);
        }
        else if(details is {Count:>0})throw new ProtocolException("Raid658 rejection has an unexpected detail array");
        return writer.Bytes();
    }
    // N581 consumes the current raid/resource state; it does not read a packet body.
    public static byte[] Prepare()=>[];
    // N574 is U8 / signed I8. N582's consumer is not established and is not fabricated here.
    public static byte[] State(byte stateRaw,sbyte substateRaw)=>[stateRaw,unchecked((byte)substateRaw)];
    // N1583 (0x62F) subtype 4 at 0233E0B0..0233E380 reads U32(4) / U32 action / U32 partySlot / U32 areaKey.
    public static byte[] PreyTargetNotice(uint actionRaw,uint partySlotRaw,uint areaKeyRaw)
        =>new PacketWriter(16).U32(4).U32(actionRaw).U32(partySlotRaw).U32(areaKeyRaw).Bytes();
    public static byte[] Costs(IReadOnlyList<LocalRaidCostRow> rows)
    {
        var writer=new PacketWriter().U32(checked((uint)rows.Count));
        foreach(var row in rows)writer.U16(row.Key).U8(row.ValueRawA).U16(row.ValueRawB);
        return writer.Bytes();
    }
    public static byte[] List(IReadOnlyList<LocalRaidListRow> rows)=>List(rows,client110:false);
    public static byte[] List110(IReadOnlyList<LocalRaidListRow> rows)=>List(rows,client110:true);
    public static byte[] List(IReadOnlyList<LocalRaidListRow> rows,bool client110)
    {
        var writer=new PacketWriter().U32(checked((uint)rows.Count));
        foreach(var row in rows){Metadata(writer,row.Metadata,client110);writer.U8(row.ListRaw110);}
        return writer.Bytes();
    }
    public static LocalRaidSearchRequest ReadSearch(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);byte kind=reader.U8();
        if(kind==1){reader.End();return new(kind,0,0,0,0,0,0,[]);}
        if(kind!=0)throw new ProtocolException("Unknown raid search kind");
        uint offset=reader.U32();byte sort=reader.U8(),direction=reader.U8(),channel=reader.U8(),
            recruiting=reader.U8(),roles=reader.U8();
        // 02D52C91 copies the entire 12-byte native filter, including three uninitialized alignment bytes.
        reader.Raw(3);var title=reader.Block(MaximumTextBytes).ToArray();reader.End();
        return new(kind,offset,sort,direction,channel,recruiting,roles,title);
    }
    public static byte[] SearchResults(uint total,IReadOnlyList<LocalRaidListRow> rows)=>SearchResults(total,rows,client110:false);
    public static byte[] SearchResults110(uint total,IReadOnlyList<LocalRaidListRow> rows)=>SearchResults(total,rows,client110:true);
    public static byte[] SearchResults(uint total,IReadOnlyList<LocalRaidListRow> rows,bool client110)
    {
        if(rows.Count>33||rows.Count>total)throw new ProtocolException("Raid search page exceeds the result window");
        var writer=new PacketWriter().U32(total).U32(total).U32(checked((uint)rows.Count));
        foreach(var row in rows)
        {
            Metadata(writer,row.Metadata,client110);writer.U8(row.ListRaw110);
            // 02D3DC60 consumes a class marker and an opaque DWORD for each real member.
            // No dealer/support classification is owned by the recruiting roster.
            for(int i=0;i<row.ListRaw110;i++)writer.U8(0).U32(0);
        }
        return writer.Bytes();
    }
    public static byte[] Created(LocalRaidMetadataView raid,IReadOnlyList<LocalRaidMemberView> members)=>Created(raid,members,client110:false);
    public static byte[] Created110(LocalRaidMetadataView raid,IReadOnlyList<LocalRaidMemberView> members)=>Created(raid,members,client110:true);
    public static byte[] Created(LocalRaidMetadataView raid,IReadOnlyList<LocalRaidMemberView> members,bool client110)
    {
        var writer=Header(raid.Id,0);Metadata(writer,raid,client110);Members(writer,members,client110);return writer.Bytes();
    }
    public static byte[] Removed(uint id)=>Header(id,1).Bytes();
    public static byte[] MetadataChanged(LocalRaidMetadataView raid)=>MetadataChanged(raid,client110:false);
    public static byte[] MetadataChanged110(LocalRaidMetadataView raid)=>MetadataChanged(raid,client110:true);
    public static byte[] MetadataChanged(LocalRaidMetadataView raid,bool client110)
    {var writer=Header(raid.Id,2);Metadata(writer,raid,client110);return writer.Bytes();}
    public static byte[] MembersChanged(uint id,IReadOnlyList<LocalRaidMemberView> members)=>MembersChanged(id,members,client110:false);
    public static byte[] MembersChanged110(uint id,IReadOnlyList<LocalRaidMemberView> members)=>MembersChanged(id,members,client110:true);
    public static byte[] MembersChanged(uint id,IReadOnlyList<LocalRaidMemberView> members,bool client110)
    {var writer=Header(id,3);Members(writer,members,client110);return writer.Bytes();}
    public static byte[] StatusChanged(uint id,LocalRaidStatusTail state)=>Header(id,4).U8(state.Raw110)
        .U8(state.Raw13C).U8(state.Raw13D).U8(state.Raw13E).U8(state.Raw13F).U8(state.Raw141).U8(state.Raw142).U8(state.Raw145).Bytes();
    private static PacketWriter Header(uint id,uint action)=>new PacketWriter().U32(id).U32(action);
    private static void Members(PacketWriter writer,IReadOnlyList<LocalRaidMemberView> members,bool client110=false)
    {
        if(members.Count>byte.MaxValue)throw new ProtocolException("Raid member count exceeds its wire width");
        writer.U8((byte)members.Count);foreach(var member in members)Member(writer,member,client110);
    }
    private static void Metadata(PacketWriter writer,LocalRaidMetadataView raid,bool client110=false)
    {
        writer.U32(raid.Id);Text(writer,raid.TitleBytes,MaximumTextBytes);
        writer.U8(raid.RaidType).U8(raid.StateRaw).U8(raid.SubstateRaw).U32(raid.Raw40);
        var flags=raid.Flags;
        writer.U8(flags.SingleRaw).U8(flags.HardRaw).U8(flags.Raw13B).U8(flags.Raw13C).U8(flags.Raw13D).U8(flags.Raw13E)
            .U8(flags.Raw13F).U8(flags.Raw141).U8(flags.RecruitRolesRaw).U8(flags.Raw145).U8(flags.Raw142).U8(flags.Raw146);
        Member(writer,raid.Leader,client110);
    }
    private static void Member(PacketWriter writer,LocalRaidMemberView member,bool client110=false)
    {
        writer.U16(member.Id).U8(member.MatchRaw04);Text(writer,member.NameBytes,MaximumTextBytes);
        var prefix=member.Prefix;
        writer.U8(unchecked((byte)prefix.Raw30)).U8(prefix.Raw34).U8(prefix.Raw35).U8(prefix.Raw36).U32(prefix.Raw38)
            .U8(prefix.Raw3C).U8(prefix.Raw3D).U8(prefix.Raw40).U32(prefix.Raw44).U16(prefix.Raw48).U32(prefix.Raw4A).U8(prefix.DiscardedRaw);
        Text(writer,member.SecondaryNameBytes,MaximumSecondaryNameBytes);
        writer.U8(member.Status.Raw78).U16(member.Status.Raw7A).U32(member.Status.Raw7C).U32(checked((uint)member.Pairs.Count));
        foreach(var pair in member.Pairs)writer.U32(pair.Key).U32(pair.Value);
        var tail=member.Tail;
        writer.U8(tail.Raw98Bool).U8(tail.RawA8Bool).U32(tail.Raw9C).U8(tail.Raw99EqualsOne).U16(tail.RawA0).U8(tail.RawA2)
            .U32(tail.RawA4).U8(tail.RawB8).U8(tail.RawBC).U8(tail.RawC0).U32(tail.RawAC).U32(tail.RawB0).U8(tail.RawB4Bool);
        // Native 110CN Raid Member (0x39a3ef8) reads one additional trailing U8 ([r13+0xc4], 70B -> 71B).
        if(client110)writer.U8(0);
    }
    private static void Text(PacketWriter writer,byte[] bytes,int maximum)
    {
        if(bytes.Length>maximum||bytes.Contains((byte)0))throw new ProtocolException("Raid encoded text exceeds its native capacity or contains NUL");
        writer.Block(bytes);
    }
}
