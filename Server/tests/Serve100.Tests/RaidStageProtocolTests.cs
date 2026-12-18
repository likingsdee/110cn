using Serve100.Protocol;
using Serve100.Game;
using Serve100.Host;
using System.Collections.Immutable;

namespace Serve100.Tests;

internal static class RaidStageProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Shared Prey internal tower timers stay in VM and never use an unknown I8 key",InternalTowerTimers);
        yield return("Raid N570 symbol zero-count and explicit clear sentinel preserve different bodies",Symbols);
        yield return("Raid N571 consumes UID count for every kind and preserves two independent rows",Participation);
        yield return("Raid N572 always includes its U32 tail even with no dungeon rows",DungeonStates);
        yield return("Raid N573 N575 N576 retain complete raw fields and encoded text",OtherNotices);
        yield return("Raid N583 signed key and independent timer words match the native 13 bytes",Timers);
        yield return("Raid stage U8 row and UID counts accept 255 and reject 256",Bounds);
        yield return("Raid stage notices fit uncompressed class0 server frames with their own opcode",Frames);
    }
    private static void Bytes(string expected,byte[] actual)=>Check.Bytes(Convert.FromHexString(expected),actual);
    private static Task Symbols()
    {
        Bytes("00",LocalRaidStagePackets.Symbols([]));
        Bytes("010000000000000000",LocalRaidStagePackets.Symbols([new(0,0)]));
        Bytes("02010000000200000078563412FFFFFFFF",LocalRaidStagePackets.Symbols([new(1,2),new(0x12345678,uint.MaxValue)]));
        Check.Equal((ushort)570,LocalRaidStagePackets.SymbolsOpcode);
        return Task.CompletedTask;
    }
    private static Task Participation()
    {
        Bytes("00",LocalRaidStagePackets.Participation([]));
        Bytes("0178563412030234127856",LocalRaidStagePackets.Participation([new(0x12345678,3,[0x1234,0x5678])]));
        Bytes("0201000000000002000000FF01FFFF",LocalRaidStagePackets.Participation([new(1,0,[]),new(2,255,[ushort.MaxValue])]));
        Check.Equal((ushort)571,LocalRaidStagePackets.ParticipationOpcode);
        return Task.CompletedTask;
    }
    private static Task DungeonStates()
    {
        Bytes("000000000000",LocalRaidStagePackets.DungeonStates(0,[],0));
        Bytes("800012345678",LocalRaidStagePackets.DungeonStates(128,[],0x78563412));
        Bytes("0001785634120209000000",LocalRaidStagePackets.DungeonStates(0,[new(0x12345678,2)],9));
        Bytes("010201000000000200000003DDCCBBAA",LocalRaidStagePackets.DungeonStates(1,[new(1,0),new(2,3)],0xAABBCCDD));
        Check.Equal((ushort)572,LocalRaidStagePackets.DungeonStatesOpcode);
        return Task.CompletedTask;
    }
    private static Task OtherNotices()
    {
        Bytes("785634120102",LocalRaidStagePackets.DungeonState(0x12345678,1,2));
        Bytes("010100000041",LocalRaidStagePackets.Message(1,[0x41]));
        Bytes("020400000081308130",LocalRaidStagePackets.Message(2,Convert.FromHexString("81308130")));
        Bytes("FF00000000",LocalRaidStagePackets.Message(255,[]));
        Bytes("341200",LocalRaidStagePackets.MemberState(0x1234,0));
        Check.Equal(260,LocalRaidStagePackets.Message(0,Enumerable.Repeat((byte)0x41,255).ToArray()).Length);
        Check.Throws<ProtocolException>(()=>LocalRaidStagePackets.Message(0,new byte[256]));
        Check.Throws<ProtocolException>(()=>LocalRaidStagePackets.Message(0,[0x41,0]));
        Check.Equal((ushort)573,LocalRaidStagePackets.DungeonStateOpcode);
        Check.Equal((ushort)575,LocalRaidStagePackets.MessageOpcode);
        Check.Equal((ushort)576,LocalRaidStagePackets.MemberStateOpcode);
        return Task.CompletedTask;
    }
    private static Task Timers()
    {
        Bytes("FF785634120100000002000000",LocalRaidStagePackets.Timer(-1,0x12345678,1,2));
        Bytes("8000000000FFFFFFFF00000000",LocalRaidStagePackets.Timer(sbyte.MinValue,0,uint.MaxValue,0));
        Bytes("7FFFFFFFFF00000000FFFFFFFF",LocalRaidStagePackets.Timer(sbyte.MaxValue,uint.MaxValue,0,uint.MaxValue));
        Bytes("083C000000",LocalRaidStagePackets.Remaining(8,60));
        Bytes("FF00000000",LocalRaidStagePackets.Remaining(255,0));
        Check.Equal((ushort)583,LocalRaidStagePackets.TimerOpcode);
        Check.Equal((ushort)584,LocalRaidStagePackets.RemainingOpcode);
        return Task.CompletedTask;
    }
    private static Task Bounds()
    {
        Check.Equal(2041,LocalRaidStagePackets.Symbols(Enumerable.Repeat(new LocalRaidPairView(1,1),255).ToArray()).Length);
        Check.Throws<ProtocolException>(()=>LocalRaidStagePackets.Symbols(Enumerable.Repeat(new LocalRaidPairView(1,1),256).ToArray()));
        Check.Equal(1281,LocalRaidStagePackets.DungeonStates(0,Enumerable.Repeat(new LocalRaidDungeonStateView(1,0),255).ToArray(),0).Length);
        Check.Throws<ProtocolException>(()=>LocalRaidStagePackets.DungeonStates(0,Enumerable.Repeat(new LocalRaidDungeonStateView(1,0),256).ToArray(),0));
        var row=new LocalRaidDungeonParticipationView(1,0,Enumerable.Repeat((ushort)1,255).ToArray());
        Check.Equal(131581,LocalRaidStagePackets.Participation(Enumerable.Repeat(row,255).ToArray()).Length);
        Check.Throws<ProtocolException>(()=>LocalRaidStagePackets.Participation(Enumerable.Repeat(row,256).ToArray()));
        Check.Throws<ProtocolException>(()=>LocalRaidStagePackets.Participation([row with {Members=new ushort[256]}]));
        return Task.CompletedTask;
    }
    private static Task Frames()
    {
        foreach(var (opcode,body,length) in new (ushort,byte[],int)[]
        {
            (570,LocalRaidStagePackets.Symbols([]),1),(571,LocalRaidStagePackets.Participation([]),1),
            (572,LocalRaidStagePackets.DungeonStates(0,[],0),6),(573,LocalRaidStagePackets.DungeonState(1,0,3),6),
            (575,LocalRaidStagePackets.Message(0,[]),5),(576,LocalRaidStagePackets.MemberState(1,0),3),
            (583,LocalRaidStagePackets.Timer(0,1,2,3),13),(584,LocalRaidStagePackets.Remaining(0,1),5)
        })
        {
            Check.Equal(length,body.Length);
            byte[] frame=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,0x1234,body);
            Check.Equal(length+16,frame.Length);
            var parsed=PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);
            Check.Equal((byte)0,parsed.Class);Check.Equal(opcode,parsed.Opcode);Check.Equal((ushort)0x1234,parsed.Sequence);
            Check.Bytes(body,parsed.Body);Check.True(!parsed.Compressed);
        }
        return Task.CompletedTask;
    }
    private static Task InternalTowerTimers()
    {
        foreach(int id in new[]{4993,4994,291100388,291100389})
        {
            var scope=new StageExecutionScope(Guid.NewGuid(),1,Guid.NewGuid(),3,0,1,new('A',64));
            var key=new StageTimerKey(StageTimerFamily.Ordinary,500,id);
            var internalTimer=new StagePendingTimer(key,180,1900,1);
            var nativeTimer=new StagePendingTimer(new(StageTimerFamily.Raid,1,150),30,400,2);
            var state=new StageExecutionState(scope,1,100,false,ImmutableDictionary<int,int>.Empty,
                ImmutableDictionary<StageDungeonId,StageDungeonState>.Empty,
                ImmutableDictionary<StageTimerKey,StagePendingTimer>.Empty.Add(key,internalTimer).Add(nativeTimer.Key,nativeTimer),[],2);
            LocalRaidSharedRuntimeEvent Event(params StageRuntimeRequest[] requests)=>new(1,LocalRaidSharedRuntimeEventKind.Clock,null,null,null,
                [new(scope,0,Guid.NewGuid(),new('B',64),state,requests.ToImmutableArray(),[],1,false)]);
            var rows=LocalRaidSharedFrames.Plans(Event(new StageTimerScheduledRequest(internalTimer),new StageTimerResetRequest(key),
                new StageTimerScheduledRequest(nativeTimer),new StageTimerResetRequest(nativeTimer.Key)),null,0);
            Check.Equal(2,rows.Length);Check.True(rows.All(row=>row.Opcode==583));
            Bytes("0196000000000000001E000000",rows[0].Body);Bytes("01960000000000000000000000",rows[1].Body);
            var utc=new DateTimeOffset(2026,11,18,0,0,0,TimeSpan.Zero);var mechanics=new LocalRaidMechanicsSnapshot(scope,[]);
            var image=new LocalRaidInitializationImage("synthetic","",new("synthetic",new('A',64),new('A',64),"synthetic.symbol",new('A',64),new('A',64)),
                scope,Guid.NewGuid(),100,utc,10,0,[],[],[],[],mechanics);
            var lobby=new LocalRaidLobbyDefinition(3,50,95,1,new(59,1,0,0,5),new(59,2,0,0,5),1,2,1,1,true,false,new('A',64));
            var reservation=new LocalRaidSharedRuntimeReservation(Guid.NewGuid(),Guid.NewGuid(),null!,[],lobby,null!,image,state,mechanics);
            var runtime=new LocalRaidSharedRuntime(scope.RaidId,1,1,LocalRaidSharedRuntimePhase.Running,reservation,state,mechanics,new(10,100,utc,0),null,
                ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty,[],[],1);
            var initial=LocalRaidSharedFrames.Initial(runtime).Where(row=>row.Opcode==583).ToArray();
            Check.Equal(1,initial.Length);Bytes("0196000000000000001E000000",initial[0].Body);
            Check.Equal(2,state.Timers.Count);
            Check.Throws<OverflowException>(()=>LocalRaidSharedFrames.Plans(Event(new StageTimerResetRequest(new(StageTimerFamily.Ordinary,500,777))),null,0));
            Check.Throws<OverflowException>(()=>LocalRaidSharedFrames.Plans(Event(new StageTimerResetRequest(new(StageTimerFamily.Raid,500,id))),null,0));
        }
        return Task.CompletedTask;
    }

}
