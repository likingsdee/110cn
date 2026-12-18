using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class InventoryExpansionTests
{
    private const string Definition="[stackable type]\n`[etc]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[impossible contents]\n`gift`\n[/impossible contents]\n";
    private const string CatalogText="[item etc]\n101098 2660296 1 0 0 500 `1阶段` 0 0\n102046 2660297 1 0 0 990 `2阶段` 0 0\n102531 2683675 1 0 0 1590 `3阶段` 0 0\n[/item etc]\n";
    private static readonly ImmutableArray<LocalCashOffer> Offers=LocalPvfInventoryExpansionCatalog.Parse(CatalogText,
        new Dictionary<uint,string>{{2660296,Definition},{2660297,Definition},{2683675,Definition}});
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Inventory expansion exact PVF services reject altered currency gift count limits and discounts",Resources);
    }
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Inventory expansion MySQL stage order replay rollback cold owner and no manufactured coupon",Storage);
        yield return("Inventory expansion real TCP64 CERA wallet and native13 absolute expansion stages",Tcp);
    }
    private static Task Resources()
    {
        Check.Equal(3,Offers.Length);Check.Equal((ushort)8,Offers[0].TargetBagExpansion);Check.Equal((ushort)24,Offers[2].TargetBagExpansion);
        var definitions=new Dictionary<uint,string>{{2660296,Definition},{2660297,Definition},{2683675,Definition}};
        foreach(string altered in new[]{CatalogText.Replace("1 0 0 500","2 0 0 500"),CatalogText.Replace("1 0 0 500","1 1 0 500"),
            CatalogText.Replace("1 0 0 500","1 0 1 500"),CatalogText.Replace("500 `1阶段` 0 0","500 `1阶段` 1 0"),
            CatalogText.Replace("2660296","2660298"),CatalogText.Replace("500 `1阶段`","0 `1阶段`"),
            CatalogText+"[discount list]\n101098 20\n[/discount list]\n",CatalogText+"[buy restrict item]\n0 101098 1 2 3\n[/buy restrict item]\n",
            CatalogText+"[buy only cera point]\n2660296\n[/buy only cera point]\n",CatalogText.Replace("[/item etc]","101098 2660296 1 0 0 500 `duplicate` 0 0\n[/item etc]")})
            Check.Throws<InvalidDataException>(()=>LocalPvfInventoryExpansionCatalog.Parse(altered,definitions));
        definitions[2660296]=Definition.Replace("`gift`","`trade`");
        Check.Throws<InvalidDataException>(()=>LocalPvfInventoryExpansionCatalog.Parse(CatalogText,definitions));
        definitions[2660296]=Definition+"[expiration date]\n`tomorrow`\n";
        Check.Throws<InvalidDataException>(()=>LocalPvfInventoryExpansionCatalog.Parse(CatalogText,definitions));
        definitions[2660296]=Definition;
        Check.Throws<InvalidDataException>(()=>LocalPvfInventoryExpansionCatalog.Parse(CatalogText,definitions,"101098 1"));
        Check.Equal(0,LocalPvfInventoryExpansionCatalog.Parse("[item etc]\n[/item etc]\n",definitions).Length);
        return Task.CompletedTask;
    }
    private sealed class Catalog : ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>Offers.SingleOrDefault(o=>o.Commodity==commodity)
            ??throw new InvalidDataException("Unknown synthetic cash commodity");
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint npc,uint shop,uint template)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint npc)=>throw new InvalidDataException();
        public uint SalePrice(uint template)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw new InvalidDataException();
    }
    private sealed class Items : ILocalItemTemplates {public LocalItemTemplate? Get(uint id)=>throw new InvalidOperationException("Cash expansion must never resolve a physical grant template");}
    private sealed class Policy : ILocalPlayerMailPolicy
    {
        public long GoldCarryLimit(byte level)=>int.MaxValue;
        public long ItemWeight(uint template)=>0;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint template)=>null;
    }
    private sealed class Characters : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)=>job==0?new(0,new(new[]{"hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"}
            .ToImmutableDictionary(k=>k,k=>k=="inventory_limit"?40000L:k=="hp_max"?100L:k=="mp_max"?80L:1L)),new('A',64)):null;
    }
    private static MySqlStateStore Store(MySqlWriteLease lease)
    {
        var store=new MySqlStateStore(lease);
        store.BindAssetCarryPolicy(new Policy());
        return store;
    }
    private static async Task Sql(MySqlConnectionFactory factory,string text)
    {
        await using var connection=await factory.OpenAsync(default);
        using var command=connection.CreateCommand();
        command.CommandText=text;
        await command.ExecuteNonQueryAsync();
    }
    private static async Task Seed(MySqlStateStore store,MySqlConnectionFactory factory)
    {
        await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareCreateAsync(account,"Expansion",new Characters().Get(0)!,1,default)){write.Commit();account=write.Proposed;}
        var character=account.Characters.Single();
        using(var write=await store.PrepareSaveAsync(account,account with {Selected=character,Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);Check.Equal((ushort)0,before.BagExpansion);
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,LocalAssetMutations.PlanChange(account,before,[],[],new(Cera:10000)),default))
        {write.Commit();account=write.ProposedAccount;}
        using(var write=await store.PrepareSaveAsync(account,account with {OwnerGuid=Guid.Empty,Selected=null,Phase=LocalEntryPhase.Exited},true,default))write.Commit();
        await Sql(factory,"UPDATE local_entry_characters SET town=38,area=0");
    }
    private static GameSession Owner(MySqlStateStore store)=>new(8,new LocalCommerceExecutor(store,new Catalog(),new Items(),new LocalEntryExecutor(store,new Characters())));
    private static async Task Enter(GameSession session)
    {await session.SubmitAsync(new LocalLoginCommand());await session.SubmitAsync(new LocalListCommand());await session.SubmitAsync(new LocalSelectCommand(0));await session.SubmitAsync(new LocalTownSyncCommand());await session.SubmitAsync(new LocalTownSyncCommand());}
    private static LocalAccountSnapshot Account(GameSession session)=>session.Snapshot.Get<LocalAccountSnapshot>()!;
    private static async Task<LocalCommerceOutcome> Buy(GameSession session,ushort seq,uint commodity)
        =>(LocalCommerceOutcome)(await session.SubmitAsync(new LocalCashBuyCommand(seq,commodity))).Outcome!;
    private static async Task Storage()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=Store(lease);
        await Seed(store,database.Factory);
        await using(var owner=Owner(store))
        {
            await Enter(owner);var before=await store.ReadAssetsAsync(Account(owner),default);
            Check.Equal((ushort)0,before.BagExpansion);Check.Equal(40000L,before.CarryLimits!.MaximumWeight);
            var planned=LocalInventoryExpansionRules.PlanPurchase(Account(owner),before,Offers[0]);
            foreach(var forged in new[]{before with {BagExpansion=8},planned with {BagExpansion=16},planned with {Gold=before.Gold+1}})
                await RejectPrepare(Account(owner).Selected!,forged);
            await RejectPrepare(Account(owner).Selected! with {Stats=new(Account(owner).Selected!.Stats.Values.SetItem("inventory_limit",50000))},planned);
            async Task RejectPrepare(LocalCharacter character,LocalAssetsSnapshot next)
            {
                bool rejected=false;try{using var write=await store.PrepareGameplayChangeAsync(Account(owner),before,character,next,default);}
                catch(InvalidDataException){rejected=true;}
                Check.True(rejected,"Writer accepted a forged inventory expansion plan");
                Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
            }
            var outOfOrder=await Buy(owner,1,102046);Check.Equal(LocalCommerceStatus.Rejected,outOfOrder.Result);
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
            var first=await Buy(owner,2,101098);Check.Equal(LocalCommerceStatus.CashBought,first.Result);Check.Equal((ushort)8,first.Assets!.BagExpansion);
            Check.Equal(9500L,first.Assets.Cera);Check.Equal(50000L,first.Assets.CarryLimits!.MaximumWeight);Check.Equal(0,LocalItemRules.All(first.Assets).Length);
            Check.True(first.Grants.IsEmpty);Check.Equal(40000L,Account(owner).Selected!.Stats.Get("inventory_limit"));
            long revision=first.Assets.Revision;
            var replay=await Buy(owner,2,101098);Check.Equal(LocalCommerceStatus.Replayed,replay.Result);Check.Equal(revision,Account(owner).Selected!.Revision);
            var repeated=await Buy(owner,3,101098);Check.Equal(LocalCommerceStatus.Rejected,repeated.Result);
            await Sql(database.Factory,"""
                CREATE TRIGGER reject_expansion BEFORE UPDATE ON local_entry_characters FOR EACH ROW
                BEGIN
                    IF NEW.bag_expansion=16 THEN
                        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic expansion rollback';
                    END IF;
                END
                """);
            var failed=await Buy(owner,4,102046);Check.Equal(LocalCommerceStatus.PersistenceFailure,failed.Result);
            var restored=await store.ReadAssetsAsync(Account(owner),default);Check.Equal((ushort)8,restored.BagExpansion);Check.Equal(9500L,restored.Cera);Check.Equal(revision,restored.Revision);
            await Sql(database.Factory,"DROP TRIGGER reject_expansion");
            var second=await Buy(owner,4,102046);Check.Equal(LocalCommerceStatus.CashBought,second.Result);Check.Equal((ushort)16,second.Assets!.BagExpansion);Check.Equal(8510L,second.Assets.Cera);
            var third=await Buy(owner,5,102531);Check.Equal(LocalCommerceStatus.CashBought,third.Result);Check.Equal((ushort)24,third.Assets!.BagExpansion);Check.Equal(6920L,third.Assets.Cera);
            Check.Equal(70000L,third.Assets.CarryLimits!.MaximumWeight);
            var maximum=await Buy(owner,6,102531);Check.Equal(LocalCommerceStatus.Rejected,maximum.Result);Check.Equal(6920L,(await store.ReadAssetsAsync(Account(owner),default)).Cera);
            var stale=before with {Owner=Guid.NewGuid()};Check.Throws<LocalEntryLeaseException>(()=>LocalInventoryExpansionRules.PlanPurchase(Account(owner),stale,Offers[0]));
        }
        var coldStore=Store(lease);await using(var cold=Owner(coldStore))
        {await Enter(cold);var saved=await coldStore.ReadAssetsAsync(Account(cold),default);Check.Equal((ushort)24,saved.BagExpansion);Check.Equal(6920L,saved.Cera);Check.Equal(70000L,saved.CarryLimits!.MaximumWeight);Check.Equal(0,LocalItemRules.All(saved).Length);}
        // Test insufficient funds in a separate fresh role, including code11 and unchanged stage.
        await using var poorDatabase=await MySqlTestDatabase.CreateAsync();
        await using var poorLease=await MySqlLocalEntryTests.Activate(poorDatabase);
        var poorStore=Store(poorLease);
        await Seed(poorStore,poorDatabase.Factory);
        await Sql(poorDatabase.Factory,"UPDATE local_entry_accounts SET cera=499");
        await using var poor=Owner(poorStore);await Enter(poor);
        var rejected=await Buy(poor,7,101098);Check.Equal(LocalCommerceStatus.Rejected,rejected.Result);Check.Equal((ushort)11,rejected.Error);Check.Equal((ushort)0,(await poorStore.ReadAssetsAsync(Account(poor),default)).BagExpansion);
    }
    private static async Task Tcp()
    {
        string folder=Path.Combine(Program.Work,"expansion-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=Store(lease);
        await Seed(store,database.Factory);
        await using var sink=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames.jsonl"));TcpServer? server=null;var sessions=new List<GameSession>();
        using var entry=new LocalEntryModule(store,Encoding.UTF8.GetBytes("[server]\n0\n19 `#ch.19` 22 `synthetic-only`\n[/server]\n"),()=>server!.GamePort);
        server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalAssetsModule.Routes(entry.Routes()).Concat(LocalCommerceModule.Routes()),false),sink,NullLogger.Instance,
            ()=>{var session=new GameSession(8,new ChannelEntryExecutor(new LocalCommerceExecutor(store,new Catalog(),new Items(),new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new Characters())))));sessions.Add(session);return session;},entry);
        await using(server)
        {
            await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await socket.ConnectAsync(IPAddress.Loopback,server.GamePort);await Expected(socket,1,1,0);
            await Send(socket,8,[255,255,2],1);await Expected(socket,0,2,1);await Send(socket,4,[0,0],10);await Until(socket,0,1378);
            await Send(socket,143,Convert.FromHexString("002400000001"),11);var initial=await Until(socket,0,13);Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(initial.Body.AsSpan(1)));
            await Expected(socket,0,14,11);await Expected(socket,0,53,11);CommerceIntegrationTests.AssertMileageSnapshot((await Expected(socket,0,413,11)).Body);await Expected(socket,0,13,11);
            await Send(socket,120,[],12);await Expected(socket,1,120,12);await Expected(socket,0,2,12);
            foreach(var offer in Offers)
            {
                ushort seq=checked((ushort)(20+offer.TargetBagExpansion));byte[] request=CashRequest(offer.Commodity);
                await Send(socket,64,request,seq);var ack=await Expected(socket,1,64,seq);Check.Bytes(LocalCommercePackets.CashBought(offer.Commodity),ack.Body);
                await Expected(socket,0,53,seq);CommerceIntegrationTests.AssertMileageSnapshot((await Expected(socket,0,413,seq)).Body);var bag=await Expected(socket,0,13,seq);
                Check.Equal(5+2*153,bag.Body.Length);Check.Equal(offer.TargetBagExpansion,BinaryPrimitives.ReadUInt16LittleEndian(bag.Body.AsSpan(1)));
                Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(bag.Body.AsSpan(3)));long revision=Account(sessions[^1]).Selected!.Revision;
                await Send(socket,64,request,seq);var replay=await Expected(socket,1,64,seq);Check.Bytes(ack.Body,replay.Body);await Expected(socket,0,53,seq);CommerceIntegrationTests.AssertMileageSnapshot((await Expected(socket,0,413,seq)).Body);
                var replayBag=await Expected(socket,0,13,seq);Check.Bytes(bag.Body,replayBag.Body);Check.Equal(revision,Account(sessions[^1]).Selected!.Revision);
            }
            await Send(socket,64,CashRequest(102531),60);var failed=await Expected(socket,1,64,60);Check.Equal((byte)0,failed.Body[0]);
            var saved=await store.ReadAssetsAsync(Account(sessions[^1]),default);Check.Equal((ushort)24,saved.BagExpansion);Check.Equal(6920L,saved.Cera);
        }
    }
    private static byte[] CashRequest(uint commodity)=>new PacketWriter().U8(0).U8(0).U8(1).U8(0).U8(0).U8(255).U8(0).U32(commodity).U8(0).U8(0).U32(0).U16(0).Bytes();
    private static async Task Send(Socket socket,ushort opcode,byte[] body,ushort seq)
    {byte[] frame=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,seq,body);int at=0;while(at<frame.Length)at+=await socket.SendAsync(frame.AsMemory(at),SocketFlags.None);}
    private static async Task<WirePacket> Read(Socket socket)
    {
        async Task Exact(Memory<byte> bytes){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));int at=0;while(at<bytes.Length){int n=await socket.ReceiveAsync(bytes[at..],SocketFlags.None,timeout.Token);if(n==0)throw new EndOfStreamException();at+=n;}}
        byte[] prefix=new byte[16];await Exact(prefix);int length=BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(3));if(length is <16 or >1048576)throw new IOException("Expansion reply frame length invalid");
        byte[] frame=new byte[length];prefix.CopyTo(frame,0);await Exact(frame.AsMemory(16));return PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);
    }
    private static async Task<WirePacket> Expected(Socket socket,byte cls,ushort opcode,ushort seq)
    {var packet=await Read(socket);Check.Equal(cls,packet.Class);Check.Equal(opcode,packet.Opcode);Check.Equal(seq,packet.Sequence);return packet;}
    private static async Task<WirePacket> Until(Socket socket,byte cls,ushort opcode)
    {for(int i=0;i<40;i++){var packet=await Read(socket);if(packet.Class==cls && packet.Opcode==opcode)return packet;}throw new IOException("Expansion expected projection absent");}
}
