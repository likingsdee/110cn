using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalLotteryProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Ordinary lottery27 exact request and native153 single equipment reply",Vectors);
    }

    private static Task Vectors()
    {
        var ordinary=LocalLotteryPackets.Read([0,0,65,0]);
        Check.Equal((ushort)65,ordinary.SourceSlot);Check.True(!ordinary.DoubleReward);
        Check.True(LocalLotteryPackets.Read([1,0,120,0]).DoubleReward);
        foreach(var bytes in new byte[][]{[],[0,0,65],[0,0,65,0,0],[2,0,65,0],[0,0,64,0],[0,0,121,0]})
            Check.Throws<ProtocolException>(()=>LocalLotteryPackets.Read(bytes));
        var raw=Enumerable.Range(0,119).Select(x=>(byte)x).ToArray();
        byte[] preserved=(byte[])raw.Clone();
        var reward=new LocalCommerceItemView(9,20002,123456,0,raw);
        byte[] reply=LocalLotteryPackets.Opened(65,reward);
        Check.Equal(160,reply.Length);Check.Bytes([1,65,0],reply.AsSpan(0,3).ToArray());
        Check.Equal((ushort)9,BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(3)));
        Check.Equal((uint)20002,BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(5)));
        Check.Equal((uint)123456,BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(9)));
        Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(14)));
        Check.Bytes(raw.AsSpan(13).ToArray(),reply.AsSpan(16,106).ToArray());
        Check.Bytes(new byte[38],reply.AsSpan(122).ToArray());
        Check.Bytes(preserved,raw);
        Check.Bytes([0,0,0],LocalLotteryPackets.Rejected());
        Check.Bytes([0,4,0],LocalLotteryPackets.Rejected(4));
        Check.Throws<ProtocolException>(()=>LocalLotteryPackets.Opened(64,reward));
        Check.Throws<ProtocolException>(()=>LocalLotteryPackets.Opened(65,reward with {Slot=65}));
        Check.Throws<ProtocolException>(()=>LocalLotteryPackets.Opened(65,reward with {Raw119=new byte[118]}));
        Check.Throws<ProtocolException>(()=>LocalLotteryPackets.Opened(65,reward with {CountOrQuality=0}));
        return Task.CompletedTask;
    }
}
