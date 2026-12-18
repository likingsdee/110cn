using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class WeiyangProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weiyang event monsters carry enemy team100 on entry and room changes without changing static map teams",EventMonsterTeams);
        yield return("Weiyang dungeon info preserves the native18B field widths",DungeonInfo);
        yield return("Weiyang dungeon info rejects a non-eight-byte buff list",BuffCount);
        yield return("Weiyang five ACK consumers retain complete business results",Acknowledgements);
        yield return("Weiyang common failed ACK contains only the native error",Rejected);
        yield return("Weiyang five native requests distinguish application prefixes from outer headers",Requests);
        yield return("Weiyang request lengths reject truncation and trailing bytes",RequestLengths);
        yield return("Weiyang enterable compass preview follows the native153-byte adapter",EnterableCompass);
        yield return("Weiyang requests retain an immutable prefix and full body for replay proof",NativeRequestProof);
        yield return("Weiyang fresh Odd rows retain core bytes and native zero defaults",FreshOdd);
        yield return("Weiyang Compass rows preserve every native block field",FreshCompass);
        yield return("Weiyang special inventory rows preserve full native instances and clear rows",ItemRows);
        yield return("Weiyang special inventory rejects ambiguous row widths and sentinels",InvalidItemRows);
    }

    private static Task EventMonsterTeams()
    {
        // Native event generation (source >=10000) passes the row's U32 at
        // offset16 directly to the team setter; it has no static map team row.
        var monsters=Enumerable.Range(0,5).Select(index=>new LocalDungeonWireMonster(407001205,100,0)
            {NativeSpawnIndex=10000U+(uint)index}).Append(new(51,100,0)).ToArray();
        foreach(byte transition in new byte[]{0,2})
        {
            var run=new LocalDungeonWireRun(400000197,0,3,1,1,1,400000771,7,monsters){TransitionMode=transition};
            byte[] body=LocalDungeonPackets.Start(run);
            Check.Equal((byte)6,body[18]);
            for(int index=0;index<5;index++)
            {
                var row=body.AsSpan(19+21*index,21);
                Check.Equal(10000U+(uint)index,BinaryPrimitives.ReadUInt32LittleEndian(row[2..]));
                Check.Equal((ushort)(402+index),BinaryPrimitives.ReadUInt16LittleEndian(row[6..]));
                Check.Equal((byte)0,row[15]);
                Check.Bytes([100,0,0,0],row.Slice(16,4).ToArray());
            }
            Check.Bytes([0,0,0,0],body.AsSpan(19+21*5+16,4).ToArray());
        }
        return Task.CompletedTask;
    }

    private static Task DungeonInfo()
    {
        var info=new LocalWeiyangDungeonInfo([0,1,127,128,250,255,3,4],254,255,0x12345678,-2);
        Check.Bytes([0,1,127,128,250,255,3,4,254,255,0x78,0x56,0x34,0x12,254,255,255,255],
            LocalWeiyangPackets.DungeonInfo(info));
        Check.Bytes([0,0,0,0,0,0,0,0,0,0,0,0,0,128,255,255,255,127],
            LocalWeiyangPackets.DungeonInfo(new([0,0,0,0,0,0,0,0],0,0,int.MinValue,int.MaxValue)));
        return Task.CompletedTask;
    }

    private static Task BuffCount()
    {
        foreach(var buffs in new[]{default(ImmutableArray<byte>),ImmutableArray<byte>.Empty,
            ImmutableArray.Create<byte>(1,2,3,4,5,6,7),ImmutableArray.Create<byte>(1,2,3,4,5,6,7,8,9)})
            Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.DungeonInfo(new(buffs,1,2,3,4)));
        return Task.CompletedTask;
    }

    private static Task Acknowledgements()
    {
        Check.Bytes([1,0,0,0,0,2,0x78,0x56,0x34,0x12],LocalWeiyangPackets.DungeonAcknowledged(0,2,0x12345678));
        // The consumer first reads all9B, even for a nonzero business error.
        Check.Bytes([1,254,255,255,255,255,0,0,0,128],LocalWeiyangPackets.DungeonAcknowledged(-2,-1,int.MinValue));
        Func<int,int,byte[]>[] encoders=[LocalWeiyangPackets.OddCompoundAcknowledged,LocalWeiyangPackets.OddSealAcknowledged,
            LocalWeiyangPackets.CompassCompoundAcknowledged,LocalWeiyangPackets.CompassFusionAcknowledged];
        foreach(var encode in encoders)
        {
            Check.Bytes([1,0,0,0,0,0x78,0x56,0x34,0x12],encode(0,0x12345678));
            // A negative sentinel and a business error are signed I32 wire values.
            Check.Bytes([1,214,0,0,0,255,255,255,255],encode(214,-1));
        }
        return Task.CompletedTask;
    }

    private static Task Rejected()
    {
        Check.Bytes([0,0,0],LocalWeiyangPackets.Rejected());
        Check.Bytes([0,0x34,0x12],LocalWeiyangPackets.Rejected(0x1234));
        Check.Bytes([0,214,0],LocalWeiyangPackets.Rejected(214));
        return Task.CompletedTask;
    }

    private static byte[] Request(byte[] fields)=>[..Enumerable.Repeat((byte)0xA5,13),..fields];
    private static Task Requests()
    {
        var dungeon=LocalWeiyangPackets.ReadDungeon(Request([255,0,0,0,128]));
        Check.Equal((sbyte)-1,dungeon.Operation);Check.Equal(int.MinValue,dungeon.CompassSlot);
        var odd=LocalWeiyangPackets.ReadOddCompound(Request([7,0x78,0x56,0x34,0x12,0xEF,0xCD,0xAB,0x89,
            254,255,255,255,1,2,3,4,255,255,255,127]));
        Check.Equal((byte)7,odd.Mode);Check.Equal(new LocalWeiyangItemReference(0x12345678,0x89ABCDEF),odd.First);
        Check.Equal(new LocalWeiyangItemReference(-2,0x04030201),odd.Second);Check.Equal(int.MaxValue,odd.MaterialSlot);
        var seal=LocalWeiyangPackets.ReadOddSeal(Request([1,0,0,0,0xEF,0xCD,0xAB,0x89,254,255,255,255]));
        Check.Equal(new LocalWeiyangItemReference(1,0x89ABCDEF),seal.Source);Check.Equal(-2,seal.MaterialSlot);
        var compass=LocalWeiyangPackets.ReadCompassCompound(Request([1,0,0,0,0x11,0x22,0x33,0x44,
            2,0,0,0,0x55,0x66,0x77,0x88,3,0,0,0,0x99,0xAA,0xBB,0xCC,4,0,0,0,0xDD,0xEE,0xFF,0x10]));
        Check.Equal(4,compass.Sources.Length);
        Check.Equal(new LocalWeiyangItemReference(1,0x44332211),compass.Sources[0]);
        Check.Equal(new LocalWeiyangItemReference(2,0x88776655),compass.Sources[1]);
        Check.Equal(new LocalWeiyangItemReference(3,0xCCBBAA99),compass.Sources[2]);
        Check.Equal(new LocalWeiyangItemReference(4,0x10FFEEDD),compass.Sources[3]);
        var fusion=LocalWeiyangPackets.ReadCompassFusion(Request([4,3,2,1,255,255,255,255,0,0,0,128]));
        Check.Equal(new LocalWeiyangItemReference(0x01020304,uint.MaxValue),fusion.Source);Check.Equal(int.MinValue,fusion.MaterialSlot);
        return Task.CompletedTask;
    }

    private static Task RequestLengths()
    {
        (int Length,Action<byte[]> Read)[] parsers=[(18,b=>LocalWeiyangPackets.ReadDungeon(b)),
            (34,b=>LocalWeiyangPackets.ReadOddCompound(b)),(25,b=>LocalWeiyangPackets.ReadOddSeal(b)),
            (45,b=>LocalWeiyangPackets.ReadCompassCompound(b)),(25,b=>LocalWeiyangPackets.ReadCompassFusion(b))];
        foreach(var (length,read) in parsers)
        {
            Check.Throws<ProtocolException>(()=>read(new byte[length-1]));
            Check.Throws<ProtocolException>(()=>read(new byte[length+1]));
        }
        return Task.CompletedTask;
    }

    private static Task EnterableCompass()
    {
        var raw=Enumerable.Range(0,153).Select(i=>(byte)i).ToArray();
        Check.Bytes([0,..raw],LocalWeiyangPackets.EnterableCompass(raw));
        Check.Bytes([1],LocalWeiyangPackets.EnterableCompassCleared());
        foreach(var length in new[]{0,118,119,120,152,154})
            Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.EnterableCompass(new byte[length]));
        foreach(var sentinel in new[]{0u,uint.MaxValue})
            Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.EnterableCompass(ItemRaw(153,sentinel)));
        return Task.CompletedTask;
    }

    private static byte[] ItemRaw(int size,uint template=400410000)
    {
        var raw=Enumerable.Range(0,size).Select(i=>(byte)(i+1)).ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),template);return raw;
    }

    private static Task FreshOdd()
    {
        var core=ItemRaw(119);var original=core.ToArray();byte[] types=[1,2,3,134],values=[0,255,127,128];
        var full=LocalWeiyangPackets.FreshOddRaw(core,types,values);
        Check.Equal(153,full.Length);Check.Bytes(original,full[..119]);
        Check.Bytes(types,full[128..132]);Check.Bytes(values,full[132..136]);
        Check.True(full[119..128].All(x=>x==0));Check.True(full[136..153].All(x=>x==0));
        full[0]=0;Check.Bytes(original,core);
        foreach(var length in new[]{0,118,120,153})
            Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.FreshOddRaw(new byte[length],types,values));
        foreach(var length in new[]{0,3,5})
        {
            Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.FreshOddRaw(core,new byte[length],values));
            Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.FreshOddRaw(core,types,new byte[length]));
        }
        foreach(var sentinel in new[]{0u,uint.MaxValue})
            Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.FreshOddRaw(ItemRaw(119,sentinel),types,values));
        return Task.CompletedTask;
    }

    private static Task FreshCompass()
    {
        var core=ItemRaw(119,490015175);var original=core.ToArray();byte[] buffs=[0,1,127,128,173,178,254,255];
        var full=LocalWeiyangPackets.FreshCompassRaw(core,buffs,254,21,0xFEDC,0x89ABCDEF);
        Check.Equal(153,full.Length);Check.Bytes(original,full[..119]);
        Check.Bytes([..buffs,254,21,0xDC,0xFE,0xEF,0xCD,0xAB,0x89],full[128..144]);
        Check.True(full[119..128].All(x=>x==0));Check.True(full[144..153].All(x=>x==0));
        full[0]=0;Check.Bytes(original,core);
        foreach(var length in new[]{0,118,120,153})
            Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.FreshCompassRaw(new byte[length],buffs,0,21,0,0));
        foreach(var length in new[]{0,7,9})
            Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.FreshCompassRaw(core,new byte[length],0,21,0,0));
        foreach(var sentinel in new[]{0u,uint.MaxValue})
            Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.FreshCompassRaw(ItemRaw(119,sentinel),buffs,0,21,0,0));
        return Task.CompletedTask;
    }

    private static Task ItemRows()
    {
        var first=ItemRaw(153);var second=ItemRaw(153,490015175);var clear=ItemRaw(153,uint.MaxValue);
        // Complete full rows deliberately include nonzero bytes whose meaning is not assigned here.
        LocalWeiyangItemRow[] rows=[new([..first]),new([..second]),new([..clear])];
        foreach(var list in new byte[]{47,48})
        {
            Check.Bytes([list,3,0,..first,..second,..clear],LocalWeiyangPackets.ItemRows(list,rows));
            Check.Bytes([list,0,0],LocalWeiyangPackets.ItemRows(list,[]));
        }
        Check.Bytes(first,rows[0].Raw.ToArray());Check.Bytes(second,rows[1].Raw.ToArray());
        return Task.CompletedTask;
    }

    private static Task InvalidItemRows()
    {
        foreach(var list in new byte[]{0,1,46,49,255})
            Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.ItemRows(list,[]));
        foreach(var raw in new[]{new byte[0],ItemRaw(118),ItemRaw(119),ItemRaw(120),ItemRaw(152),ItemRaw(154),
            ItemRaw(153,0),ItemRaw(119,uint.MaxValue),ItemRaw(119,0)})
            Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.ItemRows(47,[new([..raw])]));
        Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.ItemRows(47,[new(default)]));
        Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.ItemRows(48,Enumerable.Repeat(new LocalWeiyangItemRow([..ItemRaw(153)]),65536).ToArray()));
        return Task.CompletedTask;
    }

    private static Task NativeRequestProof()
    {
        (int Length,Func<byte[],LocalWeiyangRequest> Read)[] parsers=[(18,b=>LocalWeiyangPackets.ReadDungeon(b)),
            (34,b=>LocalWeiyangPackets.ReadOddCompound(b)),(25,b=>LocalWeiyangPackets.ReadOddSeal(b)),
            (45,b=>LocalWeiyangPackets.ReadCompassCompound(b)),(25,b=>LocalWeiyangPackets.ReadCompassFusion(b))];
        foreach(var (length,read) in parsers)
        {
            var body=Enumerable.Range(0,length).Select(i=>(byte)(255-i)).ToArray();var original=body.ToArray();
            var request=read(body);body[0]=0;body[13]=0;
            Check.Bytes(original[..13],request.NativePrefix.ToArray());Check.Bytes(original,request.Body.ToArray());
        }
        return Task.CompletedTask;
    }
}
