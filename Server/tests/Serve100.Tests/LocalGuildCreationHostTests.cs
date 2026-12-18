using System.Collections.Immutable;
using System.Reflection;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGuildCreationHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Guild creation opening preserves native unverified controls without a synthetic certification result",Opening);
        yield return("Guild certification projections reject expired invitations and old identities before enqueue and after character leave",ProjectionScope);
        yield return("Guild certification disconnect cleanup still ends the matching consent when the trading peer closes concurrently",CleanupAfterTradeFailure);
    }
    private sealed record Seed(ImmutableArray<IModuleState> Values):SessionCommand;
    private sealed record Seeded(ImmutableArray<IModuleState> Values):IModuleOutcome
    {public string Status=>"Seeded";public ImmutableArray<IModuleState> StateChanges=>Values;}
    private sealed class ScopeExecutor:ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        =>ValueTask.FromResult(new CommandEffect("Seeded",new Seeded(((Seed)command).Values)));}
    private sealed class ClosingLifecycle:IConnectionLifecycle
    {
        public int ClosedCalls;
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)=>ValueTask.CompletedTask;
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)
        {ClosedCalls++;return ValueTask.CompletedTask;}
    }
    private sealed class LeaveHandler(LocalAccountSnapshot account,LocalGuildCertification state):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {await context.Session.SubmitAsync(new Seed([account with{Phase=LocalEntryPhase.CharacterList,Selected=null},state]),token);return new("Left");}
    }
    private sealed class OpeningExecutor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var character=new LocalCharacter(1,0,"Founder",0,50,1,0,new(ImmutableDictionary<string,long>.Empty),1,0,1,1,1,0,new('A',64));
            var account=new LocalAccountSnapshot("local",context.SessionId,1,LocalEntryPhase.TownReady,[character],character);
            return ValueTask.FromResult(new CommandEffect("LocalGuild",new LocalGuildOutcome(LocalGuildStatus.Opened,account,
                Pending:new(context.SessionId,1,1,null),Apply:true)));
        }
    }
    private static async Task Opening()
    {
        await using var session=new GameSession(8,new OpeningExecutor());var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>
            {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,158,1,[]),TransportKind.Game,PacketDirection.ClientToServer);
        var result=await LocalGuildModule.Routes().Single(route=>route.Key.Opcode==158).Value.HandleAsync(request,context,default);
        Check.Equal("LocalGuildOpened",result.Outcome);
        Check.True(frames.Count==0,"C158 must not send N673: true disables invitation, while false displays a rejected certification");
    }
    private static async Task ProjectionScope()
    {
        await using var session=new GameSession(8,new ScopeExecutor());
        var character=new LocalCharacter(1,0,"Founder",0,50,1,0,new(ImmutableDictionary<string,long>.Empty),1,0,1,1,1,0,new('A',64));
        var account=new LocalAccountSnapshot("local",session.Id,1,LocalEntryPhase.TownReady,[character],character);
        var identity=LocalGuildCertificationIdentity.Capture(account);long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var otherIdentity=new LocalGuildCertificationIdentity("cloud:733",Guid.NewGuid(),1,10,"Other");
        var state=new LocalGuildCertification(Guid.NewGuid(),identity,otherIdentity,"Alpha","Intro",now+60,true,false);
        Func<bool>? queued=null;var context=new RouteContext(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {TrySendProjection=(_,current,_)=>{queued=current;return true;}};
        var module=new LocalGuildCreationModule(null!,null!,null!,null!);
        var notify=typeof(LocalGuildCreationModule).GetMethod("Notify",BindingFlags.NonPublic|BindingFlags.Instance)!;
        async Task Notify(ushort opcode,LocalGuildCertification source)
        {await ((ValueTask)notify.Invoke(module,[context,opcode,opcode==672?LocalGuildCreationPackets.Invitation("Alpha",1,"Other","Intro"):new byte[]{1},source,CancellationToken.None])!);Check.True(queued is not null);}
        await session.SubmitAsync(new Seed([account,state]));await Notify(673,state);Check.True(queued!());
        var changed=character with{Id=2,Name="Alternate"};var alternate=account with{Characters=[character,changed],Selected=changed};
        await session.SubmitAsync(new Seed([alternate,state]));Check.True(!queued!());
        // A notification created after the identity change must not capture the
        // new character as the receiver of the old certification.
        await Notify(673,state);Check.True(!queued!());
        var expired=state with{Creator=otherIdentity,Witness=identity,Accepted=false,Expires=now-1};await session.SubmitAsync(new Seed([account,expired]));
        await Notify(672,expired);Check.True(!queued!());
        await session.SubmitAsync(new Seed([account,state]));
        var leave=new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,7),new LeaveHandler(account,state));
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,7,2,[]),TransportKind.Game,PacketDirection.ClientToServer);
        await module.Routes([leave]).Single(route=>route.Key.Opcode==7).Value.HandleAsync(request,context,default);
        Check.True(!session.Snapshot.Get<LocalGuildCertification>()!.Active);
    }
    private static async Task CleanupAfterTradeFailure()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));var token=deadline.Token;
        await using var creator=new GameSession(8,new ScopeExecutor());
        await using var witness=new GameSession(8,new ScopeExecutor());
        await using var tradingPeer=new GameSession(8,new ScopeExecutor());
        LocalAccountSnapshot Account(GameSession session,ushort id,string identity)
        {
            var actor=new LocalCharacter(id,0,"Actor"+id,0,100,1,0,new(ImmutableDictionary<string,long>.Empty),8,2,1,1,1,0,new('A',64))
                {Gameplay=LocalGameplayProfile.Empty with{Initialized=true,Progression=LocalProgressionState.Empty with{Hp=100}}};
            return new(identity,session.Id,1,LocalEntryPhase.TownReady,[actor],actor);
        }
        var first=Account(creator,1,"cloud:1");var second=Account(witness,2,"cloud:2");
        var consent=new LocalGuildCertification(Guid.NewGuid(),LocalGuildCertificationIdentity.Capture(first),
            LocalGuildCertificationIdentity.Capture(second),"Founders","Intro",1,true,false);
        Guid trade=Guid.NewGuid();
        await creator.SubmitAsync(new Seed([first,consent]),token);
        await witness.SubmitAsync(new Seed([second,consent,new LocalPlayerTradeState(trade,witness.Id,1,2,tradingPeer.Id,3,long.MaxValue,true,true,[])]),token);
        await tradingPeer.SubmitAsync(new Seed([new LocalPlayerTradeState(trade,tradingPeer.Id,1,3,witness.Id,2,long.MaxValue,false,true,[])]),token);
        var frames=new List<WirePacket>();
        var receiver=new RouteContext(creator,(bytes,_)=>
            {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var disappearing=new RouteContext(tradingPeer,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask);
        var inner=new ClosingLifecycle();var creation=new LocalGuildCreationModule(null!,null!,null!,null!);
        var lifecycle=new LocalSocialLifecycle(inner,new LocalPlayerTradeModule(null!,null!),()=>[receiver,disappearing],creation);
        // Hold only the trading peer's projection gate. ClosedAsync reaches
        // this wait before returning its task, so cancellation below happens
        // after the active-peer lookup and before ReserveAsync, without sleeps.
        var gate=LocalSessionProjectionGate.For(tradingPeer);await gate.WaitAsync(token);Task closing;
        try
        {
            closing=lifecycle.ClosedAsync(TransportKind.Game,witness).AsTask();
            Check.True(!closing.IsCompleted,"Trade disconnect cleanup must reach the held peer gate");
            tradingPeer.Cancel();
        }
        finally{gate.Release();}
        Exception? failure=null;try{await closing.WaitAsync(token);}catch(Exception error){failure=error;}
        Check.True(failure is OperationCanceledException,"The first trading-peer cleanup error must retain its original classification");
        Check.Equal(1,inner.ClosedCalls);
        Check.True(!creator.Snapshot.Get<LocalGuildCertification>()!.Active,
            "A trading-peer cleanup failure must not skip the independent guild-certification cleanup");
        Check.Equal(1,frames.Count);Check.Equal((ushort)673,frames[0].Opcode);Check.Bytes([0],frames[0].Body);
        Check.True(creator.Snapshot.Active,"The unrelated certification creator must remain online");
    }
}
