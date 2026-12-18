using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static async Task ActualPetConsumableStorage(ILocalCommerceCatalog catalog,ILocalItemTemplates items,DateTimeOffset now)
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        Sql(path,"UPDATE local_entry_accounts SET cera=10000,asset_revision=asset_revision+1");
        var store=(await path.OpenStoreAsync());
        GameSession MakeOwner()=>new(8,new LocalCommerceExecutor(store,catalog,items,new LocalEntryExecutor(store,new Characters()),clock:()=>now));
        // Sanitized native C64 body:100-feed SKU105001, not an invented cart layout.
        var feedBody=Convert.FromHexString("0000010000FFFF299A01000000000000000000");
        LocalCashBuyCommand Request(ushort sequence,byte[] body)
        {
            var rows=LocalCommercePackets.ReadCashSelections(body);
            return new(sequence,rows.Select(row=>row.Commodity).ToImmutableArray())
                {Selections=rows.Select(row=>new LocalCashBuySelection(row.Commodity,row.AvatarFlag,row.AbilityId,row.PurchaseModel)
                    {CouponTemplate=row.CouponTemplate,CouponSlot=row.CouponSlot}).ToImmutableArray()};
        }
        LocalAssetsSnapshot saved;
        await using(var owner=MakeOwner())
        {
            await Enter(owner);var before=await store.ReadAssetsAsync(Account(owner),default);
            Check.True(Account(owner).Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
            var first=Request(1200,feedBody);Check.Equal(105001u,first.Commodity);
            string facts=CashCartFacts(path);
            Sql(path,"CREATE TRIGGER reject_pet_feed BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF json_extract(CONVERT(NEW.template_json USING utf8mb4),'$.TemplateId')=24 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='pet feed rollback'; END IF; END");
            Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Run(owner,first)).Result);
            Check.Equal(facts,CashCartFacts(path));Sql(path,"DROP TRIGGER reject_pet_feed");
            ushort sequence=1200;long balance=10000;uint feedCount=0;
            foreach(var product in new (uint Sku,uint Count,uint Cera)[]{(105001,100,280),(105002,300,680),(105003,500,1080),(105004,1000,1880)})
            {
                byte[] body=(byte[])feedBody.Clone();BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7),product.Sku);
                var command=Request(sequence++,body);var bought=await Run(owner,command);
                Check.Equal(LocalCommerceStatus.CashBought,bought.Result);balance-=product.Cera;feedCount+=product.Count;
                Check.Equal(balance,bought.Assets!.Cera);Check.Equal(before.Gold,bought.Assets.Gold);
                var feed=LocalItemRules.All(bought.Assets).Single(row=>row.Template.TemplateId==24);
                Check.Equal(feedCount,feed.Count);Check.True(feed.InstanceId!=Guid.Empty&&feed.Raw119.Length==119&&feed.Detail.IsEmpty);
                Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,command)).Result);
                Check.True(LocalItemRules.SameAssets(bought.Assets,await store.ReadAssetsAsync(Account(owner),default)));
            }
            var rename=Request(sequence,Convert.FromHexString("0000010000FF002D9A01000000000000000000"));
            var renamed=await Run(owner,rename);Check.Equal(LocalCommerceStatus.CashBought,renamed.Result);
            saved=renamed.Assets!;Check.Equal(5800L,saved.Cera);
            Check.Equal(3u,LocalItemRules.All(saved).Single(row=>row.Template.TemplateId==25).Count);
            Check.True(Account(owner).Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        await using var reconnect=MakeOwner();await Enter(reconnect);
        var restored=await store.ReadAssetsAsync(Account(reconnect),default);Check.Equal(saved.Cera,restored.Cera);
        foreach(var item in LocalItemRules.All(saved))
            Check.True(LocalItemRules.Same(item,LocalItemRules.All(restored).Single(row=>row.InstanceId==item.InstanceId)));
    }
}
