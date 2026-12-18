namespace Serve100.Protocol;

public sealed record LocalPartyInviteRequest(ushort Target,byte Kind,uint Peer,ushort Raw7,uint Raw9);
public sealed record LocalPartyAnswerRequest(ushort Target,byte Kind,uint RawValue,bool Accepted);
public readonly record struct LocalPartyMemberView(byte Slot,ushort Uid,LocalOculusPartyMemberRaw Raw);
public readonly record struct LocalPartyRealtimeView(ushort Uid,byte HpRaw,byte Raw21,byte Raw22,byte Raw572);

/// <summary>Matching-client decoded ordinary-party peer bodies, without frame or cipher padding.</summary>
public static class LocalPartyPeerPackets
{
    public const byte NearbyMenuKind=15;

    // C10/03F9CA19..03F9CAAE always writes the ordinary type0 thirteen-byte
    // body. A seven-byte prefix is retained only for unsupported peer kinds;
    // it is never sufficient authority to create ordinary membership.
    public static LocalPartyInviteRequest ReadInvite(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (7 or 13))throw new ProtocolException("Party invite requires an exact native peer body");
        var reader=new PacketReader(body);
        ushort target=reader.U16();byte kind=reader.U8();uint peer=reader.U32();
        if(kind==0&&body.Length!=13)throw new ProtocolException("Ordinary party invite requires thirteen bytes");
        ushort raw7=0;uint raw9=0;
        if(body.Length==13){raw7=reader.U16();raw9=reader.U32();}
        reader.End();return new(target,kind,peer,raw7,raw9);
    }

    // Manual accept04C4D7F3 ->03F9D4B9 writes rawValue0; the automatic
    // accept path can write1. Refusal04C4C7C5..04C4C824 appends U16(0x85)
    // after rawValue0. The shared U32 is not an accept/reject boolean.
    public static LocalPartyAnswerRequest ReadAnswer(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (7 or 9))throw new ProtocolException("Party answer requires seven or nine bytes");
        var reader=new PacketReader(body);
        ushort target=reader.U16();byte kind=reader.U8();uint value=reader.U32();
        if(kind!=0)return new(target,kind,value,false);
        bool accepted=body.Length==7;
        if(accepted?value>1:value!=0||reader.U16()!=0x85)
            throw new ProtocolException("Unsupported ordinary party answer form");
        reader.End();return new(target,kind,value,accepted);
    }

    // ACK10/033BBBF0 success returns immediately; failure consumes the
    // shared error envelope followed by the rejected peer kind.
    public static byte[] InviteReply(bool accepted,byte kind,ushort error=0)
        =>accepted?[1]:new PacketWriter(4).U8(0).U16(error).U8(kind).Bytes();

    // ACK11/033C0302..033C0314 success consumes target/kind even for party
    // type0. Other peer kinds have additional independent native behavior.
    public static byte[] AnswerReply(bool accepted,ushort target,byte kind,ushort error=0)
    {
        if(accepted&&kind!=0)throw new ProtocolException("Only ordinary party answers have a supported success projection");
        return accepted?new PacketWriter(4).U8(1).U16(target).U8(kind).Bytes():
            new PacketWriter(4).U8(0).U16(error).U8(kind).Bytes();
    }

    // N7/0342FE64..0342FF6B type0 is seventeen bytes. Inviter must already
    // resolve through the client's actor directory before this consumer runs.
    public static byte[] Invite(ushort inviter,uint peer,uint partyId,ushort conditionRaw=0)
        =>new PacketWriter(17).U16(inviter).U8(0).U32(peer).U16(0).U16(conditionRaw).U16(0).U32(partyId).Bytes();

    public static byte[] NearbyMenu(ushort target,ushort? partyId)
        =>new PacketWriter(9).U16(target).U8(NearbyMenuKind).U32(0).U16(partyId??ushort.MaxValue).Bytes();

    // N8 type0/0343072F..0343074C consumes this prefix, then clears the
    // invitation and displays its response message without inspecting U32.
    public static byte[] Declined(ushort responder,uint rawValue)
        =>new PacketWriter(7).U16(responder).U8(0).U32(rawValue).Bytes();

    // N6/034344C0 consumes one U16 UID, destroys its actor and unbinds
    // corresponding party actor pointers. Area changes use N23 instead.
    public static byte[] LeaveActor(ushort uid)
    {
        if(uid==0)throw new ProtocolException("Actor leave requires a real UID");
        return new PacketWriter(2).U16(uid).Bytes();
    }

    // C14/04CCC03F..04CCC065 writes exactly one stable party slot.
    public const ushort TransferLeaderOpcode=121;
    public static byte ReadLeaderSlot(ReadOnlySpan<byte> body)
    {if(body.Length!=1)throw new ProtocolException("Party leader transfer requires exactly one slot byte");return body[0];}

    public static byte ReadKick(ReadOnlySpan<byte> body)
    {if(body.Length!=1)throw new ProtocolException("Party kick requires exactly one slot byte");return body[0];}
    // ACK14/033CBBA0 success and failure have no business tail.
    public static byte[] KickReply(bool accepted,ushort error=0)
        =>accepted?[1]:new PacketWriter(3).U8(0).U16(error).Bytes();

    // N153/0342D200 consumes count and SIX bytes per row, including raw572
    // after the three earlier bytes. Preserve raw fields without inferring slots.
    public static byte[] Realtime(IReadOnlyList<LocalPartyRealtimeView> members,bool client110UnknownForest=false)
    {
        if(members is null||members.Count>(client110UnknownForest?6:4))throw new ProtocolException("Party realtime exceeds its channel capacity");
        var ids=new HashSet<ushort>();var writer=new PacketWriter(1+6*members.Count).U8((byte)members.Count);
        foreach(var member in members)
        {
            if(member.Uid==0||!ids.Add(member.Uid))throw new ProtocolException("Party realtime member identity must be unique and nonzero");
            writer.U16(member.Uid).U8(member.HpRaw).U8(member.Raw21).U8(member.Raw22).U8(member.Raw572);
        }
        return writer.Bytes();
    }
}
