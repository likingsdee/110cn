using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task AbaddonClockTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));var clock=new CardClock();
        var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        await using var f=await AbaddonFixture("abaddon-clock-tcp",owner.Id);await AbaddonExecute(f,new LocalDungeonEnterCommand(100000157,true,0));
        await AbaddonExecute(f,new LocalDungeonLoadedCommand());
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalAbaddonModule.Routes(entry.Routes()));
        server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner,
            new LocalDeathLifecycle(new CardTestLifecycle(),timeProvider:clock));
        bootstrap.Fixture=f;bootstrap.Inner=new LocalAbaddonMechanicsExecutor(f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonExecutor(f.Store,new AbaddonTowns(),AbaddonTests.Catalog(),new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),f.Store,f.Quests,true),
            ()=>clock.Tick*Stopwatch.Frequency/1000),clock);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var cancellation=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            ushort sequence=1;
            async Task Fence(){await LocalEntryTests.Send(client,120,[],sequence);await LocalEntryTests.ReadExpected(client,1,120,sequence++);}
            long coins=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Coin;
            await LocalEntryTests.Send(client,40,[1,0,1,0,0,0],sequence);await LocalEntryTests.ReadExpected(client,0,32,sequence++);
            clock.Tick=3500;await LocalEntryTests.ReadExpected(client,0,32,0);await LocalEntryTests.ReadExpected(client,0,14,0);
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.Death is null);Check.Equal(coins,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);
            var revive=new byte[2];BinaryPrimitives.WriteUInt16LittleEndian(revive,f.Account.Selected!.Id);
            await LocalEntryTests.Send(client,41,revive,sequence);await LocalEntryTests.ReadExpected(client,1,41,sequence++);await Fence();
            long start=clock.Tick;
            await LocalEntryTests.Send(client,1701,[],sequence++);await Fence();
            Check.Equal(20000U,owner.Snapshot.Get<LocalDungeonState>()!.AbaddonClock!.Remaining);long revision=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
            var hp=AbaddonHp(LocalDungeonNavigation.ActorBase(f.Run),1,750);
            await LocalEntryTests.Send(client,1703,hp.Body.ToArray(),sequence++);await Fence();
            Check.Equal(60000U,owner.Snapshot.Get<LocalDungeonState>()!.AbaddonClock!.Remaining);
            clock.Tick=start+1000;await LocalEntryTests.Send(client,1701,[],sequence++);await LocalEntryTests.Send(client,1703,hp.Body.ToArray(),sequence++);await Fence();
            Check.Equal(start,owner.Snapshot.Get<LocalDungeonState>()!.AbaddonClock!.Updated);Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
            var invalid=AbaddonHp(LocalDungeonNavigation.ActorBase(f.Run)+1U,1,500);
            await LocalEntryTests.Send(client,1703,invalid.Body.ToArray(),sequence++);await Fence();
            Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
            await LocalEntryTests.Send(client,1702,[],sequence++);await Fence();
            Check.True(LocalAbaddonMechanicsRules.Failed(owner.Snapshot.Get<LocalDungeonState>()!));Check.Equal(revision+1,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
            clock.Tick=start+4000;
            await LocalEntryTests.ReadExpected(client,0,23,0);await LocalEntryTests.ReadExpected(client,0,24,0);
            Check.Equal(LocalDungeonState.Empty,owner.Snapshot.Get<LocalDungeonState>()!);Check.True(owner.Snapshot.Get<LocalTownRecovery>()!.Current(owner.Snapshot.Get<LocalAccountSnapshot>()!));
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;var cold=await f.Store.ReadAssetsAsync(account,deadline.Token);
            Check.Equal(1,cold.Receipts.Keys.Count(key=>key.StartsWith("abaddon-timeout:",StringComparison.Ordinal)));Check.True(account.Selected!.Gameplay.Mailbox.Mails.IsEmpty);
        }
        catch(Exception error){throw new InvalidDataException(string.Join('\n',sink.Traces.Where(t=>t.Outcome is not ("Received" or "Sending" or "Sent" or "SendEnqueued")).Select(t=>t.Outcome+": "+t.Detail)),error);}
        finally{client.Dispose();await server.StopAsync();await server.DisposeAsync();}
    }
    internal static Task AbaddonTcp()=>AbaddonResultTcp(100000159);
    internal static Task AbaddonFirstResultTcp()=>AbaddonResultTcp(100000158);
    internal static Task AbaddonFifthResultTcp()=>AbaddonResultTcp(100000161);
    private static async Task AbaddonResultTcp(uint dungeon)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        await using var f=await AbaddonFixture("abaddon-tcp-"+dungeon,owner.Id);await AbaddonExecute(f,new LocalDungeonEnterCommand(dungeon,true,0));
        await AbaddonExecute(f,new LocalDungeonLoadedCommand());await AbaddonClear(f);
        ushort boss=(ushort)(LocalDungeonNavigation.ActorBase(f.Run)+f.Run.Room!.Monsters.Length-1);
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalRevivalModule.Routes(LocalAbaddonModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),f.Quests)))),false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;bootstrap.Inner=new LocalMailboxPresentationExecutor(new LocalAbaddonMechanicsExecutor(f.Store,new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalDungeonExecutor(f.Store,new AbaddonTowns(),AbaddonTests.Catalog(),new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),f.Store,f.Quests,true),true)))));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var cancellation=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            ushort seq=1;
            await LocalEntryTests.Send(client,117,Confirmation(boss,f.Account.Selected!.Id).CompleteBody.ToArray(),seq);
            await LocalEntryTests.ReadExpected(client,0,115,seq);await LocalEntryTests.ReadExpected(client,0,31,seq++);
            await LocalEntryTests.Send(client,46,Play().CompleteBody.ToArray(),seq);
            await LocalEntryTests.ReadExpected(client,0,34,seq);await LocalEntryTests.ReadExpected(client,0,37,seq++);
            var emptyResult=await LocalEntryTests.ReadExpected(client,0,35,(ushort)(seq-1));
            Check.Bytes(LocalDungeonSettlementPackets.ClearResultWithoutCards(),emptyResult.Body);
            await LocalEntryTests.ReadExpected(client,0,36,(ushort)(seq-1));
            var times=await LocalEntryTests.ReadExpected(client,0,1724,(ushort)(seq-1));Check.Equal(12,times.Body.Length);
            if(!LocalAbaddonRules.First(dungeon))
            {
                var mail=await LocalEntryTests.ReadExpected(client,0,1723,(ushort)(seq-1));Check.Equal(84,mail.Body.Length);
                await LocalEntryTests.ReadExpected(client,0,99,(ushort)(seq-1));
            }
            await LocalEntryTests.Send(client,120,[],seq);await LocalEntryTests.ReadExpected(client,1,120,seq++);
            long beforeCallbacks=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
            var settled=owner.Snapshot.Get<LocalDungeonSettlementState>();
            for(int repeat=0;repeat<2;repeat++)
            {
                await LocalEntryTests.Send(client,69,[],seq);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,69,seq++)).Body);
                await LocalEntryTests.Send(client,70,[],seq);
                var layout=await LocalEntryTests.ReadExpected(client,1,70,seq++);
                Check.Equal(17,layout.Body.Length);Check.Equal((byte)1,layout.Body[0]);
                Check.Equal(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue,BinaryPrimitives.ReadUInt16LittleEndian(layout.Body.AsSpan(1)));
                Check.True(layout.Body.AsSpan(3).ToArray().All(value=>value==255));
                await LocalEntryTests.Send(client,120,[],seq);await LocalEntryTests.ReadExpected(client,1,120,seq++);
                Check.Equal(beforeCallbacks,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
                Check.Equal(settled,owner.Snapshot.Get<LocalDungeonSettlementState>());
                Check.True(settled is {ResultSent:true,EmptyCardRevealed:true,LayoutSent:false,FreeCardOpenedAt:null});
            }
            if(LocalAbaddonRules.First(dungeon)||dungeon==100000161)
            {
                long resultRevision=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
                await LocalEntryTests.Send(client,46,Play().CompleteBody.ToArray(),seq++);
                await LocalEntryTests.Send(client,120,[],seq);await LocalEntryTests.ReadExpected(client,1,120,seq++);
                Check.Equal(resultRevision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
                Check.True(owner.Snapshot.Get<LocalDungeonSettlementState>() is {ResultSent:true,EmptyCardRevealed:true});
                await LocalEntryTests.Send(client,72,[2,2,1],seq);await LocalEntryTests.ReadExpected(client,1,72,seq++);
                await LocalEntryTests.Send(client,72,ExitCommand(2).CompleteBody.ToArray(),seq);
                await LocalEntryTests.ReadExpected(client,1,72,seq);
                await LocalEntryTests.ReadExpected(client,0,23,seq);await LocalEntryTests.ReadExpected(client,0,24,seq++);
                Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
                long townRevision=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
                await LocalEntryTests.Send(client,69,[],seq++);await LocalEntryTests.Send(client,70,[],seq++);
                await LocalEntryTests.Send(client,120,[],seq);await LocalEntryTests.ReadExpected(client,1,120,seq++);
                Check.Equal(townRevision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
                return;
            }
            await LocalEntryTests.Send(client,72,ExitCommand(1).CompleteBody.ToArray(),seq);
            await LocalEntryTests.ReadExpected(client,1,72,seq);
            await LocalEntryTests.ReadExpected(client,0,23,seq);await LocalEntryTests.ReadExpected(client,0,24,seq++);
            await LocalEntryTests.Send(client,15,[0,0,0,0],seq);
            await LocalEntryTests.ReadExpected(client,1,15,seq);
            var first=await LocalEntryTests.ReadExpected(client,0,1722,seq);Check.Equal((byte)1,first.Body[0]);
            var second=await LocalEntryTests.ReadExpected(client,0,1772,seq);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(second.Body));
            Check.Equal((byte)1,second.Body[^2]);Check.Equal((byte)1,second.Body[^1]);
            foreach(ushort op in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(client,0,op,seq);seq++;
            var body=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(body,100000160);body[4]=1;
            await LocalEntryTests.Send(client,16,body,seq);
            await LocalEntryTests.ReadExpected(client,0,9,seq);await LocalEntryTests.ReadExpected(client,1,16,seq);
            await LocalEntryTests.ReadExpected(client,0,1722,seq);await LocalEntryTests.ReadExpected(client,0,1772,seq);
            foreach(ushort op in new ushort[]{5,2,2})await LocalEntryTests.ReadExpected(client,0,op,seq);
            var info=await LocalEntryTests.ReadExpected(client,0,28,seq);Check.Equal(100000160U,BinaryPrimitives.ReadUInt32LittleEndian(info.Body));
            foreach(ushort op in new ushort[]{29,36,2,9,120})await LocalEntryTests.ReadExpected(client,0,op,seq);seq++;
            long revision=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
            await LocalEntryTests.Send(client,16,body,seq);await LocalEntryTests.ReadExpected(client,1,16,seq++);
            await LocalEntryTests.Send(client,120,[],seq);await LocalEntryTests.ReadExpected(client,1,120,seq++);
            Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);Check.Equal((ushort)146,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
        }
        catch(Exception error){throw new InvalidDataException(string.Join('\n',sink.Traces.Where(t=>t.Outcome is not ("Received" or "Sending" or "Sent" or "SendEnqueued")).Select(t=>t.Outcome+": "+t.Detail)),error);}
        finally{client.Dispose();await server.StopAsync();await server.DisposeAsync();}
    }
}
