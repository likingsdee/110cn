using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalAssetsTests
{
    private sealed class JadePickupCatalog : ILocalAssetCarryPolicy,ILocalWeiyangOddCatalog
    {
        public long GoldCarryLimit(byte level)=>100;
        public long ItemWeight(uint templateId)=>1000;
        public LocalWeiyangOddOptionDefinition? GetOption(string key,string slot)=>key=="inventory max weight"&&slot=="[real]"
            ?new(key,slot,[-5,5,0,0,1000,300001157,0],new("synthetic",new('A',64))):null;
        public LocalWeiyangOddTemplate? GetTemplate(uint id)=>null;
        public LocalWeiyangOddOptionResources GetOptionResources()=>throw new NotSupportedException();
        public LocalWeiyangOddFloorPool? GetFloorPool(int floor)=>throw new NotSupportedException();
        public LocalWeiyangOddCompoundResources GetCompoundResources()=>throw new NotSupportedException();
        public LocalWeiyangOddSealResources GetSealResources()=>throw new NotSupportedException();
        public LocalWeiyangOddDisjointResources GetDisjointResources()=>throw new NotSupportedException();
    }
    private static async Task PickupAfterGoldWithJade()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(database);var store=new MySqlStateStore(lease);
        var account=await CostCharacter(store,token);var catalog=new JadePickupCatalog();
        store.BindAssetCarryPolicy(catalog);store.BindWeiyangAttributes(catalog);
        await MySqlCounterTests.ExecuteAsync(database.Factory,
            "UPDATE local_entry_characters SET bag_expansion=0,stats_json=JSON_SET(CONVERT(stats_json USING utf8mb4),'$.Values.inventory_limit',1000)",token);
        account=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        var before=await store.ReadAssetsAsync(account,token);
        var jade=new LocalItemTemplate(100,LocalItemKind.WeiyangOdd,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
            {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"[sealing]")};
        // Isolated fixture for an already worn jade; all pickups below use the real writer.
        await using(var db=await database.Factory.OpenAsync(token))
        {
            Guid uid=Guid.NewGuid();using var seed=db.CreateCommand();
            seed.CommandText="""
                INSERT INTO local_asset_uid_registry(uid) VALUES(@uid);
                INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                VALUES('local',@character,@instance,@template,1,47,200,@attributes,@core,X'')
                """;
            seed.Parameters.AddWithValue("@uid",uid.ToByteArray(bigEndian:true));seed.Parameters.AddWithValue("@instance",uid.ToString("N"));
            seed.Parameters.AddWithValue("@character",account.Selected!.Id);
            seed.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(jade));
            seed.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(new LocalItemAttributes(1,0){WeiyangOdd=new(new(49,2,0))}));
            seed.Parameters.AddWithValue("@core",new byte[119]);await seed.ExecuteNonQueryAsync(token);
        }
        before=await store.ReadAssetsAsync(account,token);
        Check.Equal(3000L,LocalAssetCarryingRules.MaximumWeight(account.Selected!,before));
        var gold=LocalAssetMutations.PlanChange(account,before,[],[],new(Gold:17),new("dungeon-pickup:jade-gold","input","result"));
        using(var write=await store.PrepareDungeonPickupAsync(account,before,account.Selected!,gold,token))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        var material=new CommerceIntegrationTests.Items().Get(10)!;
        var items=LocalAssetMutations.PlanChange(account,before,[],[new(material,3,new(0,0))],new(),
            new("dungeon-pickup:jade-material","input","result"),account.Selected!,preferQuickSlots:false);
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanChange(account,before,[],[new(material,4,new(0,0))],new(),nextCharacter:account.Selected!));
        using(await store.PrepareDungeonPickupAsync(account,before,account.Selected!,items,token)){}
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,token)));
        using(var write=await store.PrepareDungeonPickupAsync(account,before,account.Selected!,items,token))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        var cold=new MySqlStateStore(lease);cold.BindAssetCarryPolicy(catalog);cold.BindWeiyangAttributes(catalog);
        var restored=await cold.ReadAssetsAsync(account,token);
        Check.True(LocalItemRules.SameAssets(before,restored));
        Check.Equal(17L,restored.Gold);Check.Equal(3u,restored.Items.Single(row=>row.Template.TemplateId==material.TemplateId).Count);
        Check.Equal(3000L,LocalAssetCarryingRules.MaximumWeight(account.Selected!,restored));
    }
}
