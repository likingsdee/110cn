using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class ExpertJobTutorialQuestTests
{
    private static async Task PrepareTeaching(QuestCinematicTests.Fixture f,Resources r,byte job)
    {
        await f.Save(f.Account.Selected! with {Level=100});await Grant(f,r,3037,200,50000);await Enroll(f,r,job);
        foreach(var row in Rows.Where(row=>row.Job==job))
        {
            await Apply(f,r,new LocalQuestAcceptCommand(row.Id),LocalGameplayStatus.Accepted);
            if(row.Seeking)await Grant(f,r,(uint)row.Data[0],(uint)row.Data[1]);
            await Apply(f,r,new LocalQuestTriggerCommand(row.Id,0,0),LocalGameplayStatus.Progressed);
            await Apply(f,r,new LocalQuestCompleteCommand(row.Id),LocalGameplayStatus.Completed);
        }
        await Apply(f,r,new LocalQuestAcceptCommand(TeachingRows.Single(row=>row.Job==job).Id),LocalGameplayStatus.Accepted);
    }
    private static async Task<LocalExpertJobCommand> TeachingRequest(QuestCinematicTests.Fixture f,Resources r,byte job,ushort sequence)
    {
        uint recipe=job switch {1=>10015129,2=>2600149,4=>2600083,_=>0};
        if(job is 1 or 3)await Grant(f,r,18400,1);
        if(recipe!=0)
            foreach(var material in r.Expert.FindRecipe(recipe)!.Materials)await Grant(f,r,material.ItemId,material.Count);
        if(job==1)await Grant(f,r,3619,1);
        var shoe=LocalItemRules.All(f.Assets).FirstOrDefault(item=>item.Location==0&&item.Template.TemplateId==18400);
        return job switch
        {
            1=>new(sequence,LocalExpertJobOperation.Enchant,recipe,SourceSlot:(short)LocalItemRules.All(f.Assets).First(item=>item.Location==0&&item.Template.TemplateId==3619).Slot,
                TargetSlot:shoe!.Slot,Owner:f.Account.Selected!.Id),
            3=>new(sequence,LocalExpertJobOperation.Disassemble,Owner:f.Account.Selected!.Id){SourceSlots=[shoe!.Slot]},
            _=>new(sequence,LocalExpertJobOperation.Craft,recipe)
        };
    }
    private static async Task<LocalExpertJobPlan> SuccessfulTeaching(QuestCinematicTests.Fixture f,Resources r,byte job,ushort sequence,
        LocalEquipmentCraftCatalog equipment,LocalCommerceCatalog commerce,bool rollback=false)
    {
        var request=await TeachingRequest(f,r,job,sequence);
        var plan=Enumerable.Range(0,1000).Select(seed=>LocalExpertJobOperations.Plan(f.Account,f.Assets,request,r.Expert,r.Items,equipment,commerce,seed,ExpertJobOperationTests.Now))
            .First(p=>p.Result.Successes>0);
        Check.True(plan.Result.Tutorial is not null);LocalExpertJobOperations.ValidatePlan(f.Account,f.Assets,plan);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var denied=await f.AssetsStore.PrepareExpertJobAsync(f.Account,f.Assets,
            plan with {Result=plan.Result with {Tutorial=plan.Result.Tutorial! with {GiveUpCount=9}}},default);});
        if(rollback)
        {
            string before=await f.ReadFactsAsync();var assets=f.Assets;
            await f.ExecuteMySqlAsync("CREATE TRIGGER tutorial_action_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='tutorial action failure'");
            try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var denied=await f.AssetsStore.PrepareExpertJobAsync(f.Account,f.Assets,plan,default);});}
            finally{await f.ExecuteMySqlAsync("DROP TRIGGER tutorial_action_failure");}
            Check.Equal(before,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        }
        using(var write=await f.AssetsStore.PrepareExpertJobAsync(f.Account,f.Assets,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var q=r.Quests.Get(TeachingRows.Single(row=>row.Job==job).Id)!;
        Check.Equal(0u,f.Account.Selected!.Gameplay.Quests.Active[q.Id].Remaining[0]);
        LocalExpertJobTutorialRules.RequireCompleted(f.Account.Selected!,f.Assets,q);
        return plan;
    }
    private static async Task TeachingMySql()
    {
        using var r=new Resources(teaching:true);var commerce=new LocalCommerceCatalog(r.Provider);commerce.Prepare();commerce.PreheatItems([18400]);
        r.Expert.PrepareDisassembly([18400]);var equipment=new LocalEquipmentCraftCatalog(r.Provider,commerce);
        equipment.Prepare([18400,3619,r.Expert.FindCard(3619)!.BeadId]);
        foreach(var row in TeachingRows)
        {
            await using var f=await QuestCinematicTests.Fixture.CreateMySql(catalog:r.Quests);await PrepareTeaching(f,r,row.Job);
            var q=r.Quests.Get(row.Id)!;Check.Equal(q.Hash,r.Expert.FindTutorial(row.Id)!.Hash);
            string original=f.Account.Selected!.Gameplay.Quests.Active[row.Id].Receipts.Single();
            await Reject(f,r,new LocalQuestTriggerCommand(row.Id,0,0));await Reject(f,r,new LocalQuestCompleteCommand(row.Id));
            var first=await SuccessfulTeaching(f,r,row.Job,301,equipment,commerce,rollback:true);
            var accepted=f.Account.Selected!.Gameplay.Quests.Active[row.Id];
            string sourceKey=accepted.Receipts.Single(key=>key.StartsWith("expert-tutorial:",StringComparison.Ordinal))["expert-tutorial:".Length..];
            var source=f.Assets.Receipts[sourceKey];
            // Malformed old input must be a clean refusal, never an owner crash.
            foreach(string input in new[]{"{}","{\"Request\":null}"})
                Check.Throws<InvalidDataException>(()=>LocalExpertJobTutorialRules.RequireCompleted(f.Account.Selected!,f.Assets with
                    {Receipts=f.Assets.Receipts.SetItem(sourceKey,source with {Input=input})},q));
            await f.Reconnect(Guid.NewGuid());LocalExpertJobTutorialRules.RequireCompleted(f.Account.Selected!,f.Assets,q);
            await Apply(f,r,new LocalQuestTriggerCommand(row.Id,0,0),LocalGameplayStatus.Progressed);
            // Abandon/reaccept cannot spend an action from its previous acceptance.
            await Apply(f,r,new LocalQuestAbandonCommand(row.Id),LocalGameplayStatus.Abandoned);
            await Apply(f,r,new LocalQuestAcceptCommand(row.Id),LocalGameplayStatus.Accepted);
            Check.True(!f.Account.Selected!.Gameplay.Quests.Active[row.Id].Receipts.Contains(original));
            await Reject(f,r,new LocalQuestCompleteCommand(row.Id));await SuccessfulTeaching(f,r,row.Job,302,equipment,commerce);
            // Simulate an old already-active zero count without the new private action receipts.
            var legacy=f.Account.Selected!;var active=legacy.Gameplay.Quests.Active[row.Id] with {Remaining=[row.Job is 1 or 3?1u:0u],Receipts=ImmutableHashSet<string>.Empty};
            await f.Save(legacy with {Gameplay=legacy.Gameplay with {Quests=legacy.Gameplay.Quests with {Active=legacy.Gameplay.Quests.Active.SetItem(row.Id,active)}}});
            await f.Reconnect(Guid.NewGuid());Check.Equal(q.Hash,f.Account.Selected!.Gameplay.Quests.Active[row.Id].ObjectiveHash);
            await Reject(f,r,new LocalQuestCompleteCommand(row.Id));await SuccessfulTeaching(f,r,row.Job,303,equipment,commerce);
            await f.Reconnect(Guid.NewGuid());var before=f.Assets;await Apply(f,r,new LocalQuestCompleteCommand(row.Id),LocalGameplayStatus.Completed);
            Check.Equal(before.Gold+922,f.Assets.Gold);Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[row.Id]);
            var paid=f.Assets.Receipts["quest:"+row.Id];var reward=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(paid.Result)!;
            Check.Equal(0u,reward.ExperienceAward);Check.Equal(922u,reward.GoldAward);Check.True(reward.Rewards.IsEmpty);
            await f.Reconnect(Guid.NewGuid());string facts=await f.ReadFactsAsync();await Apply(f,r,new LocalQuestCompleteCommand(row.Id),LocalGameplayStatus.Completed);
            Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameReceipt(paid,f.Assets.Receipts[paid.Key]));
            var giveUp=LocalExpertJobOperations.Plan(f.Account,f.Assets,new(400,LocalExpertJobOperation.GiveUp),r.Expert,r.Items,equipment,new ExpertJobOperationTests.Commerce(),17,ExpertJobOperationTests.Now);
            using(var write=await f.AssetsStore.PrepareExpertJobAsync(f.Account,f.Assets,giveUp,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            Check.True(LocalItemRules.SameReceipt(paid,f.Assets.Receipts[paid.Key]));await f.Reconnect(Guid.NewGuid());
            // Re-enter through actual enrollment + the seven ordinary tutorial steps.
            await Enroll(f,r,row.Job);
            foreach(var prior in Rows.Where(x=>x.Job==row.Job))
            {
                await Apply(f,r,new LocalQuestAcceptCommand(prior.Id),LocalGameplayStatus.Accepted);
                if(prior.Seeking)await Grant(f,r,(uint)prior.Data[0],(uint)prior.Data[1]);
                await Apply(f,r,new LocalQuestTriggerCommand(prior.Id,0,0),LocalGameplayStatus.Progressed);
                await Apply(f,r,new LocalQuestCompleteCommand(prior.Id),LocalGameplayStatus.Completed);
            }
            await Apply(f,r,new LocalQuestAcceptCommand(row.Id),LocalGameplayStatus.Accepted);await Reject(f,r,new LocalQuestCompleteCommand(row.Id));
            Check.True(LocalItemRules.SameReceipt(paid,f.Assets.Receipts[paid.Key]));
            await SuccessfulTeaching(f,r,row.Job,401,equipment,commerce);await Apply(f,r,new LocalQuestCompleteCommand(row.Id),LocalGameplayStatus.Completed);
            Check.True(f.Assets.Receipts.ContainsKey($"quest:{row.Id}:expert:1"));
        }
    }
}
