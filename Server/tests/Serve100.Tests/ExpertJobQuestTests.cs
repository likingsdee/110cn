using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class ExpertJobQuestTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Expert jobs parse the four native enrollment quests without combat advancement",ParseQuests);
        yield return("Expert jobs enrollment qualifications preserve mutually exclusive jobs and old profile defaults",Qualifications);
        yield return("Expert jobs all four enroll atomically with materials receipts rollback and SQLite reconnect",SqliteEnrollment);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Expert jobs restore old skill pages and retain the PVF profession grant through reset and second style",ProfessionSkills);
        yield return("Expert jobs enrollment MySQL rollback receipt replay stale owner and cold reconnect",MySqlEnrollment);
        yield return("Expert jobs legacy profession skill migrates both ordinary pages once on normal MySQL initialization",LegacySkillsMySql);
        yield return("Expert jobs actual PVF four enrollment rewards complete without invented EXP and preserve MySQL rollback",ActualEnrollment);
        yield return("Expert give-up MySQL rolls back and replays then re-enrolls into the same and another profession",GiveUpAndReEnroll);
        yield return("Expert give-up MySQL retires copied duel skill preserves unrelated rows balances locks and native projection",GiveUpDuelMySql);
    }
    internal static readonly ushort[] Ids=[2702,2708,2710,2712];
    internal static string Text(ushort id)
    {
        int job=Array.IndexOf(Ids,id)+1;
        return $"""
            [level]
            20 10000
            [type]
            `[seeking]`
            [job]
            `[all]`
            [sub type]
            -1
            [grade]
            `[common unique]`
            [exception filter]
            `character`
            [job change quest]
            20
            [npc index]
            144
            [complete npc index]
            -1
            [grow type]
            -1
            [collision quest]
            {string.Join(' ',Ids.Where(other=>other!=id))}
            [/collision quest]
            [int data]
            3037 100
            [/int data]
            [reward type]
            `[expert job]`
            [reward int data]
            {job}
            [/reward int data]
            """;
    }
    private static Task ParseQuests()
    {
        foreach(ushort id in Ids)
        {
            var q=LocalQuestCatalog.Parse(id,Text(id));
            Check.True(q.UnsupportedReason is null);Check.Equal(LocalQuestKind.Seeking,q.Kind);
            Check.Equal((byte)(Array.IndexOf(Ids,id)+1),q.ExpertJobAward);Check.Equal(0,q.AdvancementChain);Check.Equal((byte)20,q.MinimumLevel);
            Check.Equal(-1,q.Job);Check.True(q.AwakeningAward is null);
            Check.Equal(new LocalQuestItemRequirement(3037,100),q.Materials.Single());
            Check.True(q.Collisions.SequenceEqual(Ids.Where(other=>other!=id)));
        }
        foreach(string invalid in new[]{Text(2702).Replace("3037 100","3037 99"),Text(2702).Replace("20 10000","19 10000"),
            Text(2708),Text(2702)+"\n[job change quest]\n20"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(2702,invalid));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(2703,Text(2702)));
        return Task.CompletedTask;
    }
    internal sealed class Catalog : ILocalQuestCatalog
    {
        public ImmutableArray<LocalQuestDefinition> All {get;}=Ids.Select(id=>LocalQuestCatalog.Parse(id,Text(id)) with
            {ExpertJobInitialState=Initial(id)}).ToImmutableArray();
        public LocalQuestDefinition? Get(ushort id)=>All.SingleOrDefault(q=>q.Id==id);
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>12;
        public uint GoldReward(LocalQuestDefinition quest,byte level)=>7;
    }
    private static LocalExpertJobState Initial(ushort id)=>new((byte)(Array.IndexOf(Ids,id)+1),1,0,
        id is 2702 or 2710?(ushort)300:(ushort)0,
        id switch {2702=>ImmutableHashSet.Create(10015129u),2708=>ImmutableHashSet.Create(2600149u),2712=>ImmutableHashSet.Create(2600083u),_=>ImmutableHashSet<uint>.Empty});
    private static Task Qualifications()
    {
        var legacy=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(LocalGameplayProfile.Empty))!;
        Check.True(legacy.ExpertJob is null);Check.Equal(0u,legacy.ExpertJobGiveUpCount);
        Check.True(!JsonSerializer.Serialize(legacy).Contains("ExpertJob"));
        var catalog=new Catalog();var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        // Use a real fixture-shaped character without a database for the branch matrix.
        var c=new LocalCharacter(1,0,"Expert",0,20,0,0,template.Stats,0,0,0,0,0,0,new string('A',64));
        c=c with {Gameplay=new([new(17,2,9)],LocalProgressionState.Empty,LocalQuestState.Empty,true)
            {SkillStyles=new(1,new([new(18,3,11)],7,3))}};
        foreach(var q in catalog.All)
        {
            Check.True(LocalQuestsRules.AcceptanceIssue(c,q,catalog) is null);
            Check.True(LocalQuestsRules.AcceptanceIssue(c with {Level=19},q,catalog) is not null);
            Check.True(LocalQuestsRules.AcceptanceIssue(c with {Gameplay=c.Gameplay with {ExpertJob=Initial(q.Id)}},q,catalog) is not null);
            var accepted=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
                {Active=c.Gameplay.Quests.Active.Add(q.Id,new(q.Hash,[1],ImmutableHashSet<string>.Empty))}}};
            foreach(var other in catalog.All.Where(other=>other.Id!=q.Id))
                Check.True(LocalQuestsRules.AcceptanceIssue(accepted,other,catalog) is not null);
            var changed=LocalQuestsRules.MarkCompleted(accepted,q);
            Check.Equal(c.Job,changed.Job);Check.Equal(c.Gameplay.Progression.GrowType,changed.Gameplay.Progression.GrowType);
            Check.True(LocalExpertJobRules.Same(Initial(q.Id),changed.Gameplay.ExpertJob));
            ushort skill=q.ExpertJobAward switch {1=>191,2=>193,3=>194,4=>192,_=>throw new InvalidDataException()};
            foreach(byte page in new byte[]{0,1})
            {
                var original=LocalSkillStyles.Page(c.Gameplay,page);
                var granted=LocalSkillStyles.Page(changed.Gameplay,page);
                Check.Equal((byte)1,granted.Skills.SingleOrDefault(row=>row.Id==skill)?.Level??(byte)0);
                Check.True(original.Skills.SequenceEqual(granted.Skills.Where(row=>row.Id!=skill)));
                Check.Equal(original.Sp,granted.Sp);Check.Equal(original.Tp,granted.Tp);
            }
            Check.True(!LocalItemRules.SameProfile(c.Gameplay,changed.Gameplay));
            Check.True(LocalItemRules.SameProfile(changed.Gameplay,JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(changed.Gameplay))!));
        }
        return Task.CompletedTask;
    }
    private static Task ProfessionSkills()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var skills=new LocalSkillCatalog(provider);skills.Prepare(Enumerable.Range(0,16).Select(job=>(byte)job));
        var progression=new LocalGameplayRulesTests.ProgressionCatalog();
        var c=ExpertJobOperationTests.Fixture(1).Account.Selected!;
        var initial=skills.Initial(c.Job);
        var profile=c.Gameplay with {Skills=initial,SkillStyles=new(1,new(initial.RemoveAt(0),43,7)),
            DuelSkills=new(initial,11,0)};
        foreach(var q in new Catalog().All)
        {
            ushort id=LocalExpertJobSkills.SkillId(q.ExpertJobAward);
            for(byte job=0;job<16;job++)
                Check.True(skills.Get(job,id) is {ExpertSkill:true,Active:false,Purchasable:false});
            var legacy=profile with {ExpertJob=q.ExpertJobInitialState};
            var restored=LocalGameplayInitialization.Initialize(c.Job,c.Stats,legacy,skills,progression,DateTimeOffset.UnixEpoch);
            LocalSkillStyles.ValidateTransition(legacy,restored);
            Check.True(ReferenceEquals(legacy.DuelSkills,restored.DuelSkills));
            foreach(byte page in new byte[]{0,1})
            {
                var before=LocalSkillStyles.Page(legacy,page);var after=LocalSkillStyles.Page(restored,page);
                Check.Equal(before.Sp,after.Sp);Check.Equal(before.Tp,after.Tp);
                Check.True(after.Skills.Single(row=>row.Id==id) is {Level:1,Slot:>=102});
                Check.True(before.Skills.SequenceEqual(after.Skills.Where(row=>row.Id!=id)));
            }
            var repeat=LocalGameplayInitialization.Initialize(c.Job,c.Stats,restored,skills,progression,DateTimeOffset.UnixEpoch);
            Check.True(LocalItemRules.SameProfile(restored,repeat));
            Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.Train(c.Job,c.Level,restored,new(1,0,[new(id,1,true)]),skills));
            var reset=LocalSkillResetRules.Reset(c.Job,c.Level,restored,1,skills);
            Check.True(reset.Skills.Any(row=>row.Id==id&&row.Level==1));
            var firstBranch=LocalSkillsRules.Advance(c.Job,c.Level,restored,1,skills);
            var replaced=LocalClassReplacementSkills.Replace(c.Job,c.Level,firstBranch,2,skills);
            foreach(byte page in new byte[]{0,1})
                Check.Equal(LocalSkillStyles.Page(firstBranch,page).Skills.Single(row=>row.Id==id),
                    LocalSkillStyles.Page(replaced,page).Skills.Single(row=>row.Id==id));
            var unlocked=LocalSkillStyles.Grant(c with {Gameplay=restored with {SkillStyles=null}},skills);
            Check.True(LocalSkillStyles.Page(unlocked,1).Skills.Any(row=>row.Id==id));
            var full=Enumerable.Range(102,153).Select(slot=>new LocalLearnedSkill((ushort)(1000+slot),1,(ushort)slot)).ToImmutableArray();
            var crowded=legacy with {Skills=full};
            Check.True(LocalGameplayInitialization.Initialize(c.Job,c.Stats,crowded,skills,progression,DateTimeOffset.UnixEpoch).Skills.SequenceEqual(full));
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.MarkCompleted(c with {Gameplay=crowded with {ExpertJob=null}},q));
        }
        return Task.CompletedTask;
    }
    private static async Task SqliteEnrollment()
    {
        foreach(ushort id in Ids)
        {
            await using var f=await QuestCinematicTests.Fixture.Create("expert-"+id,catalog:new Catalog());
            await Enrollment(f,id,false);
        }
    }
    private static async Task ActualEnrollment()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalQuestCatalog(provider);catalog.Prepare(Ids);
        foreach(ushort id in Ids)
        {
            var q=catalog.Get(id)!;Check.True(q.UnsupportedReason is null);Check.True(q.ExpertJobInitialState is not null);
            Check.Equal(0u,catalog.ExperienceReward(q,20));Check.Equal(0u,catalog.ExperienceReward(q,100));
            Check.Equal(0u,catalog.GoldReward(q,100));
            await using var f=await QuestCinematicTests.Fixture.CreateMySql(catalog:catalog);
            await f.Save(f.Account.Selected! with {Level=100});
            await Enrollment(f,id,true,0,0);
        }
    }
    private static async Task LegacySkillsMySql()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var character=f.Account.Selected!;
        var legacy=character.Gameplay with {ExpertJob=Initial(2708),Skills=[new(10,1,102)],
            SkillStyles=new(1,new([new(11,2,103)],19,3)),DuelSkills=new([new(12,1,110)],13,4)};
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        await f.ExecuteMySqlAsync("UPDATE local_entry_characters SET gameplay_json=0x"
            +Convert.ToHexString(JsonSerializer.SerializeToUtf8Bytes(legacy))+" WHERE id="+character.Id);
        await f.Reconnect(Guid.NewGuid());
        var initialize=new LocalSkillsExecutor(f.AssetsStore,new LocalGameplayRulesTests.SkillsCatalog(),
            new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor());
        var effect=await initialize.ExecuteAsync(new LocalGameplayInitializeCommand(),f.Context(),default);
        using(var prepared=effect.Prepared)
        {
            Check.True(prepared is not null);Check.True(prepared!.Commit() is null);
            var result=(LocalGameplayOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalGameplayStatus.Initialized,result.Result);f.Account=result.Account;f.Assets=result.Assets!;
        }
        await f.Reconnect(Guid.NewGuid());
        var cold=await f.ColdMySqlStoreAsync();
        var restored=(await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!.Gameplay;
        Check.Equal((ushort)103,LocalSkillStyles.Page(restored,1).Skills.Single(row=>row.Id==193).Slot);
        Check.Equal((ushort)102,LocalSkillStyles.Page(restored,0).Skills.Single(row=>row.Id==193).Slot);
        Check.True(restored.DuelSkills!.Skills.SequenceEqual(legacy.DuelSkills!.Skills));
        Check.Equal(legacy.Progression.Sp,restored.Progression.Sp);Check.Equal((ushort)19,restored.SkillStyles!.Other.Sp);
        string before=await f.ReadFactsAsync();
        var repeat=await initialize.ExecuteAsync(new LocalGameplayInitializeCommand(),f.Context(),default);
        Check.True(repeat.Prepared is null);Check.Equal(LocalGameplayStatus.Unchanged,((LocalGameplayOutcome)repeat.Outcome!).Result);
        Check.Equal(before,await f.ReadFactsAsync());
    }
    private static async Task MySqlEnrollment()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(catalog:new Catalog());
        await Enrollment(f,2710,true);
        var cold=await f.ColdMySqlStoreAsync();
        var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalExpertJobRules.Same(f.Account.Selected!.Gameplay.ExpertJob,restored.Selected!.Gameplay.ExpertJob));
    }
    private static async Task GiveUpAndReEnroll()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(catalog:new Catalog());
        var material=new LocalItemTemplate(3037,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('A',64));
        var granted=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[new(material,300,new LocalItemAttributes(0,0))],
            new(Gold:50000),nextCharacter:f.Account.Selected);
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var catalog=new ExpertJobOperationTests.Catalog(3);
        catalog.Definition=catalog.Definition with {GiveUpCosts=[1000,10000,100000,1000000],GiveUpClearQuests=Ids.ToImmutableArray()};
        var executor=new LocalExpertJobExecutor(f.AssetsStore,catalog,new ExpertJobOperationTests.Templates(),ExpertJobOperationTests.Equipment,
            new ExpertJobOperationTests.Commerce(),new FoundationExecutor());
        CommandContext Context(LocalExpertJobReplay? replay=null)
        {
            var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),f.Account)
                .Add(typeof(LocalAssetsSnapshot),f.Assets);
            if(replay is not null)states=states.Add(typeof(LocalExpertJobReplay),replay);
            return new(f.Account.OwnerGuid,new(true,0,null,states));
        }
        async Task<LocalExpertJobOutcome> GiveUp(ushort sequence)
        {
            var effect=await executor.ExecuteAsync(new LocalExpertJobCommand(sequence,LocalExpertJobOperation.GiveUp),Context(),default);
            using var prepared=effect.Prepared!;
            Check.True(prepared is not null&&prepared.Commit() is null);
            var result=(LocalExpertJobOutcome)prepared!.Success.Outcome!;
            f.Account=result.Account;f.Assets=result.Assets!;return result;
        }
        await f.Apply(new LocalQuestAcceptCommand(2710),LocalGameplayStatus.Accepted);
        await f.Apply(new LocalQuestCompleteCommand(2710),LocalGameplayStatus.Completed);
        var originalReceipt=f.Assets.Receipts["quest:2710"];
        long gold=f.Assets.Gold;string facts=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_expert_exit BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic expert give-up rollback'");
        try
        {
            var failed=await executor.ExecuteAsync(new LocalExpertJobCommand(72,LocalExpertJobOperation.GiveUp),Context(),default);
            Check.True(failed.Prepared is null);
            Check.Equal("Rejected",((LocalExpertJobOutcome)failed.Outcome!).Status);
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_expert_exit");}
        Check.Equal(facts,await f.ReadFactsAsync());Check.Equal(0u,f.Account.Selected!.Gameplay.ExpertJobGiveUpCount);
        var committed=await GiveUp(72);
        Check.Equal(gold-1000,f.Assets.Gold);
        Check.Equal(1u,f.Account.Selected!.Gameplay.ExpertJobGiveUpCount);
        Check.True(f.Account.Selected.Gameplay.ExpertJob is null);
        Check.True(!f.Account.Selected.Gameplay.Skills.Any(row=>row.Id==194));
        var replay=await executor.ExecuteAsync(new LocalExpertJobCommand(72,LocalExpertJobOperation.GiveUp),Context(committed.Replay),default);
        Check.True(replay.Prepared is null&&((LocalExpertJobOutcome)replay.Outcome!).Replayed);
        Check.Equal(gold-1000,((LocalExpertJobOutcome)replay.Outcome!).Assets!.Gold);
        await f.Reconnect(Guid.NewGuid());
        var cold=await f.ColdMySqlStoreAsync();
        var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(restored.Selected!.Gameplay.ExpertJob is null);
        Check.Equal(1u,restored.Selected.Gameplay.ExpertJobGiveUpCount);
        Check.True(LocalItemRules.SameReceipt(originalReceipt,f.Assets.Receipts["quest:2710"]));
        await f.Reject(new LocalQuestCompleteCommand(2710));
        await f.Apply(new LocalQuestAcceptCommand(2710),LocalGameplayStatus.Accepted);
        await f.Apply(new LocalQuestCompleteCommand(2710),LocalGameplayStatus.Completed);
        await f.Apply(new LocalQuestCompleteCommand(2710),LocalGameplayStatus.Completed);
        Check.Equal(1u,f.Account.Selected!.Gameplay.ExpertJobGiveUpCount);
        Check.True(f.Assets.Receipts.ContainsKey("quest:2710:expert:1"));
        var change=await GiveUp(73);
        Check.Equal(gold-1000+7-10000,change.Assets!.Gold);
        await f.Apply(new LocalQuestAcceptCommand(2702),LocalGameplayStatus.Accepted);
        await f.Apply(new LocalQuestCompleteCommand(2702),LocalGameplayStatus.Completed);
        Check.True(LocalExpertJobRules.Same(Initial(2702),f.Account.Selected!.Gameplay.ExpertJob));
        Check.Equal(2u,f.Account.Selected.Gameplay.ExpertJobGiveUpCount);
        Check.True(f.Assets.Receipts.ContainsKey("quest:2702:expert:2"));
        Check.True(LocalItemRules.SameReceipt(originalReceipt,f.Assets.Receipts["quest:2710"]));
        Check.True(f.Assets.Items.All(item=>item.Template.TemplateId!=3037));
    }

    private static async Task Enrollment(QuestCinematicTests.Fixture f,ushort id,bool mysql,uint experienceAward=12,uint goldAward=7)
    {
        var q=f.Catalog.Get(id)!;var c=f.Account.Selected!;var expectedJob=q.ExpertJobInitialState??Initial(id);
        // Existing profiles without the optional field remain writable.
        Check.True(c.Gameplay.ExpertJob is null);
        await f.Apply(new LocalQuestAcceptCommand(id),LocalGameplayStatus.Accepted);
        foreach(ushort other in Ids.Where(other=>other!=id))await f.Reject(new LocalQuestAcceptCommand(other));
        await f.Reject(new LocalQuestCompleteCommand(id));
        var material=new LocalItemTemplate(3037,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64));
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(material,101,new LocalItemAttributes(0,0)));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        string before=await f.ReadFactsAsync();long gold=f.Assets.Gold;
        if(mysql)await f.ExecuteMySqlAsync("CREATE TRIGGER fail_expert BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic expert rollback'");
        else f.Sql("CREATE TRIGGER fail_expert BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'synthetic expert rollback'); END");
        try{await f.Reject(new LocalQuestCompleteCommand(id),LocalGameplayStatus.PersistenceFailure);}
        finally{if(mysql)await f.ExecuteMySqlAsync("DROP TRIGGER fail_expert");else f.Sql("DROP TRIGGER fail_expert");}
        Check.Equal(before,await f.ReadFactsAsync());Check.True(f.Account.Selected!.Gameplay.ExpertJob is null);
        var forged=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {ExpertJob=expectedJob}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var denied=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,forged,f.Assets,default);});
        await f.Apply(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);
        Check.Equal(gold+goldAward,f.Assets.Gold);Check.Equal(1u,LocalItemRules.All(f.Assets).Single(item=>item.Template.TemplateId==3037).Count);
        Check.True(LocalExpertJobRules.Same(expectedJob,f.Account.Selected!.Gameplay.ExpertJob));
        Check.Equal((byte)1,f.Account.Selected.Gameplay.Skills.Single(row=>row.Id==LocalExpertJobSkills.SkillId(expectedJob.Job)).Level);
        var receipt=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts["quest:"+id].Result)!;
        Check.True(LocalExpertJobRules.Same(expectedJob,receipt.ExpertJob));Check.Equal(experienceAward,receipt.ExperienceAward);Check.Equal(goldAward,receipt.GoldAward);
        Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[id]);Check.True(!f.Account.Selected.Gameplay.Quests.Active.ContainsKey(id));
        await f.Apply(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);
        var stale=f.Account;var staleAssets=f.Assets;await f.Reconnect(Guid.NewGuid());
        await f.Apply(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);
        Check.True(LocalExpertJobRules.Same(expectedJob,f.Account.Selected!.Gameplay.ExpertJob));
        foreach(ushort other in Ids.Where(other=>other!=id))await f.Reject(new LocalQuestAcceptCommand(other));
        var altered=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {ExpertJob=expectedJob with {Experience=1}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var denied=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,altered,f.Assets,default);});
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var denied=await f.AssetsStore.PrepareGameplayChangeAsync(stale,staleAssets,stale.Selected!,staleAssets,default);});
    }
}
