using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class OculusProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Party C12 native preset and custom title branches reject every truncation and surplus",OrdinaryCreateVector);
        yield return("Oculus C12 preserves the complete native 19+N body and opaque title bytes",CreateVector);
        yield return("Oculus C12 rejects truncation, surplus bytes and invalid title lengths",CreateBoundaries);
        yield return("Oculus C1735 and C1736 accept only empty native command bodies",EmptyCommands);
        yield return("Oculus C15 native zero suffix and existing dispatch form reject all other lengths and values",SelectorVector);
        yield return("Oculus native board retreat shares exact C72 choice and preserves its four-byte rejection suffix",RetreatVector);
        yield return("Oculus N1769 has three exact signed seven-byte groups and qualification",CounterVector);
        yield return("Oculus N1770 has a complete independent 360-byte row-major grid",RoomVector);
        yield return("Oculus N1771 preserves status, ritual, coins and raw result in fifteen bytes",StateVector);
        yield return("Oculus N9 preserves both title-style branches including the default name length",PartyVector);
        yield return("Oculus N9 paired launcher projection omits skipped extensions without losing type or member identity",PartyLauncherVector);
        yield return("Native N9 ordinary self party and common kind3 removal retain complete original fields",NativeOrdinaryParty);
        yield return("Native N9 custom encoded title preserves byte boundaries and paired extension offsets",NativePartyTitle);
    }

    private static Task OrdinaryCreateVector()
    {
        byte[] preset=Convert.FromHexString("000604000000000500000000000007");
        var request=LocalPartyCreatePackets.Read(preset);
        Check.Equal((byte)6,request.TitleStyle);Check.Equal((byte)4,request.Capacity);
        Check.Equal(0U,request.Dungeon);Check.Equal((byte)5,request.Difficulty);
        Check.Equal((byte)0,request.SemiRaidType);Check.Equal((byte)7,request.OptionsRaw);
        Check.Equal(0,request.TitleBytes.Length);
        byte[] custom=Convert.FromHexString("00000300000041424304000000000500000000000007");
        Check.Bytes([65,66,67],LocalPartyCreatePackets.Read(custom).TitleBytes);
        foreach(var vector in new[]{preset,custom})
        {
            for(int size=0;size<vector.Length;size++)
            {int prefix=size;Check.Throws<ProtocolException>(()=>LocalPartyCreatePackets.Read(vector.AsSpan(0,prefix)));}
            Check.Throws<ProtocolException>(()=>LocalPartyCreatePackets.Read([..vector,0]));
        }
        byte[] bad=(byte[])custom.Clone();bad[2]=255;
        Check.Throws<ProtocolException>(()=>LocalPartyCreatePackets.Read(bad));
        return Task.CompletedTask;
    }

    private static Task CreateVector()
    {
        // Synthetic: four multibyte title bytes and deliberately distinct raw
        // fields. This is not a captured request or a proof of text encoding.
        byte[] bytes=Convert.FromHexString("08A104000000B6B4B2EC017856341205EFCD8906020087");
        var request=LocalOculusPackets.ReadCreate(bytes);
        Check.Equal(23,bytes.Length);Check.Equal((byte)8,request.TitleStyleRaw);
        Check.Equal((byte)0xA1,request.HeaderRaw);Check.Bytes([0xB6,0xB4,0xB2,0xEC],request.TitleBytes);
        Check.Equal((byte)1,request.ModeDerivedRaw);Check.Equal(0x12345678U,request.DungeonIndex);
        Check.Equal((byte)5,request.Difficulty);Check.Equal((ushort)0xCDEF,request.DetailRaw6);
        Check.Equal((byte)0x89,request.DetailRaw8);Check.Equal((byte)6,request.SemiRaidType);
        Check.Equal((ushort)2,request.SemiRaidMode);Check.Equal((byte)0x87,request.OptionsRaw);
        bytes[6]=0;Check.Equal((byte)0xB6,request.TitleBytes[0]);
        // Empty title is a structural boundary. The owner decides which title
        // and raw settings it supports; the parser does not guess their names.
        var empty=LocalOculusPackets.ReadCreate(Convert.FromHexString("000000000000FFFFFFFFFFFFFFFFFFFFFFFFFF"));
        Check.Equal(0,empty.TitleBytes.Length);Check.Equal(byte.MaxValue,empty.ModeDerivedRaw);
        Check.Equal(uint.MaxValue,empty.DungeonIndex);Check.Equal(ushort.MaxValue,empty.DetailRaw6);
        Check.Equal(ushort.MaxValue,empty.SemiRaidMode);Check.Equal(byte.MaxValue,empty.OptionsRaw);
        return Task.CompletedTask;
    }

    private static Task CreateBoundaries()
    {
        byte[] full=Convert.FromHexString("08000300000041424304000000000500000006020007");
        Check.Equal(22,full.Length);Check.Bytes([65,66,67],LocalOculusPackets.ReadCreate(full).TitleBytes);
        for(int length=0;length<full.Length;length++)
        {
            byte[] truncated=full[..length];
            Check.Throws<ProtocolException>(()=>LocalOculusPackets.ReadCreate(truncated));
        }
        Check.Throws<ProtocolException>(()=>LocalOculusPackets.ReadCreate([..full,0]));
        foreach(uint length in new uint[]{0,2,4,int.MaxValue,uint.MaxValue})
        {
            byte[] wrong=full.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(wrong.AsSpan(2,4),length);
            Check.Throws<ProtocolException>(()=>LocalOculusPackets.ReadCreate(wrong));
        }
        byte[] largest=new byte[LocalOculusPackets.MaximumCreateTitleBytes+19];
        BinaryPrimitives.WriteUInt32LittleEndian(largest.AsSpan(2,4),(uint)(largest.Length-19));
        Check.Equal(largest.Length-19,LocalOculusPackets.ReadCreate(largest).TitleBytes.Length);
        byte[] excessive=new byte[largest.Length+1];
        BinaryPrimitives.WriteUInt32LittleEndian(excessive.AsSpan(2,4),(uint)(excessive.Length-19));
        Check.Throws<ProtocolException>(()=>LocalOculusPackets.ReadCreate(excessive));
        return Task.CompletedTask;
    }

    private static Task EmptyCommands()
    {
        LocalOculusPackets.ReadStart([]);LocalOculusPackets.ReadFail([]);
        Check.Bytes([1],LocalOculusPackets.CommandAccepted());
        Check.Bytes([0,0,0],LocalOculusPackets.CommandRejected());
        Check.Bytes([0,0xF7,0],LocalOculusPackets.CommandRejected(0xF7));
        foreach(byte[] nonempty in new byte[][]{[0],[0,0],[1,0,0]})
        {
            Check.Throws<ProtocolException>(()=>LocalOculusPackets.ReadStart(nonempty));
            Check.Throws<ProtocolException>(()=>LocalOculusPackets.ReadFail(nonempty));
        }
        Check.Equal((byte)1,LocalOculusPackets.RequestClass);Check.Equal((byte)0,LocalOculusPackets.NotificationClass);
        Check.Equal((ushort)12,LocalOculusPackets.CreateOpcode);Check.Equal((ushort)1735,LocalOculusPackets.FailOpcode);
        Check.Equal((ushort)1736,LocalOculusPackets.StartOpcode);Check.Equal((ushort)1769,LocalOculusPackets.CountersOpcode);
        Check.Equal((ushort)1770,LocalOculusPackets.RoomsOpcode);Check.Equal((ushort)1771,LocalOculusPackets.StateOpcode);
        Check.Equal((ushort)9,LocalOculusPackets.PartyOpcode);return Task.CompletedTask;
    }

    private static Task SelectorVector()
    {
        // Independent literal guide dungeon400000389, native U32/zeroU16.
        byte[] native=Convert.FromHexString("8585D7170000");
        Check.Equal(400000389U,LocalDungeonPackets.ReadSelector(native));
        Check.Equal(400000389U,LocalDungeonPackets.ReadSelector(native[..4]));
        Check.Equal(0U,LocalDungeonPackets.ReadSelector(new byte[4]));
        Check.Equal((uint)int.MaxValue,LocalDungeonPackets.ReadSelector(Convert.FromHexString("FFFFFF7F0000")));
        for(int length=0;length<=8;length++)
            if(length is not (4 or 6))Check.Throws<ProtocolException>(()=>LocalDungeonPackets.ReadSelector(new byte[length]));
        foreach(byte[] wrong in new byte[][]{Convert.FromHexString("8585D7170100"),Convert.FromHexString("8585D7170001"),
            Convert.FromHexString("00000080"),Convert.FromHexString("FFFFFFFF0000")})
            Check.Throws<ProtocolException>(()=>LocalDungeonPackets.ReadSelector(wrong));
        return Task.CompletedTask;
    }

    private static Task RetreatVector()
    {
        var request=LocalDungeonSettlementPackets.ReadExit([1,2,1]);
        Check.Equal((byte)1,request.Action);Check.Equal((byte)2,request.Option);
        Check.Bytes([1,2,1],request.CompleteBody.ToArray());
        Check.Bytes([1,1,2],LocalDungeonSettlementPackets.Exit(1,2));
        Check.Bytes([0,0,0,2],LocalDungeonSettlementPackets.ExitRejected(2));
        Check.Bytes([0,0x34,0x12,2],LocalDungeonSettlementPackets.ExitRejected(2,0x1234));
        return Task.CompletedTask;
    }

    private static Task CounterVector()
    {
        sbyte[] daily=[-128,-1,0,1,2,126,127],weekly=[127,126,2,1,0,-1,-128],raw=[-7,-6,-5,-4,-3,-2,-1];
        byte[] expected=Convert.FromHexString("80FF0001027E7F7F7E020100FF80F9FAFBFCFDFEFFA5");
        byte[] body=LocalOculusPackets.Counters(daily,weekly,raw,0xA5);
        Check.Bytes(expected,body);Check.Equal(22,body.Length);
        foreach(int length in new[]{0,6,8})
        {
            var wrong=new sbyte[length];
            Check.Throws<ProtocolException>(()=>LocalOculusPackets.Counters(wrong,weekly,raw,0));
            Check.Throws<ProtocolException>(()=>LocalOculusPackets.Counters(daily,wrong,raw,0));
            Check.Throws<ProtocolException>(()=>LocalOculusPackets.Counters(daily,weekly,wrong,0));
        }
        Check.Equal(byte.MaxValue,LocalOculusPackets.Counters(daily,weekly,raw,255)[21]);
        return Task.CompletedTask;
    }

    private static Task RoomVector()
    {
        // Synthetic independent hex: each source monster is 01020300+i;
        // native cell width/order is U8/U32LE/U8, sixty cells without a count.
        byte[] expected=Convert.FromHexString(
            "000003020180010103020181020203020182030303020183040403020184050503020185000603020186010703020187020803020188030903020189"+
            "040A0302018A050B0302018B000C0302018C010D0302018D020E0302018E030F0302018F041003020190051103020191001203020192011303020193"+
            "021403020194031503020195041603020196051703020197001803020198011903020199021A0302019A031B0302019B041C0302019C051D0302019D"+
            "001E0302019E011F0302019F0220030201A00321030201A10422030201A20523030201A30024030201A40125030201A50226030201A60327030201A7"+
            "0428030201A80529030201A9002A030201AA012B030201AB022C030201AC032D030201AD042E030201AE052F030201AF0030030201B00131030201B1"+
            "0232030201B20333030201B30434030201B40535030201B50036030201B60137030201B70238030201B80339030201B9043A030201BA053B030201BB");
        var rooms=Enumerable.Range(0,60).Select(i=>new LocalOculusRoomView((byte)(i%6),0x01020300U+(uint)i,(byte)(0x80+i))).ToArray();
        byte[] body=LocalOculusPackets.Rooms(rooms);Check.Equal(360,body.Length);Check.Bytes(expected,body);
        // Cover the row transition, every quadrant boundary and the last cell.
        foreach(int index in new[]{4,5,9,10,24,25,29,30,34,35,54,55,59})
            Check.Equal(0x01020300U+(uint)index,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(index*6+1,4)));
        foreach(int count in new[]{0,59,61})
            Check.Throws<ProtocolException>(()=>LocalOculusPackets.Rooms(new LocalOculusRoomView[count]));
        Check.Throws<ProtocolException>(()=>LocalOculusPackets.Rooms(null!));
        rooms[59]=new(255,uint.MaxValue,255);
        Check.Bytes([255,255,255,255,255,255],LocalOculusPackets.Rooms(rooms)[354..]);
        return Task.CompletedTask;
    }

    private static Task StateVector()
    {
        byte[] expected=Convert.FromHexString("78563412EFCDAB895AAA5510325476");
        byte[] body=LocalOculusPackets.State(0x12345678,0x89ABCDEF,0x5A,0xAA,0x55,0x76543210);
        Check.Equal(15,body.Length);Check.Bytes(expected,body);
        Check.Bytes(new byte[15],LocalOculusPackets.State(0,0,0,0,0,0));
        Check.Bytes(Enumerable.Repeat((byte)255,15).ToArray(),
            LocalOculusPackets.State(uint.MaxValue,uint.MaxValue,255,255,255,uint.MaxValue));
        return Task.CompletedTask;
    }

    private static Task PartyLauncherVector()
    {
        var view=new LocalOculusPartySelfView(9999,0x1234,0x56,0x78,0,0x9ABC,0x12345678,5,0,6,6,
            new(0x82,0,0),new(0xA0,0x5A,1,0xBEEF,0x89,0,0,0,0,0,0,0,0,0,0),
            new(0xC5,0xB8,0xC0,0xA7,0xA0,0x90,0x11223344),new(0xDA,0x50,0,0,0,0,0,0,0));
        byte[] expected=Convert.FromHexString("01000F27341256788200A000000000005A017856341205EFBE890606000100BC9AC5B8C0A7A09044332211DA500000");
        var body=LocalOculusPackets.PartySelfLauncher(view);
        Check.Equal(47,body.Length);Check.Bytes(expected,body);
        Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(12,4)));
        Check.Equal((ushort)6,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(27,2)));
        Check.Equal((ushort)0x9ABC,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(31,2)));
        // Nonzero title style does not call the nested string reader.
        Check.Bytes(Convert.FromHexString("01000F27341256788200A0085A017856341205EFBE890606000100BC9AC5B8C0A7A09044332211DA500000"),
            LocalOculusPackets.PartySelfLauncher(view with {TitleStyleRaw=8}));
        foreach(var unsupported in new[]{
            view with {HeaderRaw=view.HeaderRaw with {Raw4=1}},
            view with {DetailRaw=view.DetailRaw with {Raw7C=1}},
            view with {PostRaw=view.PostRaw with {Raw64=1}},
            view with {PostRaw=view.PostRaw with {Raw239=1}}})
            Check.Throws<ProtocolException>(()=>LocalOculusPackets.PartySelfLauncher(unsupported));
        return Task.CompletedTask;
    }

    private static Task NativePartyTitle()
    {
        var view=new LocalOculusPartySelfView(9999,1,0,19,0,1,0,0,0,0,0,
            new(0,0,0),new(0,0,4,0,0,0,0,0,0,0,0,0,0,0,0),
            new(0,0,0,0,0,0,0),new(0,0,0,0,0,0,0,0,0));
        byte[] title=[0xB6,0xB4,0xB2,0xEC];
        byte[] expected=Convert.FromHexString("01000F270100001300000000000004000000B6B4B2EC0004000000000000000000000000000000000000000000000000010001000000000000000000000000000000000000000000000000000000");
        Check.Bytes(expected,LocalPartyPackets.Self(view with {TitleBytes=title}));
        byte[] maximum=Enumerable.Repeat((byte)65,63).ToArray();
        byte[] body=LocalPartyPackets.Self(view with {TitleBytes=maximum});
        Check.Equal(137,body.Length);Check.Equal(63U,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(14)));
        Check.Bytes(maximum,body[18..81]);Check.Equal((byte)4,body[82]);
        Check.Throws<ProtocolException>(()=>LocalPartyPackets.Self(view with {TitleBytes=new byte[64]}));
        Check.Throws<ProtocolException>(()=>LocalPartyPackets.Self(view with {TitleStyleRaw=1,TitleBytes=title}));
        // Legacy paired consumers skip native extension fields by offset. A
        // nonempty title must shift every skip, not just increase the budget.
        var oculus=view with {SemiRaidType=6,TitleBytes=title};
        byte[] paired=LocalOculusPackets.PartySelfLauncher(oculus);
        Check.Equal(51,paired.Length);Check.Bytes(title,paired[16..20]);
        Check.Equal((byte)6,paired[30]);
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(paired.AsSpan(35)));
        return Task.CompletedTask;
    }

    private static Task NativeOrdinaryParty()
    {
        byte[] expected=Convert.FromHexString("01000F2701000000000000000000000000000004000000000000000000000000000000000000000000000000010001000000000000000000000000000000000000000000000000000000");
        foreach(ushort id in new ushort[]{1,255,256,65535})
        {
            var body=expected.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),id);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(46),id);
            Check.Bytes(body,LocalPartyPackets.Self(id));
            byte[] remove=Convert.FromHexString("01000F270100000000030000");
            BinaryPrimitives.WriteUInt16LittleEndian(remove.AsSpan(4),id);Check.Bytes(remove,LocalPartyPackets.Remove(id));
        }
        Check.Throws<ProtocolException>(()=>LocalPartyPackets.Self((ushort)0));
        Check.Throws<ProtocolException>(()=>LocalPartyPackets.Remove(0));
        return Task.CompletedTask;
    }

    private static Task PartyVector()
    {
        // Synthetic frozen 70-byte branch. Unknown fields are deliberately
        // distinct, so omissions, aliases and short dungeon IDs cannot hide.
        var view=new LocalOculusPartySelfView(9999,0x1234,0x56,0x78,0,0x9ABC,0x12345678,5,8,6,0x0201,
            new(0x82,0x84,0x85),
            new(0xA0,0x5A,1,0xBEEF,0x89,0x64,0x6D,0x6E,0x77,0xC1C2C3C4,0x28,0x2C,0x30,0x39,0x78),
            new(0xC5,0xB8,0xC0,0xA7,0xA0,0x90,0x11223344),
            new(0xDA,0x50,0,0xE4,0xED,0xEE,0xF7,0xF9,0xF8));
        byte[] expected=Convert.FromHexString(
            "01000F273412567882008485A0085A017856341205EFBE89060102646D6E77"+
            "C4C3C2C1282C3039780100BC9AC5B8C0A7A0904433221100DA5000E4EDEEF706F9F80000000000");
        byte[] body=LocalOculusPackets.PartySelf(view);Check.Equal(70,body.Length);Check.Bytes(expected,body);
        // Style0 adds its empty-string length, independently of skipped launcher extensions.
        byte[] defaultTitle=Convert.FromHexString(
            "01000F273412567882008485A000000000005A017856341205EFBE89060102646D6E77"+
            "C4C3C2C1282C3039780100BC9AC5B8C0A7A0904433221100DA5000E4EDEEF706F9F80000000000");
        Check.Equal(74,defaultTitle.Length);
        Check.Bytes(defaultTitle,LocalOculusPackets.PartySelf(view with {TitleStyleRaw=0}));
        Check.Equal(0x12345678U,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(16,4)));
        Check.Equal((byte)0x56,body[6]);Check.Equal((byte)0x78,body[7]);
        Check.Equal((ushort)0x9ABC,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(42,2)));
        Check.Bytes([0,0,0,0,0],body[65..]);
        var edge=view with {HeaderWordRaw=ushort.MaxValue,PartyIndex=ushort.MaxValue,ChannelGroup=255,
            ChannelIndex=255,SelfUid=ushort.MaxValue,DungeonIndex=uint.MaxValue,SemiRaidMode=ushort.MaxValue};
        byte[] edgeBody=LocalOculusPackets.PartySelf(edge);
        Check.Bytes([255,255,255,255,255,255],edgeBody[2..8]);
        Check.Bytes([255,255,255,255],edgeBody[16..20]);Check.Bytes([255,255],edgeBody[25..27]);
        Check.Bytes([255,255],edgeBody[42..44]);
        foreach(byte slot in new byte[]{1,3,255})
            Check.Throws<ProtocolException>(()=>LocalOculusPackets.PartySelf(view with {SelfSlot=slot}));
        foreach(byte type in new byte[]{0,5,7,255})
            Check.Throws<ProtocolException>(()=>LocalOculusPackets.PartySelf(view with {SemiRaidType=type}));
        Check.Throws<ProtocolException>(()=>LocalOculusPackets.PartySelf(null!));
        return Task.CompletedTask;
    }
}
