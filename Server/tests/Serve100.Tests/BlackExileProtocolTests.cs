using Serve100.Protocol;

namespace Serve100.Tests;

internal static class BlackExileProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Exile and Black Purgatory native start and fail requests require empty bodies",EmptyRequests);
        yield return("Exile native counters and complete dungeon snapshots match independent bytes",ExileVectors);
        yield return("Black Purgatory native fixed state and breakin flags match independent bytes",BlackFixedVectors);
        yield return("Black Purgatory native APC lists retain both lists and exact field widths",BlackApcVectors);
        yield return("Black and Exile native snapshots reject truncated surplus and impossible counts",Boundaries);
        yield return("Black and Exile shared N1661 rewards preserve actual member slots and explicit raw card fields",RewardVector);
    }

    private static Task EmptyRequests()
    {
        Check.Equal((ushort)1816,LocalExilePackets.StartOpcode);
        Check.Equal((ushort)1851,LocalBlackPurgatoryPackets.StartOpcode);
        Check.Equal((ushort)1735,LocalExilePackets.FailOpcode);
        Check.Equal((ushort)1735,LocalBlackPurgatoryPackets.FailOpcode);
        LocalExilePackets.ReadStart([]);LocalExilePackets.ReadFail([]);
        LocalBlackPurgatoryPackets.ReadStart([]);LocalBlackPurgatoryPackets.ReadFail([]);
        foreach(byte[] body in new byte[][]{[0],[1,0],[0,0,0,0]})
        {
            Check.Throws<ProtocolException>(()=>LocalExilePackets.ReadStart(body));
            Check.Throws<ProtocolException>(()=>LocalExilePackets.ReadFail(body));
            Check.Throws<ProtocolException>(()=>LocalBlackPurgatoryPackets.ReadStart(body));
            Check.Throws<ProtocolException>(()=>LocalBlackPurgatoryPackets.ReadFail(body));
        }
        return Task.CompletedTask;
    }

    private static Task ExileVectors()
    {
        Check.Bytes([0x12,0x34,0xFE],LocalExilePackets.Counters(0x12,0x34,0xFE));
        // Independent synthetic wire order: U8,U8,I32,I32,I32 count, then 7B rows.
        byte[] wire=Convert.FromHexString("020378563412FEFFFFFF0200000078563412A1B2C3FFFFFFFF102030");
        var state=new LocalExileStateView(2,3,0x12345678,-2,
            [new(0x12345678,0xA1,0xB2,0xC3),new(-1,0x10,0x20,0x30)]);
        Check.Bytes(wire,LocalExilePackets.State(state));
        var read=LocalExilePackets.ReadState(wire);
        Check.Equal((byte)2,read.StateRaw);Check.Equal((byte)3,read.ResultSubtypeRaw);
        Check.Equal(0x12345678,read.RemainingSeconds);Check.Equal(-2,read.ResultValueRaw);
        Check.True(state.Dungeons.SequenceEqual(read.Dungeons));
        Check.Bytes(Convert.FromHexString("0502000000000000000000000000"),
            LocalExilePackets.State(new(5,2,0,0,[])));
        return Task.CompletedTask;
    }

    private static Task BlackFixedVectors()
    {
        // The nine I32 fields are deliberately distinct; U8 Raw40 is unaligned.
        byte[] wire=Convert.FromHexString("030101000000FEFFFFFF030000000400000005000000060000000700000008000000A109000000");
        var state=new LocalBlackPurgatoryStateView(3,1,1,-2,3,4,5,6,7,8,0xA1,9);
        Check.Bytes(wire,LocalBlackPurgatoryPackets.State(state));
        Check.Equal(state,LocalBlackPurgatoryPackets.ReadState(wire));
        Check.Equal(39,wire.Length);
        Check.Bytes([0,1,2,0xFE,0xFF],LocalBlackPurgatoryPackets.MonsterBreakin([0,1,2,0xFE,0xFF]));
        Check.Bytes([0,1,2,0xFE,0xFF],LocalBlackPurgatoryPackets.ReadMonsterBreakin([0,1,2,0xFE,0xFF]));
        return Task.CompletedTask;
    }

    private static Task BlackApcVectors()
    {
        byte[] enter=Convert.FromHexString("0100000078563412FEFFFFFF020000000403020108070605FFFFFFFF11223344");
        var first=new LocalBlackPurgatoryRawPair[]{new(0x12345678,-2)};
        var second=new LocalBlackPurgatoryRawPair[]{new(0x01020304,0x05060708),new(-1,0x44332211)};
        Check.Bytes(enter,LocalBlackPurgatoryPackets.ApcEnter(first,second));
        var read=LocalBlackPurgatoryPackets.ReadApcEnter(enter);
        Check.True(first.SequenceEqual(read.FirstRawEntries));Check.True(second.SequenceEqual(read.SecondRawEntries));
        byte[] obtain=Convert.FromHexString("78563412EFCD020000003412040302010500000009000000FFFFFEFFFFFF0000000001000000");
        var state=new LocalBlackPurgatoryApcView(0x12345678,0xCDEF,
            [new(0x1234,0x01020304,5,9),new(0xFFFF,-2,0,1)]);
        Check.Bytes(obtain,LocalBlackPurgatoryPackets.ObtainApc(state));
        var decoded=LocalBlackPurgatoryPackets.ReadObtainApc(obtain);
        Check.Equal(state.ActiveApcIndexRaw,decoded.ActiveApcIndexRaw);Check.Equal(state.ActiveUidRaw,decoded.ActiveUidRaw);
        Check.True(state.Entries.SequenceEqual(decoded.Entries));
        Check.Bytes(new byte[8],LocalBlackPurgatoryPackets.ApcEnter([],[]));
        Check.Bytes(new byte[10],LocalBlackPurgatoryPackets.ObtainApc(new(0,0,[])));
        return Task.CompletedTask;
    }

    private static Task Boundaries()
    {
        byte[] exile=Convert.FromHexString("020000000000000000000100000001000000000002");
        byte[] black=Convert.FromHexString("030101000000FEFFFFFF030000000400000005000000060000000700000008000000A109000000");
        byte[] enter=Convert.FromHexString("01000000010000000200000000000000");
        byte[] obtain=Convert.FromHexString("000000000000010000003412010000000200000003000000");
        foreach(var (wire,decode) in new (byte[],Action<byte[]>)[]{
            (exile,x=>LocalExilePackets.ReadState(x)),(black,x=>LocalBlackPurgatoryPackets.ReadState(x)),
            (enter,x=>LocalBlackPurgatoryPackets.ReadApcEnter(x)),(obtain,x=>LocalBlackPurgatoryPackets.ReadObtainApc(x))})
        {
            decode(wire);
            for(int n=0;n<wire.Length;n++){int size=n;Check.Throws<ProtocolException>(()=>decode(wire[..size]));}
            Check.Throws<ProtocolException>(()=>decode([..wire,0]));
        }
        foreach(byte[] count in new byte[][]{[0xFF,0xFF,0xFF,0x7F],[0xFF,0xFF,0xFF,0xFF],[2,0,0,0]})
        {
            byte[] bad=(byte[])exile.Clone();count.CopyTo(bad,10);
            Check.Throws<ProtocolException>(()=>LocalExilePackets.ReadState(bad));
            bad=(byte[])enter.Clone();count.CopyTo(bad,0);
            Check.Throws<ProtocolException>(()=>LocalBlackPurgatoryPackets.ReadApcEnter(bad));
            bad=(byte[])obtain.Clone();count.CopyTo(bad,6);
            Check.Throws<ProtocolException>(()=>LocalBlackPurgatoryPackets.ReadObtainApc(bad));
        }
        foreach(int length in new[]{0,1,4,6,100})
        {
            Check.Throws<ProtocolException>(()=>LocalBlackPurgatoryPackets.MonsterBreakin(new byte[length]));
            Check.Throws<ProtocolException>(()=>LocalBlackPurgatoryPackets.ReadMonsterBreakin(new byte[length]));
        }
        Check.Throws<ProtocolException>(()=>LocalExilePackets.State(new(0,0,0,0,
            new LocalExileDungeonView[WireRules.MaximumFrameBytes/7+1])));
        Check.Throws<ProtocolException>(()=>LocalBlackPurgatoryPackets.ApcEnter(
            new LocalBlackPurgatoryRawPair[WireRules.MaximumFrameBytes/8+1],[]));
        Check.Throws<ProtocolException>(()=>LocalBlackPurgatoryPackets.ObtainApc(new(0,0,
            new LocalBlackPurgatoryApcEntry[WireRules.MaximumFrameBytes/14+1])));
        return Task.CompletedTask;
    }

    private static Task RewardVector()
    {
        byte[] wire=Convert.FromHexString("78563412020002017856341202000000EFCDAB8903214365870500000004030201030104FFFFFFFF0100000000000000");
        LocalBlackExileRewardMemberView[] rows=[new(0,[new(1,0x12345678,2,0x89ABCDEF),new(3,0x87654321,5,0x01020304)]),
            new(3,[new(4,uint.MaxValue,1,0)])];
        Check.Bytes(wire,LocalBlackExileRewardPackets.Rewards(0x12345678,rows));
        Check.Equal((ushort)1661,LocalBlackExileRewardPackets.RewardsOpcode);
        Check.Throws<ProtocolException>(()=>LocalBlackExileRewardPackets.Rewards(0,[rows[0],rows[0]]));
        Check.Throws<ProtocolException>(()=>LocalBlackExileRewardPackets.Rewards(0,[new(4,[])]));
        Check.Throws<ProtocolException>(()=>LocalBlackExileRewardPackets.Rewards(0,[new(0,new LocalBlackExileRewardItemView[256])]));
        Check.Throws<ProtocolException>(()=>LocalBlackExileRewardPackets.Rewards(0,[new(0,[new(5,1,1,0)])]));
        return Task.CompletedTask;
    }
}
