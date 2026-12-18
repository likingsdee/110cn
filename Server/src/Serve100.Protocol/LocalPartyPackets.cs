namespace Serve100.Protocol;

/// <summary>Original N9 grammar for same-channel members, without auxiliary or foreign-channel metadata.</summary>
public static class LocalPartyPackets
{
    // Observed native self-leave C13 is four zero bytes. Preserve the raw
    // value; nonzero forms are not authority to remove another member.
    public static uint ReadLeave(ReadOnlySpan<byte> body)
    {
        if(body.Length!=4)throw new ProtocolException("Party leave requires exactly four bytes");
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body);
    }
    // ACK13/033B1030 has no success tail; failure uses the shared U16 error.
    public static byte[] LeaveReply(bool accepted)=>accepted?[1]:[0,0,0];
    public static byte[] Self(ushort characterId,byte group=0,byte channel=0)
    {
        if(characterId==0)throw new ProtocolException("Native self party requires a current character");
        return Self(new LocalOculusPartySelfView(9999,characterId,group,channel,0,characterId,0,0,0,0,0,
            new(0,0,0),new(0,0,4,0,0,0,0,0,0,0,0,0,0,0,0),
            new(0,0,0,0,0,0,0),new(0,0,0,0,0,0,0,0,0)));
    }

    public static byte[] Remove(ushort characterId,byte group=0,byte channel=0)
    {
        if(characterId==0)throw new ProtocolException("Native party removal requires a current character");
        // Kind3 skips both the detail/member body and the pair/extra-member tail.
        // The two common header bytes still precede that branch.
        return new PacketWriter(12).U16(1).U16(9999).U16(characterId).U8(group).U8(channel).U8(0).U8(3).U16(0).Bytes();
    }

    public static byte[] Self(LocalOculusPartySelfView view)
    {
        if(view is null || view.SelfSlot!=0 || view.SemiRaidType is not (0 or 5 or 6 or 7 or 8))
            throw new ProtocolException("Native N9 requires one known slot0 member and a supported party type");
        return Write(view,[new(view.SelfSlot,view.SelfUid,view.MemberRaw)],view.PostRaw.Raw50);
    }

    public static byte[] Self(LocalOculusPartySelfView view,ReadOnlySpan<byte> titleBytes)
    {
        if(view is null||titleBytes.Contains((byte)0))throw new ProtocolException("Native N9 requires original non-NUL title bytes");
        return Self(view with {TitleBytes=titleBytes.ToArray()});
    }

    // 034077F0 reads one stable slot and UID per member; when the record's
    // channel identity matches the current N1 identity it jumps03407EEB,
    // omitting the foreign-channel actor metadata for every member UID.
    public static byte[] Members(LocalOculusPartySelfView view,IReadOnlyList<LocalPartyMemberView> members,byte leaderSlot)
    {
        if(view is null||view.SemiRaidType is not (0 or 5 or 6 or 7 or 8)||members is null||members.Count is <1 or >4)
            throw new ProtocolException("Native N9 requires one to four members of a supported party type");
        if(view.DetailRaw.Raw3 is <1 or >4||members.Count>view.DetailRaw.Raw3)
            throw new ProtocolException("Native N9 members exceed the ordinary party capacity");
        var slots=new HashSet<byte>();var ids=new HashSet<ushort>();
        foreach(var member in members)
            if(member.Uid==0||member.Slot>=view.DetailRaw.Raw3||!slots.Add(member.Slot)||!ids.Add(member.Uid))
                throw new ProtocolException("Native N9 requires unique nonzero identities and unique occupied slots within capacity");
        if(!slots.Contains(leaderSlot))throw new ProtocolException("Native N9 leader must occupy a member slot");
        return Write(view,members,leaderSlot);
    }

    private static byte[] Write(LocalOculusPartySelfView view,IReadOnlyList<LocalPartyMemberView> members,byte leaderSlot)
    {
        // 03407410 passes 0x40 to 04FB41D0. Lengths >=64 take the
        // fallback branch without consuming the text and corrupt later fields.
        if(view.TitleBytes.Length>63||view.TitleStyleRaw!=0&&!view.TitleBytes.IsEmpty)
            throw new ProtocolException("Native N9 custom title requires fewer than 64 encoded bytes and preset0");
        var header=view.HeaderRaw;var detail=view.DetailRaw;var post=view.PostRaw;
        var writer=new PacketWriter(74+view.TitleBytes.Length+13*(members.Count-1)).U16(1).U16(view.HeaderWordRaw).U16(view.PartyIndex)
            .U8(view.ChannelGroup).U8(view.ChannelIndex).U8(header.Raw2).U8(0).U8(header.Raw4).U8(header.Raw5)
            .U8(detail.Raw0).U8(view.TitleStyleRaw);
        if(view.TitleStyleRaw==0)writer.Block(view.TitleBytes.Span);
        writer.U8(detail.Raw5A).U8(detail.Raw3)
            .U32(view.DungeonIndex).U8(view.Difficulty).U16(detail.Raw6).U8(detail.Raw8)
            .U8(view.SemiRaidType).U16(view.SemiRaidMode).U8(detail.Raw64).U8(detail.Raw6D)
            .U8(detail.Raw6E).U8(detail.Raw77).U32(detail.Raw7C).U8(detail.Raw228).U8(detail.Raw22C)
            .U8(detail.Raw230).U8(detail.Raw239).U8(detail.Raw78).U8((byte)members.Count);
        foreach(var entry in members)
        {
            var member=entry.Raw;
            writer.U8(entry.Slot).U16(entry.Uid).U8(member.RawC5).U8(member.RawBySlotB8)
                .U8(member.RawByOrdinalC0).U8(member.RawA7).U8(member.RawBySlotA0).U8(member.Raw90).U32(member.RawU32);
        }
        // post.Raw50 stores the leader slot (getter03F94E70 indexes the UID
        // table with it). Self preserves its historical raw value unchanged.
        return writer.U8(0).U8(post.Raw5A).U8(leaderSlot).U8(post.ResetDungeonFlag).U8(post.Raw64)
            .U8(post.Raw6D).U8(post.Raw6E).U8(post.Raw77).U8(view.SemiRaidType).U8(post.Raw239).U8(post.Raw78)
            .U32(0).U8(0).Bytes();
    }
}
