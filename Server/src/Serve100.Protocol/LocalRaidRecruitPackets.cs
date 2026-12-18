namespace Serve100.Protocol;

public sealed record LocalRaidRecruitApplyRequest(ushort TargetLeaderUid,byte KindRaw,uint SummaryRaw,
    ushort AuxiliaryRaw,uint TailRaw,uint AuxiliaryRaw32=0);
public sealed record LocalRaidRecruitReplyRequest(ushort ApplicantUid,byte KindRaw,uint TailRaw);
public sealed record LocalRaidRecruitReplyRequest110(ushort TargetUid,byte KindRaw,uint TailRaw,bool Accepted,ushort DeclineCodeRaw=0);
public sealed record LocalRaidTargetInfoRequest(byte ServerId,ushort TargetUid,byte ChannelFlag);
public sealed record LocalRaidRecruitOzmaTailView(byte AuxiliaryRawA,byte AuxiliaryRawB,byte AuxiliaryRawC);
public sealed record LocalRaidRecruitNotificationView(ushort ApplicantUid,byte KindRaw,uint SummaryRaw,
    ushort AuxiliaryRawA,ushort AuxiliaryRawB,ushort AuxiliaryRawC,LocalRaidRecruitOzmaTailView? OzmaTail,uint? AuxiliaryRawC32=null);

/// <summary>
/// Matching C1 same-channel kind10 recruiting bytes only. Parsed UIDs and raw
/// fields grant no identity, eligibility, pending request or membership authority.
/// </summary>
public static class LocalRaidRecruitPackets
{
    public const ushort ApplyOpcode=10,ReplyOpcode=11,RequestedOpcode=7,TargetInfoOpcode=883;
    public const byte RecruitKindRaw=10;
    // Explicit local reply policy, not an observed commercial ACK11 variant.
    public const byte ReplyVariantRaw=10;
    public const int RequestedBytes110=19,RequestedOzmaBytes110=22;

    // C883 (0x373): U8 serverId / U16 targetUid / U8 channelFlag, 4B total.
    public static LocalRaidTargetInfoRequest ReadTargetInfo(ReadOnlySpan<byte> body)
    {
        if(body.Length!=4)throw new ProtocolException("Raid target query C883 requires exactly four decoded bytes");
        var reader=new PacketReader(body);
        var value=new LocalRaidTargetInfoRequest(reader.U8(),reader.U16(),reader.U8());
        reader.End();return value;
    }

    // ACK883 success: 0x01 / U32 raidId / U16 leaderUid / U8 memberCount / 3x U8(0).
    // ACK883 failure: 0x00 / U16 errorRaw (clears client query cache).
    public static byte[] TargetInfoAccepted(uint raidId,ushort leaderUid,byte memberCount)
        =>new PacketWriter(11).U8(1).U32(raidId).U16(leaderUid).U8(memberCount).U8(0).U8(0).U8(0).Bytes();
    public static byte[] TargetInfoRejected(ushort errorRaw=0)
        =>new PacketWriter(3).U8(0).U16(errorRaw).Bytes();

    // 02D513E0..02D5152A: selected leader UID / kind10 / raw summary /
    // raw auxiliary word / zero U32. No character qualification is decoded here.
    public static LocalRaidRecruitApplyRequest ReadApply(ReadOnlySpan<byte> body)
    {
        if(body.Length!=13)throw new ProtocolException("Raid recruit C10 requires exactly thirteen decoded bytes");
        var reader=new PacketReader(body);
        ushort target=reader.U16();
        byte kind=reader.U8();
        uint summary=reader.U32();
        ushort aux=reader.U16();
        uint tail=reader.U32();
        var value=new LocalRaidRecruitApplyRequest(target,kind,summary,aux,tail,aux);
        reader.End();RequireRecruitKind(value.KindRaw);RequireZeroTail(value.TailRaw);return value;
    }

    // Native 110CN C10 recruit apply may arrive as 15B (U16 target + U8 kind=10 + 3*U32) or 13B legacy form.
    public static LocalRaidRecruitApplyRequest ReadApply110(ReadOnlySpan<byte> body)
    {
        if(body.Length==13)return ReadApply(body);
        if(body.Length!=15)throw new ProtocolException("110CN raid recruit C10 requires a 13- or 15-byte body");
        var reader=new PacketReader(body);
        ushort target=reader.U16();
        byte kind=reader.U8();
        uint summary=reader.U32();
        uint aux32=reader.U32();
        uint tail=reader.U32();
        reader.End();
        RequireRecruitKind(kind);RequireZeroTail(tail);
        return new(target,kind,summary,unchecked((ushort)aux32),tail,aux32);
    }

    // Request-window slot79 04C4D620: same-channel identity match reaches
    // 04C4DDFD; DE0E/DE22/DE32 write selected applicant U16/kind U8/zero U32.
    // Auto kind0 and the separate 9B guard-failure form are unsupported here.
    // The guard's unclosed error semantics are not relabelled as user decline.
    public static LocalRaidRecruitReplyRequest ReadReply(ReadOnlySpan<byte> body)
    {
        if(body.Length!=7)throw new ProtocolException("Raid recruit C11 supports only the seven-byte kind10 reply; other forms are unsupported");
        var reader=new PacketReader(body);
        var value=new LocalRaidRecruitReplyRequest(reader.U16(),reader.U8(),reader.U32());
        reader.End();RequireRecruitKind(value.KindRaw);RequireZeroTail(value.TailRaw);return value;
    }

