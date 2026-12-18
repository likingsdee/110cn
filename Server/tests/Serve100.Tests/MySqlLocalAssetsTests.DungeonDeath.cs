using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalAssetsTests
{
    private sealed class DeathCarryPolicy : ILocalAssetCarryPolicy
    {
        public long GoldCarryLimit(byte level)=>throw new InvalidOperationException("Death queried gold carry policy");
        public long ItemWeight(uint templateId)=>throw new InvalidOperationException("Death queried item carry weight");
    }

    private static async Task DeathFences()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(database);var store=new MySqlStateStore(lease);
        var account=await CostCharacter(store,token);var before=await store.ReadAssetsAsync(account,token);
        var template=new CommerceIntegrationTests.Items().Get(10)!;
        var seeded=LocalAssetMutations.PlanChange(account,before,[],[new(template,1,new(0,0))],new());
        using(var seed=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,seeded,token))
        {seed.Commit();account=seed.ProposedAccount;before=seed.ProposedAssets;}
        var source=account.Selected!;
        var character=source with {Gameplay=source.Gameplay with {Progression=source.Gameplay.Progression with
            {Experience=source.Gameplay.Progression.Experience+1,LuckPoints=source.Gameplay.Progression.LuckPoints+1}}};
        string deathResult=JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(402,1,false,false,[100],0,[1,0,0,0]));
        var next=LocalAssetMutations.PlanChange(account,before,[],[],new(),new("dungeon-death:scope","input",deathResult),character);
        async Task<IPreparedLocalAssetsWrite> Prepare()=>await store.PrepareDungeonDeathAsync(account,before,character,next,token);
        foreach(string field in new[]{"Experience","LuckPoints"})
        {
            string path="$.Progression."+field;
            await MySqlCounterTests.ExecuteAsync(database.Factory,
                $"UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'{path}',17)",token);
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var rejected=await Prepare();});
            await MySqlCounterTests.ExecuteAsync(database.Factory,
                $"UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'{path}',0)",token);
        }
        var commands=new ConcurrentQueue<string>();bool measuring=false;
        using var listener=new ActivityListener
        {
            ShouldListenTo=s=>s.Name=="MySqlConnector",
            Sample=(ref ActivityCreationOptions<ActivityContext> _)=>ActivitySamplingResult.AllData,
            ActivityStopped=a=>
            {
                if(measuring&&a.OperationName=="Execute"&&(a.GetTagItem("db.query.text")??a.GetTagItem("db.statement")) is string sql)
                    commands.Enqueue(sql);
            }
        };
        ActivitySource.AddActivityListener(listener);store.BindAssetCarryPolicy(new DeathCarryPolicy());
        measuring=true;
        using(var prepared=await Prepare())
        {
            Check.Equal(character.Gameplay.Progression,prepared.ProposedAccount.Selected!.Gameplay.Progression);
            Check.True(before.Items==prepared.ProposedAssets.Items);
            prepared.Commit();account=prepared.ProposedAccount;before=prepared.ProposedAssets;
        }
        measuring=false;
        foreach(string sql in commands.Where(sql=>sql.TrimStart().StartsWith("SELECT",StringComparison.OrdinalIgnoreCase)))
        {
            Check.True(!sql.Contains("FROM local_item_assets",StringComparison.OrdinalIgnoreCase)
                &&!sql.Contains("FROM local_weapon_assets",StringComparison.OrdinalIgnoreCase)
                &&!sql.Contains("stats_json",StringComparison.OrdinalIgnoreCase)
                &&!sql.Contains("ORDER BY storage_slot",StringComparison.OrdinalIgnoreCase),"Death fetched unrelated bag/stat/roster facts.");
        }
        var cold=new MySqlStateStore(lease);var restored=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        Check.True(LocalAssetsRules.SameAccountFacts(account,restored));
        Check.True(LocalItemRules.SameAssets(before,await cold.ReadAssetsAsync(restored,token)));
        await MySqlCounterTests.ExecuteAsync(database.Factory,"""
            CREATE TRIGGER corrupt_death_profile BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            SET NEW.gameplay_json=JSON_SET(CONVERT(NEW.gameplay_json USING utf8mb4),'$.Progression.LuckPoints',99)
            """,token);
        source=account.Selected!;character=source with {Gameplay=source.Gameplay with {Progression=source.Gameplay.Progression with
            {Experience=source.Gameplay.Progression.Experience+1}}};
        next=LocalAssetMutations.PlanChange(account,before,[],[],new(),new("dungeon-death:readback","input",deathResult),character);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var rejected=await Prepare();});
        await MySqlCounterTests.ExecuteAsync(database.Factory,"DROP TRIGGER corrupt_death_profile",token);
        Check.True(LocalItemRules.SameAssets(before,await cold.ReadAssetsAsync(account,token)));
    }
}
