using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task UnfinishedReturnCallbacksTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        await using var f=await Seed("unfinished-return-callbacks-tcp",owner:owner.Id,token:deadline.Token);
        f.Settlement=LocalDungeonSettlementState.Empty;
        var sink=new MemorySink();TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(entry.Routes())),false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,
            new LocalRevivalExecutor(f.Store,new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters())));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticRetryBootstrapCommand(),deadline.Token);
            // C42 may commit before the native window's queued empty C70 even
            // when this run never acquired a result receipt. Neither callback
            // can reopen cards, cancel the pending real C35 or create a reward.
            await LocalEntryTests.Send(client,42,[],1);
            await LocalEntryTests.ReadExpected(client,0,23,1);await LocalEntryTests.ReadExpected(client,0,24,1);
            await Barrier(2);
            var returned=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            var recovery=owner.Snapshot.Get<LocalTownRecovery>()!;
            Check.Equal(LocalDungeonState.Empty,owner.Snapshot.Get<LocalDungeonState>()!);
            Check.True(recovery.Current(returned)&&!recovery.SelectorOnly&&recovery.CommittedDungeonReturn);
            Check.Equal(LocalDungeonSettlementState.Empty,owner.Snapshot.Get<LocalDungeonSettlementState>()!);
            await Sql(f,"CREATE TRIGGER unfinished_callback_no_write BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='late layout must not write'");
            await LocalEntryTests.Send(client,70,[],3);await LocalEntryTests.Send(client,69,[],4);await Barrier(5);
            // A native C117 can already be queued when return commits and retires the run.
            await LocalEntryTests.Send(client,117,Boss().CompleteBody.ToArray(),6);await Barrier(7);
            Check.True(owner.Snapshot.Active);Check.Equal(1,server.ActiveConnections);
            Check.True(ReferenceEquals(returned,owner.Snapshot.Get<LocalAccountSnapshot>()));
            Check.True(ReferenceEquals(assets,owner.Snapshot.Get<LocalAssetsSnapshot>()));
            Check.True(ReferenceEquals(recovery,owner.Snapshot.Get<LocalTownRecovery>()));
            var cold=await f.ColdStoreAsync();var saved=await cold.ReadLocalEntryAsync(owner.Id,returned.Epoch,deadline.Token);
            Check.True(LocalAssetsRules.SameAccountFacts(returned,saved));Check.True(LocalItemRules.SameAssets(assets,await cold.ReadAssetsAsync(saved,deadline.Token)));
            await Sql(f,"DROP TRIGGER unfinished_callback_no_write");
            using(var replacement=await f.Store.PrepareLoginAsync(Guid.NewGuid(),deadline.Token))replacement.Commit();
            var retired = await owner.SubmitAsync(Boss(), deadline.Token);
            Check.Equal(LocalDungeonSettlementStatus.LeaseLost, ((LocalDungeonSettlementOutcome)retired.Outcome!).Result);
            await LocalEntryTests.Send(client,70,[],8);
            Check.Equal(0,await client.ReceiveAsync(new byte[1],SocketFlags.None,deadline.Token));
        }
        finally{client.Dispose();await server.DisposeAsync();}
        async Task Barrier(ushort sequence)
        {
            try
            {await LocalEntryTests.Send(client,120,[],sequence);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence)).Body);}
            catch(Exception error)
            {
                var traces=sink.Traces.Where(trace=>trace.Opcode is 42 or 69 or 70 or 117 or 120||trace.Exception is not null).TakeLast(16)
                    .Select(trace=>new {trace.Direction,trace.Opcode,trace.Outcome,trace.Detail,Sequence=trace.Payload?.Sequence,
                        Exception=trace.Exception?.Message});
                throw new InvalidOperationException($"Unfinished return TCP barrier{sequence}: {JsonSerializer.Serialize(traces)}",error);
            }
        }
    }
    private static async Task UnrelatedRecoveryRejectsCardCallbacks()
    {
        await using var f=await Seed("unrelated-recovery-callbacks");
        f.Run=LocalDungeonState.Empty;f.Settlement=LocalDungeonSettlementState.Empty;
        var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,new FoundationExecutor()));
        var cancellation=f.Apply(await executor.ExecuteAsync(new LocalDungeonSelectionReturnCommand(),f.Context,default));
        Check.Equal(LocalRevivalStatus.Returned,((LocalRevivalOutcome)cancellation.Outcome!).Result);
        var unopened=f.Recovery!;
        Check.True(unopened.Current(f.Account)&&!unopened.SelectorOnly&&!unopened.CommittedDungeonReturn);
        // Teleport and communicator scene transitions construct the default
        // recovery token too; its Current/SelectorOnly facts grant no result UI.
        foreach(var recovery in new[]{unopened,new LocalTownRecovery(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,Guid.NewGuid()),
            unopened with { SelectorOnly=true, CommittedDungeonReturn=true }})
        {
            f.Recovery=recovery;var account=f.Account;var assets=f.Assets;
            Check.True(recovery.Current(account)&&(recovery.SelectorOnly||!recovery.CommittedDungeonReturn));
            foreach(SessionCommand command in new SessionCommand[]{new LocalDungeonCardLayoutCommand(),new LocalDungeonCardScrollCommand(),Boss()})
            {
                var rejected=await executor.ExecuteAsync(command,f.Context,default);
                Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)rejected.Outcome!).Result);
                Check.True(rejected.Prepared is null&&rejected.Outcome.StateChanges.IsEmpty);
            }
            Check.True(ReferenceEquals(account,f.Account)&&ReferenceEquals(assets,f.Assets));
            var cold=await f.ColdStoreAsync();var saved=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
            Check.True(LocalAssetsRules.SameAccountFacts(account,saved));Check.True(LocalItemRules.SameAssets(assets,await cold.ReadAssetsAsync(saved,default)));
        }
    }
    private static async Task ReturnedCallbacks()
    {
        await using var f=await Seed("returned-callbacks");await Kill(f,402);await Kill(f,403);
        await Execute(f,Boss());await Execute(f,Play());var completed=f.Run;
        var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,new FoundationExecutor()));
        f.Apply(await executor.ExecuteAsync(new LocalDungeonReturnCommand(),f.Context,default));
        Check.Equal(LocalDungeonState.Empty,f.Run);Check.True(f.Recovery!.Current(f.Account));
        var returned=f.Context;var account=f.Account;var assets=f.Assets;
        await Sql(f,"CREATE TRIGGER returned_callback_no_write BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='late UI must be read-only'");
        foreach(var command in new SessionCommand[]{new LocalDungeonCardScrollCommand(),new LocalDungeonCardLayoutCommand()})
        {
            for(int replay=0;replay<2;replay++)
            {
                var effect=await executor.ExecuteAsync(command,f.Context,default);
                Check.Equal(LocalDungeonSettlementStatus.RetiredWindow,((LocalDungeonSettlementOutcome)effect.Outcome!).Result);
                Check.True(effect.Prepared is null);Check.True(effect.Outcome.StateChanges.IsEmpty);
            }
        }
        await Sql(f,"DROP TRIGGER returned_callback_no_write");
        f.Apply(await executor.ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),f.Context,default));
        Check.True(!f.Recovery!.Current(f.Account));
        Check.Equal(LocalDungeonSettlementStatus.RetiredWindow,(await Execute(f,new LocalDungeonCardScrollCommand())).Result);
        Check.Equal(account,f.Account);Check.True(LocalItemRules.SameAssets(assets,f.Assets));
        var cold=await f.ColdStoreAsync();var saved=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.True(LocalAssetsRules.SameAccountFacts(account,saved));Check.True(LocalItemRules.SameAssets(assets,await cold.ReadAssetsAsync(saved,default)));
        // Active/loading runs, missing or foreign result windows and reward
        // commands cannot acquire this purely retired-UI disposition.
        foreach(var run in new[]{completed,completed with {Phase=LocalDungeonPhase.Loading},LocalDungeonState.Empty with {RunId=Guid.NewGuid()}})
        {
            var context=f.Context with {Snapshot=f.Context.Snapshot with {Modules=f.Context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run)}};
            var effect=await executor.ExecuteAsync(new LocalDungeonCardScrollCommand(),context,default);
            Check.True(((LocalDungeonSettlementOutcome)effect.Outcome!).Result!=LocalDungeonSettlementStatus.RetiredWindow);
        }
        foreach(var state in new[]{LocalDungeonSettlementState.Empty,f.Settlement! with {Owner=Guid.NewGuid()},
            f.Settlement! with {Epoch=f.Account.Epoch+1},f.Settlement! with {CharacterId=999},f.Settlement! with {ResultSent=false}})
        {
            var context=f.Context with {Snapshot=f.Context.Snapshot with {Modules=f.Context.Snapshot.Modules!.SetItem(typeof(LocalDungeonSettlementState),state)}};
            Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)(await executor.ExecuteAsync(new LocalDungeonCardScrollCommand(),context,default)).Outcome!).Result);
        }
        foreach(var command in new SessionCommand[]{Play(),Free(),Paid()})
            Check.Equal(LocalDungeonSettlementStatus.LeaseLost,(await Execute(f,command)).Result);
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)(await executor.ExecuteAsync(new LocalDungeonCardScrollCommand(),returned with {SessionId=Guid.NewGuid()},default)).Outcome!).Result);
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:1)));
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)(await executor.ExecuteAsync(new LocalDungeonCardScrollCommand(),returned,default)).Outcome!).Result);
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default))login.Commit();
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)(await executor.ExecuteAsync(new LocalDungeonCardLayoutCommand(),returned,default)).Outcome!).Result);
    }
    private static async Task ReturnedCallbacksTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        await using var f=await Seed("returned-callbacks-tcp",owner:owner.Id,token:deadline.Token);
        await Kill(f,402);await Kill(f,403);await Execute(f,Boss());await Execute(f,Play());var completed=f.Run;
        var sink=new MemorySink();TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(entry.Routes())),false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(completed.Definition!),
                new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),f.Store)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticRetryBootstrapCommand(),deadline.Token);
            // Reproduce the incident order: successful native42 then a late
            // empty69 before the first native town-position35.
            await CounterTests.Write(client,PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,42,1,[])
                .Concat(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,69,2,[])).ToArray());
            await LocalEntryTests.ReadExpected(client,0,23,1);await LocalEntryTests.ReadExpected(client,0,24,1);
            await Barrier(3);var returned=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.True(owner.Snapshot.Get<LocalTownRecovery>()!.Current(returned));
            await Sql(f,"CREATE TRIGGER returned_tcp_no_write BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='late UI must be read-only'");
            await LocalEntryTests.Send(client,69,[],4);await LocalEntryTests.Send(client,70,[],5);await Barrier(6);
            Check.True(ReferenceEquals(returned,owner.Snapshot.Get<LocalAccountSnapshot>()));
            Check.True(ReferenceEquals(assets,owner.Snapshot.Get<LocalAssetsSnapshot>()));
            await Sql(f,"DROP TRIGGER returned_tcp_no_write");
            await LocalEntryTests.Send(client,35,LocalEntryTests.Position(450,234),7);
            int restored=0;
            while(true)
            {
                var packet=await LocalEntryTests.Read(client);Check.Equal((byte)0,packet.Class);
                Check.True(packet.Opcode is not (34 or 35 or 69 or 70 or 71));Check.True(++restored<=30);
                if(packet.Opcode==120)break;
            }
            Check.True(restored>10);Check.Equal(LocalTownRecovery.Empty,owner.Snapshot.Get<LocalTownRecovery>()!);
            await LocalEntryTests.Send(client,69,[],8);await LocalEntryTests.Send(client,70,[],9);await Barrier(10);
            var town=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Equal(returned.Selected!.Gameplay.Progression.Experience,town.Selected!.Gameplay.Progression.Experience);
            Check.Equal(JsonSerializer.Serialize(assets.Receipts),JsonSerializer.Serialize(owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts));
            var saved=await (await f.ColdStoreAsync()).ReadLocalEntryAsync(owner.Id,f.Account.Epoch,deadline.Token);
            Check.True(LocalAssetsRules.SameAccountFacts(town,saved));Check.Equal(assets.Gold,(await f.Store.ReadAssetsAsync(saved,deadline.Token)).Gold);
            await LocalEntryTests.Send(client,15,[3,0,0,0],11);Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,15,11)).Body);
            foreach(ushort opcode in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(client,0,opcode,11);
            await LocalEntryTests.Send(client,16,[3,0,0,0,0,0,0,0,0,255,255,0,0,0,0,0,0,0,0,0,0],12);
            foreach(var (cls,opcode) in new (byte,ushort)[]{(0,9),(1,16),(0,5),(0,2),(0,2),(0,28),(0,29),(0,36),(0,2),(0,9),(0,120)})
                await LocalEntryTests.ReadExpected(client,cls,opcode,12);
            Check.True(owner.Snapshot.Active);Check.Equal(1,server.ActiveConnections);
            Check.Equal(LocalDungeonPhase.Loading,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.True(completed.RunId!=owner.Snapshot.Get<LocalDungeonState>()!.RunId);
            Check.Equal(LocalDungeonSettlementState.Empty,owner.Snapshot.Get<LocalDungeonSettlementState>()!);
        }
        finally{client.Dispose();await server.DisposeAsync();}
        async Task Barrier(ushort sequence)
        {await LocalEntryTests.Send(client,120,[],sequence);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence)).Body);}
    }
}
