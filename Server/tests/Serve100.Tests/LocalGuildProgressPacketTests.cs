using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGuildProgressPacketTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native100 guild expansion content and dungeon packets retain exact widths and tails",Wire);
        yield return("Native100 guild hall query and N1819 preserve packet widths and master permission",HallWire);
        yield return("Native100 actor Mode3 personal power war points occupy their complete existing tail without changing defaults",PersonalPoints);
    }
    private static Task HallWire()
    {
        Check.True(LocalGuildModule.Routes().Any(route=>route.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,1761)));
        Check.Equal((ushort)1761,LocalGuildPackets.Read(1761,[]).Opcode);
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.Read(1761,[0]));
        for(byte grade=0;grade<=5;grade++)
            Check.Equal(grade==1,(LocalGuildPackets.GradePermissions(grade)&(1U<<18))!=0);

        var rows=Enumerable.Range(0,8).Reverse()
            .Select(i=>new LocalGuildHallNpcRow(400001060U+(uint)i,i==0?(byte)2:(byte)1,i==0?0x12345678:0))
            .ToArray();
        var body=LocalGuildPackets.Hall(rows);
        Check.Equal(128,body.Length);
        Check.Bytes(Convert.FromHexString("2488D717020000007856341200000000"),body[..16]);
        Check.Bytes(Convert.FromHexString("2B88D717010000000000000000000000"),body[^16..]);
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.Hall(rows[..^1]));
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.Hall(rows.Select(row=>row with{Id=rows[0].Id}).ToArray()));
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.Hall([rows[0] with{Level=5},..rows[1..]]));
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.Hall([rows[0] with{UpgradeEndsAt=(long)int.MaxValue+1},..rows[1..]]));
        return Task.CompletedTask;
    }
    private static Task PersonalPoints()
    {
        var actor=new LocalCharacterView(7,"Actor",0,1,0,0,new byte[92],false);
        var baseline=LocalEntryPackets.Mode3(actor);var projected=LocalEntryPackets.Mode3(actor with{PersonalPowerWarPoints=0x12345678});
        Check.Equal(baseline.Length,projected.Length);
        // Independent native3752697 ignored U32;375269F helper consumes
        // U16/U32/DSTR/U8/U8;37526B1 consumes an empty U32 list, then two flags.
        Check.Bytes(Convert.FromHexString("00000000000078563412000000000000000000000000"),projected[^22..]);
        Check.Bytes(baseline[..^16],projected[..^16]);Check.Bytes(baseline[^12..],projected[^12..]);
        Check.Bytes(new byte[22],baseline[^22..]);
        Check.Bytes(LocalEntryPackets.Mode0(actor),LocalEntryPackets.Mode0(actor with{PersonalPowerWarPoints=123}));
        Check.Bytes(LocalEntryPackets.Mode1(actor),LocalEntryPackets.Mode1(actor with{PersonalPowerWarPoints=123}));
        return Task.CompletedTask;
    }
    private static Task Wire()
    {
        foreach(ushort opcode in new ushort[]{73,265})
        {
            Check.Equal(0U,LocalGuildProgressPackets.Read(opcode,[]).ContentId);
            Check.Throws<ProtocolException>(()=>LocalGuildProgressPackets.Read(opcode,[0]));
        }
        Check.Equal(18U,LocalGuildProgressPackets.Read(753,[18,0,0,0]).ContentId);
        Check.Equal(1000,LocalGuildProgressPackets.Read(346,[232,3,0,0]).DonationGold);
        Check.Equal(-1,LocalGuildProgressPackets.Read(346,[255,255,255,255]).DonationGold);
        foreach(var body in new byte[][]{[],[18,0,0],[18,0,0,0,0]})
        {
            Check.Throws<ProtocolException>(()=>LocalGuildProgressPackets.Read(753,body));
            Check.Throws<ProtocolException>(()=>LocalGuildProgressPackets.Read(346,body));
        }
        Check.Throws<ProtocolException>(()=>LocalGuildProgressPackets.Read(761,[]));
        Check.Bytes([1,0,18,0,0,0],LocalGuildProgressPackets.ContentPurchased(18));
        var view=new LocalGuildDungeonView(true,0x12345678,0x23456789,0x3456789A,
            [new(20000,3),new(20005,6)]);
        Check.Bytes(Convert.FromHexString("0178563412896745239A78563402000000204E000003000000254E000006000000"),LocalGuildProgressPackets.DungeonInfo(view));
        Check.Bytes([7,0,0,0],LocalGuildProgressPackets.DungeonRepeatProgress(7));
        Check.Equal(17,LocalGuildProgressPackets.DungeonInfo(new(false,0,0,0,[])).Length);
        Check.Throws<ProtocolException>(()=>LocalGuildProgressPackets.DungeonInfo(view with{Rows=[new(20000,1),new(20000,2)]}));
        var members=Enumerable.Range(1,1000).Select(i=>new LocalGuildMemberView((uint)i,"Member",0,0,100,4)).ToArray();
        var guild=new LocalGuildView(7,"Alpha",1,members)
            {Contents=[new(16,0x12345678,1,0x89ABCDEF)],LegacyFund=123000};
        var bodyInfo=new PacketReader(LocalGuildPackets.Info(guild,4));
        bodyInfo.Block(49);bodyInfo.Raw(2);Check.Equal((ushort)1000,bodyInfo.U16());bodyInfo.U8();
        bodyInfo.Block(255);bodyInfo.Raw(3);bodyInfo.U32();Check.Equal(123000U,bodyInfo.U32());bodyInfo.Block(1023);bodyInfo.Block(16);bodyInfo.U16();bodyInfo.Block(255);bodyInfo.Raw(168);
        Check.Equal((byte)1,bodyInfo.U8());Check.Equal((byte)16,bodyInfo.U8());Check.Equal(0x12345678U,bodyInfo.U32());
        Check.Equal((byte)1,bodyInfo.U8());Check.Equal(0x89ABCDEFU,bodyInfo.U32());
        foreach(bool all in new[]{false,true})
        {
            var page=new PacketReader(LocalGuildPackets.Members(guild,all));page.U8();page.U32();page.Block(30);
            Check.Equal((ushort)1000,page.U16());Check.Equal((ushort)1000,page.U16());
        }
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.Info(guild with{Members=members.Append(members[0] with{Id=1001}).ToArray()},4));
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.Info(guild with{Contents=[new(16,0,0,0),new(16,0,0,0)]},4));
        var grown=LocalGuildPackets.Info(guild with{Reform=new(4,10,0x0102030405060708,0x12345678,0x23456789,0x3456789A,2)},4);
        Check.Bytes(Convert.FromHexString("040000000A000000080706050403020178563412896745239A78563402"),grown[^29..]);
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.Info(guild with{Reform=new(5,1,0)},4));
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.Info(guild with{Reform=new(0,11,0)},4));
        return Task.CompletedTask;
    }
}
