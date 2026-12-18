using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class DungeonDropProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Dungeon ground pickup preserves native20-byte request and opaque fields",PickupGrammar);
        yield return("Dungeon death notification matches independent119-byte ground rows",DeathRows);
        yield return("Awakening seal ground core carries quantity rather than equipment quality",MaterialRows);
        yield return("Dungeon equipment and gold pickup use distinct native result branches",PickupReplies);
        yield return("Dungeon pickup inventory14 updates use absolute list0 rows without a replacement header",InventoryUpdate);
        yield return("Weiyang ground rows retain153B native cores beside ordinary119B rows and reject contradictory headers",ExtendedGroundRows);
    }

    private static Task ExtendedGroundRows()
    {
        var raw=new byte[153];BinaryPrimitives.WriteUInt16LittleEndian(raw,3);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),400410171);BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),1);
        raw[13]=1;raw[128]=6;raw[132]=226;raw[152]=0xA7;
        var jade=new LocalDungeonWireDrop(0x01920001,3,400410171,1,false,1){Binding=1,NativeItemRaw=raw.ToImmutableArray()};
        var gold=new LocalDungeonWireDrop(0x01920002,4,0,15,true);
        byte[] actual=LocalDungeonDropPackets.DeathNotice(402,[jade,gold],1);
        byte[] expected=[..Convert.FromHexString("9201020001009201"),..raw,..Convert.FromHexString("FFFF0100"),
            ..Convert.FromHexString("020092010400000000000F00000000000000"),..new byte[105],..Convert.FromHexString("FFFF01000000FF00")];
        Check.Bytes(expected,actual);Check.Equal(296,actual.Length);Check.Equal((byte)0xA7,actual[160]);
        Check.Equal(19,LocalDungeonDropPackets.PickupResult(jade,1,0).Length);
        foreach(var invalid in new[]{jade with {NativeItemRaw=raw[..119].ToImmutableArray()},jade with {SceneSlot=5},
            jade with {ItemId=400410172},jade with {QualitySeed=2},jade with {Binding=0},
            gold with {NativeItemRaw=raw.ToImmutableArray()}})
            Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.DeathNotice(402,[invalid],1));
        return Task.CompletedTask;
    }

    private static Task MaterialRows()
    {
        var drop=new LocalDungeonWireDrop(0x01920001,1,3051,1,false){IsStackable=true};
        var expected=new byte[135];
        BinaryPrimitives.WriteUInt16LittleEndian(expected,402);expected[2]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(4),0x01920001);expected[8]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(10),3051);expected[14]=1;
        expected[127]=255;expected[128]=255;expected[129]=1;expected[133]=255;
        Check.Bytes(expected,LocalDungeonDropPackets.DeathNotice(402,[drop],1));
        Check.Equal(19,LocalDungeonDropPackets.PickupResult(drop,1,104).Length);
        Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.DeathNotice(402,[drop with {QualitySeed=1}],1));
        Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.DeathNotice(402,[drop with {Amount=0}],1));
        Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.DeathNotice(402,[drop with {Amount=uint.MaxValue}],1));
        var stones=new LocalDungeonWireDrop(0x01920002,2,10312874,28,false){IsStackable=true};
        byte[] two=LocalDungeonDropPackets.DeathNotice(402,[drop,stones],1);
        Check.Equal(262,two.Length);Check.Equal(10312874U,BinaryPrimitives.ReadUInt32LittleEndian(two.AsSpan(137)));
        Check.Equal(28U,BinaryPrimitives.ReadUInt32LittleEndian(two.AsSpan(141)));
        Check.Equal(19,LocalDungeonDropPackets.PickupResult(stones,1,121).Length);
        return Task.CompletedTask;
    }

    private static Task InventoryUpdate()
    {
        var expected=new byte[156];expected[1]=1;
        // Independent header00/0100, slot0/template0, absolute gold@9.
        expected[9]=0x78;expected[10]=0x56;expected[11]=0x34;expected[12]=0x12;
        Check.Bytes(expected,LocalAssetsPackets.OrdinaryBagUpdate(0x12345678,[]));
        expected.AsSpan(9,4).Clear();Check.Bytes(expected,LocalAssetsPackets.OrdinaryBagUpdate(0,[]));
        expected[9]=255;expected[10]=255;expected[11]=255;expected[12]=127;
        Check.Bytes(expected,LocalAssetsPackets.OrdinaryBagUpdate(uint.MaxValue,[]));
        Check.Bytes([0,0,0],LocalAssetsPackets.OrdinaryBagUpdate(null,[]));
        var item=new LocalBagItemView(9,120,123,45,new byte[119],true);
        var two=LocalAssetsPackets.OrdinaryBagUpdate(17,[item]);
        Check.Equal(309,two.Length);Check.Equal((byte)0,two[0]);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(two.AsSpan(1)));
        Check.Equal(17U,BinaryPrimitives.ReadUInt32LittleEndian(two.AsSpan(9)));
        Check.Equal((ushort)9,BinaryPrimitives.ReadUInt16LittleEndian(two.AsSpan(156)));
        Check.Equal(120U,BinaryPrimitives.ReadUInt32LittleEndian(two.AsSpan(158)));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagUpdate(null,[item,item]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagUpdate(null,[item with {Slot=0}]));
        return Task.CompletedTask;
    }
    private static Task PickupGrammar()
    {
        // Independent synthetic native sender layout, not a player capture.
        byte[] body=Convert.FromHexString("78563412007FA2A1B2B1C2C1D2D1E2E1F2F10201");
        var request=LocalDungeonDropPackets.ReadPickup(body);
        Check.Equal(0x12345678U,request.ObjectKey);Check.Equal((byte)0x7F,request.Field5);
        Check.Equal((ushort)0xA1A2,request.ReportedPlayerX);Check.Equal((ushort)0xB1B2,request.ReportedPlayerY);
        Check.Equal((ushort)0xC1C2,request.Field10);Check.Equal((ushort)0xD1D2,request.ReportedGroundX);
        Check.Equal((ushort)0xE1E2,request.ReportedGroundY);Check.Equal((ushort)0xF1F2,request.Field16);
        Check.Equal((ushort)0x0102,request.Field18);Check.Bytes(body,request.CompleteBody.ToArray());
        for(int length=0;length<20;length++)
        {byte[] truncated=body[..length];Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.ReadPickup(truncated));}
        Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.ReadPickup([..body,0]));
        byte[] malformed=body.ToArray();malformed[4]=1;
        Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.ReadPickup(malformed));
        body[0]=0;body[^1]=0;
        Check.Equal(0x12345678U,request.ObjectKey);Check.Equal((byte)0x78,request.CompleteBody[0]);
        Check.Equal((byte)1,request.CompleteBody[^1]);
        return Task.CompletedTask;
    }

    private static Task DeathRows()
    {
        var equipment=new LocalDungeonWireDrop(0x12345678,9,0x11223344,1,false,0x23456789,0x3456);
        var gold=new LocalDungeonWireDrop(0x87654321,10,0,0xA1B2C3D4,true);
        // Each expected row is independently described as a native prefix,
        // 105 baseline core bytes and sentinel/owner; no production reader.
        byte[] equipmentRow=[..Convert.FromHexString("785634120900443322118967452300563400"),
            ..new byte[105],..Convert.FromHexString("FFFF3412")];
        byte[] goldRow=[..Convert.FromHexString("214365870A0000000000D4C3B2A100000000"),
            ..new byte[105],..Convert.FromHexString("FFFF3412")];
        byte[] expected=[..Convert.FromHexString("92010200"),..equipmentRow,..goldRow,0,0,255,0];
        byte[] actual=LocalDungeonDropPackets.DeathNotice(402,[equipment,gold],0x1234);
        Check.Bytes(expected,actual);Check.Equal(262,actual.Length);
        Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(actual.AsSpan(2)));
        Check.Bytes(Convert.FromHexString("920100000000FF00"),LocalDungeonDropPackets.DeathNotice(402,[],0));
        Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.DeathNotice(402,[equipment],0));
        Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.DeathNotice(402,[equipment],ushort.MaxValue));
        Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.DeathNotice(0,[],0));
        Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.DeathNotice(402,[equipment,equipment],0x1234));
        Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.DeathNotice(402,[equipment,equipment with {ObjectKey=99}],0x1234));
        foreach(uint quality in new uint[]{0,999_999_999,uint.MaxValue})
            Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.DeathNotice(402,[equipment with {QualitySeed=quality}],0x1234));
        foreach(uint quality in new uint[]{1,999_999_998})
        {
            byte[] bounded=LocalDungeonDropPackets.DeathNotice(402,[equipment with {QualitySeed=quality}],0x1234);
            Check.Equal(quality,BinaryPrimitives.ReadUInt32LittleEndian(bounded.AsSpan(14)));
        }
        int maximumRows=(WireRules.MaximumFrameBytes-16-8)/127;
        var tooMany=Enumerable.Repeat(equipment,maximumRows+1).ToArray();
        Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.DeathNotice(402,tooMany,0x1234));
        return Task.CompletedTask;
    }

    private static Task PickupReplies()
    {
        var equipment=new LocalDungeonWireDrop(0x12345678,9,0x11223344,1,false,0x23456789,0x3456);
        Check.Bytes(Convert.FromHexString("78563412341200000000000000003412B2A100"),
            LocalDungeonDropPackets.PickupResult(equipment,0x1234,0xA1B2));
        foreach(uint amount in new uint[]{1,65536,uint.MaxValue})
        {
            var gold=new LocalDungeonWireDrop(0x87654321,10,0,amount,true);
            byte[] actual=LocalDungeonDropPackets.PickupResult(gold,0x1234,0);
            // Independent native member reader:6-byte header, one14-byte
            // active row, then seven5-byte inactive rows. Amount is not bonus.
            using var r=new BinaryReader(new MemoryStream(actual));
            Check.Equal(55,actual.Length);Check.Equal(0x87654321U,r.ReadUInt32());Check.Equal((ushort)0x1234,r.ReadUInt16());
            Check.Equal((byte)1,r.ReadByte());Check.Equal(amount,r.ReadUInt32());Check.Equal((byte)1,r.ReadByte());
            Check.Equal(0U,r.ReadUInt32());Check.Equal(0U,r.ReadUInt32());
            for(int member=1;member<8;member++){Check.Equal((byte)0,r.ReadByte());Check.Equal(0U,r.ReadUInt32());}
            Check.Equal(r.BaseStream.Length,r.BaseStream.Position);
        }
        Check.Bytes([1],LocalDungeonDropPackets.PickupAccepted());
        Check.Bytes([0,4,0],LocalDungeonDropPackets.PickupRejected());
        Check.Bytes([0,21,0],LocalDungeonDropPackets.PickupRejected(21));
        Check.Bytes([0,22,0],LocalDungeonDropPackets.PickupRejected(22));
        Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.PickupRejected(0));
        Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.PickupResult(equipment,ushort.MaxValue,9));
        Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.PickupResult(equipment,0x1234,ushort.MaxValue));
        foreach(var invalid in new[]{equipment with {ObjectKey=0},equipment with {SceneSlot=0},
            equipment with {SceneSlot=ushort.MaxValue},equipment with {Amount=2},equipment with {ItemId=1199},
            new LocalDungeonWireDrop(1,1,0,0,true),new LocalDungeonWireDrop(1,1,7,1,true),
            new LocalDungeonWireDrop(1,1,0,1,true,1),new LocalDungeonWireDrop(1,1,0,1,true,0,1)})
            Check.Throws<ProtocolException>(()=>LocalDungeonDropPackets.PickupResult(invalid,0x1234,9));
        return Task.CompletedTask;
    }
}
