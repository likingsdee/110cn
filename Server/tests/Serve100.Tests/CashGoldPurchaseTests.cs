using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CashGoldPurchaseTests
{
    internal const uint Sku=700701,Source=822701;
    private const string Row="700701 822701 1 37 0 0 `ordinary Gold material` 104 0";
    private const string Definition="[name]\n`Gold material`\n[grade]\n1\n[rarity]\n3\n[stackable type]\n`[material]` 1\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stack limit]\n1000\n[need material]\n822702 2\n[/need material]\n";
    private const string Recovery="[price]\n5\n[value]\n10\n[stackable type]\n`[waste]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n";
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static LocalItemTemplate Template=>LocalPvfGiftItemTemplates.Parse(Source,false,Definition,Hash(Definition));
    internal sealed class Items:ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==Source?Template:id==10?LocalPvfItemTemplates.Parse(10,false,Recovery,Hash(Recovery)):null;}
    private static LocalCharacter Character=>new(1,0,"gold",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
    internal static LocalCommerceCatalog Catalog(string row=Row,string policy="",string? definition=null,string coupon="",string bonus="")
        =>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["etc/(r)cerashop.etc"]+="[item etc]\n"+row+"\n[/item etc]\n"+policy;
            texts["stackable/gold-material.stk"]=definition??Definition;
            ((Dictionary<long,string>)indices["stackable"])[Source]="stackable/gold-material.stk";
            texts["etc/chn_coupon.etc"]=coupon;texts["etc/chn_cerashop_multibonus.etc"]=bonus;
        });
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Gold and CERA cart MySQL debit grant rollback insufficient-funds replay and cold reconnect stay atomic",Storage);
        yield return("Gold and CERA cart real TCP ordered ACK64 wallet53 complete bag13 replay and cold reconnect",CommerceIntegrationTests.CashGoldTcp);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Ordinary Gold C64 material quotes preserve complete acquisition and reject unproved group currency and source metadata",Resources);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Gold material105871 enters main commerce preparation while group boxes stay closed and premium services keep their dedicated owner",Actual);}
    private static Task Resources()
    {
        var catalog=Catalog();var offer=catalog.ResolveCash(Character,Sku);
        Check.Equal(37u,offer.Gold);Check.Equal(0u,offer.Cera);Check.Equal(Source,offer.TemplateId);Check.Equal(1u,offer.Count);
        Check.True(catalog.TemplateIds.Contains(Source));Check.True(catalog.FindGiftBox(Source) is null);
        var changed=Catalog(row:"700702 822701 3 41 0 0 `another` 104 0").ResolveCash(Character,700702);
        Check.Equal(41u,changed.Gold);Check.Equal(3u,changed.Count);
        Check.True(Template.PvfGiftItem);Check.Equal((ushort)121,Template.FirstBagSlot);
        foreach(string row in new[]{"700701 822701 0 37 0 0 `x` 104 0","700701 822701 1 0 0 0 `x` 104 0",
            "700701 822701 1 37 1 0 `x` 104 0","700701 822701 1 37 0 1 `x` 104 0",
            "700701 822701 1 37 0 0 `x` 99 0","700701 822701 1 37 0 0 `x` 104 70313",
            "700701 822701 1 2147483648 0 0 `x` 104 0"})
            Check.Throws<InvalidDataException>(()=>Catalog(row:row).ResolveCash(Character,Sku));
        foreach(string policy in new[]{"[buy restrict item]\n950 700701 102 1 1\n[/buy restrict item]\n",
            "[discount list]\n700701 45\n[/discount list]\n","[buy only cera point]\n822701\n[/buy only cera point]\n",
            "[buy only cera]\n822701\n[/buy only cera]\n","[not stackable buy]\n700701\n[/not stackable buy]\n",
            "[specific product mileage]\n700701 1\n[/specific product mileage]\n","[return user buy restrict code]\n700701 1\n[/return user buy restrict code]\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(policy:policy).ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(coupon:"[coupon]\n79 106034 700701\n").ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(bonus:"700701 1").ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(definition:Definition+"[unknown acquisition metadata]\n1\n").ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(definition:Definition.Replace("`[material]` 1","`[contract]` 0")).ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(row:Row+" truncated"));
        // Native payment0 supports ordinary quotes; the server selects Gold from the immutable quote.
        byte[] body=Convert.FromHexString("0000010000FFFF1DB10A000000000000000000");
        Check.Equal(19,body.Length);Check.Equal(Sku,LocalCommercePackets.ReadCash(body));
        body[0]=1;Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCash(body));
        return Task.CompletedTask;
    }
    private static async Task<string> Facts(QuestCinematicTests.Fixture fixture)
    {
        await using var db=await fixture.OpenMySqlAsync();
        await using var transaction=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,isReadOnly:true);
        var tables=new List<List<object[]>>();
        using var query=db.CreateCommand();
        query.Transaction=transaction;
        foreach(string sql in new[]{
            "SELECT cera,asset_revision FROM local_entry_accounts",
            "SELECT revision,gold,coin,gameplay_json FROM local_entry_characters ORDER BY id",
            "SELECT instance_id,count,location,slot,raw119 FROM local_item_assets ORDER BY instance_id"})
        {
            query.CommandText=sql;
            await using var rows=await query.ExecuteReaderAsync();
            var table=new List<object[]>();
            while(await rows.ReadAsync())
            {
                var row=new object[rows.FieldCount];
                rows.GetValues(row);
                table.Add(row);
            }
            tables.Add(table);
        }
        await transaction.CommitAsync();
        return JsonSerializer.Serialize(tables);
    }
    private static async Task Storage()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();var catalog=Catalog();var items=new Items();
        async Task Wallet(long gold,long cera)
        {
            var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:gold-f.Assets.Gold,Cera:cera-f.Assets.Cera));
            using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        await Wallet(100,100);var executor=new LocalCommerceExecutor(f.AssetsStore,catalog,items,new FoundationExecutor());LocalCommerceReplay? replay=null;
        async Task<LocalCommerceOutcome> Buy(ushort sequence,params uint[] commodities)
        {
            var context=f.Context();if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var effect=await executor.ExecuteAsync(new LocalCashBuyCommand(sequence,commodities.ToImmutableArray()),context,default);using var prepared=effect.Prepared;
            var publication=prepared?.Success??effect;if(prepared?.Commit() is {} failure)publication=failure;
            var result=(LocalCommerceOutcome)publication.Outcome!;
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;replay=result.Replay;}return result;
        }
        string before=await Facts(f);
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_gold_cash BEFORE INSERT ON local_item_assets FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='gold material rollback'
            """);
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Buy(3000,Sku,99)).Result);Check.Equal(before,await Facts(f));
        await f.ExecuteMySqlAsync("DROP TRIGGER reject_gold_cash");var bought=await Buy(3001,Sku,99);
        Check.Equal(LocalCommerceStatus.CashBought,bought.Result);Check.Equal(63L,f.Assets.Gold);Check.Equal(93L,f.Assets.Cera);
        var source=f.Assets.Items.Single(row=>row.Template.TemplateId==Source);Guid uid=source.InstanceId;
        Check.Equal(1u,source.Count);Check.True(LocalItemRules.SameBoxSourceTemplate(Template,source.Template));
        Check.Equal(3u,f.Assets.Items.Single(row=>row.Template.TemplateId==10).Count);
        Check.True(!f.Assets.Items.Any(row=>row.Template.TemplateId==822702)); // [need material] is not a C64 purchase debit or grant.
        string paid=await Facts(f);Check.Equal(LocalCommerceStatus.Replayed,(await Buy(3001,Sku,99)).Result);Check.Equal(paid,await Facts(f));
        var insufficient=await Buy(3002,99,Sku,Sku);Check.Equal(LocalCommerceStatus.Rejected,insufficient.Result);Check.Equal((ushort)20,insufficient.Error);
        Check.Equal(paid,await Facts(f)); // A later Gold failure cannot charge the earlier CERA line.
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(3003,Sku)).Result);Check.Equal(26L,f.Assets.Gold);Check.Equal(93L,f.Assets.Cera);
        paid=await Facts(f);Check.Equal(LocalCommerceStatus.Rejected,(await Buy(3004,Sku)).Result);Check.Equal(paid,await Facts(f));
        await f.Reconnect(Guid.NewGuid());replay=null;Check.Equal(26L,f.Assets.Gold);Check.Equal(93L,f.Assets.Cera);
        source=f.Assets.Items.Single(row=>row.Template.TemplateId==Source);Check.Equal(uid,source.InstanceId);Check.Equal(2u,source.Count);
        Check.True(LocalItemRules.SameBoxSourceTemplate(Template,source.Template));
        await Wallet(100,0);paid=await Facts(f);
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(3005,Sku,99)).Result);Check.Equal(paid,await Facts(f));
        // Gold cannot pay the CERA line, and the complete cart rolls back without charging the Gold line.
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var items=new LocalPvfItemTemplates(provider);items.Prepare(catalog.TemplateIds);catalog.PrepareGiftBoxes(catalog.TemplateIds,items);
        var offer=catalog.ResolveCash(Character,105871);Check.Equal(490708134u,offer.TemplateId);Check.Equal(1u,offer.Count);
        Check.Equal(4000000u,offer.Gold);Check.Equal(0u,offer.Cera);Check.True(catalog.TemplateIds.Contains(offer.TemplateId));
        var resources=new CommerceResourceTexts(provider);string path=resources.Resolve("stackable",offer.TemplateId);
        var source=LocalPvfGiftItemTemplates.Parse(offer.TemplateId,false,resources.Text(path),resources.Hash(path));
        Check.True(items.Get(offer.TemplateId) is {} prepared&&LocalItemRules.SameBoxSourceTemplate(source,prepared));
        Check.True(source.ResourceExpiration is null);Check.Equal(0u,source.RelativeLifetimeSeconds);Check.True(catalog.FindGiftBox(offer.TemplateId) is null);
        for(uint sku=105723;sku<=105735;sku++)Check.Throws<InvalidDataException>(()=>catalog.ResolveCash(Character,sku));
        foreach(uint sku in new uint[]{105770,105771,103061})
        {
            var premium=catalog.ResolveCash(Character,sku);LocalPremiumRules.RequireOffer(premium);
            Check.True(!catalog.TemplateIds.Contains(premium.TemplateId));
        }
        Check.Throws<InvalidDataException>(()=>catalog.ResolveCash(Character,105772));
        return Task.CompletedTask;
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task CashGoldTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-gold-tcp");Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var catalog=CashGoldPurchaseTests.Catalog();var items=new CashGoldPurchaseTests.Items();
        ImmutableArray<LocalItemAsset> committed;
        await using(var fixture=await Fixture.Create(folder,path,commerce:catalog,items:items))
        {
            using var socket=await fixture.Open();await Enter(socket);
            var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            var bought=await Purchase(fixture,socket,3100,463,43,1,3);
            Check.Equal(before.Revision+1,bought.Revision);Check.Equal(before.AccountRevision+1,bought.AccountRevision);
            committed=LocalItemRules.All(bought);string paid=CashCartFacts(path);
            var replay=await Purchase(fixture,socket,3100,463,43,1,3);
            Check.True(LocalItemRules.SameAssets(bought,replay));Check.Equal(paid,CashCartFacts(path));
        }
        // Fresh server/store/session must retain both wallets, identities and complete source metadata.
        await using(var cold=await Fixture.Create(folder,path,commerce:catalog,items:items))
        {
            using var socket=await cold.Open();byte[] bag=(await Enter(socket)).Body;
            var saved=await cold.Store.ReadAssetsAsync(cold.Account,default);
            Check.Equal(463L,saved.Gold);Check.Equal(43L,saved.Cera);
            AssertCartRows(committed,LocalItemRules.All(saved));AssertGoldBag(bag,saved,463,1,3);
            // Sequence numbers do not prevent a new purchase after a cold reconnect.
            var next=await Purchase(cold,socket,3100,426,36,2,6);
            Check.Equal(saved.Revision+1,next.Revision);Check.Equal(saved.AccountRevision+1,next.AccountRevision);
            Check.True(committed.All(row=>LocalItemRules.All(next).Any(item=>item.InstanceId==row.InstanceId)));
        }

        static async Task<LocalAssetsSnapshot> Purchase(Fixture fixture,Socket socket,ushort sequence,uint gold,uint cera,uint materials,uint recovery)
        {
            uint[] cart=[CashGoldPurchaseTests.Sku,99];
            await Send(socket,64,CommerceTests.CashCartBody(cart),sequence);
            for(int i=0;i<cart.Length;i++)Check.Bytes(CashCartAck(cart[i],(uint)i,1),(await Expected(socket,1,64,sequence)).Body);
            byte[] wallet=new byte[13];wallet[0]=1;BinaryPrimitives.WriteUInt32LittleEndian(wallet.AsSpan(1),cera);
            Check.Bytes(wallet,(await Expected(socket,0,53,sequence)).Body);AssertMileageSnapshot((await Expected(socket,0,413,sequence)).Body);
            byte[] bag=(await Expected(socket,0,13,sequence)).Body;
            await CashCartBarrier(socket,checked((ushort)(sequence+1)));
            var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal((long)gold,saved.Gold);Check.Equal((long)cera,saved.Cera);AssertGoldBag(bag,saved,gold,materials,recovery);
            return saved;
        }
    }
    private static void AssertGoldBag(byte[] body,LocalAssetsSnapshot saved,uint gold,uint materials,uint recovery)
    {
        AssertBag(body,gold,recovery);var rows=LocalItemRules.All(saved).Where(row=>row.Location==0).OrderBy(row=>row.Slot).ToArray();
        Check.Equal(rows.Length+2,(int)BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3)));
        Check.Equal(materials,rows.Single(row=>row.Template.TemplateId==CashGoldPurchaseTests.Source).Count);
        Check.True(rows.All(row=>row.Template.TemplateId is 10 or CashGoldPurchaseTests.Source));
        Check.True(LocalItemRules.SameBoxSourceTemplate(new CashGoldPurchaseTests.Items().Get(CashGoldPurchaseTests.Source)!,
            rows.Single(row=>row.Template.TemplateId==CashGoldPurchaseTests.Source).Template));
        // Check every granted byte against the independently persisted complete inventory row.
        for(int i=0;i<rows.Length;i++)
        {
            var item=rows[i];byte[] expected=item.Raw119.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(expected,item.Slot);
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(2),item.Template.TemplateId);
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(6),item.Count);
            Check.Bytes(expected,body.AsSpan(5+(i+2)*153,119).ToArray());
        }
    }
}
