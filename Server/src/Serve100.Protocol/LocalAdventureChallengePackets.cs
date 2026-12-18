namespace Serve100.Protocol;

public readonly record struct LocalAdventureChallengeView(byte Type,ushort Id,uint Progress,bool Complete);
public static partial class LocalAdventurePackets
{
    public const ushort SelectChallenge=1723,ChallengeListNotice=1763,ChallengeDeltaNotice=1765;

    public static ushort ReadChallengeCategory(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);
        ushort category=reader.U16();
        EndRequest(ref reader,2,8);
        return category!=0?category:throw new ProtocolException("Adventure challenge category must be nonzero");
    }

    public static byte[] ChallengeList(IReadOnlyList<LocalAdventureChallengeView> rows,ushort[] unlocked,ushort selected)
    {
        var writer=new PacketWriter().U8(5);
        for(byte type=1;type<=4;type++)
        {
            var group=rows.Where(row=>row.Type==type).ToArray();
            writer.U8(type).U16(checked((ushort)(short)group.Length));
            foreach(var row in group)WriteChallenge(writer,row);
        }
        return WriteUnlocked(writer,unlocked).U32(selected).Bytes();
    }

    public static byte[] ChallengeDelta(LocalAdventureChallengeView row,ushort[] unlocked)
    {
        var writer=new PacketWriter().U8(row.Type);
        WriteChallenge(writer,row);
        return WriteUnlocked(writer,unlocked).Bytes();
    }

    private static void WriteChallenge(PacketWriter writer,LocalAdventureChallengeView row)
        =>writer.U16(row.Id).U32(row.Progress).U8(row.Complete?(byte)1:(byte)0);
    private static PacketWriter WriteUnlocked(PacketWriter writer,ushort[] unlocked)
    {
        writer.U16(checked((ushort)(short)unlocked.Length));
        foreach(var category in unlocked)writer.U16(category);
        return writer;
    }
}
