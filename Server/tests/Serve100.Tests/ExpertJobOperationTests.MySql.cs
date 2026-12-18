using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class ExpertJobOperationTests
{
    private static async Task Storage()
    {
        await using var db=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(db);
        var store=new MySqlStateStore(lease);var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        var seed=Fixture();var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=seed.Account.Selected!.Gameplay};
        using(var create=await store.PrepareCreateAsync(account,"ExpertOps",template,1,default)){create.Commit();account=create.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);var templates=new Templates();
        var grant=LocalAssetsRules.PlanGrant(account,before,LocalGiftBoxRules.Grant(templates.Get(Material)!,10,DateTimeOffset.FromUnixTimeSeconds(Now)));
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Level=100},grant,default))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        var catalog=new Catalog();var plan=Plan(account,before,catalog);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var denied=await store.PrepareGameplayChangeAsync(account,before,plan.Character,plan.Assets,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var denied=await store.PrepareExpertJobAsync(account,before,plan with {Result=plan.Result with {Successes=9}},default);});
        using(await store.PrepareExpertJobAsync(account,before,plan,default)){}
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        await using var connection=await db.Factory.OpenAsync(default);using var sql=connection.CreateCommand();
        sql.CommandText="CREATE TRIGGER fail_expert_craft BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic craft rollback'";
        await sql.ExecuteNonQueryAsync();
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var denied=await store.PrepareExpertJobAsync(account,before,plan,default);});}
        finally{sql.CommandText="DROP TRIGGER fail_expert_craft";await sql.ExecuteNonQueryAsync();}
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        var executor=new LocalExpertJobExecutor(store,catalog,templates,Equipment,new Commerce(),new FoundationExecutor(),()=>DateTimeOffset.FromUnixTimeSeconds(Now));
        CommandContext Context(LocalExpertJobReplay? replay=null)=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),before)
            .SetItems(replay is null?[]:new[]{KeyValuePair.Create<Type,IModuleState>(typeof(LocalExpertJobReplay),replay)})));
        var request=new LocalExpertJobCommand(99,LocalExpertJobOperation.Craft,Book);
        var effect=await executor.ExecuteAsync(request,Context(),default);LocalExpertJobReplay published;
        using(var prepared=effect.Prepared!)
        {
            Check.True(prepared is not null);Check.True(prepared!.Commit() is null);
            var outcome=(LocalExpertJobOutcome)prepared.Success.Outcome!;Check.Equal("Completed",outcome.Status);
            account=outcome.Account;before=outcome.Assets!;published=outcome.Replay!;
        }
        var replayEffect=await executor.ExecuteAsync(request,Context(published),default);
        Check.True(replayEffect.Prepared is null);Check.Equal("Completed",((LocalExpertJobOutcome)replayEffect.Outcome!).Status);
        Check.Equal(8u,before.Items.Single(item=>item.Template.TemplateId==Material).Count);
        Check.Equal(1u,before.Items.Single(item=>item.Template.TemplateId==Product).Count);
        Check.Equal(20u,account.Selected!.Gameplay.ExpertJob!.Experience);
        var old=account;var stalePlan=Plan(old,before,catalog);await store.ReleaseOwnerAsync(account.OwnerGuid,default);
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        await db.Factory.ClearPoolAsync();var cold=new MySqlStateStore(lease);var restored=await cold.ReadAssetsAsync(account,default);
        Check.Equal(8u,restored.Items.Single(item=>item.Template.TemplateId==Material).Count);
        Check.Equal(20u,account.Selected!.Gameplay.ExpertJob!.Experience);
        Check.Equal(before.Receipts.Count,restored.Receipts.Count);
        foreach(var pair in before.Receipts)Check.True(LocalItemRules.SameReceipt(pair.Value,restored.Receipts[pair.Key]));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var denied=await store.PrepareExpertJobAsync(old,before,stalePlan,default);});
    }
}
