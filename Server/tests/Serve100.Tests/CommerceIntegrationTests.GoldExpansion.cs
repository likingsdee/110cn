using MySqlConnector;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private sealed class GoldExpansionPolicy : ILocalPlayerMailPolicy
    {
        public long GoldCarryLimit(byte level)=>400_000_000;
        public long ItemWeight(uint templateId)=>0;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint templateId)=>null;
    }
    private static async Task SeedGoldExpansion(CommerceTestDatabase path,long gold=50_000_000)
    {
        await Seed(path);
        // Only the closed, test-owned fixture is changed. Missing JSON fields model an existing save.
        using var db=Open(path);using var command=db.CreateCommand();
        command.CommandText="UPDATE local_entry_characters SET level=100,gold=@gold,gameplay_json=json_remove(CONVERT(gameplay_json USING utf8mb4),'$.GoldExpansion')";
        command.Parameters.Add("@gold",MySqlDbType.Int64).Value=gold;Check.Equal(1,command.ExecuteNonQuery());
    }
    private static async Task GoldExpansionStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await SeedGoldExpansion(path);
        var store=(await path.OpenStoreAsync(new GoldExpansionPolicy()));LocalAccountSnapshot staleAccount;LocalAssetsSnapshot staleAssets;LocalGoldExpansionPlan stalePlan;
        await using(var owner=Owner(store))
        {
            await Enter(owner);staleAccount=Account(owner);staleAssets=await store.ReadAssetsAsync(staleAccount,default);
            Check.Equal((byte)0,staleAccount.Selected!.Gameplay.GoldExpansion);Check.Equal(50_000_000L,staleAssets.Gold);
            stalePlan=LocalGoldExpansionRules.Plan(staleAccount,staleAssets,1);
            foreach(var forged in new[]{staleAssets,stalePlan.Assets with {Gold=45_000_001},stalePlan.Assets with {Coin=1}})
            {
                await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(staleAccount,staleAssets,stalePlan.Character,forged,default);});
                Check.True(LocalItemRules.SameAssets(staleAssets,await store.ReadAssetsAsync(staleAccount,default)));
            }
            var skipped=await Run(owner,new LocalGoldExpansionCommand(700,2));Check.Equal(LocalCommerceStatus.Rejected,skipped.Result);Check.Equal((ushort)4,skipped.Error);
            for(byte stage=1;stage<=8;stage++)
            {
                ushort sequence=(ushort)(700+stage);var command=new LocalGoldExpansionCommand(sequence,stage);
                var before=await store.ReadAssetsAsync(Account(owner),default);
                if(stage==2)
                {
                    Sql(path,"CREATE TRIGGER reject_gold_expansion BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF json_extract(CONVERT(NEW.gameplay_json USING utf8mb4),'$.GoldExpansion')=2 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='gold expansion rollback'; END IF; END");
                    var failed=await Run(owner,command);Check.Equal(LocalCommerceStatus.PersistenceFailure,failed.Result);
                    Check.Equal((byte)1,Account(owner).Selected!.Gameplay.GoldExpansion);Check.Equal(before.Revision,Account(owner).Selected!.Revision);
                    Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
                    Sql(path,"DROP TRIGGER reject_gold_expansion");
                }
                var result=await Run(owner,command);Check.Equal(LocalCommerceStatus.GoldExpanded,result.Result);
                Check.Equal(stage,Account(owner).Selected!.Gameplay.GoldExpansion);Check.Equal(50_000_000L-stage*5_000_000L,result.Assets!.Gold);
                Check.Equal(before.Cera,result.Assets.Cera);Check.Equal(before.Coin,result.Assets.Coin);Check.Equal(0,LocalItemRules.All(result.Assets).Length);
                Check.Equal(before.Revision+1,result.Assets.Revision);
                long revision=result.Assets.Revision;
                var replay=await Run(owner,command);Check.Equal(LocalCommerceStatus.Replayed,replay.Result);Check.Equal(revision,Account(owner).Selected!.Revision);
                Check.True(LocalItemRules.SameAssets(result.Assets,replay.Assets!));
                var oldStage=await Run(owner,new LocalGoldExpansionCommand((ushort)(800+stage),stage));
                Check.Equal(LocalCommerceStatus.Rejected,oldStage.Result);Check.Equal((ushort)4,oldStage.Error);
                Check.Equal(revision,Account(owner).Selected!.Revision);Check.True(LocalItemRules.SameAssets(result.Assets,await store.ReadAssetsAsync(Account(owner),default)));
            }
            var maximum=await Run(owner,new LocalGoldExpansionCommand(900,9));Check.Equal(LocalCommerceStatus.Rejected,maximum.Result);
            Check.Equal(10_000_000L,(await store.ReadAssetsAsync(Account(owner),default)).Gold);
            using(var db=Open(path))using(var query=db.CreateCommand())
            {query.CommandText="SELECT CAST(json_extract(CONVERT(gameplay_json USING utf8mb4),'$.GoldExpansion') AS SIGNED) FROM local_entry_characters";Check.Equal(8L,(long)query.ExecuteScalar()!);}
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        var coldStore=(await path.RestartStoreAsync(new GoldExpansionPolicy()));await coldStore.InitializeLocalEntryAsync(default);
        await using(var cold=Owner(coldStore))
        {
            await Enter(cold);var saved=await coldStore.ReadAssetsAsync(Account(cold),default);
            Check.Equal((byte)8,Account(cold).Selected!.Gameplay.GoldExpansion);Check.Equal(10_000_000L,saved.Gold);
            Check.Equal(1_200_000_000L,LocalGoldExpansionRules.CarryLimit(Account(cold).Selected!,saved.CarryLimits!.Policy));
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await coldStore.PrepareGameplayChangeAsync(staleAccount,staleAssets,stalePlan.Character,stalePlan.Assets,default);});
            Check.True(LocalItemRules.SameAssets(saved,await coldStore.ReadAssetsAsync(Account(cold),default)));
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(cold,new LocalGoldExpansionCommand(708,8))).Result);
        }
        await using var poorPath=await CommerceTestDatabase.CreateAsync();await SeedGoldExpansion(poorPath,4_999_999);
        var poorStore=(await poorPath.OpenStoreAsync(new GoldExpansionPolicy()));await using var poor=Owner(poorStore);await Enter(poor);
        var poorBefore=await poorStore.ReadAssetsAsync(Account(poor),default);var insufficient=await Run(poor,new LocalGoldExpansionCommand(901,1));
        Check.Equal(LocalCommerceStatus.Rejected,insufficient.Result);Check.Equal((ushort)1,insufficient.Error);
        Check.Equal((byte)0,Account(poor).Selected!.Gameplay.GoldExpansion);Check.True(LocalItemRules.SameAssets(poorBefore,await poorStore.ReadAssetsAsync(Account(poor),default)));
    }
    private sealed class GoldExpansionTcpFixture : IAsyncDisposable
    {
        public required MySqlStateStore Store {get;init;}public required CommerceTestDatabase Database {get;init;}public required MySqlWriteLease Lease {get;init;}public required TcpServer Server {get;init;}
        public required LocalEntryModule Entry {get;init;}public required JsonLinesDiagnosticSink Sink {get;init;}
        public List<GameSession> Sessions {get;}=[];
        public LocalAccountSnapshot Account=>Sessions.Last(s=>s.Snapshot.Get<LocalAccountSnapshot>() is not null).Snapshot.Get<LocalAccountSnapshot>()!;
        public static async Task<GoldExpansionTcpFixture> Create(string folder,CommerceTestDatabase database)
        {
            var store=await database.RestartStoreAsync(new GoldExpansionPolicy());await store.InitializeLocalEntryAsync(default);
            var sink=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames.jsonl"));TcpServer? server=null;GoldExpansionTcpFixture? fixture=null;
            var entry=new LocalEntryModule(store,Encoding.UTF8.GetBytes("[server]\n0\n19 `#ch.19` 22 `synthetic-only`\n[/server]\n"),()=>server!.GamePort);
            var routes=LocalAssetsModule.Routes(entry.Routes()).Select(LocalGoldExpansionModule.WithState).Concat(LocalGoldExpansionModule.Routes());
            server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>
            {
                var owner=new GameSession(8,new ChannelEntryExecutor(new LocalCommerceExecutor(store,CommerceTests.FixtureCatalog(),new Items(),
                    new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new Characters())))));
                fixture!.Sessions.Add(owner);return owner;
            },entry);
            fixture=new(){Store=store,Database=database,Lease=database.Lease,Server=server,Entry=entry,Sink=sink};try{await server.StartAsync();return fixture;}catch{await fixture.DisposeAsync();throw;}
        }
        public async Task<Socket> Open()
        {var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort);await Expected(socket,1,1,0);return socket;}
        public async ValueTask DisposeAsync(){try{await Server.DisposeAsync();}finally{try{Entry.Dispose();await Sink.DisposeAsync();}finally{await Database.ReleaseWriterAsync(Lease);}}Check.Equal(0,Server.ActiveConnections);Check.True(Sessions.All(session=>session.Completion.IsCompleted));}
    }
    private static async Task GoldExpansionEnter(Socket socket,byte stage,uint gold)
    {
        await Send(socket,8,[255,255,2],1);await Expected(socket,0,2,1);await Send(socket,4,[0,0],10);await Until(socket,0,1378);
        await Send(socket,143,Convert.FromHexString("002400000001"),11);var bag=await Until(socket,0,13);AssertBag(bag.Body,gold,0);
        await Expected(socket,0,14,11);await Expected(socket,0,53,11);AssertMileageSnapshot((await Expected(socket,0,413,11)).Body);await Expected(socket,0,13,11);
        Check.Bytes([stage],(await Expected(socket,0,938,11)).Body);
        await Send(socket,120,[],12);await Expected(socket,1,120,12);await Expected(socket,0,2,12);
    }
    private static byte[] GoldExpansionRequest(byte stage)=>[..Convert.FromHexString("00112233445566778899AABBCC"),stage];
    private static async Task GoldExpansionTcp()
    {
        string folder=Path.Combine(Program.Work,"gold-expansion-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var database=await CommerceTestDatabase.CreateAsync();await SeedGoldExpansion(database);await using var fixture=await GoldExpansionTcpFixture.Create(folder,database);
        using(var socket=await fixture.Open())
        {
            await GoldExpansionEnter(socket,0,50_000_000);
            await Send(socket,972,GoldExpansionRequest(2),710);Check.Bytes(Convert.FromHexString("0004000004000000"),(await Expected(socket,1,972,710)).Body);
            await Send(socket,972,GoldExpansionRequest(1),711);Check.Bytes(Convert.FromHexString("010100000000"),(await Expected(socket,1,972,711)).Body);
            var paid=(await Expected(socket,0,13,711)).Body;AssertBag(paid,45_000_000,0);
            long revision=fixture.Account.Selected!.Revision;
            await Send(socket,972,GoldExpansionRequest(1),711);Check.Bytes(Convert.FromHexString("010100000000"),(await Expected(socket,1,972,711)).Body);
            Check.Bytes(paid,(await Expected(socket,0,13,711)).Body);Check.Equal(revision,fixture.Account.Selected!.Revision);
            await Send(socket,972,GoldExpansionRequest(1),712);Check.Bytes(Convert.FromHexString("0004000104000000"),(await Expected(socket,1,972,712)).Body);
            await Send(socket,972,GoldExpansionRequest(2),713);Check.Bytes(Convert.FromHexString("010200000000"),(await Expected(socket,1,972,713)).Body);
            AssertBag((await Expected(socket,0,13,713)).Body,40_000_000,0);
            Check.Equal((byte)2,fixture.Account.Selected!.Gameplay.GoldExpansion);
        }
        using var reconnect=await fixture.Open();await GoldExpansionEnter(reconnect,2,40_000_000);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        await Send(reconnect,972,GoldExpansionRequest(2),713);Check.Bytes(Convert.FromHexString("0004000204000000"),(await Expected(reconnect,1,972,713)).Body);
        Check.Equal((byte)2,fixture.Account.Selected!.Gameplay.GoldExpansion);Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
    }
}
