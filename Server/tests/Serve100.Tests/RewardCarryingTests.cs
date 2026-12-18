using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class RewardCarryingTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Quest growth and reward use the final carry limit in one MySQL commit and cold read",()=>Completion(15,true));
        yield return("Quest reward above the final growth carry limit retains its original claim and assets",()=>Completion(16,false));
    }
    private sealed class Policy : ILocalAssetCarryPolicy
    {
        public long GoldCarryLimit(byte level)=>level==1?10:15;
        public long ItemWeight(uint templateId)=>1;
    }
    private sealed class Progression : ILocalProgressionCatalog
    {
        public long ThresholdForNext(byte level)=>level*100;
        public ushort SkillPointsAtLevel(byte level)=>0;
        public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved)
            =>new(saved.Values.SetItem("inventory_limit",15));
    }
    private static CommandContext Context(LocalAccountSnapshot account,LocalAssetsSnapshot assets)
        =>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets)));
    private static LocalGameplayOutcome Commit(CommandEffect effect)
    {
        using var prepared=effect.Prepared;
        Check.True(prepared is not null,((LocalGameplayOutcome?)effect.Outcome)?.Reason??"Missing quest preparation");
        Check.True(prepared!.Commit() is null);
        return(LocalGameplayOutcome)prepared.Success.Outcome!;
    }
    private static MySqlStateStore Store(MySqlWriteLease lease,Policy policy)
    {
        var store=new MySqlStateStore(lease);
        store.BindAssetCarryPolicy(policy);
        return store;
    }
    private static async Task Completion(uint count,bool allowed)
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var policy=new Policy();var store=Store(lease,policy);await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default))
        {write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        template=template with {Stats=new(template.Stats.Values.SetItem("inventory_limit",10)),Gameplay=LocalGameplayProfile.Empty with
            {Initialized=true,Progression=new(0,0,0,0,156,156,0,100,100)}};
        using(var write=await store.PrepareCreateAsync(account,"RewardCarry",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        Check.Equal((ushort)0,assets.BagExpansion);Check.Equal(10L,assets.CarryLimits!.MaximumWeight);
        var item=new LocalItemTemplate(123,LocalItemKind.Stackable,65,120,ushort.MaxValue,999,0,1,ushort.MaxValue,new string('A',64));
        var finalCharacter=account.Selected! with {Level=2,Stats=new(account.Selected!.Stats.Values.SetItem("inventory_limit",15))};
        ImmutableArray<LocalAssetGrant> grants=[new(item,count,new(0,0))];
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanChange(account,assets,[],grants,new()));
        if(allowed)
        {
            var plan=LocalAssetsRules.PlanChange(account,assets,[],grants,new(Gold:15),nextCharacter:finalCharacter);
            var direct=LocalAssetMutations.PlanChange(account,assets,[],grants,new(Gold:15),nextCharacter:finalCharacter);
            Check.True(LocalItemRules.SameAssets(plan,direct));Check.Equal(15L,plan.Gold);
            Check.Equal(15L,LocalAssetCarryingRules.Weight(plan));
        }
        else Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanChange(account,assets,[],grants,new(),nextCharacter:finalCharacter));
        var quest=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc+
            "[reward type]\n`[item]`\n[reward int data]\n123 "+count+"\n[/reward int data]\n");
        var executor=new LocalQuestsExecutor(store,new LocalGameplayRulesTests.QuestCatalog(quest){Award=100},new Progression(),
            id=>id==item.TemplateId?item:null,new FoundationExecutor());
        var accepted=Commit(await executor.ExecuteAsync(new LocalQuestAcceptCommand(100),Context(account,assets),default));
        var ready=Commit(await executor.ExecuteAsync(new LocalQuestTriggerCommand(100,0,0),Context(accepted.Account,accepted.Assets!),default));
        account=ready.Account;assets=ready.Assets!;
        var effect=await executor.ExecuteAsync(new LocalQuestCompleteCommand(100),Context(account,assets),default);
        if(allowed)
        {
            var result=Commit(effect);Check.Equal(LocalGameplayStatus.Completed,result.Result);
            Check.Equal((byte)2,result.Account.Selected!.Level);Check.Equal(100U,result.ExperienceAward);
            Check.Equal(count,result.Assets!.Items.Single().Count);Check.Equal(15L,result.Assets.CarryLimits!.MaximumWeight);
            Check.True(ReferenceEquals(policy,result.Assets.CarryLimits.Policy));
            Check.Equal((byte)1,result.Account.Selected.Gameplay.Quests.Cleared[100]);
            var cold=Store(lease,policy);var loaded=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
            var loadedAssets=await cold.ReadAssetsAsync(loaded,default);
            Check.Equal((byte)2,loaded.Selected!.Level);Check.Equal(15L,loaded.Selected.Stats.Get("inventory_limit"));
            Check.Equal(15L,loadedAssets.CarryLimits!.MaximumWeight);Check.Equal(15L,LocalAssetCarryingRules.Weight(loadedAssets));
            Check.True(LocalItemRules.SameAssets(result.Assets,loadedAssets));Check.Equal(result.Assets.Revision,loadedAssets.Revision);
            Check.True(loadedAssets.Receipts.ContainsKey("quest:100"));
        }
        else
        {
            Check.True(effect.Prepared is null);var result=(LocalGameplayOutcome)effect.Outcome!;
            Check.Equal(LocalGameplayStatus.Rejected,result.Result);Check.True(result.Reason!.Contains("weight",StringComparison.OrdinalIgnoreCase));
            var cold=Store(lease,policy);var loaded=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
            var loadedAssets=await cold.ReadAssetsAsync(loaded,default);
            Check.Equal((byte)1,loaded.Selected!.Level);Check.Equal(0U,loaded.Selected.Gameplay.Progression.Experience);
            Check.Equal(account.Selected!.Revision,loaded.Selected.Revision);Check.Equal(10L,loadedAssets.CarryLimits!.MaximumWeight);
            Check.True(loaded.Selected.Gameplay.Quests.Active.ContainsKey(100));Check.True(!loaded.Selected.Gameplay.Quests.Cleared.ContainsKey(100));
            Check.True(LocalItemRules.SameAssets(assets,loadedAssets));Check.Equal(assets.Revision,loadedAssets.Revision);
            Check.True(!loadedAssets.Receipts.ContainsKey("quest:100"));
        }
    }
}
