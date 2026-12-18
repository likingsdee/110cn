using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    // Synthetic ordinary cores. Production recipes/prices are not implied by these vectors.
    private static string AwakeningMaterial(uint id)=>"[minimum level]\n1\n[usable job]\n`[all]`\n[attach type]\n`[free]`\n"
        +"[stackable type]\n`[material]` 1\n[item group name]\n`"+(id==3150?"mineral stuff":"stuff etc")+"`\n";
    private static IEnumerable<(string,Func<Task>)> QuestMaterialCases()
    {
        yield return("Quest hand-in materials pinned steel and hardener ordinary cores reject mismatched and unknown templates",QuestMaterialShapes);
    }
    private static IEnumerable<(string,Func<Task>)> QuestMaterialMySqlCases()
    {
        yield return("Quest timed rewards freeze complete expiry and sealed cores with SQL rollback and reconnect replay",TimedQuestRewards);
        yield return("Queen Maya parent3249 projects ready and jointly claims letter with SQL rollback and reconnect replay",()=>QueenHandIn(false));
        yield return("Queen Maya parent3249 also accepts an already claimed terminal without charging the letter again",()=>QueenHandIn(true));
        yield return("Snow parent3286 projects ready from saved Orca dialogue and jointly claims with SQL rollback and replay",()=>SnowParent(false));
        yield return("Snow parent3286 accepts an already claimed dialogue terminal without duplicate rewards",()=>SnowParent(true));
        yield return("Slough parent3698 projects ready from NPC arrival and validates the frozen chain",()=>SloughParent(false));
        yield return("Slough parent3699 projects ready from the frozen chain and grants the parent reward",()=>SloughParent04());
        yield return("Slough parent3729 hands in the four crystal stacks and completes the research chain",()=>SloughParent05());
        yield return("Slough parent3736 turns in the research magic stone and completes the transfer chain",()=>SloughParent06());
        yield return("Silent City parent3830 projects ready from NPC arrival and jointly claims the chain",SilentCityParent);
        yield return("Energy Furnace parent3851 joins a dungeon clear child with the town MeetNpc hand-in",EnergyFurnaceParent);
        yield return("Quest hand-in materials acquisition multistack payment SQL rollback and reconnect replay preserve complete assets",QuestMaterialTransaction);
    }
    public static IEnumerable<(string,Func<Task>)> QuestMaterialFullCases()
    {
        yield return("Wisdom product quest8722 actual PVF thirty-day box claim preserves expiry rollback and reconnect replay",WisdomProductQuest);
        yield return("Queen Maya and Snow actual PVF parent3249 and3286 match their supported town chains",QueenHandInResources);
        yield return("Quest hand-in materials actual PVF awakening dependencies preheat steel and hardener without enabling production",QuestMaterialResources);
    }
    private static Task QuestMaterialShapes()
    {
        foreach(uint id in new uint[]{3150,3155})
        {
            string text=AwakeningMaterial(id);var template=LocalPvfItemTemplates.Parse(id,false,text,new('A',64));
            Check.Equal(LocalItemKind.Stackable,template.Kind);Check.Equal((ushort)121,template.FirstBagSlot);
            Check.Equal((ushort)176,template.LastBagSlot);Check.Equal(uint.MaxValue,template.StackLimit);
            Check.True(!LocalSharedMaterialRules.TrySlot(id,out _));
            foreach(string invalid in new[]{text.Replace("[material]` 1","[material]` 0"),text.Replace("[material]` 1","[quest]` 1"),
                text.Replace("[free]","[account]"),text.Replace("[all]","[swordman]"),text.Replace("[minimum level]\n1","[minimum level]\n2"),
                text.Replace("[minimum level]\n1\n",""),text.Replace("[usable job]\n`[all]`\n",""),
                text.Replace(id==3150?"mineral stuff":"stuff etc","cube stuff"),text+"[expiration date]\n`2030-01-01 06:00:00`\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,false,invalid,new('A',64)));
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,true,text,new('A',64)));
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(9999,false,text,new('A',64)));
        }
        return Task.CompletedTask;
    }
    private static Task QuestMaterialResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();var items=new LocalPvfItemTemplates(resources);
        var dependencies=quests.MaterialTemplateIds;
        Check.True(dependencies.Contains(3150)&&dependencies.Contains(3155));
        Check.True(!quests.RewardTemplateIds.Contains(3150)&&!quests.RewardTemplateIds.Contains(3155),"These inputs must not depend on a reward edge to preheat");
        items.Prepare(dependencies);
        var commerce=new LocalCommerceCatalog(resources);
        foreach(uint id in dependencies.Where(id=>items.Get(id) is not null))commerce.PreheatItem(id);
        foreach(uint id in new uint[]{3150,3155})
        {
            var item=items.Get(id)??throw new InvalidDataException($"Awakening input {id} was not preheated");
            Check.Equal((ushort)121,item.FirstBagSlot);Check.Equal((ushort)176,item.LastBagSlot);
            Check.Equal(LocalItemKind.Stackable,item.Kind);Check.Equal((byte)1,item.MinimumLevel);
            Check.Equal(ushort.MaxValue,item.UsableJobs);Check.True(item.ResourceExpiration is null);
        }
        var joint=quests.All.Where(q=>q.UnsupportedReason is null&&q.Materials.Any(m=>m.Template==3150)&&q.Materials.Any(m=>m.Template==3155)).ToArray();
        Check.Equal(60,joint.Length);Check.True(joint.Any(q=>q.Id==156));Check.True(joint.All(q=>q.MinimumLevel==50));
        return Task.CompletedTask;
    }
    private static async Task QuestMaterialTransaction()
    {
        await using var seeded=await Seed("MAT",true);var store=seeded.Store;var account=seeded.Account;
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var steel=LocalPvfItemTemplates.Parse(3150,false,AwakeningMaterial(3150),new('A',64)) with {StackLimit=2};
        var hardener=LocalPvfItemTemplates.Parse(3155,false,AwakeningMaterial(3155),new('B',64)) with {StackLimit=2};
        var q=LocalQuestCatalog.Parse(100,MeetNpc.Replace("meet npc","seeking").Replace("100\n[/int data]","3150 3 3155 1\n[/int data]"));
        var catalog=new QuestCatalog(q){Award=0};var assets=await store.ReadAssetsAsync(account,default);
        var grant=LocalAssetsRules.PlanChange(account,assets,[],[new(steel,5,new(0,0)),new(hardener,2,new(0,0))],new());
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,grant,default)){write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        Check.Equal(3,assets.Items.Count(i=>i.Template.TemplateId==3150));
        var original=assets.Items.ToDictionary(i=>i.InstanceId);
        var executor=new LocalQuestsExecutor(store,catalog,new ProgressionCatalog(),id=>id==3150?steel:id==3155?hardener:null,new FoundationExecutor());
        var accepted=Commit(await executor.ExecuteAsync(new LocalQuestAcceptCommand(100),Context(account,assets),default));account=accepted.Account;assets=accepted.Assets!;
        Check.Equal(0U,LocalQuestsRules.Remaining(account.Selected!,assets,q,catalog));
        var debits=LocalQuestsRules.Materials(assets,q);Check.Equal(3,debits.Length);
        void Sql(string text){using var db=seeded.Open();using var command=db.CreateCommand();command.CommandText=text;command.ExecuteNonQuery();}
        Sql("CREATE TRIGGER material_failure BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF NOT (NEW.receipts_json <=> _binary '{}') THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic material failure'; END IF; END;");
        var rejected=await executor.ExecuteAsync(new LocalQuestCompleteCommand(100),Context(account,assets),default);
        Check.True(rejected.Prepared is null);Check.Equal(LocalGameplayStatus.PersistenceFailure,((LocalGameplayOutcome)rejected.Outcome!).Result);
        Check.True(LocalItemRules.SameAssets(assets,await store.ReadAssetsAsync(account,default)));
        Check.True((await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.Gameplay.Quests.Active.ContainsKey(100));
        Sql("DROP TRIGGER material_failure");
        var completed=Commit(await executor.ExecuteAsync(new LocalQuestCompleteCommand(100),Context(account,assets),default));
        Check.Equal(LocalGameplayStatus.Completed,completed.Result);account=completed.Account;assets=completed.Assets!;
        Check.Equal(2U,assets.Items.Where(i=>i.Template.TemplateId==3150).Aggregate(0U,(sum,i)=>sum+i.Count));
        Check.Equal(1U,assets.Items.Single(i=>i.Template.TemplateId==3155).Count);
        Check.True(assets.Items.All(i=>original.TryGetValue(i.InstanceId,out var prior)&&i.Template==prior.Template&&i.Attributes==prior.Attributes&&i.Location==prior.Location&&i.Slot==prior.Slot));
        Check.Equal((byte)1,account.Selected!.Gameplay.Quests.Cleared[100]);Check.True(assets.Receipts.ContainsKey("quest:100"));
        // A fresh store and owner read only committed instances and the permanent claim receipt.
        var reopened=await seeded.ReopenAsync();await reopened.InitializeLocalEntryAsync(default);
        using(var login=await reopened.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await reopened.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default)){select.Commit();account=select.Proposed;}
        var restored=await reopened.ReadAssetsAsync(account,default);Check.True(LocalItemRules.SameAssets(assets,restored));
        var retry=new LocalQuestsExecutor(reopened,catalog,new ProgressionCatalog(),id=>id==3150?steel:id==3155?hardener:null,new FoundationExecutor());
        var replay=await retry.ExecuteAsync(new LocalQuestCompleteCommand(100),Context(account,restored),default);
        Check.True(replay.Prepared is null);Check.Equal(LocalGameplayStatus.Completed,((LocalGameplayOutcome)replay.Outcome!).Result);
        Check.True(LocalItemRules.SameAssets(restored,await reopened.ReadAssetsAsync(account,default)));
    }
}
