using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class ExpertJobTutorialQuestTests
{
    private sealed class Resources:IDisposable
    {
        internal readonly PvfResourceProvider Provider;
        internal readonly LocalQuestCatalog Quests;
        internal readonly LocalExpertJobCatalog Expert;
        internal readonly LocalPvfItemTemplates Items;
        public Resources(bool teaching=false)
        {
            string folder=Path.Combine(Program.Root,"Data/Pvf");
            Provider=new(Path.Combine(folder,"Script.pvf"),Path.Combine(folder,"Client100Profile.json"));
            Expert=new(Provider);Expert.PrepareTemplates();
            Quests=new(Provider,expertJobs:Expert);Quests.Prepare(Rows.Select(r=>r.Id).Concat(ExpertJobQuestTests.Ids).Concat(teaching?TeachingRows.Select(r=>r.Id):[]));
            Items=new(Provider);Items.RegisterGiftTemplates(Expert.PreparedTemplates);
            var itemIds=Quests.All.SelectMany(q=>q.Rewards.Concat(q.Materials)).Select(q=>q.Template).Distinct().ToArray();
            Items.Prepare(itemIds);
            if(teaching)
            {
                Items.Prepare(LocalSharedMaterialRules.Templates);
                foreach(uint id in LocalSharedMaterialRules.Templates)Check.True(Items.Get(id) is not null,"Missing actual shared disassembly product "+id);
            }
            foreach(uint id in itemIds)
                Check.True(Items.Get(id) is not null,"Missing actual tutorial input/reward "+id);
        }
        public void Dispose()=>Provider.Dispose();
    }
    private static LocalQuestsExecutor Executor(QuestCinematicTests.Fixture f,Resources r)=>new(f.AssetsStore,r.Quests,
        new LocalGameplayRulesTests.ProgressionCatalog(),r.Items.Get,new FoundationExecutor());
    private static async Task<LocalGameplayOutcome> Apply(QuestCinematicTests.Fixture f,Resources r,SessionCommand command,LocalGameplayStatus expected)
    {
        var effect=await Executor(f,r).ExecuteAsync(command,f.Context(),default);using var write=effect.Prepared;
        var published=write?.Commit()??write?.Success??effect;var outcome=(LocalGameplayOutcome)published.Outcome!;
        Check.True(outcome.Result==expected,$"{command}: expected {expected}, got {outcome.Result}: {outcome.Reason}");
        if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;f.Replay=outcome.QuestReplay??f.Replay;}
        return outcome;
    }
    private static async Task Reject(QuestCinematicTests.Fixture f,Resources r,SessionCommand command,LocalGameplayStatus expected=LocalGameplayStatus.Rejected)
    {
        string before=await f.ReadFactsAsync();var assets=f.Assets;
        var effect=await Executor(f,r).ExecuteAsync(command,f.Context(),default);using var write=effect.Prepared;
        Check.True(write is null);var outcome=(LocalGameplayOutcome)effect.Outcome!;Check.Equal(expected,outcome.Result);
        Check.True(outcome.StateChanges.IsEmpty);Check.Equal(before,await f.ReadFactsAsync());
        Check.True(LocalItemRules.SameAssets(assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
    }
    private static async Task Grant(QuestCinematicTests.Fixture f,Resources r,uint id,uint count,long gold=0)
    {
        var next=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(r.Items.Get(id)!,count,DateTimeOffset.UtcNow)],new(Gold:gold));
        using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    private static ulong Held(LocalAssetsSnapshot assets,uint id)=>LocalItemRules.All(assets).Where(i=>i.Location==0&&i.Template.TemplateId==id).Aggregate(0UL,(n,i)=>n+i.Count);
    private static async Task Enroll(QuestCinematicTests.Fixture f,Resources r,byte job)
    {
        ushort id=ExpertJobQuestTests.Ids[job-1];
        await Apply(f,r,new LocalQuestAcceptCommand(id),LocalGameplayStatus.Accepted);
        await Apply(f,r,new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);
        Check.Equal(job,f.Account.Selected!.Gameplay.ExpertJob!.Job);
    }
    private static async Task SevenMySql()
    {
        using var r=new Resources();
        foreach(byte job in new byte[]{1,2,3,4})
        {
            await using var f=await QuestCinematicTests.Fixture.CreateMySql(catalog:r.Quests);
            await f.Save(f.Account.Selected! with {Level=100});await Grant(f,r,3037,200,50000);
            await Enroll(f,r,job);var first=Rows.First(row=>row.Job==job);
            Check.Bytes(LocalQuestsPackets.Available(100,[first.Id]),LocalQuestsModule.ProjectionPackets(f.Account.Selected!,f.Assets,r.Quests).Single(p=>p.Opcode==21).Body);
            await Reject(f,r,new LocalQuestAcceptCommand(Rows.First(row=>row.Job!=job).Id));
            bool inject=true;
            foreach(var row in Rows.Where(row=>row.Job==job))
            {
                await Apply(f,r,new LocalQuestAcceptCommand(row.Id),LocalGameplayStatus.Accepted);
                Check.Equal(r.Quests.Get(row.Id)!.Hash,f.Account.Selected!.Gameplay.Quests.Active[row.Id].ObjectiveHash);
                await Reject(f,r,new LocalQuestCompleteCommand(row.Id));
                await Reject(f,r,new LocalQuestTriggerCommand(row.Id,0,1));
                if(row.Seeking)await Grant(f,r,(uint)row.Data[0],(uint)row.Data[1]);
                await Apply(f,r,new LocalQuestTriggerCommand(row.Id,0,0),LocalGameplayStatus.Progressed);
                await f.Reconnect(Guid.NewGuid()); // Existing active hash, NPC confirmation and profession survive a new owner.
                var before=f.Assets;var profile=f.Account.Selected!.Gameplay;
                if(inject)
                {
                    await f.ExecuteMySqlAsync("CREATE TRIGGER tutorial_claim_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='tutorial claim failure'");
                    try{await Reject(f,r,new LocalQuestCompleteCommand(row.Id),LocalGameplayStatus.PersistenceFailure);}
                    finally{await f.ExecuteMySqlAsync("DROP TRIGGER tutorial_claim_failure");}
                    inject=false;
                }
                await Apply(f,r,new LocalQuestCompleteCommand(row.Id),LocalGameplayStatus.Completed);
                Check.True(LocalExpertJobRules.Same(profile.ExpertJob,f.Account.Selected!.Gameplay.ExpertJob));
                Check.Equal(profile.Progression.Experience,f.Account.Selected.Gameplay.Progression.Experience);Check.Equal(before.Gold,f.Assets.Gold);
                foreach(uint id in row.Rewards.Chunk(2).Select(p=>(uint)p[0]).Concat(row.Seeking?new[]{(uint)row.Data[0]}:[]).Distinct())
                {
                    ulong reward=(ulong)row.Rewards.Chunk(2).Where(p=>p[0]==id).Sum(p=>p[1]);
                    ulong debit=row.Seeking&&row.Data[0]==id?(ulong)row.Data[1]:0;
                    Check.Equal(Held(before,id)-debit+reward,Held(f.Assets,id));
                }
                Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[row.Id]);Check.True(!f.Account.Selected.Gameplay.Quests.Active.ContainsKey(row.Id));
                var receipt=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts["quest:"+row.Id].Result)!;
                Check.Equal(0u,receipt.ExperienceAward);Check.Equal(0u,receipt.GoldAward);Check.True(receipt.ExpertJob is null);
                string paid=await f.ReadFactsAsync();var paidAssets=f.Assets;
                await Apply(f,r,new LocalQuestCompleteCommand(row.Id),LocalGameplayStatus.Completed);
                Check.Equal(paid,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(paidAssets,f.Assets));
            }
            await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();
            var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            Check.True(Rows.Where(row=>row.Job==job).All(row=>saved.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault(row.Id)==1));
            var oldReceipts=f.Assets.Receipts;var priorIds=LocalItemRules.All(f.Assets).Select(i=>i.InstanceId).ToHashSet();
            var giveUp=LocalExpertJobOperations.Plan(f.Account,f.Assets,new(90,LocalExpertJobOperation.GiveUp),r.Expert,r.Items,
                new EquipmentCraftTests.Catalog(),new ExpertJobOperationTests.Commerce(),17,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            using(var write=await f.AssetsStore.PrepareExpertJobAsync(f.Account,f.Assets,giveUp,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            Check.True(f.Account.Selected!.Gameplay.ExpertJob is null);Check.Equal(1u,f.Account.Selected.Gameplay.ExpertJobGiveUpCount);
            Check.True(Rows.All(row=>f.Account.Selected.Gameplay.Quests.Cleared.GetValueOrDefault(row.Id)==0));
            foreach(var receipt in oldReceipts)Check.True(LocalItemRules.SameReceipt(receipt.Value,f.Assets.Receipts[receipt.Key]));
            await Reject(f,r,new LocalQuestAcceptCommand(first.Id));await f.Reconnect(Guid.NewGuid());
            await Enroll(f,r,job);
            await Apply(f,r,new LocalQuestAcceptCommand(first.Id),LocalGameplayStatus.Accepted);
            await Apply(f,r,new LocalQuestTriggerCommand(first.Id,0,0),LocalGameplayStatus.Progressed);
            await Apply(f,r,new LocalQuestCompleteCommand(first.Id),LocalGameplayStatus.Completed);
            Check.True(f.Assets.Receipts.ContainsKey($"quest:{first.Id}:expert:1"));
            Check.True(LocalItemRules.All(f.Assets).Any(i=>i.Template.TemplateId==first.Rewards[0]&&!priorIds.Contains(i.InstanceId)));
            await f.Reconnect(Guid.NewGuid());await Apply(f,r,new LocalQuestCompleteCommand(first.Id),LocalGameplayStatus.Completed);
        }
    }
}
