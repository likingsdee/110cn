using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Microsoft.Extensions.Logging.Abstractions;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static LocalDungeonExecutor RubyExtendedExecutor(Fixture f,ILocalDungeonCatalog? catalog=null)=>new(f.Store,new RubyTowns(),catalog??new RubyExtensionTests.Catalog(),new FoundationExecutor(),f.Store,f.Quests,true);
    private static async Task RubyExtendedFloor(Fixture f,ILocalDungeonCatalog? catalog=null)
    {
        var executor=RubyExtendedExecutor(f,catalog);
        var outcome=(LocalDungeonOutcome)f.Apply(await executor.ExecuteAsync(new LocalDungeonEnterCommand(9700,true,0){Difficulty=2},f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonStatus.EntryStarted,outcome.Result);
        f.Apply(await executor.ExecuteAsync(new LocalDungeonLoadedCommand(),f.Context,default));
        await RubyReachBoss(f);await RubyRoomKills(f);Check.True(f.Run.DungeonCleared);
    }
    private static LocalRubyTreasureExecutor RubyTreasures(Fixture f,ILocalAssetsStore? store=null)=>new(store??f.Store,new RubyExtensionTests.Catalog(),new RubyExtensionTests.Templates(),new RubyTowns(),new FoundationExecutor());
    private static LocalRubyTreasureCommand RubyClaim(params int[] slots)=>new([..slots],[..RubyExtensionTests.Selection(slots)]);
    private static async Task<LocalRubyTreasureOutcome> RubyClaim(Fixture f,params int[] slots)
        =>(LocalRubyTreasureOutcome)f.Apply(await RubyTreasures(f).ExecuteAsync(RubyClaim(slots),f.Context,default)).Outcome!;
    private static async Task<Fixture> RubyExtendedSeed(string name,Guid? owner=null)
    {
        var f=await RubyFixture(name,owner);
        try
        {
            f.Run=f.Run with {Permissions=f.Run.Permissions.AddRange(RubyExtensionTests.Rules().HiddenIds)};
            return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    internal static async Task RubyExtensions()
    {
        await using var f=await RubyExtendedSeed("ruby-extra");var now=DateTimeOffset.UtcNow;var config=RubyExtensionTests.Rules();
        var d=new RubyExtensionTests.Catalog().GetForCharacter(180,9711,f.Account.Selected!,0,[],2,1)!;
        var possible=new HashSet<uint>();
        for(uint seed=1;seed<=128;seed++)
        {
            var probe=f.Run with {Definition=d with {RubyResources=config with {BossRate=0}},Seed=seed,
                RubyEntry=new(LocalRubyCurse.Policy,f.Account.Selected!.Id,Guid.NewGuid(),9711,9711,12,20261022,seed,d.ResourceHash)};
            possible.Add(LocalRubyRoutes.Plan(f.Assets,probe).Next);
        }
        Check.Equal(10,possible.Count);Check.True(possible.All(LocalRubyRoutes.Hidden));
        bool sawHidden=false,sawJump=false,checkedRollback=false;int count=0;ushort fatigue=f.Account.Selected!.Gameplay.Progression.Fatigue;
        while(LocalRubyCurse.Progress(f.Assets,now).Cleared<60)
        {
            Check.True(count++<100);byte before=LocalRubyCurse.Progress(f.Assets,now).Cleared;
            uint next=LocalRubyCurse.Next(f.Assets,9700,now);
            if(LocalRubyRoutes.Hidden(next)&&!checkedRollback)
            {
                long revision=f.Account.Selected.Revision;
                await Sql(f,"CREATE TRIGGER abort_hidden_entry BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='hidden rollback'");
                try{f.Apply(await RubyExtendedExecutor(f).ExecuteAsync(new LocalDungeonEnterCommand(9700,true,0){Difficulty=2},f.Context,default));}catch(LocalEntryPersistenceException){}
                Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(next,LocalRubyCurse.Next(f.Assets,9700,now));Check.Equal(fatigue,f.Account.Selected.Gameplay.Progression.Fatigue);
                await Sql(f,"DROP TRIGGER abort_hidden_entry");checkedRollback=true;
            }
            await RubyExtendedFloor(f);Check.Equal(next,f.Run.Definition!.Id);
            fatigue-=LocalRubyRoutes.Hidden(next)?(ushort)3:(ushort)2;Check.Equal(fatigue,f.Account.Selected.Gameplay.Progression.Fatigue);
            byte after=LocalRubyCurse.Progress(f.Assets,now).Cleared;
            if(LocalRubyRoutes.Hidden(next))
            {
                sawHidden=true;Check.Equal(before,after);
                var projected=LocalRubyProjection.Packets(f.Assets,f.Run).Single(packet=>packet.Opcode==1737).Body;
                Check.Equal(6,projected.Length);Check.Equal((byte)1,projected[0]);
                Check.Equal(next,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(projected.AsSpan(1)));
                Check.Equal(after,projected[5]);
                // A hidden clear identifies its own box kind, while the native
                // hidden-return consumer selects the next normal floor by progress.
                Check.Equal(LocalRubyCurse.Ids[after],LocalRubyCurse.Next(f.Assets,9700,now));
            }
            else if(after>before+1)sawJump=true;
            _=LocalRubyCurse.RequireClear(f.Account,f.Assets,f.Run);
        }
        Check.True(sawHidden&&sawJump&&checkedRollback);
        var earned=LocalRubyTreasure.Read(f.Assets,now);Check.True(earned.Boxes.Length>=12);Check.Equal((byte)0,earned.Claimed);
        // Real no-board return, followed by the already verified town recovery
        // command; no synthetic inventory or clear proof is introduced.
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(2))).Result);
        f.Apply(await new LocalRevivalExecutor(f.Store,new FoundationExecutor()).ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),f.Context,default));
        Check.Equal(LocalRubyTreasureStatus.Projected,(await RubyClaim(f)).Result);
        long rev=f.Account.Selected!.Revision;var request=RubyClaim(0,1);
        await Sql(f,"CREATE TRIGGER abort_ruby_claim BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='claim rollback'");
        var rolled=(LocalRubyTreasureOutcome)f.Apply(await RubyTreasures(f).ExecuteAsync(request,f.Context,default)).Outcome!;
        Check.True(rolled.Result==LocalRubyTreasureStatus.PersistenceFailure,rolled.Reason??rolled.Result.ToString());
        Check.Equal(rev,f.Account.Selected.Revision);Check.Equal((byte)0,LocalRubyTreasure.Read(f.Assets,now).Claimed);await Sql(f,"DROP TRIGGER abort_ruby_claim");
        Check.Equal(LocalRubyTreasureStatus.Claimed,(await RubyClaim(f,0,1)).Result);rev=f.Account.Selected.Revision;
        // Read a v1 receipt made from the same actual committed source/grants;
        // only the historical request representation and policy identity differ.
        var current=f.Assets.Receipts[LocalRubyTreasure.ClaimKey(f.Run.RubyTreasureView!,RubyClaim(0,1).Body)];
        var currentProof=System.Text.Json.JsonSerializer.Deserialize<LocalRubyTreasureClaim>(current.Input)!;
        byte[] legacyBody=RubyExtensionTests.CompoundBody(0,1);
        string legacyKey=$"ruby-treasure:{earned.Week}:{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(legacyBody))}";
        var legacyProof=currentProof with {Policy=LocalRubyTreasure.LegacyPolicy,Body=Convert.ToBase64String(legacyBody),View=null};
        var legacyAssets=f.Assets with {Receipts=f.Assets.Receipts.Remove(current.Key).Add(legacyKey,current with {Key=legacyKey,Input=System.Text.Json.JsonSerializer.Serialize(legacyProof)})};
        Check.True(LocalRubyTreasure.Read(legacyAssets,now).Boxes.SequenceEqual(LocalRubyTreasure.Read(f.Assets,now).Boxes));
        string v2Key=LocalRubyTreasure.ClaimKey(earned.Week,RubyClaim(0,1).Body);
        var v2Proof=currentProof with {Policy=LocalRubyTreasure.PreviousPolicy,View=null};
        var v2Assets=f.Assets with {Receipts=f.Assets.Receipts.Remove(current.Key).Add(v2Key,current with {Key=v2Key,Input=System.Text.Json.JsonSerializer.Serialize(v2Proof)})};
        Check.True(LocalRubyTreasure.Read(v2Assets,now).Boxes.SequenceEqual(LocalRubyTreasure.Read(f.Assets,now).Boxes));
        Check.Equal((byte)2,LocalRubyTreasure.Read(v2Assets,now).Claimed);
        Check.Equal(LocalRubyTreasureStatus.Replay,(await RubyClaim(f,0,1)).Result);Check.Equal(rev,f.Account.Selected.Revision);
        Check.Equal(LocalRubyTreasureStatus.Projected,(await RubyClaim(f)).Result);
        var cause=new IOException("Synthetic Ruby claim result lost after COMMIT");
        var effect=await RubyTreasures(f,new UnknownStore(f.Store,cause)).ExecuteAsync(RubyClaim(0,1,2),f.Context,default);
        using(var write=effect.Prepared!)
        {try{write.Commit();throw new InvalidDataException("Unknown Ruby COMMIT was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
        Check.Equal(rev,f.Account.Selected.Revision);
        var cold=await f.ColdStoreAsync();f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal((byte)5,LocalRubyTreasure.Read(f.Assets,now).Claimed);Check.Equal(LocalRubyTreasureStatus.Replay,(await RubyClaim(f,0,1,2)).Result);
        Check.Equal(LocalRubyTreasureStatus.Rejected,(await RubyClaim(f,5)).Result);
        Check.Equal(5U,LocalItemRules.All(f.Assets).Where(item=>LocalRubyTreasure.BoxIds.Contains(item.Template.TemplateId)).Aggregate(0U,(sum,item)=>sum+item.Count));
        Check.True(LocalRubyTreasure.Read(f.Assets,now.AddDays(7)).Boxes.IsEmpty);
        var stale=await RubyTreasures(f).ExecuteAsync(RubyClaim(5),f.Context with {SessionId=Guid.NewGuid()},default);
        Check.Equal(LocalRubyTreasureStatus.LeaseLost,((LocalRubyTreasureOutcome)stale.Outcome!).Result);
    }
    internal static async Task RubyTreasureTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(35));var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        await using var f=await RubyExtendedSeed("ruby-treasure-tcp",owner.Id);
        while(LocalRubyTreasure.VisibleSlots(LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow).Boxes).Length<2)await RubyExtendedFloor(f);
        var initial=LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow);
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Selecting,180,LocalRubyCurse.Ids);
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        bootstrap.Fixture=f;bootstrap.Inner=new LocalRubyTreasureExecutor(f.Store,new RubyExtensionTests.Catalog(),new RubyExtensionTests.Templates(),new RubyTowns(),new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()));
        server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalRubyTreasureModule.Routes(entry.Routes()),false),sink,NullLogger.Instance,()=>owner);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var cancellation=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            ushort seq=1;
            long compoundRevision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
            var compoundAssets=await f.Store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,deadline.Token);
            foreach(var body in new[]{RubyExtensionTests.CompoundBody(0,1),RubyExtensionTests.CompoundBody(0,1),new byte[23],new byte[24]})
            {
                await LocalEntryTests.Send(client,1875,body,seq);
                Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(client,1,1875,seq++)).Body);
            }
            var afterCompound=await f.Store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,deadline.Token);
            Check.Equal(compoundRevision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            Check.Equal(compoundAssets.Revision,afterCompound.Revision);Check.Equal(compoundAssets.Receipts.Count,afterCompound.Receipts.Count);
            await LocalEntryTests.Send(client,1719,RubyExtensionTests.Selection(),seq);
            Check.Bytes(LocalRubyPackets.Treasury(initial.Boxes),(await LocalEntryTests.ReadExpected(client,0,1738,seq)).Body);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,1719,seq++)).Body);
            await LocalEntryTests.Send(client,1719,RubyExtensionTests.Selection(0),seq);
            await LocalEntryTests.ReadExpected(client,0,14,seq);
            var afterFirst=initial.Boxes.SetItem(0,uint.MaxValue);
            Check.Bytes(LocalRubyPackets.Treasury(afterFirst,1),(await LocalEntryTests.ReadExpected(client,0,1738,seq)).Body);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,1719,seq++)).Body);
            long revision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
            await LocalEntryTests.Send(client,1719,RubyExtensionTests.Selection(0),seq);
            await LocalEntryTests.ReadExpected(client,0,1738,seq);await LocalEntryTests.ReadExpected(client,1,1719,seq++);
            Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            // The identical twenty bytes now select another earned source after
            // an explicit refresh. They must produce a second inventory delta.
            await LocalEntryTests.Send(client,1875,RubyExtensionTests.CompoundBody(),seq);
            Check.Bytes(LocalRubyPackets.Treasury(afterFirst,1),(await LocalEntryTests.ReadExpected(client,0,1738,seq++)).Body);
            await LocalEntryTests.Send(client,1719,RubyExtensionTests.Selection(0),seq);
            await LocalEntryTests.ReadExpected(client,0,14,seq);
            Check.Bytes(LocalRubyPackets.Treasury(afterFirst.SetItem(1,uint.MaxValue),2),(await LocalEntryTests.ReadExpected(client,0,1738,seq)).Body);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,1719,seq++)).Body);
            revision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
            await LocalEntryTests.Send(client,1719,RubyExtensionTests.Selection(0),seq);
            await LocalEntryTests.ReadExpected(client,0,1738,seq);await LocalEntryTests.ReadExpected(client,1,1719,seq++);
            Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            var committed=await f.Store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,deadline.Token);
            Check.Equal((byte)2,LocalRubyTreasure.Read(committed,DateTimeOffset.UtcNow).Claimed);
            Check.Equal(2U,LocalItemRules.All(committed).Aggregate(0U,(count,item)=>count+item.Count));
            await LocalEntryTests.Send(client,1719,RubyExtensionTests.Selection(99),seq);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(client,1,1719,seq++)).Body);
            await LocalEntryTests.Send(client,120,[],seq);await LocalEntryTests.ReadExpected(client,1,120,seq);
        }
        catch(Exception error){throw new InvalidDataException(string.Join('\n',sink.Traces.Where(t=>t.Outcome=="DispatchFailed"||t.Outcome.Contains("Ruby",StringComparison.Ordinal)).Select(t=>t.Outcome+":"+t.Detail)),error);}
        finally{client.Dispose();await server.StopAsync();await server.DisposeAsync();}
    }
}
