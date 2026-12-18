namespace Serve100.Protocol;

public sealed record LocalRaidPartyMemberView(byte Slot,ushort Uid,LocalOculusPartyMemberRaw Raw);

/// <summary>
/// One ordinary kind0/style0 N9 party with already-known real members. The
/// caller supplies its committed party identity and every opaque raw field.
/// Raw record names retain native offsets; they do not establish game rules.
/// </summary>
public sealed record LocalRaidPartyView(ushort HeaderWordRaw,ushort PartyIndex,byte ChannelGroup,
    byte ChannelIndex,uint DungeonIndex,byte Difficulty,byte[] TitleBytes,
    LocalOculusPartyHeaderRaw HeaderRaw,LocalOculusPartyDetailRaw DetailRaw,
    IReadOnlyList<LocalRaidPartyMemberView> Members,LocalOculusPartyPostRaw PostRaw);
public sealed record LocalRaidPartyAutoConfirmRequest(ushort TargetUid,byte KindRaw,uint TailRaw);

/// <summary>
/// Matching native N9 and N581-triggered C11 kind0 bytes only. This codec
/// grants no identity, grouping, pending approval or membership authority.
/// </summary>
public static class LocalRaidPartyPackets
{
    public const ushort PartyOpcode=9,AutoConfirmOpcode=11;
    // The ACK variant0 is explicit local server policy, not an observed
    // commercial value or a rule derived from the request kind.
    public const byte AutoKindRaw=0,AutoReplyVariantRaw=0;

    // Recipient values must be the actual N1 group/channel identity. A foreign
    // identity selects variable actor metadata, which this writer cannot emit.
    // Every supplied member must already have a real known UID at the recipient.
    public static byte[] Roster(byte recipientGroup,byte recipientChannel,LocalRaidPartyView view)
    {
        if(view is null || view.ChannelGroup!=recipientGroup || view.ChannelIndex!=recipientChannel)
            throw new ProtocolException("Raid party N9 requires the actual recipient N1 group and channel; foreign actor metadata is unsupported");
        // Same native N9 text consumer as ordinary parties: 03407410 passes
        // capacity0x40; length>=64 takes a branch that does not consume text.
        if(view.TitleBytes is null || view.TitleBytes.Length>63 || view.TitleBytes.AsSpan().Contains((byte)0))
            throw new ProtocolException("Raid party N9 requires fewer than 64 original non-NUL title bytes");
        if(view.Members is null || view.Members.Count is <1 or >4)
            throw new ProtocolException("Raid party N9 requires one to four known real members");
        var members=view.Members;
        int occupied=0;
        for(int ordinal=0;ordinal<members.Count;ordinal++)
        {
            var member=members[ordinal];
            if(member is null || member.Slot>3 || member.Uid==0 || (occupied&(1<<member.Slot))!=0)
                throw new ProtocolException("Raid party N9 requires unique physical slots0..3 and nonzero real UIDs");
            for(int previous=0;previous<ordinal;previous++)
                if(members[previous].Uid==member.Uid)
                    throw new ProtocolException("Raid party N9 cannot repeat a real UID");
            occupied|=1<<member.Slot;
        }

        var header=view.HeaderRaw;var detail=view.DetailRaw;var post=view.PostRaw;
        var writer=new PacketWriter(61+13*members.Count+view.TitleBytes.Length)
            .U16(1).U16(view.HeaderWordRaw).U16(view.PartyIndex).U8(view.ChannelGroup).U8(view.ChannelIndex)
            .U8(header.Raw2).U8(0).U8(header.Raw4).U8(header.Raw5)
            .U8(detail.Raw0).U8(0).Block(view.TitleBytes).U8(detail.Raw5A).U8(detail.Raw3)
            .U32(view.DungeonIndex).U8(view.Difficulty).U16(detail.Raw6).U8(detail.Raw8)
            .U8(0).U16(0).U8(detail.Raw64).U8(detail.Raw6D).U8(detail.Raw6E).U8(detail.Raw77)
            .U32(detail.Raw7C).U8(detail.Raw228).U8(detail.Raw22C).U8(detail.Raw230).U8(detail.Raw239).U8(detail.Raw78)
            .U8((byte)members.Count);
        foreach(var member in members)
        {
            var raw=member.Raw;
            writer.U8(member.Slot).U16(member.Uid).U8(raw.RawC5).U8(raw.RawBySlotB8)
                .U8(raw.RawByOrdinalC0).U8(raw.RawA7).U8(raw.RawBySlotA0).U8(raw.Raw90).U32(raw.RawU32);
        }
        // Proven zero auxiliary/pair/extra lists only; keep the complete tail.
        return writer.U8(0).U8(post.Raw5A).U8(post.Raw50).U8(post.ResetDungeonFlag).U8(post.Raw64)
            .U8(post.Raw6D).U8(post.Raw6E).U8(post.Raw77).U8(0).U8(post.Raw239).U8(post.Raw78)
            .U32(0).U8(0).Bytes();
    }

    // N581 helper02D5297C/98: U16 first real peer UID / U8(0) / U32(0).
    // Kind10 recruiting and the separate 9B guard form retain their own codecs.
    public static LocalRaidPartyAutoConfirmRequest ReadAutoConfirm(ReadOnlySpan<byte> body)
    {
        if(body.Length!=7)throw new ProtocolException("Raid party auto C11 requires exactly seven decoded bytes");
        var reader=new PacketReader(body);
        var value=new LocalRaidPartyAutoConfirmRequest(reader.U16(),reader.U8(),reader.U32());
        reader.End();
        if(value.KindRaw!=AutoKindRaw || value.TailRaw!=0)
            throw new ProtocolException("Raid party auto C11 supports only kind0 with the proven zero U32 tail");
        return value;
    }

    // ACK11/033C02B0 requires a variant in both branches. Variant0 skips the
    // conditional actor-dependent variant1 byte; generic 3B errors are invalid.
    public static byte[] AutoConfirmed(ushort targetUid)=>new PacketWriter(4).U8(1).U16(targetUid).U8(AutoReplyVariantRaw).Bytes();
    public static byte[] AutoRejected(ushort errorRaw)=>new PacketWriter(4).U8(0).U16(errorRaw).U8(AutoReplyVariantRaw).Bytes();
}
