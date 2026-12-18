using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalAssetsTests
{
    private sealed class PickupCarryPolicy : ILocalAssetCarryPolicy
    {
        public long GoldCarryLimit(byte level)=>100;
        public long ItemWeight(uint templateId)=>2;
    }

    private static async Task PickupFences()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(database);var store=new MySqlStateStore(lease);
        var account=await CostCharacter(store,token);
        await MySqlCounterTests.ExecuteAsync(database.Factory,
            "UPDATE local_entry_characters SET stats_json=JSON_SET(CONVERT(stats_json USING utf8mb4),'$.Values.inventory_limit',10)",token);
        account=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        store.BindAssetCarryPolicy(new PickupCarryPolicy());
        var before=await store.ReadAssetsAsync(account,token);
        // Fixed account material slots are displayed as list0 too. The full
        // shared grant must work, then ordinary pickups must retain and validate
        // this visible row as part of their absolute bag reply.
        var shared=new LocalItemTemplate(3033,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,1,new string('A',64));
        var seeded=LocalAssetMutations.PlanChange(account,before,[],[new(shared,7,new(0,0))],new(),new("dungeon-pickup:shared","input","result"));
        using(var seed=await store.PrepareDungeonPickupAsync(account,before,account.Selected!,seeded,token))
        {seed.Commit();account=seed.ProposedAccount;before=seed.ProposedAssets;}
        var sharedRow=before.Items.Single();Check.True(LocalSharedMaterialRules.IsShared(sharedRow));
        var template=new CommerceIntegrationTests.Items().Get(10)!;
        LocalAssetsSnapshot Plan(bool gold)=>LocalAssetMutations.PlanChange(account,before,[],
            gold?[]:[new(template,1,new(0,0))],new(Gold:gold?17:0),new("dungeon-pickup:scope","input","result"),preferQuickSlots:false);
        async Task Mutate(string set)=>await MySqlCounterTests.ExecuteAsync(database.Factory,
            "UPDATE local_entry_characters SET "+set+" WHERE id="+account.Selected!.Id,token);
        foreach(var (change,restore,gold) in new (string,string,bool)[]
        {
            ("gold=1","gold=0",true),
            ("level=2","level=1",true),
            ("gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.GoldExpansion',1)","gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.GoldExpansion',0)",true),
            ("gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.Progression.Hp',1)","gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.Progression.Hp',0)",true),
            ("stats_json=JSON_SET(CONVERT(stats_json USING utf8mb4),'$.Values.inventory_limit',1)","stats_json=JSON_SET(CONVERT(stats_json USING utf8mb4),'$.Values.inventory_limit',10)",false),
            ("bag_expansion="+(before.BagExpansion==0?8:0),"bag_expansion="+before.BagExpansion,false),
            ("coin="+(before.Coin+1),"coin="+before.Coin,false),
            ("revision=revision+1","revision=revision-1",true)
        })
        {
            var plan=Plan(gold);await Mutate(change);
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
            {using var rejected=await store.PrepareDungeonPickupAsync(account,before,account.Selected!,plan,token);});
            await Mutate(restore);
        }
        await MySqlCounterTests.ExecuteAsync(database.Factory,"UPDATE local_shared_material_assets SET count=8",token);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var rejected=await store.PrepareDungeonPickupAsync(account,before,account.Selected!,Plan(false),token);});
        await MySqlCounterTests.ExecuteAsync(database.Factory,"UPDATE local_shared_material_assets SET count=7",token);
        // Readback must use actual values, including a trigger's unauthorized changes.
        await MySqlCounterTests.ExecuteAsync(database.Factory,"""
            CREATE TRIGGER corrupt_pickup_gold BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            SET NEW.gold=NEW.gold+1
            """,token);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var rejected=await store.PrepareDungeonPickupAsync(account,before,account.Selected!,Plan(true),token);});
        await MySqlCounterTests.ExecuteAsync(database.Factory,"DROP TRIGGER corrupt_pickup_gold",token);
        await MySqlCounterTests.ExecuteAsync(database.Factory,"""
            CREATE TRIGGER corrupt_pickup_item BEFORE INSERT ON local_item_assets FOR EACH ROW
            SET NEW.count=NEW.count+1
            """,token);
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var rejected=await store.PrepareDungeonPickupAsync(account,before,account.Selected!,Plan(false),token);});
        await MySqlCounterTests.ExecuteAsync(database.Factory,"DROP TRIGGER corrupt_pickup_item",token);
        Check.True(LocalItemRules.SameAssets(before,await new MySqlStateStore(lease).ReadAssetsAsync(account,token)));
        // Required policy still applies if a caller strips the optional snapshot policy.
        var goldLimit=LocalAssetMutations.PlanChange(account,before with {CarryLimits=null},[],[],new(Gold:101),new("dungeon-pickup:limit","input","result"));
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var rejected=await store.PrepareDungeonPickupAsync(account,before with {CarryLimits=null},account.Selected!,goldLimit,token);});
        // Disposing a valid prepared pickup rolls back both the grant and its receipt.
        using(var rollback=await store.PrepareDungeonPickupAsync(account,before,account.Selected!,Plan(false),token))
        {
            Check.Equal(2,rollback.ProposedAssets.Items.Length);
            Check.True(LocalItemRules.Same(sharedRow,rollback.ProposedAssets.Items.Single(LocalSharedMaterialRules.IsShared)));
        }
        Check.True(LocalItemRules.SameAssets(before,await new MySqlStateStore(lease).ReadAssetsAsync(account,token)));
    }
}
