using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGuildMembershipTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Guild application fixed wire vectors and rejected truncated, extra or invalid fields",ApplicationWire);
        yield return ("Guild native membership exact request and notification layouts",Wire);
        yield return ("Guild membership rules preserve one master and reject unauthorized stale identities",Rules);
    }
    private static Task ApplicationWire()
    {
        Check.Equal(new LocalGuildApplicationRequest("A","B",0,0),LocalGuildPackets.ReadApplication(348,Convert.FromHexString("01000000410100000042")));
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.ReadApplication(348,Convert.FromHexString("010000004101000000")));
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.ReadApplication(348,Convert.FromHexString("01000000410100000000")));
        Check.Equal(0x12345678u,LocalGuildPackets.ReadApplication(349,[0x78,0x56,0x34,0x12]).Reference);
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.ReadApplication(351,[1,0,0,0,1]));
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.ReadApplication(350,[1,0,0,0,1,0,0,0]));
        foreach(ushort opcode in new ushort[]{352,365,736})Check.Throws<ProtocolException>(()=>LocalGuildPackets.ReadApplication(opcode,[0]));
        Check.Bytes(Convert.FromHexString("0102000000010000004101000000420300000000"),LocalGuildPackets.Applied(2,"A","B",3));
        Check.Bytes(Convert.FromHexString("01020000000100000041010000004200000000030000000000000000"),LocalGuildPackets.PendingApplication(2,"A","B",3));
        Check.Bytes(Convert.FromHexString("01010100000058010000004101"),LocalGuildPackets.AccountApplications([("X","A")]));
        return Task.CompletedTask;
    }
    private static Task Wire()
    {
        foreach(ushort op in new ushort[]{151,153,155})
        {
            var request=LocalGuildPackets.ReadMembership(op,Convert.FromHexString("0105000000416C706861"));
            Check.Equal((byte)1,request.Server);Check.Equal("Alpha",request.Name);
            Check.Throws<ProtocolException>(()=>LocalGuildPackets.ReadMembership(op,Convert.FromHexString("0105000000416C70686100")));
        }
        Check.Equal("",LocalGuildPackets.ReadMembership(153,new byte[5]).Name);
        Check.Equal((byte)2,LocalGuildPackets.ReadMembership(126,Convert.FromHexString("0105000000416C70686102")).Grade);
        Check.Equal((byte)1,LocalGuildPackets.ReadMembership(152,[1]).Accept);
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.ReadMembership(152,[2]));
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.ReadMembership(303,[0]));
        Check.Bytes([1,1,5,0,0,0,65,108,112,104,97,1,4,0,0,0,66,101,116,97],LocalGuildPackets.Seceded(1,"Alpha","Beta"));
        Check.Bytes([1,0,1,4,0,0,0,66,101,116,97,2],LocalGuildPackets.GradeChanged("Beta",2));
        Check.Equal(433570U,LocalGuildPackets.GradePermissions(1));Check.Equal(34178U,LocalGuildPackets.GradePermissions(2));
        Check.Equal(32768U,LocalGuildPackets.GradePermissions(4));Check.Equal(0U,LocalGuildPackets.GradePermissions(5));
        var routes=new LocalGuildLifecycleModule(null!,null!).Routes().Select(p=>p.Key.Opcode).ToHashSet();
        Check.True(routes.SetEquals(new ushort[]{126,151,152,153,155,303,350}));
        return Task.CompletedTask;
    }
    private static Task Rules()
    {
        var a=Ready(LocalPlayerTradeTests.Participant(1,"cloud:1",0));var b=Ready(LocalPlayerTradeTests.Participant(2,"cloud:2",0));
        var guild=new LocalGuildSnapshot(7,"Alpha",1,[new(1,"Trader1",0,0,10,1)]);
        var master=a.Account.Selected! with{Gameplay=a.Account.Selected!.Gameplay with{Guild=new(7,"Alpha",1,1)}};
        a=a with{Account=a.Account with{Selected=master,Characters=[master]}};
        var join=new LocalGuildLifecyclePlan(guild,1,2,LocalGuildLifecycleOperation.Join,0,[a,b]);
        Check.Equal(new LocalGuildMembership(7,"Alpha",4,1),LocalGuildLifecycleRules.Changes(join)[2]);
        Check.Throws<InvalidDataException>(()=>LocalGuildLifecycleRules.Changes(join with{Operation=LocalGuildLifecycleOperation.Leave,Target=1}));
        Check.Throws<InvalidDataException>(()=>LocalGuildLifecycleRules.Changes(join with{Operation=LocalGuildLifecycleOperation.Delegate}));
        var vice=b.Account.Selected! with{Gameplay=b.Account.Selected!.Gameplay with{Guild=new(7,"Alpha",2,1)}};
        b=b with{Account=b.Account with{Selected=vice,Characters=[vice]}};
        guild=guild with{Members=guild.Members.Add(new(2,"Trader2",0,0,10,2))};
        var transfer=new LocalGuildLifecyclePlan(guild,1,2,LocalGuildLifecycleOperation.Delegate,0,[a,b]);
        var changes=LocalGuildLifecycleRules.Changes(transfer);Check.Equal((byte)2,changes[1]!.Grade);Check.Equal((byte)1,changes[2]!.Grade);
        Check.Throws<InvalidDataException>(()=>LocalGuildLifecycleRules.Changes(transfer with{Operation=LocalGuildLifecycleOperation.Grade,Grade=1}));
        Check.Throws<InvalidDataException>(()=>LocalGuildLifecycleRules.Changes(transfer with{Operation=LocalGuildLifecycleOperation.Kick,Actor=2,Target=1}));
        Check.Throws<InvalidDataException>(()=>LocalGuildLifecycleRules.Changes(transfer with{Operation=LocalGuildLifecycleOperation.Dissolve,Target=1,Participants=[a]}));
        Check.Equal(2,LocalGuildLifecycleRules.Changes(transfer with{Operation=LocalGuildLifecycleOperation.Dissolve,Target=1}).Count);
        return Task.CompletedTask;
        static LocalSocialParticipant Ready(LocalSocialParticipant participant)
        {
            var character=participant.Account.Selected! with{Gameplay=participant.Account.Selected!.Gameplay with
                {Initialized=true,Progression=participant.Account.Selected.Gameplay.Progression with{Hp=100,Mp=80}}};
            return participant with{Account=participant.Account with{Selected=character,Characters=[character]}};
        }
    }
}