    // Native 110CN C11 kind=10 (0x14555b2dd / 0x14555d2fc):
    // 7B accept (U16 target + U8 10 + U32 0) or 9B decline (appends U16 0x85).
    public static LocalRaidRecruitReplyRequest110 ReadReply110(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (7 or 9))
            throw new ProtocolException("110CN raid recruit C11 requires a 7-byte accept or 9-byte decline body");
        var reader=new PacketReader(body);
        ushort target=reader.U16();
        byte kind=reader.U8();
        uint tail=reader.U32();
        RequireRecruitKind(kind);RequireZeroTail(tail);
        if(body.Length==7){reader.End();return new(target,kind,tail,Accepted:true);}
        ushort decline=reader.U16();
        if(decline!=0x85)throw new ProtocolException("Unsupported 110CN raid recruit C11 decline code");
        reader.End();
        return new(target,kind,tail,Accepted:false,DeclineCodeRaw:decline);
    }

    // N7 consumer 0342FE10: UID/kind/summary + three U16 for kind10.
    // Actual recipient ACK1 channel types 50/67 have no tail; 76 adds three U8.
    // Types64/65 require a different U16 grammar; 78 and all other profiles are
    // deliberately unsupported. Every raw field and the tail choice are explicit.
    public static bool SupportsRequestedChannel(byte recipientChannelType,bool client110=false)
        =>recipientChannelType is 50 or 67 or 76||(client110&&recipientChannelType is 23 or 32 or 45 or 82);

    public static bool TryRequested(byte recipientChannelType,LocalRaidRecruitNotificationView view,out byte[] body,bool client110=false)
    {
        if(!SupportsRequestedChannel(recipientChannelType,client110))
        {
            body=[];
            return false;
        }
        body=Requested(recipientChannelType,view,client110);
        return true;
    }

    public static byte[] Requested(byte recipientChannelType,LocalRaidRecruitNotificationView view)
        =>Requested(recipientChannelType,view,client110:false);

    // Native 110CN N7 kind=10 (0x400c500..0x400c645):
    // U16(applicant) + U8(10) + U32(summary) + U16(auxA) + U16(auxB) + U32(auxC) [+ 3xU8 for ch76] + U32(0).
    // Channel 50/67 => 19B (+6B over 100-cap 13B); Channel 76 => 22B (+6B over 100-cap 16B).
    public static byte[] Requested110(byte recipientChannelType,LocalRaidRecruitNotificationView view)
        =>Requested(recipientChannelType,view,client110:true);

    public static byte[] Requested(byte recipientChannelType,LocalRaidRecruitNotificationView view,bool client110)
    {
        if(!SupportsRequestedChannel(recipientChannelType,client110))
            throw new ProtocolException("Raid recruit N7 recipient channel profile is unsupported");
        RequireRecruitKind(view.KindRaw);
        bool ozma=recipientChannelType==76;
        if(ozma!=(view.OzmaTail is not null))
            throw new ProtocolException("Raid recruit N7 raw tail must match the recipient channel profile");
        if(client110)
        {
            var writer110=new PacketWriter(ozma?RequestedOzmaBytes110:RequestedBytes110)
                .U16(view.ApplicantUid).U8(view.KindRaw).U32(view.SummaryRaw)
                .U16(view.AuxiliaryRawA).U16(view.AuxiliaryRawB).U32(view.AuxiliaryRawC32??view.AuxiliaryRawC);
            if(view.OzmaTail is {} tail110)writer110.U8(tail110.AuxiliaryRawA).U8(tail110.AuxiliaryRawB).U8(tail110.AuxiliaryRawC);
            return writer110.U32(0).Bytes();
        }
        var writer=new PacketWriter(ozma?16:13).U16(view.ApplicantUid).U8(view.KindRaw).U32(view.SummaryRaw)
            .U16(view.AuxiliaryRawA).U16(view.AuxiliaryRawB).U16(view.AuxiliaryRawC);
        if(view.OzmaTail is {} tail)writer.U8(tail.AuxiliaryRawA).U8(tail.AuxiliaryRawB).U8(tail.AuxiliaryRawC);
        return writer.Bytes();
    }

    // ACK10 consumer033BBBF0 has no success tail. FailureRaw10 is this
    // server's explicit policy, not a proven mapping from request kind10.
    // Raw4/raw13 failures with another U32 belong to another capability.
    public static byte[] ApplyAccepted()=>[1];
    public static byte[] ApplyRejected(ushort errorRaw)=>new PacketWriter(4).U8(0).U16(errorRaw).U8(RecruitKindRaw).Bytes();

    // Dedicated ACK11 grammar: both branches include the variant byte. This
    // cannot use a one-byte success or the generic three-byte rejection helper.
    public static byte[] ReplyAccepted(ushort applicantUid)=>new PacketWriter(4).U8(1).U16(applicantUid).U8(ReplyVariantRaw).Bytes();
    public static byte[] ReplyRejected(ushort errorRaw)=>new PacketWriter(4).U8(0).U16(errorRaw).U8(ReplyVariantRaw).Bytes();

    // N8 kind10 base 7B consumer: responder UID + kind10 + raw U32.
    public static byte[] Declined(ushort responderUid,uint rawValue=0)
        =>new PacketWriter(7).U16(responderUid).U8(RecruitKindRaw).U32(rawValue).Bytes();
    private static void RequireRecruitKind(byte kindRaw)
    {if(kindRaw!=RecruitKindRaw)throw new ProtocolException("Raid recruiting supports only the proven kind10 grammar");}
    private static void RequireZeroTail(uint tailRaw)
    {if(tailRaw!=0)throw new ProtocolException("Raid recruiting requires the proven zero U32 tail");}
}
