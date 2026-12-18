using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalEvildomWarProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Evildom native C12 preserves type5 modes and real member capacity",Create);
        yield return ("Evildom native N9 accepts the type5 common party grammar",Party);
        yield return ("Evildom start accepts only the empty native request",Start);
        yield return ("Evildom ending completion accepts only native C1645 byte01",MovieCompleted);
        yield return ("Evildom progress preserves the complete native header and dungeon rows",Progress);
        yield return ("Evildom counters carry separate daily and weekly remaining bytes",Counters);
        yield return ("Evildom rewards preserve every actual member slot and complete item row",Rewards);
    }

    private static Task Create()
    {
        foreach(ushort mode in new ushort[]{0,1,2,4,6})
        {
            byte capacity=mode is 0 or 1?(byte)4:(byte)1;
            byte[] body=Convert.FromHexString("000002000000414204000000000500000005000003");
            body[8]=capacity;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(18),mode);
            var request=LocalPartyCreatePackets.Read(body);
            Check.Equal((byte)5,request.SemiRaidType);Check.Equal(mode,request.SemiRaidMode);
            Check.Equal((byte)5,request.Difficulty);Check.Equal(capacity,request.Capacity);
            Check.Bytes([65,66],request.TitleBytes);Check.Equal((uint)0,request.Dungeon);
        }
        return Task.CompletedTask;
    }
    private static Task MovieCompleted()
    {
        LocalEvildomWarPackets.ReadMovieCompleted([1]);
        foreach(var body in new byte[][]{[],[0],[1,0]})Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.ReadMovieCompleted(body));
        return Task.CompletedTask;
    }

    private static Task Party()
    {
        // Independent common N9 vector; the native SemiRaid selector reports
        // type5 for channel54. Nonzero raw bytes expose any omitted field.
        var view=new LocalOculusPartySelfView(9999,0x1234,0x56,54,0,0x9ABC,0x12345678,5,8,5,6,
            new(0x82,0x84,0x85),
            new(0xA0,0x5A,1,0xBEEF,0x89,0x64,0x6D,0x6E,0x77,0xC1C2C3C4,0x28,0x2C,0x30,0x39,0x78),
            new(0xC5,0xB8,0xC0,0xA7,0xA0,0x90,0x11223344),
            new(0xDA,0,0,0xE4,0xED,0xEE,0xF7,0xF9,0xF8));
        byte[] expected=Convert.FromHexString(
            "01000F273412563682008485A0085A017856341205EFBE89050600646D6E77"+
            "C4C3C2C1282C3039780100BC9AC5B8C0A7A0904433221100DA0000E4EDEEF705F9F80000000000");
        Check.Bytes(expected,LocalPartyPackets.Self(view));
        Check.Bytes(expected,LocalPartyPackets.Members(view,[new(0,0x9ABC,view.MemberRaw)],0));
        // The common builder also owns the proved type7/8 lobby grammar.
        foreach(byte other in new byte[]{1,2,3,4,9,255})
            Check.Throws<ProtocolException>(()=>LocalPartyPackets.Self(view with {SemiRaidType=other}));
        return Task.CompletedTask;
    }

    private static Task Start()
    {
        Check.Equal((ushort)1644,LocalEvildomWarPackets.StartOpcode);
        LocalEvildomWarPackets.ReadStart([]);
        foreach(byte[] body in new byte[][]{[0],[1,0,0],new byte[32]})
            Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.ReadStart(body));
        return Task.CompletedTask;
    }

    private static Task Progress()
    {
        Check.Equal((ushort)1659,LocalEvildomWarPackets.ProgressOpcode);
        byte[] expected=Convert.FromHexString("0355B80B000002000000281500000102032C150000040506");
        Check.Bytes(expected,LocalEvildomWarPackets.Progress(3,0x55,3000,
            [new(5416,1,2,3),new(5420,4,5,6)]));
        Check.Bytes(new byte[10],LocalEvildomWarPackets.Progress(0,0,0,[]));
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.Progress(0,0,0,
            Enumerable.Range(0,7).Select(i=>new LocalEvildomWarDungeonView(i,0,0,0)).ToArray()));
        return Task.CompletedTask;
    }
    private static Task Counters()
    {
        Check.Equal((ushort)537,LocalEvildomWarPackets.CountersOpcode);
        Check.Bytes(Convert.FromHexString("341500000101"),LocalEvildomWarPackets.Counters(5428,1,1));
        Check.Bytes(Convert.FromHexString("FFFFFFFFFF80"),LocalEvildomWarPackets.Counters(uint.MaxValue,255,128));
        return Task.CompletedTask;
    }
    private static Task Rewards()
    {
        Check.Equal((ushort)1661,LocalEvildomWarPackets.RewardsOpcode);
        byte[] expected=Convert.FromHexString("04030201010302007856341244332211EFCDAB8903040302010100000000000000");
        LocalEvildomWarMemberRewardView member=new(3,[new(0,0x12345678,0x11223344,0x89ABCDEF),new(3,0x01020304,1,0)]);
        Check.Bytes(expected,LocalEvildomWarPackets.Rewards(0x01020304,[member]));
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.Rewards(0,[member,member]));
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.Rewards(0,[member with {Slot=4}]));
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.Rewards(0,
            [member with {Items=Enumerable.Repeat(new LocalEvildomWarItemRewardView(0,1,1,0),65).ToArray()}]));
        return Task.CompletedTask;
    }
}
