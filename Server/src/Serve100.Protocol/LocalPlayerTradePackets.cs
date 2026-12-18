using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalPlayerTradeInviteRequest(ushort TargetId,byte Mode,uint Gold,ushort NativeValue,uint OpaqueTail);
public sealed record LocalPlayerTradeResponseRequest(ushort TargetId,byte Mode,uint Value,ushort? RefusalCode=null);
public sealed record LocalPlayerTradeReturn(ushort TradeSlot,byte SourceList,ushort SourceSlot);
public sealed record LocalPlayerTradeDestination(ushort TradeSlot,ushort DestinationSlot);

/// <summary>Matched100 peer and item-trade bodies; the Game owner owns permission, state transitions and assets.</summary>
public static class LocalPlayerTradePackets
{
    public const ushort RegistrationFinishedOpcode=642;
    public const ushort ManualRefusalCode=0x85,AutoRefusalCode=0x13;
    // Kind1 has the observed eleven-byte body: peer, kind, gold, opaque U32.
    // The additional U16 belongs to the thirteen-byte ordinary kind0 producer
    // 03F9CA19..03F9CAAE; preserve that shape for the existing fallback.
    public static LocalPlayerTradeInviteRequest ReadInvite(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);
        ushort target=reader.U16();byte mode=reader.U8();uint gold=reader.U32();
        ushort nativeValue=mode==1?(ushort)0:reader.U16();
        var request=new LocalPlayerTradeInviteRequest(target,mode,gold,nativeValue,reader.U32());
        reader.End();return request;
    }
    // Accept03F9D4B9..03F9D500 has seven bytes. The kind1 refusal branch
    // 04C4C86C..04C4C8B5 rejoins04C4C807 and appends U16(0x85); 110CN N7
    // auto-refusal (0x14400c90d..0x14400c972) appends U16(0x13) when the
    // recipient enabled "reject trade". Its U32 remains opaque.
    public static LocalPlayerTradeResponseRequest ReadResponse(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (7 or 9))throw new ProtocolException("Player trade response requires seven or nine bytes");
        var reader=new PacketReader(body);ushort target=reader.U16();byte mode=reader.U8();uint value=reader.U32();
        ushort? refusal=body.Length==9?reader.U16():null;
        if(mode==1&&refusal is not (null or ManualRefusalCode or AutoRefusalCode))throw new ProtocolException("Unsupported player trade refusal tail");
        var request=new LocalPlayerTradeResponseRequest(target,mode,value,refusal);
        reader.End();return request;
    }
    // C24 producer03B396C0 writes one U8 (registration5). No protocol-layer
    // inference turns other raw values into successful business transitions.
    public static byte ReadState(ReadOnlySpan<byte> body)
    {var reader=new PacketReader(body);byte state=reader.U8();reader.End();return state;}
    // ACK10 success033BBBF0 has no tail. Failure033BBC3F..49 consumes mode
    // after the common error; ACK11 failure033C03E6..03F0 does the same.
    public static byte[] RequestAccepted()=>[1];
    public static byte[] PeerRejected(ushort error,byte mode)=>new PacketWriter(4).U8(0).U16(error).U8(mode).Bytes();
    // ACK11 mode1 success033C0302..035F: peer U16, mode U8, trade flag U8.
    public static byte[] ResponseAccepted(ushort peerId,byte tradeFlag=0)
    {RequirePeer(peerId);return new PacketWriter(5).U8(1).U16(peerId).U8(1).U8(tradeFlag).Bytes();}
    // N7 trade mode1: common header0342FE64..FE84, timestamp0342FFE8..FFF1.
    // Both N7/N8 first resolve peerId to an already projected town actor.
    public static byte[] Invitation(ushort peerId,uint gold,uint lastTrade=0)
    {RequirePeer(peerId);return new PacketWriter(11).U16(peerId).U8(1).U32(gold).U32(lastTrade).Bytes();}
    // N8 common header0343072F..074C; trade-only flag/time03430941..095A.
    // Mode0 has no trade tail and does not initialize the native trade manager.
    public static byte[] ResponseNotice(ushort peerId,byte mode,uint value,byte tradeFlag=0,uint lastTrade=0)
    {
        RequirePeer(peerId);if(mode>1)throw new ProtocolException("Player-trade notice only supports verified ordinary peer modes0/1");
        var writer=new PacketWriter(12).U16(peerId).U8(mode).U32(value);
        if(mode==1)writer.U8(tradeFlag).U32(lastTrade);return writer.Bytes();
    }
    // N15/033F3BC0 reads raw153, with the trade slot INSIDE core[0..1].
    // 03A411C0/03A41200 and033F3C55..6F add avatar blocks/option only
    // when the resource predicate03AC9DA0 is true. Ordinary rows have no tail.
    // The caller supplies a complete supported instance; this method never
    // truncates a153 core or infers absent native extension bytes.
    public static byte[] OfferChanged(ReadOnlySpan<byte> core153,LocalAvatarWireDetail? avatar=null)
    {
        if(core153.Length!=153)throw new ProtocolException("Player-trade preview requires its complete153-byte core");
        var writer=new PacketWriter(195).Raw(core153);
        if(avatar is not null)LocalSpecialAssetsPackets.AvatarSuffix(writer,avatar);return writer.Bytes();
    }
    public static byte[] OfferRemoved(ushort tradeSlot)
    {
        var core=new byte[153];BinaryPrimitives.WriteUInt16LittleEndian(core,tradeSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),uint.MaxValue);return core;
    }
    public static byte[] GoldOffer(uint amount)
    {var core=new byte[153];BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),amount);return core;}
    // Native 110CN N15 (0x143fcf430 -> 0x143fcf47c ReadRaw(0xBC)) consumes a 188-byte core.
    public static byte[] OfferChanged110(ReadOnlySpan<byte> core188,LocalAvatarWireDetail? avatar=null)
    {
        if(core188.Length!=Client110AssetsPackets.ItemRowBytes)
            throw new ProtocolException("110CN player-trade preview requires its complete 188-byte core");
        var writer=new PacketWriter(230).Raw(core188);
        if(avatar is not null)LocalSpecialAssetsPackets.AvatarSuffix(writer,avatar);
        return writer.Bytes();
    }
    public static byte[] OfferRemoved110(ushort tradeSlot)
    {
        var core=new byte[Client110AssetsPackets.ItemRowBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(core,tradeSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),uint.MaxValue);
        return core;
    }
    public static byte[] GoldOffer110(uint amount)
    {
        var core=new byte[Client110AssetsPackets.ItemRowBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),amount);
        return core;
    }
    // N16/033F2E19..2EF7 returns each local offered object's original list/slot.
    public static byte[] Cancel(IReadOnlyList<LocalPlayerTradeReturn> rows)
    {
        if(rows.Count>ushort.MaxValue || rows.Select(row=>row.TradeSlot).Distinct().Count()!=rows.Count)
            throw new ProtocolException("Player-trade cancellation count or trade slots are invalid");
        var writer=new PacketWriter(2+rows.Count*5).U16(checked((ushort)rows.Count));
        foreach(var row in rows)writer.U16(row.TradeSlot).U8(row.SourceList).U16(row.SourceSlot);return writer.Bytes();
    }
    // N18/033FD82A..D832 and033FD8E0..D8F5 maps already projected
    // peer-offer objects to destination slots; it does not carry new cores.
    public static byte[] Complete(IReadOnlyList<LocalPlayerTradeDestination> rows)
    {
        if(rows.Count>ushort.MaxValue || rows.Select(row=>row.TradeSlot).Distinct().Count()!=rows.Count)
            throw new ProtocolException("Player-trade completion count or trade slots are invalid");
        var writer=new PacketWriter(2+rows.Count*4).U16(checked((ushort)rows.Count));
        foreach(var row in rows)writer.U16(row.TradeSlot).U16(row.DestinationSlot);return writer.Bytes();
    }
    // N17/0341731D..7334. State semantics remain in the Game owner.
    public static byte[] StateNotice(ushort characterId,byte state)
    {RequirePeer(characterId);return new PacketWriter(3).U16(characterId).U8(state).Bytes();}
    // N642 registration03436D0F..D1E ->0342BD50 ->03B38CB0 sets+7C;
    // the callback reads no payload. N655 belongs to another native consumer.
    public static byte[] RegistrationFinished()=>[];
    // ACK24/033C1F90 returns immediately on success, shared U16 error on failure.
    public static byte[] StateAccepted()=>[1];
    public static byte[] StateRejected(ushort error)=>new PacketWriter(3).U8(0).U16(error).Bytes();
    private static void RequirePeer(ushort peerId)
    {if(peerId is 0 or ushort.MaxValue)throw new ProtocolException("Player-trade peer identity is invalid");}
}
