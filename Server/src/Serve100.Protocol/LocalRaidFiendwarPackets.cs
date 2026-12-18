namespace Serve100.Protocol;

public sealed record LocalRaidFiendwarUserRecord(uint Op,byte Area,uint Member,uint Value);
public sealed record LocalRaidFiendwarMonsterRecord(byte Area,uint Id,sbyte Kind,uint Op);
public sealed record LocalRaidFiendwarEnemyRecord(byte Area,uint Id,sbyte Kind,uint Op,uint Difficulty);
public sealed record LocalRaidFiendwarTimerRecord(byte Area,byte Type,uint EndUnix,uint DurationSeconds);

/// <summary>Complete matching C1 100-client Fiend War board notifications (RVA 0x0CCCA..0x0CE2A / handlers 0x0188A840..0x0188C010).</summary>
public static class LocalRaidFiendwarPackets
{
    public const ushort ClearBoardOpcode=1510,StateOpcode=1511,WarningOpcode=1512,
        BoardUsersOpcode=1513,BoardMonstersOpcode=1514,BoardEnemiesOpcode=1515,
        BoardTimersOpcode=1516,ImprisonNoticeOpcode=1517,SymbolsOpcode=1518,MerchantOpcode=1542;

    public const uint BoardAdd=1,BoardRemove=2;
    public const int BoardListLimit=255;

    public static byte[] ClearBoard()=>[];
    public static byte[] State(byte state,byte substate=0)=>[state,substate,0];
    public static byte[] Merchant(byte merchantArea)=>[merchantArea];
    public static byte[] ImprisonNotice(byte area,uint remainingSeconds)=>new PacketWriter(5).U8(area).U32(remainingSeconds).Bytes();

    public static IReadOnlyList<byte[]> Warnings(IReadOnlyList<byte> areas)
    {
        var bodies=new List<byte[]>();
        for(int start=0;start<areas.Count;start+=BoardListLimit)
        {
            int count=Math.Min(BoardListLimit,areas.Count-start);
            var w=new PacketWriter(1+count*2).U8((byte)count);
            for(int i=0;i<count;i++)w.U8(areas[start+i]).U8(0);
            bodies.Add(w.Bytes());
        }
        return bodies;
    }

    public static IReadOnlyList<byte[]> Users(IReadOnlyList<LocalRaidFiendwarUserRecord> rows)
    {
        var bodies=new List<byte[]>();
        for(int start=0;start<rows.Count;start+=BoardListLimit)
        {
            int count=Math.Min(BoardListLimit,rows.Count-start);
            var w=new PacketWriter(1+count*13).U8((byte)count);
            for(int i=0;i<count;i++){var r=rows[start+i];w.U32(r.Op).U8(r.Area).U32(r.Member).U32(r.Value);}
            bodies.Add(w.Bytes());
        }
        return bodies;
    }

    public static IReadOnlyList<byte[]> Monsters(IReadOnlyList<LocalRaidFiendwarMonsterRecord> rows)
    {
        var bodies=new List<byte[]>();
        for(int start=0;start<rows.Count;start+=BoardListLimit)
        {
            int count=Math.Min(BoardListLimit,rows.Count-start);
            var w=new PacketWriter(1+count*10).U8((byte)count);
            for(int i=0;i<count;i++){var r=rows[start+i];w.U8(r.Area).U32(r.Id).U8(unchecked((byte)r.Kind)).U32(r.Op);}
            bodies.Add(w.Bytes());
        }
        return bodies;
    }

    public static IReadOnlyList<byte[]> Enemies(IReadOnlyList<LocalRaidFiendwarEnemyRecord> rows)
    {
        var bodies=new List<byte[]>();
        for(int start=0;start<rows.Count;start+=BoardListLimit)
        {
            int count=Math.Min(BoardListLimit,rows.Count-start);
            var w=new PacketWriter(1+count*14).U8((byte)count);
            for(int i=0;i<count;i++){var r=rows[start+i];w.U8(r.Area).U32(r.Id).U8(unchecked((byte)r.Kind)).U32(r.Op).U32(r.Difficulty);}
            bodies.Add(w.Bytes());
        }
        return bodies;
    }

    public static IReadOnlyList<byte[]> Timers(IReadOnlyList<LocalRaidFiendwarTimerRecord> rows)
    {
        var bodies=new List<byte[]>();
        for(int start=0;start<rows.Count;start+=BoardListLimit)
        {
            int count=Math.Min(BoardListLimit,rows.Count-start);
            var w=new PacketWriter(1+count*10).U8((byte)count);
            for(int i=0;i<count;i++){var r=rows[start+i];w.U8(r.Area).U8(r.Type).U32(r.EndUnix).U32(r.DurationSeconds);}
            bodies.Add(w.Bytes());
        }
        return bodies;
    }

    public static IReadOnlyList<byte[]> Symbols(IReadOnlyList<LocalRaidPairView> rows)
    {
        var bodies=new List<byte[]>();
        for(int start=0;start<rows.Count;start+=BoardListLimit)
        {
            int count=Math.Min(BoardListLimit,rows.Count-start);
            var w=new PacketWriter(1+count*8).U8((byte)count);
            for(int i=0;i<count;i++){var r=rows[start+i];w.U32(r.Key).U32(r.Value);}
            bodies.Add(w.Bytes());
        }
        return bodies;
    }
}
