using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public static class LocalClientPreferencePackets
{
    public const ushort CinematicSkipOpcode=1417,CinematicFlagsOpcode=1352,QuestNotificationsOpcode=498;
    public static ushort ReadCinematicSkip(ReadOnlySpan<byte> body)
    {
        if(body.Length!=2 || BinaryPrimitives.ReadUInt16LittleEndian(body)>=30000)
            throw new ProtocolException("Native cinematic skip requires one bounded U16 movie identity");
        return BinaryPrimitives.ReadUInt16LittleEndian(body);
    }
    public static ImmutableArray<ushort> ReadQuestNotifications(ReadOnlySpan<byte> body)
    {
        if(body.IsEmpty || body[0]>4 || body.Length!=1+4*body[0])
            throw new ProtocolException("Native quest reminders require at most four U32 identities");
        var result=ImmutableArray.CreateBuilder<ushort>(body[0]);
        for(int i=0;i<body[0];i++)
        {
            uint id=BinaryPrimitives.ReadUInt32LittleEndian(body[(1+4*i)..]);
            if(id is 0 or >=30000 || result.Contains((ushort)id))throw new ProtocolException("Invalid or duplicate quest reminder identity");
            result.Add((ushort)id);
        }
        return result.MoveToImmutable();
    }
    public static byte[] CinematicFlags(IReadOnlyCollection<ushort> skipped)
    {
        if(skipped.Count>30000 || skipped.Any(id=>id>=30000))throw new ProtocolException("Cinematic flags exceed native bounds");
        var bits=new byte[3750];foreach(ushort id in skipped)bits[id/8]|=(byte)(1<<(id%8));
        return new PacketWriter(3754).U32(3750).Raw(bits).Bytes();
    }
}
