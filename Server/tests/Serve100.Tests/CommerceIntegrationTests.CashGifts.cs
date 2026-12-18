using MySqlConnector;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static async Task CashGiftStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var store=(await path.OpenStoreAsync());var catalog=CashGiftCatalogTests.Catalog();var items=new CashGiftCatalogTests.Items(catalog);
        // Keep the Saturday/Sunday/Monday boundary scenario while ensuring the
        // 15-day source remains valid against the writer's real expiry clock.
        var now=DateTimeOffset.FromUnixTimeSeconds(LocalCashPurchaseLimits.WeekStart(DateTimeOffset.UtcNow))
            .ToOffset(TimeSpan.FromHours(8)).AddDays(5).AddHours(6);LocalItemAsset[] committed;
        await using(var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,items,new LocalEntryExecutor(store,new Characters()),clock:()=>now)))
        {
            await Enter(owner);var before=await store.ReadAssetsAsync(Account(owner),default);string facts=CashCartFacts(path);
            var overflow=await Run(owner,new LocalCashBuyCommand(940,[CashGiftCatalogTests.Sku,CashGiftCatalogTests.Sku,CashGiftCatalogTests.Sku]));
            Check.Equal(LocalCommerceStatus.Rejected,overflow.Result);Check.Equal(facts,CashCartFacts(path));
            Sql(path,"CREATE TRIGGER reject_weekly_gift BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='cash gift rollback'");
            var failed=await Run(owner,new LocalCashBuyCommand(941,CashGiftCatalogTests.Sku));
            Check.Equal(LocalCommerceStatus.PersistenceFailure,failed.Result);Check.Equal(facts,CashCartFacts(path));
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
            Sql(path,"DROP TRIGGER reject_weekly_gift");
            var bought=await Run(owner,new LocalCashBuyCommand(942,[CashGiftCatalogTests.Sku,CashGiftCatalogTests.Sku]));
            Check.Equal(LocalCommerceStatus.CashBought,bought.Result);Check.Equal(36L,bought.Assets!.Cera);Check.Equal(2u,bought.Assets.CashPurchases[940].Count);
            committed=LocalItemRules.All(bought.Assets).ToArray();Check.Equal(2,committed.Length);
            long expiry=now.ToUnixTimeSeconds()+1296000;
            Check.True(committed.All(row=>row.Template.TemplateId==CashGiftCatalogTests.Box&&row.Count==1&&row.Attributes.ExpiresAt==expiry
                &&BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4))==expiry));
            // Purchase grants intact sources. Opening is independently planned; a reward gets its own30 days.
            var opened=LocalGiftBoxRules.Plan(bought.Account,bought.Assets,committed[0].Slot,[],catalog.FindGiftBox(CashGiftCatalogTests.Box)!,now,random:_=>60000);
            var reward=LocalItemRules.All(opened.Assets).Single(row=>row.Template.TemplateId==CashGiftCatalogTests.Timed);
            Check.Equal(now.ToUnixTimeSeconds()+2592000,reward.Attributes.ExpiresAt!.Value);
            Check.Equal(1,LocalItemRules.All(opened.Assets).Count(row=>row.Template.TemplateId==CashGiftCatalogTests.Box));
            now=now.AddHours(1);
            var replay=await Run(owner,new LocalCashBuyCommand(942,[CashGiftCatalogTests.Sku,CashGiftCatalogTests.Sku]));
            Check.Equal(LocalCommerceStatus.Replayed,replay.Result);Check.True(LocalItemRules.SameAssets(bought.Assets,replay.Assets!));
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        now=now.AddDays(1);
        var coldStore=await path.RestartStoreAsync();
        await using var reopened=new GameSession(8,new LocalCommerceExecutor(coldStore,catalog,items,new LocalEntryExecutor(coldStore,new Characters()),clock:()=>now));
        await Enter(reopened);var restored=await coldStore.ReadAssetsAsync(Account(reopened),default);
        Check.True(committed.All(row=>LocalItemRules.All(restored).Any(saved=>LocalItemRules.Same(row,saved))));
        Check.Equal(2u,restored.CashPurchases[940].Count);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(reopened,new LocalCashBuyCommand(943,CashGiftCatalogTests.Sku))).Result);
        now=now.AddDays(7);
        var nextWeek=await Run(reopened,new LocalCashBuyCommand(944,CashGiftCatalogTests.Sku));
        Check.Equal(LocalCommerceStatus.CashBought,nextWeek.Result);Check.Equal(29L,nextWeek.Assets!.Cera);Check.Equal(1u,nextWeek.Assets.CashPurchases[940].Count);
        var fresh=LocalItemRules.All(nextWeek.Assets).Single(row=>!committed.Any(old=>old.InstanceId==row.InstanceId));
        Check.Equal(now.ToUnixTimeSeconds()+1296000,fresh.Attributes.ExpiresAt!.Value);
        Check.True(committed.All(row=>LocalItemRules.All(nextWeek.Assets).Any(saved=>LocalItemRules.Same(row,saved))));
    }
}
