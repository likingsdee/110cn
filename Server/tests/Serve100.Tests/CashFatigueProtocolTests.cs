using MySqlConnector;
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

internal static class CashFatigueProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Cash fatigue real TCP64 ACK wallet bag full851 bounded replay and daily-limit rejection",CommerceIntegrationTests.CashFatiguePurchaseTcp);
        yield return("Cash fatigue real TCP reconnect and character switch first-town851 retain account-week and selected character-day limits",CommerceIntegrationTests.CashFatigueReconnectTcp);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield break;}
}

internal static partial class CommerceIntegrationTests
{
    private sealed class CashFatigueTcpFixture : IAsyncDisposable
    {
        public required MySqlStateStore Store {get;init;}public required CommerceTestDatabase Database {get;init;}public required MySqlWriteLease Lease {get;init;}
        public required TcpServer Server {get;init;}
        public required LocalEntryModule Entry {get;init;}
        public required JsonLinesDiagnosticSink Sink {get;init;}
        public List<GameSession> Sessions {get;}=[];
        public LocalAccountSnapshot Account=>Sessions.Last(s=>s.Snapshot.Get<LocalAccountSnapshot>() is not null).Snapshot.Get<LocalAccountSnapshot>()!;
        public static async Task<CashFatigueTcpFixture> Create(string folder,CommerceTestDatabase database,LocalCommerceCatalog catalog)
        {
            var store=await database.RestartStoreAsync();await store.InitializeLocalEntryAsync(default);
            var sink=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames-"+Guid.NewGuid().ToString("N")+".jsonl"));
            TcpServer? server=null;CashFatigueTcpFixture? fixture=null;
            var entry=new LocalEntryModule(store,Encoding.UTF8.GetBytes("[server]\n0\n19 `#ch.19` 22 `synthetic-only`\n[/server]\n"),()=>server!.GamePort);
            var routes=LocalCommerceModule.WithCatalog(LocalAssetsModule.Routes(entry.Routes()).Concat(LocalCommerceModule.Routes()),catalog);
            server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>
            {
                var owner=new GameSession(8,new ChannelEntryExecutor(new LocalCommerceExecutor(store,catalog,new CashFatiguePurchaseTests.Items(catalog),
                    new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new Characters())))));
                fixture!.Sessions.Add(owner);return owner;
            },entry);
            fixture=new(){Store=store,Database=database,Lease=database.Lease,Server=server,Entry=entry,Sink=sink};try{await server.StartAsync();return fixture;}catch{await fixture.DisposeAsync();throw;}
        }
        public async Task<Socket> Open()
        {var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort);await Expected(socket,1,1,0);return socket;}
        public async ValueTask DisposeAsync(){try{await Server.DisposeAsync();}finally{try{Entry.Dispose();await Sink.DisposeAsync();}finally{await Database.ReleaseWriterAsync(Lease);}}Check.Equal(0,Server.ActiveConnections);Check.True(Sessions.All(session=>session.Completion.IsCompleted));}
    }
    private static async Task CashFatigueSeedTcp(CommerceTestDatabase path,LocalCommerceCatalog catalog)
    {
        await Seed(path);var store=(await path.OpenStoreAsync());LocalAccountSnapshot seeded;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();seeded=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(seeded,seeded with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();seeded=list.Proposed;}
        using(var create=await store.PrepareCreateAsync(seeded,"TCPFATIGUEALT",new Characters().Get(0)!,1,default)){create.Commit();seeded=create.Proposed;}
        using(var exit=await store.PrepareSaveAsync(seeded,seeded with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        // Offline placement in this test-owned file only; all purchase facts use the actual owner/transaction.
        Sql(path,"UPDATE local_entry_characters SET town=38,area=0,revision=revision+1");
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new CashFatiguePurchaseTests.Items(catalog),new LocalEntryExecutor(store,new Characters())));
        await Enter(owner);var weekly=await Run(owner,new LocalCashBuyCommand(1790,CashGiftCatalogTests.Sku));
        Check.Equal(LocalCommerceStatus.CashBought,weekly.Result);Check.Equal(43L,weekly.Assets!.Cera);
        Check.Equal(1u,weekly.Assets.CashPurchases[940].Count);
        await owner.SubmitAsync(new LocalExitCommand(0));
    }
    private static void CashFatigueAssertWallet(byte[] body,long cera)
    {
        byte[] expected=new byte[13];expected[0]=1;BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(1),checked((uint)cera));Check.Bytes(expected,body);
    }
    private static uint CashFatigueAssert851(byte[] body,uint remaining)
    {
        // Independent reader: complete U32 count followed by restriction/reset/remaining U32 rows.
        Check.Equal(64,body.Length);Check.Equal(5u,BinaryPrimitives.ReadUInt32LittleEndian(body));
        var rows=new Dictionary<uint,(uint Reset,uint Remaining)>();
        for(int i=0;i<5;i++)
        {
            int at=4+12*i;Check.True(rows.TryAdd(BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at)),
                (BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+4)),BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+8)))));
        }
        var now=DateTimeOffset.UtcNow;uint week=checked((uint)(LocalCashPurchaseLimits.WeekStart(now)+604800)),day=checked((uint)(LocalCashPurchaseLimits.DayStart(now)+86400));
        Check.Equal((week,1u),rows[310]);Check.Equal((week,1u),rows[940]);Check.Equal((week,1u),rows[941]);
        Check.Equal((day,remaining),rows[CashFatiguePurchaseTests.Restriction]);Check.Equal((day,1u),rows[CashFatiguePurchaseTests.OtherRestriction]);
        return day;
    }
    private static void CashFatigueAssertBag(byte[] body,LocalAssetsSnapshot assets)
    {
        var items=LocalItemRules.All(assets).Where(row=>row.Location==0).OrderBy(row=>row.Slot).ToArray();
        Check.Equal((byte)0,body[0]);Check.Equal(assets.BagExpansion,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)));
        Check.Equal(checked((ushort)(items.Length+2)),BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3)));Check.Equal(5+153*(items.Length+2),body.Length);
        byte[] gold=new byte[153];BinaryPrimitives.WriteUInt32LittleEndian(gold.AsSpan(6),checked((uint)assets.Gold));Check.Bytes(gold,body[5..158]);
        byte[] coin=new byte[153];coin[0]=1;coin[2]=1;BinaryPrimitives.WriteUInt32LittleEndian(coin.AsSpan(6),checked((uint)assets.Coin));Check.Bytes(coin,body[158..311]);
        for(int i=0;i<items.Length;i++)
        {
            var row=items[i];Check.Equal(LocalItemKind.Stackable,row.Template.Kind);byte[] expected=row.Raw119.ToArray();
            BinaryPrimitives.WriteUInt16LittleEndian(expected,row.Slot);BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(2),row.Template.TemplateId);
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(6),row.Count);Check.Bytes(expected,body.AsSpan(311+i*153,119).ToArray());
        }
    }
    private static async Task<LocalAssetsSnapshot> CashFatigueEnterTcp(CashFatigueTcpFixture fixture,Socket socket,byte index,long cera,uint remaining,ushort sequence,bool list=true)
    {
        if(list){await Send(socket,8,[255,255,2],sequence);await Expected(socket,0,2,sequence);}
        await Send(socket,4,[index,0],checked((ushort)(sequence+1)));await Until(socket,0,1378);
        ushort first=checked((ushort)(sequence+2));await Send(socket,143,Convert.FromHexString("002400000001"),first);
        var bag=await Until(socket,0,13);Check.Equal(first,bag.Sequence);Check.Equal((byte)0,bag.Body[0]);
        Check.Equal((byte)3,(await Expected(socket,0,14,first)).Body[0]);CashFatigueAssertWallet((await Expected(socket,0,53,first)).Body,cera);
        AssertMileageSnapshot((await Expected(socket,0,413,first)).Body);
        CashFatigueAssert851((await Expected(socket,0,851,first)).Body,remaining);
        Check.Equal((byte)2,(await Expected(socket,0,13,first)).Body[0]);
        ushort ready=checked((ushort)(sequence+3));await Send(socket,120,[],ready);await Expected(socket,1,120,ready);await Expected(socket,0,2,ready);
        await CashCartBarrier(socket,checked((ushort)(sequence+4)));
        var assets=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(cera,assets.Cera);CashFatigueAssertBag(bag.Body,assets);
        Check.Equal(1u,assets.CashPurchases[940].Count);return assets;
    }
    private static async Task<LocalAssetsSnapshot> CashFatigueBuyTcp(CashFatigueTcpFixture fixture,Socket socket,ushort sequence,long cera)
    {
        await Send(socket,64,CommerceTests.CashCartBody(CashFatiguePurchaseTests.Sku),sequence);
        Check.Bytes(CashCartAck(CashFatiguePurchaseTests.Sku,0,0),(await Expected(socket,1,64,sequence)).Body);
        CashFatigueAssertWallet((await Expected(socket,0,53,sequence)).Body,cera);
        var mileage=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        AssertMileageSnapshot((await Expected(socket,0,413,sequence)).Body,mileage.Mileage);
        byte[] bag=(await Expected(socket,0,13,sequence)).Body;
        uint expiry=CashFatigueAssert851((await Expected(socket,0,851,sequence)).Body,0);
        await CashCartBarrier(socket,checked((ushort)(sequence+1000)));
        var assets=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(cera,assets.Cera);CashFatigueAssertBag(bag,assets);
        var source=LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==CashFatiguePurchaseTests.Source);
        Check.Equal(1u,source.Count);Check.True(source.InstanceId!=Guid.Empty);Check.Equal((long)expiry,source.Attributes.ExpiresAt!.Value);
        Check.Equal(expiry,BinaryPrimitives.ReadUInt32LittleEndian(source.Raw119.AsSpan(56,4)));
        Check.Equal(1u,assets.CashPurchases[940].Count);Check.True(!assets.CashPurchases.ContainsKey(CashFatiguePurchaseTests.Restriction));
        Check.Equal(new LocalCashPurchaseCount(expiry-86400,1),fixture.Account.Selected!.Gameplay.CharacterCashPurchases[CashFatiguePurchaseTests.Restriction]);
        Check.True(fixture.Account.Selected.Gameplay.GiftBoxUses.IsEmpty&&fixture.Account.Selected.Gameplay.PotionCooldowns.IsEmpty);
        return assets;
    }
    internal static async Task CashFatiguePurchaseTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-fatigue-protocol-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();var catalog=CashFatiguePurchaseTests.Catalog();await CashFatigueSeedTcp(path,catalog);
        await using var fixture=await CashFatigueTcpFixture.Create(folder,path,catalog);using var socket=await fixture.Open();
        var before=await CashFatigueEnterTcp(fixture,socket,0,43,1,1800);string original=CashCartFacts(path);
        await Send(socket,64,CommerceTests.CashCartBody(CashFatiguePurchaseTests.Sku,CashFatiguePurchaseTests.Sku),1810);
        Check.Bytes(CashCartFailure(CashFatiguePurchaseTests.Sku,20),(await Expected(socket,1,64,1810)).Body);await CashCartBarrier(socket,1811);
        Check.Equal(original,CashCartFacts(path));Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        var paid=await CashFatigueBuyTcp(fixture,socket,1812,40);string committed=CashCartFacts(path);var profile=fixture.Account.Selected!.Gameplay;
        var replay=await CashFatigueBuyTcp(fixture,socket,1812,40);Check.Equal(committed,CashCartFacts(path));Check.True(LocalItemRules.SameAssets(paid,replay));
        Check.True(LocalItemRules.SameProfile(profile,fixture.Account.Selected!.Gameplay));
        await Send(socket,64,CommerceTests.CashCartBody(CashFatiguePurchaseTests.Sku),1813);
        Check.Bytes(CashCartFailure(CashFatiguePurchaseTests.Sku,20),(await Expected(socket,1,64,1813)).Body);await CashCartBarrier(socket,1814);
        Check.Equal(committed,CashCartFacts(path));Check.True(LocalItemRules.SameAssets(paid,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Check.True(LocalItemRules.SameProfile(profile,fixture.Account.Selected!.Gameplay));
    }
    internal static async Task CashFatigueReconnectTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-fatigue-reconnect-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();var catalog=CashFatiguePurchaseTests.Catalog();await CashFatigueSeedTcp(path,catalog);
        ImmutableArray<LocalItemAsset> firstRows;
        await using(var first=await CashFatigueTcpFixture.Create(folder,path,catalog))
        {
            using var socket=await first.Open();await CashFatigueEnterTcp(first,socket,0,43,1,1900);
            firstRows=LocalItemRules.All(await CashFatigueBuyTcp(first,socket,1910,40));
            await Send(socket,3,[0],1911);Check.Bytes([1,0,0,0,0],(await Expected(socket,1,3,1911)).Body);
        }
        await using var restored=await CashFatigueTcpFixture.Create(folder,path,catalog);using var reconnect=await restored.Open();
        var original=await CashFatigueEnterTcp(restored,reconnect,0,40,0,1920);AssertCartRows(firstRows,LocalItemRules.All(original));
        long firstId=restored.Account.Selected!.Id;
        await Send(reconnect,7,[],1930);Check.Bytes([1],(await Expected(reconnect,1,7,1930)).Body);await Expected(reconnect,0,2,1930);
        var empty=await CashFatigueEnterTcp(restored,reconnect,1,40,1,1931,list:false);
        Check.True(restored.Account.Selected!.Id!=firstId);Check.Equal(0,LocalItemRules.All(empty).Length);Check.True(restored.Account.Selected.Gameplay.CharacterCashPurchases.IsEmpty);
        var second=await CashFatigueBuyTcp(restored,reconnect,1940,37);
        Check.True(LocalItemRules.All(second).All(row=>firstRows.All(first=>first.InstanceId!=row.InstanceId)));
        await Send(reconnect,7,[],1950);Check.Bytes([1],(await Expected(reconnect,1,7,1950)).Body);await Expected(reconnect,0,2,1950);
        var back=await CashFatigueEnterTcp(restored,reconnect,0,37,0,1951,list:false);Check.Equal(firstId,restored.Account.Selected!.Id);
        AssertCartRows(firstRows,LocalItemRules.All(back));Check.Equal(original.CashPurchases[940],back.CashPurchases[940]);
        // Repeated town synchronization must not send a second replacement851 or mutate purchase facts.
        string facts=CashCartFacts(path);await Send(reconnect,120,[],1960);Check.Bytes([0,0],(await Expected(reconnect,1,120,1960)).Body);
        await CashCartBarrier(reconnect,1961);Check.Equal(facts,CashCartFacts(path));
    }
}
