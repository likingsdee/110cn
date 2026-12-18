using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static LocalDungeonPaidCardRewardPlan PremiumPlan(uint count=3,uint dungeon=100000002,uint materialId=10312874)
    {
        var material=SpecialMaterial(materialId);var grant=LocalGiftBoxRules.Grant(material,count,DateTimeOffset.UnixEpoch);
        return new(dungeon==MemoryDaily?"LocalMemoryLandResourcePremium/v1":"LocalGhentResourcePremium/v1",new('D',64),dungeon==MemoryDaily?70000U:50000U,0,
            [new(grant.Template,grant.Attributes,grant.Raw119,[]){StackCount=count}]){Surprise=true};
    }
    private static void PremiumRun(Fixture f,uint dungeon=100000002)=>f.Run=f.Run with {Gate=dungeon==MemoryDaily?184:183,Permissions=[dungeon],
        Definition=f.Run.Definition! with {Id=dungeon,Difficulty=dungeon==MemoryDaily?(byte)1:(byte)0,SelectableDifficulties=dungeon==MemoryDaily?[1,2]:[]}};
    private static Task GhentPremiumAtomic()=>PremiumAtomic(100000002,10312874);
    private static Task MemoryPremiumAtomic()=>PremiumAtomic(MemoryDaily,10312873);
    private static async Task PremiumAtomic(uint dungeon,uint materialId)
    {
        long remaining=dungeon==MemoryDaily?30000:50000;
        await using var f=await Seed("ghent-premium-atomic");PremiumRun(f,dungeon);var paid=new PaidRewards(PremiumPlan(dungeon:dungeon,materialId:materialId));
        var material=PremiumPlan(dungeon:dungeon,materialId:materialId).Items.Single().Template;
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [LocalGiftBoxRules.Grant(material,material.StackLimit-1,DateTimeOffset.UnixEpoch)],new(Gold:100000)));
        await Kill(f,402);await Kill(f,403);await Execute(f,Boss(),paidRewards:paid);
        await Execute(f,Play(),paidRewards:paid);await Execute(f,new LocalDungeonCardLayoutCommand(),paidRewards:paid);
        var account=f.Account;var assets=f.Assets;var state=f.Settlement;
        await Sql(f,"CREATE TRIGGER premium_fail BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='premium rollback'");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Paid(),paidRewards:paid)).Result);
        await PaidUnchanged(f,account,assets,state);await Sql(f,"DROP TRIGGER premium_fail");
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),paidRewards:paid)).Result);
        Check.Equal(remaining,f.Assets.Gold);Check.Equal((long)material.StackLimit+2,LocalItemRules.All(f.Assets).Sum(item=>(long)item.Count));
        var result=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result)!;
        Check.True(LocalDungeonSettlementRules.HasPaidCardClaim(f.Assets,f.Run,result));
        var receipt=f.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(f.Run)];Check.Equal(2,receipt.Grants.Length);
        Check.Equal(3L,receipt.Grants.Sum(grant=>(long)grant.Granted));
        var cold=await f.ColdStoreAsync();
        f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        long revision=f.Assets.Revision;paid.Reward=PremiumPlan(4,dungeon,materialId);
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),paidRewards:paid)).Result);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(remaining,f.Assets.Gold);Check.Equal(1,paid.Calls.Count);
        var bad=receipt with {Grants=receipt.Grants.SetItem(0,receipt.Grants[0] with {Granted=2})};
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.HasPaidCardClaim(f.Assets with {Receipts=f.Assets.Receipts.SetItem(bad.Key,bad)},f.Run,result));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidatePaidPlan(PremiumPlan(dungeon:dungeon,materialId:materialId) with {Surprise=false}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidatePaidPlan(PremiumPlan(dungeon:dungeon,materialId:materialId) with {Items=[PremiumPlan(dungeon:dungeon,materialId:materialId).Items.Single() with {StackCount=0}]}));
        await using var unknown=await Seed("ghent-premium-unknown");PremiumRun(unknown,dungeon);var unknownPaid=new PaidRewards(PremiumPlan(dungeon:dungeon,materialId:materialId));
        await SaveAssets(unknown,LocalAssetMutations.PlanChange(unknown.Account,unknown.Assets,[],[],new(Gold:100000)));
        await Kill(unknown,402);await Kill(unknown,403);await Execute(unknown,Boss());
        await Execute(unknown,Play(),paidRewards:unknownPaid);await Execute(unknown,new LocalDungeonCardLayoutCommand(),paidRewards:unknownPaid);
        var cause=new IOException("Premium COMMIT result lost");
        var executor=new LocalDungeonSettlementExecutor(unknown.Store,new UnknownStore(unknown.Store,cause),new FoundationExecutor(),null,unknownPaid);
        var pending=await executor.ExecuteAsync(Paid(),unknown.Context,default);Check.True(pending.Prepared is not null);
        using(var write=pending.Prepared!)
        {try{write.Commit();throw new InvalidDataException("Unknown premium COMMIT was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
        var recovered=await unknown.ColdStoreAsync();
        unknown.Account=await recovered.ReadLocalEntryAsync(unknown.Account.OwnerGuid,unknown.Account.Epoch,default);
        unknown.Assets=await recovered.ReadAssetsAsync(unknown.Account,default);unknown.Settlement=null;
        revision=unknown.Assets.Revision;Check.Equal(remaining,unknown.Assets.Gold);
        Check.Equal(3U,LocalItemRules.All(unknown.Assets).Single().Count);
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(unknown,Paid(),paidRewards:unknownPaid)).Result);
        Check.Equal(revision,unknown.Assets.Revision);Check.Equal(remaining,unknown.Assets.Gold);
        Check.Equal(3U,LocalItemRules.All(unknown.Assets).Single().Count);
    }
    private static Task GhentPremiumTcp()=>PremiumTcp(100000002,10312874);
    private static Task MemoryPremiumTcp()=>PremiumTcp(MemoryDaily,10312873);
    private static async Task PremiumTcp(uint dungeon,uint materialId)
    {
        uint cost=dungeon==MemoryDaily?70000U:50000U,remaining=100000U-cost;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));var sink=new MemorySink();
        var bootstrap=new SyntheticBootstrapExecutor();var paid=new PaidRewards(PremiumPlan(dungeon:dungeon,materialId:materialId));var free=new CardRewards();
        await using var owner=new GameSession(8,bootstrap);await using var f=await Seed("ghent-premium-tcp",owner:owner.Id,token:deadline.Token);
        PremiumRun(f,dungeon);await Kill(f,402);await Kill(f,403);await Execute(f,Boss());
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:100000)));
        var quests=new LocalGameplayRulesTests.QuestCatalog();TcpServer? server=null;
        using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(entry.Routes()),quests);
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,
                new LocalRevivalExecutor(f.Store,new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters())),free,paid);
            // Install the already committed entry as well as its run/account.
            await owner.SubmitAsync(new SyntheticRetryBootstrapCommand(),deadline.Token);ushort seq=1;
            // Synthetic native C40 races the already committed C117 entry.
            // C46 must still complete over the same real socket.
            await LocalEntryTests.Send(client,40,[0x23,0x01,0x56,0x04,0,0],seq++);
            await LocalEntryTests.Send(client,46,Play().CompleteBody.ToArray(),seq);
            await LocalEntryTests.ReadExpected(client,0,34,seq);await LocalEntryTests.ReadExpected(client,0,37,seq);
            var result=(await LocalEntryTests.ReadExpected(client,0,35,seq)).Body;
            Check.Equal(cost,BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(175)));
            Check.Bytes([], (await LocalEntryTests.ReadExpected(client,0,301,seq)).Body);
            await LocalEntryTests.ReadExpected(client,0,36,seq);seq++;
            await LocalEntryTests.Send(client,40,[0x23,0x01,0x56,0x04,0,0],seq++);
            await LocalEntryTests.Send(client,70,[],seq);await LocalEntryTests.ReadExpected(client,1,70,seq);seq++;
            for(int repeat=0;repeat<2;repeat++)
            {
                await LocalEntryTests.Send(client,71,[1,0],seq);
                var response=(await LocalEntryTests.ReadExpected(client,1,71,seq)).Body;
                // Native paid-card rendering consumes an index0 gold tuple before material rows.
                var vector=new byte[49];vector[0]=1;vector[1]=255;vector[3]=2;
                BinaryPrimitives.WriteUInt32LittleEndian(vector.AsSpan(12),materialId);BinaryPrimitives.WriteUInt32LittleEndian(vector.AsSpan(16),3);
                for(int member=1;member<8;member++){vector[17+member*4]=255;vector[18+member*4]=255;}
                Check.Bytes(vector,response);
                var update=(await LocalEntryTests.ReadExpected(client,0,14,seq)).Body;
                Check.Equal(remaining,BinaryPrimitives.ReadUInt32LittleEndian(update.AsSpan(9)));
                Check.Equal(materialId,BinaryPrimitives.ReadUInt32LittleEndian(update.AsSpan(158)));
                Check.Equal(3U,BinaryPrimitives.ReadUInt32LittleEndian(update.AsSpan(162)));
                await LocalEntryTests.ReadExpected(client,0,13,seq);seq++;
                var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Check.Equal((long)remaining,assets.Gold);
                Check.Equal(3U,LocalItemRules.All(assets).Single().Count);
                await LocalEntryTests.Send(client,40,[0x23,0x01,0x56,0x04,0,0],seq++);
                await LocalEntryTests.Send(client,70,[],seq);await LocalEntryTests.ReadExpected(client,1,70,seq);seq++;
            }
            Check.Equal(1,paid.Calls.Count);
        }
        finally{client.Dispose();await server.StopAsync();}
    }
}
