using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    internal sealed class AwakeningSkills : ILocalSkillCatalog
    {
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public LocalSkillDefinition? Get(byte job,ushort id)=>job!=0?null:id switch
        {
            10=>new(id,true,1,0,[5],[],[],[],[],[10],[],0,"SYNTHETIC")
                {QuestDiscount=new(6413,[4])},
            12 or 13 or 14=>new(id,true,1,0,[1],[],[],[],[],[0],[],0,"SYNTHETIC"),
            _=>null
        };
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte grow)
            =>Enumerable.Range(0,grow>>4).Select(i=>new LocalSkillRequirement((ushort)(12+i),1)).ToImmutableArray();
    }
    private static async Task AwakeningTransaction()
    {
        var skillCatalog=new AwakeningSkills();
        var profile=Profile() with {Skills=[new(10,3,8)],Progression=Profile().Progression with {GrowType=1,Experience=5317313722UL}};
        await using var seed=await Seed("AWAKE",true,profile);var store=seed.Store;var account=seed.Account;
        using(var save=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default))
        {save.Commit();account=save.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        using(var save=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Level=100},assets,default))
        {save.Commit();account=save.ProposedAccount;assets=save.ProposedAssets;}
        var definitions=Enumerable.Range(1,3).Select(stage=>LocalQuestCatalog.Parse((ushort)(6400+stage),MeetNpc)
            with {MinimumLevel=(byte)(stage==1?50:stage==2?75:100),MaximumLevel=100,Job=0,Grow=1,
                AdvancementChain=stage+1,AwakeningAward=new(0,1,(byte)stage),
                Kind=stage<3?LocalQuestKind.ClearMap:LocalQuestKind.MeetNpc,Data=stage<3?[901]:[100],
                CascadeClear=stage==3?[6413]:[],SkillEffects=stage==3?[new(0,10,true,false)]:[]}).ToArray();
        var quests=new QuestCatalog(definitions){Award=1};
        var executor=new LocalQuestsExecutor(store,quests,new ProgressionCatalog(),_=>null,new FoundationExecutor(),skills:skillCatalog);
        var run=LocalDungeonState.Empty;
        CommandContext Current()=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)));
        for(int stage=1;stage<=3;stage++)
        {
            run=LocalDungeonState.Empty;
            ushort id=(ushort)(6400+stage);
            if(stage<3)
            {
                var skipped=await executor.ExecuteAsync(new LocalQuestAcceptCommand((ushort)(id+1)),Context(account,assets),default);
                Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)skipped.Outcome!).Result);
            }
            Apply(Commit(await executor.ExecuteAsync(new LocalQuestAcceptCommand(id),Context(account,assets),default)));
            if(stage<3)
            {
                var room=new LocalDungeonRoom(0,0,901,[new(2005,50,3){AiScriptIndex=1}]);
                var definition=new LocalDungeonDefinition(7123,50,0,0,0,room)
                    {Rooms=[room],ResourceHash=new('A',64),QuestConnections=ImmutableHashSet.Create(id),DisableExperience=true,DisableDrops=true,UsesOrdinaryRewards=false};
                run=new(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,7,[7123],definition)
                    {RunId=Guid.NewGuid(),Room=room,RewardLevel=100,StartedAtTimestamp=Stopwatch.GetTimestamp(),
                        InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
                Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(quests.Get(id)!,run with
                    {Definition=definition with {QuestConnections=ImmutableHashSet<ushort>.Empty}}));
            }
            var pending=await executor.ExecuteAsync(new LocalQuestCompleteCommand(id),Current(),default);
            Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)pending.Outcome!).Result);
            if(stage<3)
            {
                byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,402);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),account.Selected!.Id);
                var combat=new LocalDungeonCombatExecutor(store,quests,new ProgressionCatalog(),new AwakeningExperience(),new FoundationExecutor(),true);
                var death=await combat.ExecuteAsync(new LocalDungeonDeathCommand(402,account.Selected.Id,body.ToImmutableArray()),Current(),default);
                using var prepared=death.Prepared;Check.True(prepared is not null);Check.True(prepared!.Commit() is null);
                var killed=(LocalDungeonCombatOutcome)prepared.Success.Outcome!;
                account=killed.Account;assets=killed.Assets!;run=killed.Run;Check.True(run.DungeonCleared);
            }
            Apply(Commit(await executor.ExecuteAsync(new LocalQuestTriggerCommand(id,0,0),Current(),default)));
            string original=Facts();
            var abandoned=await executor.ExecuteAsync(new LocalQuestCompleteCommand(id),Current(),default);
            Check.True(abandoned.Prepared is not null,(abandoned.Outcome as LocalGameplayOutcome)?.Reason??"Awakening did not prepare");abandoned.Prepared!.Dispose();Check.Equal(original,Facts());
            Sql("CREATE TRIGGER fail_awake BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='awakening rollback'");
            try
            {
                var failed=await executor.ExecuteAsync(new LocalQuestCompleteCommand(id),Current(),default);
                Check.Equal(LocalGameplayStatus.PersistenceFailure,((LocalGameplayOutcome)failed.Outcome!).Result);Check.Equal(original,Facts());
            }
            finally{Sql("DROP TRIGGER fail_awake");}
            Apply(Commit(await executor.ExecuteAsync(new LocalQuestCompleteCommand(id),Current(),default)));
            Check.Equal((byte)(1|(stage<<4)),account.Selected!.Gameplay.Progression.GrowType);
            Check.Equal(5317313722UL+(ulong)stage,account.Selected.Gameplay.Progression.Experience);
            Check.Equal((ushort)(stage==3?112:100),account.Selected.Gameplay.Progression.Sp);
            Check.Equal(stage+1,account.Selected.Gameplay.Skills.Length);
            Check.Equal((ushort)8,account.Selected.Gameplay.Skills.Single(s=>s.Id==10).Slot);
            Check.Equal((byte)1,account.Selected.Gameplay.Quests.Cleared[id]);
            Check.True(!account.Selected.Gameplay.Quests.Active.ContainsKey(id));
            string committed=Facts();
            var replay=await executor.ExecuteAsync(new LocalQuestCompleteCommand(id),Current(),default);
            Check.True(replay.Prepared is null);Check.Equal(LocalGameplayStatus.Completed,((LocalGameplayOutcome)replay.Outcome!).Result);
            Check.Equal(committed,Facts());
        }
        Check.Equal((byte)1,account.Selected!.Gameplay.Quests.Cleared[6413]);
        var stale=account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        var restored=account.Characters.Single();Check.Equal((byte)0x31,restored.Gameplay.Progression.GrowType);
        Check.Equal((ushort)112,restored.Gameplay.Progression.Sp);Check.Equal(4,restored.Gameplay.Skills.Length);
        var fenced=await executor.ExecuteAsync(new LocalQuestCompleteCommand(6403),Context(stale,assets),default);
        Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)fenced.Outcome!).Result);
        void Apply(LocalGameplayOutcome result)
        {Check.True(result.Result is not (LocalGameplayStatus.Rejected or LocalGameplayStatus.PersistenceFailure),result.Reason??"Awakening step failed");account=result.Account;assets=result.Assets!;}
        void Sql(string sql)
        {using var db=seed.Open();using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();}
        string Facts()
            =>seed.Facts("SELECT revision,level,gameplay_json,stats_json,(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id) FROM local_entry_characters");
    }
    private sealed class AwakeningExperience : ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('B',64);
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>throw new InvalidOperationException("Advancement APC cannot request monster experience");
    }
}
