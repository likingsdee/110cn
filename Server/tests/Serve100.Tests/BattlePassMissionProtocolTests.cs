using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class BattlePassMissionProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Battle Pass mission native request reserved bytes ACK length and 505-byte row layout",Wire);
        yield return("Battle Pass mission route limits native shop reports to fixed commands and claims by group ID",Route);
        yield return("Battle Pass mission login comes only from successful C4 and failed projection retries",LoginAndProjection);
        yield return("Battle Pass mission period refresh precedes the first gameplay event after reset",RefreshBeforeGameplay);
    }
    private static byte[] Body(byte action,ushort id,int argument,int slot=0)
    {
        var bytes=new byte[29];bytes[0]=0xA5;bytes[12]=0xE7;bytes[13]=action;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(14),id);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16),argument);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(20),slot);return bytes;
    }
    private static Task Wire()
    {
        var body=Body(1,42,2,5);
        Check.Equal(((byte)1,(ushort)42,2,5),LocalBattlePassPackets.ReadMission(body));
        var ack=LocalBattlePassPackets.MissionAcknowledged(body);Check.Equal(17,ack.Length);Check.Equal((byte)1,ack[0]);
        Check.Bytes(body[13..],ack[1..]);
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadMission(body[..28]));
        var wrong=body.ToArray();wrong[24]=1;Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadMission(wrong));
        wrong=body.ToArray();wrong[28]=1;Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadMission(wrong));
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadMission(Body(1,42,2,29)));
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadMission(Body(1,42,3)));
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadMission(Body(0,3,99)));
        Check.Equal(((byte)0,(ushort)2,9999,0),LocalBattlePassPackets.ReadMission(Body(0,2,9999)));
        Check.Bytes(Body(0,2,9999)[13..],LocalBattlePassPackets.MissionAcknowledged(Body(0,2,9999))[1..]);
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadMission(Body(0,2,0)));
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadMission(Body(0,2,-1)));
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadMission(Body(0,2,1,1)));
        var rows=Enumerable.Range(1,42).Select(id=>new LocalBattlePassMissionWire((ushort)id,id*2,id%2==0,id%3==0)).ToArray();
        var notice=LocalBattlePassPackets.Missions(rows[..6],rows[6..12],rows[12..],true);
        Check.Equal(505,notice.Length);Check.Equal((byte)1,notice[504]);
        foreach(int i in new[]{0,5,6,11,12,41})
        {
            Check.Equal((ushort)(i+1),BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(i*12)));
            Check.Equal((i+1)*2,BinaryPrimitives.ReadInt32LittleEndian(notice.AsSpan(i*12+4)));
            Check.Equal((byte)((i+1)%2==0?1:0),notice[i*12+8]);Check.Equal((byte)((i+1)%3==0?1:0),notice[i*12+9]);
            Check.True(new[]{2,3,10,11}.All(p=>notice[i*12+p]==0));
        }
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.Missions(rows[..5],rows[6..12],rows[12..],false));
        return Task.CompletedTask;
    }
    private sealed record Set(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand;
    private sealed record FixtureOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"fixture";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Executor:ICommandExecutor
    {
        public List<bool> Refreshes {get;}=[];
        public List<LocalBattlePassMissionClaimCommand> Claims {get;}=[];
        public int Visits {get;private set;}
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Set set)return ValueTask.FromResult(new CommandEffect("fixture",new FixtureOutcome(set.Account,set.Assets)));
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;var assets=context.Snapshot.Get<LocalAssetsSnapshot>()!;
            if(command is LocalBattlePassMissionRefreshCommand refresh)
            {Refreshes.Add(refresh.CountLogin);return ValueTask.FromResult(new CommandEffect("LocalBattlePass",new LocalBattlePassOutcome("MissionsCurrent",account,assets)));}
            if(command is LocalBattlePassMissionClaimCommand claim)
            {Claims.Add(claim);return ValueTask.FromResult(new CommandEffect("LocalBattlePass",new LocalBattlePassOutcome("MissionClaimed",account,assets)));}
            if(command is LocalBattlePassShopVisitCommand)
            {Visits++;return ValueTask.FromResult(new CommandEffect("LocalBattlePass",new LocalBattlePassOutcome("ShopVisited",account,assets)));}
            throw new InvalidOperationException("Unexpected test command");
        }
    }
    private sealed class Inner(string outcome,Action? onHandle=null):IFrameHandler
    {public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token){onHandle?.Invoke();return ValueTask.FromResult(new RouteResult(outcome));}}
    private static async Task<(LocalBattlePassDefinition Definition,LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> Initialize(GameSession session,LocalEntryPhase phase)
    {
        var now=DateTimeOffset.UtcNow;
        var state=new LocalBattlePassMissionState {DailyPeriod=LocalBattlePassMissionRules.DailyPeriod(now),WeeklyPeriod=LocalBattlePassMissionRules.WeeklyPeriod(now),
            Daily=Enumerable.Range(1,6).Select(id=>new LocalBattlePassMissionProgress(id)).ToImmutableArray(),
            Weekly=Enumerable.Range(23,6).Select(id=>new LocalBattlePassMissionProgress(id)).ToImmutableArray(),
            Season=Enumerable.Range(42,30).Select(id=>new LocalBattlePassMissionProgress(id)).ToImmutableArray()};
        var definition=new LocalBattlePassDefinition(new string('A',64),1,2,3,ImmutableDictionary<int,ImmutableArray<LocalBattlePassReward>>.Empty,Enumerable.Repeat(1000,100).ToImmutableArray())
        {Schedule=new(1,int.MaxValue),Missions=Enumerable.Range(1,84).ToImmutableDictionary(id=>id,id=>new LocalBattlePassMissionDefinition(id,10,200,3,"fixture",-1))};
        var c=new LocalCharacter(1,0,"mission-wire",0,20,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var premium=LocalAccountPremium.Empty with {BattlePass=new LocalBattlePassState(definition.ResourceHash){MissionState=state}};
        var account=new LocalAccountSnapshot("local",session.Id,1,phase,[c],c){Premium=premium};
        var assets=new LocalAssetsSnapshot(session.Id,1,1,0,[]){Premium=premium};
        await session.SubmitAsync(new Set(account,assets));return(definition,account,assets);
    }
    private static WirePacket Packet(ushort opcode,byte[] body)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,1,body),TransportKind.Game,PacketDirection.ClientToServer);
    private static async Task Route()
    {
        var executor=new Executor();await using var session=new GameSession(8,executor);var f=await Initialize(session,LocalEntryPhase.TownReady);
        var handler=LocalBattlePassModule.Routes([],()=>f.Definition).Single(r=>r.Key.Opcode==1767).Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>{frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        await handler.HandleAsync(Packet(1767,Body(0,2,9999)),context,default);
        Check.Equal(0,executor.Claims.Count);Check.Equal(1,executor.Visits);
        Check.Bytes(LocalBattlePassPackets.MissionAcknowledged(Body(0,2,9999)),frames[0].Body);
        Check.True(frames.Any(frame=>frame.Opcode==1851&&frame.Body.Length==505));frames.Clear();
        await handler.HandleAsync(Packet(1767,Body(0,3,int.MaxValue)),context,default);
        Check.Equal(1,executor.Visits);Check.Equal(0,executor.Claims.Count);Check.Bytes(new byte[]{0,0,0},frames[0].Body);frames.Clear();
        await handler.HandleAsync(Packet(1767,Body(1,25,1,0)),context,default);
        Check.Equal(1,executor.Claims.Count);Check.Equal(new LocalBattlePassMissionClaimCommand(LocalBattlePassMissionGroup.Weekly,25),executor.Claims[0]);
        Check.Equal(17,frames.Single(frame=>frame.Opcode==1767).Body.Length);Check.Equal(0,executor.Refreshes.Count);
    }
    private static async Task LoginAndProjection()
    {
        var executor=new Executor();await using var session=new GameSession(8,executor);var f=await Initialize(session,LocalEntryPhase.Selected);
        var routes=LocalBattlePassModule.Routes([
            new(new(TransportKind.Game,PacketDirection.ClientToServer,1,4),new Inner("LocalEntrySelected")),
            new(new(TransportKind.Game,PacketDirection.ClientToServer,1,999),new Inner("Observed"))],()=>f.Definition).ToDictionary(row=>row.Key.Opcode,row=>row.Value);
        bool fail=false;var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>
        {
            var frame=PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);
            if(fail&&frame.Opcode==1851)throw new IOException("mission projection send failed");
            frames.Add(frame);return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        await routes[4].HandleAsync(Packet(4,[]),context,default);Check.True(executor.Refreshes.SequenceEqual(new[]{true}));
        await routes[999].HandleAsync(Packet(999,[]),context,default);Check.Equal(1,executor.Refreshes.Count);
        await session.SubmitAsync(new Set(f.Account with {Phase=LocalEntryPhase.TownReady},f.Assets));
        fail=true;
        try{await routes[999].HandleAsync(Packet(999,[]),context,default);throw new InvalidOperationException("Expected send failure");}
        catch(IOException){ }
        fail=false;frames.Clear();await routes[999].HandleAsync(Packet(999,[]),context,default);
        Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{1850,1851,1852}));
        var rejected=LocalBattlePassModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,4),new Inner("LocalEntryInvalid"))],()=>f.Definition).First().Value;
        await rejected.HandleAsync(Packet(4,[]),context,default);Check.Equal(1,executor.Refreshes.Count);
    }
    private static async Task RefreshBeforeGameplay()
    {
        var executor=new Executor();await using var session=new GameSession(8,executor);var f=await Initialize(session,LocalEntryPhase.TownReady);
        var yesterday=DateTimeOffset.UtcNow.AddDays(-1);
        var prior=f.Account.Premium.BattlePass.MissionState with {DailyPeriod=LocalBattlePassMissionRules.DailyPeriod(yesterday),WeeklyPeriod=LocalBattlePassMissionRules.WeeklyPeriod(yesterday)};
        var premium=f.Account.Premium with {BattlePass=f.Account.Premium.BattlePass with {MissionState=prior}};
        await session.SubmitAsync(new Set(f.Account with {Premium=premium},f.Assets with {Premium=premium}));
        bool observed=false;
        var inner=new Inner("Observed",()=>{Check.True(executor.Refreshes.SequenceEqual(new[]{false}));observed=true;});
        var handler=LocalBattlePassModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,999),inner)],()=>f.Definition).First().Value;
        await handler.HandleAsync(Packet(999,[]),new(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask),default);
        Check.True(observed);
    }
}
