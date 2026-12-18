using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct LocalBattlePassMissionWire(ushort Id,int Progress,bool Complete,bool Claimed,int ClaimableCount=0);

// Matched native D11E30 / D10480 / D105B0. The first 13 C1768 bytes are opaque
// payload, not another transport header. Never interpret them as reward facts.
public static class LocalBattlePassPackets
{
    // N68 / 034245B0: reset U8, count U16, buy-code U32 per row.
    // Append only: other services own their existing purchased-code entries.
    public static byte[] PurchasedCodes(IReadOnlyList<uint> codes)
    {
        if(codes.Count is <1 or >2||codes.Distinct().Count()!=codes.Count||codes.Any(code=>code is 0 or >int.MaxValue))
            throw new ProtocolException("Invalid Battle Pass purchased codes");
        var writer=new PacketWriter().U8(0).U16((ushort)codes.Count);
        foreach(uint code in codes)writer.U32(code);
        return writer.Bytes();
    }
    // D11DA0: opaque13, action U8, id U16, argument I32, visible slot I32,
    // zero U8, zero I32. Visible order is sorted by the client, not storage order.
    public static (byte Action,ushort MissionId,int Argument,int VisibleSlot) ReadMission(ReadOnlySpan<byte> body)
    {
        if(body.Length!=29||body[13]>1||body[24]!=0||BinaryPrimitives.ReadInt32LittleEndian(body[25..])!=0)
            throw new ProtocolException("Invalid Battle Pass mission body");
        byte action=body[13];ushort id=BinaryPrimitives.ReadUInt16LittleEndian(body[14..]);
        int argument=BinaryPrimitives.ReadInt32LittleEndian(body[16..]),slot=BinaryPrimitives.ReadInt32LittleEndian(body[20..]);
        if(id==0||action==1&&(argument is <0 or >2||slot is <0 or >5)
            ||action==0&&(id!=2||argument<=0||slot!=0))
            throw new ProtocolException("Invalid Battle Pass mission action fields");
        return(action,id,argument,slot);
    }
    // D10100 consumes exactly sixteen bytes on success, with no semantic use.
    // Preserve the validated request tail instead of inventing response fields.
    public static byte[] MissionAcknowledged(ReadOnlySpan<byte> request)
    {
        _=ReadMission(request);
        var body=new byte[17];body[0]=1;request[13..].CopyTo(body.AsSpan(1));return body;
    }
    // D10310 copies 505 bytes. D114D0/D11510 split the 6/6/30 native rows.
    public static byte[] Missions(IReadOnlyList<LocalBattlePassMissionWire> daily,IReadOnlyList<LocalBattlePassMissionWire> weekly,
        IReadOnlyList<LocalBattlePassMissionWire> season,bool weeklyBlocked)
    {
        if(daily.Count!=6||weekly.Count!=6||season.Count!=30)throw new ProtocolException("Invalid Battle Pass mission row counts");
        var body=new byte[505];int offset=0;
        foreach(var row in daily.Concat(weekly).Concat(season))
        {
            if(row.Id==0||row.Progress<0)throw new ProtocolException("Invalid Battle Pass mission row");
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset),row.Id);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset+4),row.Progress);
            body[offset+8]=row.Complete?(byte)1:(byte)0;body[offset+9]=row.Claimed?(byte)1:(byte)0;
            // Native structure padding +2..3 and +10..11 remains zero.
            offset+=12;
        }
        body[504]=weeklyBlocked?(byte)1:(byte)0;return body;
    }
    // D11D30 writes two independent bytes, not a combined U16 action.
    public static (byte Mode,byte Auxiliary) ReadSocial(ReadOnlySpan<byte> body)
    {
        if(body.Length!=15||body[13]>2||body[13]==1&&body[14]>2||body[13]!=1&&body[14]!=0)
            throw new ProtocolException("Invalid Battle Pass social body");
        return(body[13],body[14]);
    }
    // D10270 reads eight bytes: gave U8, received U32, three claimed U8.
    public static byte[] EmptySocial()=>new byte[8];
    public static (byte Action,byte Tier,int Level) ReadClaim(ReadOnlySpan<byte> body)
    {
        if(body.Length!=19||body[13]>2||body[14]>1)throw new ProtocolException("Invalid Battle Pass claim body");
        int level=BinaryPrimitives.ReadInt32LittleEndian(body[15..]);
        if(level is <1 or >100)throw new ProtocolException("Invalid Battle Pass reward level");
        return(body[13],body[14],level);
    }
    public static byte[] Info(bool advanced,int level,int experience)
    {
        if(level is <1 or >100||experience<0)throw new ProtocolException("Invalid Battle Pass state projection");
        var body=new byte[21];body[0]=advanced?(byte)1:(byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4),level);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8),experience);
        // Unimplemented native rest-bonus/UI fields retain their constructor defaults.
        return body;
    }
    public static byte[] Rewards(string claims)
    {
        var bytes=Convert.FromHexString(claims);
        if(bytes.Length!=28)throw new ProtocolException("Battle Pass claims require two tracks of seven words");
        return bytes;
    }
    public static byte[] Acknowledged()=>[1];
    public static byte[] Rejected()=>[0,0,0];
}
