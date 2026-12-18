namespace Serve100.Protocol;

public sealed record LocalArcadeCreateRequest(byte Flags,byte[] Title,ushort ReservedWord,byte Reserved,
    byte Kind,byte Difficulty)
{
    public bool Supported=>Flags==0 && ReservedWord==0 && Reserved==0
        &&(Kind==3&&Difficulty is >=1 and <=3||Kind==1&&Difficulty==0);
}
public sealed record LocalArcadeRoundRequest(byte Phase,uint Opponent,byte TotalRounds,byte Round,uint Elapsed,
    byte Opaque,bool Won,ushort AttackMetric,uint Metric);

/// <summary>Native single-player Arcade (room mode10), distinct from hidden ranked APC matching.</summary>
public static class LocalArcadePackets
{
    public const ushort CreateOpcode=50,SeatOpcode=52,RoundOpcode=1279;
    public const ushort RoomsOpcode=41,RoomChangedOpcode=42,SeatsChangedOpcode=43;
    public const byte Mode=10;
    // Native037186D6 selects combination UI578 only for room mode6.
    // C50 kind1 is a different enum; the module remains in WAIT state1.
    public const byte PracticeMode=6;
    public static LocalArcadeCreateRequest ReadCreate(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);byte flags=reader.U8();byte[] title=reader.Block(128).ToArray();
        ushort reservedWord=reader.U16();byte reserved=reader.U8(),kind=reader.U8(),difficulty=reader.U8();reader.End();
        return new(flags,title,reservedWord,reserved,kind,difficulty);
    }
    public static (byte Seat,byte State) ReadSeat(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);var value=(reader.U8(),reader.U8());reader.End();return value;
    }
    public static LocalArcadeRoundRequest ReadRound(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);byte phase=reader.U8();uint opponent=reader.U32();
        byte total=reader.U8(),round=reader.U8();uint elapsed=reader.U32();byte opaque=reader.U8(),won=reader.U8();
        ushort attack=reader.U16();uint metric=reader.U32();reader.End();
        if(phase>1 || won>1)throw new ProtocolException("Arcade report flags are outside the native boolean range");
        return new(phase,opponent,total,round,elapsed,opaque,won==1,attack,metric);
    }
    public static byte[] Created()=>[1];
    public static byte[] Rejected()=>[0,0,0];
    // Native0340D5C3/04FB41D0: title preset0 consumes a U32 byte length.
    // Zero selects the native fallback title; the row is then 41 bytes.
    // The native mode10 manager creates its APC from the selected PVF list.
    public static byte[] Room(ushort roomId,ushort characterId,ushort map,byte mode=Mode)
    {
        if(roomId==0 || characterId is 0 or ushort.MaxValue || map==0 || mode is not (Mode or PracticeMode))throw new ProtocolException("Invalid Arcade room identity");
        var writer=new PacketWriter(43).U16(1).U16(roomId).U8(0).U32(0).U8(1).U8(0).U16(map).U8(mode);
        writer.U8(1).U16(characterId);
        for(int seat=1;seat<8;seat++)writer.U8(255).U16(ushort.MaxValue);
        return writer.U8(0).U32(0).Bytes();
    }
    // Native0340DC20 clears the local room when its own old UID becomes FFFF.
    public static byte[] Leave(ushort roomId,byte mode=Mode)
    {
        if(mode is not (Mode or PracticeMode))throw new ProtocolException("Unsupported local room mode");
        return new PacketWriter(8).U16(roomId).U8(mode).U8(1).U8(0).U8(255).U16(ushort.MaxValue).Bytes();
    }
    public static byte[] RemoveRoom(ushort roomId,ushort map,byte mode=Mode)
        =>RoomState(roomId,map,mode,0);
    // Native0340DB9C..DBD9 returns a finished battle (+404) to WAIT
    // while currentRoom and its self seat still exist. Clear/delete follows it.
    public static byte[] ReturnToWait(ushort roomId,ushort map,byte mode=Mode)
        =>RoomState(roomId,map,mode,1);
    private static byte[] RoomState(ushort roomId,ushort map,byte mode,byte state)
    {
        if(mode is not (Mode or PracticeMode))throw new ProtocolException("Unsupported local room mode");
        return new PacketWriter(11).U16(roomId).U8(state).U8(0).U16(map).U8(mode).U32(0).Bytes();
    }
}
