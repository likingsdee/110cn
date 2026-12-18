using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

// Real isolated SQLite and actual executors. The quest IDs/objective shape are
// the migrated chain and local 2674 terminal reward policy; the fixed experience
// award and skill resources are synthetic.
internal static partial class DuelTrainingPersistenceTests
{
    private static readonly string Hash=new('D',64);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Duel training SQLite skill preparation rollback reconnect and old owner never overwrite ordinary skills",SkillTransactions);
        yield return("Duel training handbook town acceptance persists once without permitting town training or rewards",TownAcceptance);
        yield return("Ranked lobby automatic allocation commits training stage with skills and fences rollback reset identity and reconnect",LobbyAutomatic);
        yield return("Duel training SQLite chain requires four advanced wins and atomically consumes its manual for TP once",ChainAndManual);
        yield return("Real TCP duel training skills practice Arcade and manual TP reward preserve packet order with synthetic final battle admission",TcpFlow);
    }
    private sealed class Skills:ILocalSkillCatalog
    {
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>job==0?[new(10,1,0)]:[];
        public bool SupportsBranch(byte job,byte grow)=>job==0&&grow==1;
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)=>
            job==0&&growType==1&&level>=20?[new(11,1)]:[];
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==0&&id is >=10 and <=12?
            new(id,true,1,0,[10],[],[],[],[],[10],[],id is 10 or 11?(byte)1:(byte)0,Hash):null;
    }
    private sealed class Progression:ILocalProgressionCatalog
    {
        public long ThresholdForNext(byte level)=>long.MaxValue;
        public ushort SkillPointsAtLevel(byte level)=>0;
        public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved)=>saved;
    }
    private sealed class Quests:ILocalQuestCatalog
    {
        private readonly ImmutableArray<LocalQuestDefinition> _definitions=
            [LocalQuestCatalog.Parse(2671,LocalGameplayRulesTests.MeetNpc),Definition(2672),Definition(2673),Definition(2674)];
        public LocalQuestDefinition? Get(ushort id)=>_definitions.SingleOrDefault(q=>q.Id==id);
        public ImmutableArray<LocalQuestDefinition> All=>_definitions;
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>25;
    }
    private static LocalQuestDefinition Definition(ushort id)=>LocalQuestCatalog.Parse(id,LocalGameplayRulesTests.MeetNpc) with
    {
        Kind=LocalQuestKind.DuelTraining,Subtype=-1,Data=id==2673?[1,0,0,2]:[1,1,1,id==2672?0:1],
        Hash=Hash,MinimumLevel=50,MaximumLevel=100,Required=[[(ushort)(id-1)]],Rewards=[],RewardRows=[],
        Materials=id==2674?[new(LocalQuestDuelTraining.Manual,1)]:[],TpAward=id==2674?(ushort)2:(ushort)0,UnsupportedReason=null
    };
    private sealed class Arcade:ILocalArcadeCatalog
    {
        public LocalArcadeDefinition? Get(LocalCharacter character,byte difficulty)=>null;
        public LocalArcadeDefinition? GetTraining(LocalCharacter character,ushort id)=>id is 2672 or 2673 or 2674?
            new(id==2674?(byte)1:(byte)0,id==2674?4:2,99,ImmutableHashSet.Create(1201u,1202u),Hash)
            {Index=id==2672?(byte)80:id==2673?(byte)81:(byte)82,
                FixedOpponents=ImmutableDictionary<int,uint>.Empty.Add(1,1201),RandomOpponents=ImmutableHashSet.Create(1202u)}:null;
    }
    private sealed class Fixture
    {
        public required QuestCinematicTests.Fixture F;
        public Quests Catalog {get;}=new();
        public Skills Skills {get;}=new();
        public LocalDuelTrainingSkills? Training;
        public LocalDuelAutoAllocation Automatic=LocalDuelAutoAllocation.Empty;
        public LocalArcadeState? Room;
        public bool Delegated=true;
        public LocalChannelState Channel=new(LocalChannelKind.RankedDuel,true,LocalDuelEntryRules.ArcadeEntrance);
        public LocalItemTemplate Manual {get;}=new(LocalQuestDuelTraining.Manual,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,Hash);
        public LocalActiveQuest Active(ushort id)=>F.Account.Selected!.Gameplay.Quests.Active[id];
        public uint Manuals=>LocalItemRules.All(F.Assets).Where(i=>i.Location==0&&i.Template.TemplateId==LocalQuestDuelTraining.Manual).Aggregate(0u,(n,i)=>n+i.Count);
        public CommandContext Context()
        {
            var context=F.Context();var modules=context.Snapshot.Modules!.SetItem(typeof(LocalChannelState),Channel)
                .SetItem(typeof(LocalDuelAutoAllocation),Automatic);
            if(Training is not null)modules=modules.SetItem(typeof(LocalDuelTrainingSkills),Training);
            if(Room is not null)modules=modules.SetItem(typeof(LocalArcadeState),Room);
            return context with {Snapshot=context.Snapshot with {Modules=modules}};
        }
        public ICommandExecutor Executor(SessionCommand command)=>command switch
        {
            LocalSkillResetCommand or LocalSkillTrainCommand or LocalSkillSlotCommand=>new LocalDuelTrainingSkillsExecutor(F.Store,Skills,Catalog,
                new LocalSkillsExecutor(F.Store,Skills,new Progression(),new FoundationExecutor(),quests:Catalog,delegatedCombat:Delegated),Delegated),
            LocalDuelTrainingManualCommand=>new LocalDuelTrainingManualExecutor(F.Store,Catalog,id=>id==Manual.TemplateId?Manual:null,new FoundationExecutor(),Delegated),
            LocalArcadeCreateCommand or LocalArcadeRoundCommand or LocalArcadeLeaveCommand=>new LocalArcadeExecutor(F.Store,new Arcade(),new FoundationExecutor(),Delegated,Catalog),
            _=>new LocalQuestsExecutor(F.Store,Catalog,new Progression(),id=>id==Manual.TemplateId?Manual:null,new FoundationExecutor(),skills:Skills,delegatedCombat:Delegated)
        };
        public async Task<LocalGameplayOutcome> Apply(SessionCommand command,LocalGameplayStatus expected)
        {
            var effect=await Executor(command).ExecuteAsync(command,Context(),default);using var prepared=effect.Prepared;
            var publication=prepared is null?effect:prepared.Commit()??prepared.Success;
            var result=(LocalGameplayOutcome)publication.Outcome!;Check.Equal(expected,result.Result);
            if(result.Apply)
            {
                F.Account=result.Account;F.Assets=result.Assets!;F.Replay=result.QuestReplay??F.Replay;
                Training=result.TrainingSkills??Training;
                Automatic=result.AutoAllocation??Automatic;
            }
            return result;
        }
        public async Task Unchanged(string facts,LocalAssetsSnapshot assets)
        {Check.Equal(facts,F.Facts());Check.True(LocalItemRules.SameAssets(assets,await F.Store.ReadAssetsAsync(F.Account,default)));}
        public async Task Reconnect()
        {await F.Reconnect(Guid.NewGuid());await SelectPhase();Training=null;Automatic=LocalDuelAutoAllocation.Empty;Room=null;F.Replay=LocalQuestAcceptReplay.Empty;}
        public async Task SelectPhase(LocalEntryPhase phase=LocalEntryPhase.Selected)
        {
            using(var write=await F.Store.PrepareSaveAsync(F.Account,F.Account with {Phase=phase},false,default))
            {write.Commit();F.Account=write.Proposed;}
            F.Assets=await F.Store.ReadAssetsAsync(F.Account,default);
        }
        public void AdmitPractice(ushort id)
        {
            // Seed only the already-admitted completion boundary. Native kind1
            // room creation/loading is exercised by the separate protocol cases.
            Room=new(F.Account.OwnerGuid,F.Account.Epoch,F.Account.Selected!.Id,1,0,
                new(0,1,99,ImmutableHashSet<uint>.Empty,Hash),[],1,Closed:true)
            {Mode=LocalArcadeState.PracticeMode,PracticeIndex=id==2672?(byte)12:(byte)13,TrainingQuestId=id,TrainingObjectiveHash=Catalog.Get(id)!.Hash,TrainingAcceptanceKey=LocalQuestDuelTraining.AcceptanceKey(Active(id)),
                TrainingStage=1,TrainingQualified=true};
        }
        public async Task StartBattle(ushort id)
        {
            var create=new LocalArcadeCreateCommand(id==2674?(byte)1:(byte)0,true,
                [0,2,0,0,0,65,73,0,0,0,3,id==2674?(byte)2:(byte)1]);
            await ArcadeApply(create,LocalArcadeStatus.Created);
        }
        public async Task Win(ushort id,byte round)
        {
            byte total=id==2674?(byte)4:(byte)2;uint opponent=round==1?1201u:1202u;
            await ArcadeApply(new LocalArcadeRoundCommand(0,opponent,total,round,0,0,false,123,456),LocalArcadeStatus.RoundStarted);
            await ArcadeApply(new LocalArcadeRoundCommand(1,opponent,total,round,500,0,true,123,456),round==total?LocalArcadeStatus.Completed:LocalArcadeStatus.RoundFinished);
        }
        public async Task ArcadeApply(SessionCommand command,LocalArcadeStatus expected)
        {
            string before=F.Facts();var effect=await Executor(command).ExecuteAsync(command,Context(),default);
            Check.True(effect.Prepared is null);var result=(LocalArcadeOutcome)effect.Outcome!;Check.Equal(expected,result.Result);
            if(result.Apply)Room=result.Run;Check.Equal(before,F.Facts());
        }
        public static async Task<Fixture> Create(string name,Guid? owner=null)
        {
            var f=await QuestCinematicTests.Fixture.Create("duel-persist-"+name,owner);
            var selected=f.Account.Selected!;await f.Save(selected with {Level=100,Gameplay=selected.Gameplay with
            {
                DuelSkills=new([new(10,2,6),new(11,1,101)],88,4),
                Skills=[new(10,3,8),new(11,2,102)],Progression=selected.Gameplay.Progression with {Sp=77,Tp=9,GrowType=1},
                Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(2671,1)}
            }});
            var result=new Fixture{F=f};await result.SelectPhase();return result;
        }
    }
    private static LocalSkillTrainCommand Learn()=>new(new(0,3,[new(12,2,false)]));
    private static LocalQuestTriggerCommand Trigger(ushort id,int stage)=>new(id,(byte)(0x10<<stage),0){HasExplicitTrigger=true};
    private static string Ordinary(LocalCharacter character)=>JsonSerializer.Serialize(new{character.Gameplay.Skills,
        character.Gameplay.Progression.Sp,character.Gameplay.Progression.Tp,character.Gameplay.Progression.GrowType,character.Gameplay.DuelSkills});

    private static async Task TownAcceptance()
    {
        var f=await Fixture.Create("town-accept");f.Channel=new(LocalChannelKind.Town);
        await f.SelectPhase(LocalEntryPhase.TownReady);
        string ordinary=Ordinary(f.F.Account.Selected!);string before=f.F.Facts();var assets=f.F.Assets;
        // The next quest cannot bypass its prerequisite merely by using town acceptance.
        await f.Apply(new LocalQuestAcceptCommand(2673),LocalGameplayStatus.Rejected);await f.Unchanged(before,assets);
        f.Delegated=false;await f.Apply(new LocalQuestAcceptCommand(2672),LocalGameplayStatus.Rejected);f.Delegated=true;
        await f.SelectPhase(LocalEntryPhase.TownLoading);
        await f.Apply(new LocalQuestAcceptCommand(2672),LocalGameplayStatus.Rejected);
        await f.SelectPhase(LocalEntryPhase.TownReady);
        f.Channel=new(LocalChannelKind.FreeDuel,true,LocalDuelEntryRules.Spawn(LocalChannelKind.FreeDuel));
        await f.Apply(new LocalQuestAcceptCommand(2672),LocalGameplayStatus.Rejected);f.Channel=new(LocalChannelKind.Town);
        await f.Apply(new LocalQuestAcceptCommand(2672),LocalGameplayStatus.Accepted);
        Check.True(f.Active(2672).Remaining.SequenceEqual(new uint[]{1,1,1}));
        string acceptance=LocalQuestDuelTraining.AcceptanceKey(f.Active(2672));before=f.F.Facts();assets=f.F.Assets;
        await f.Apply(new LocalQuestAcceptCommand(2672),LocalGameplayStatus.Accepted);
        await f.Apply(Trigger(2672,0),LocalGameplayStatus.Rejected);
        await f.Apply(new LocalQuestCompleteCommand(2672),LocalGameplayStatus.Rejected);
        await f.Apply(new LocalSkillResetCommand(0,3),LocalGameplayStatus.Rejected);
        await f.Apply(new LocalDuelTrainingManualCommand(),LocalGameplayStatus.Rejected);
        await f.Unchanged(before,assets);Check.Equal(ordinary,Ordinary(f.F.Account.Selected!));
        await f.Reconnect();Check.Equal(acceptance,LocalQuestDuelTraining.AcceptanceKey(f.Active(2672)));
        f.Channel=new(LocalChannelKind.RankedDuel,true,LocalDuelEntryRules.ArcadeEntrance);
        await f.Apply(new LocalSkillResetCommand(0,3),LocalGameplayStatus.SkillsReset);
        await f.Apply(Learn(),LocalGameplayStatus.Learned);Check.Equal(0u,f.Active(2672).Remaining[0]);
        Check.Equal(ordinary,Ordinary(f.F.Account.Selected!));
    }

    private static async Task LobbyAutomatic()
    {
        var f=await Fixture.Create("lobby-auto");f.Channel=new(LocalChannelKind.RankedDuel,true,LocalDuelEntryRules.Spawn(LocalChannelKind.RankedDuel));
        string ordinary=JsonSerializer.Serialize(new{f.F.Account.Selected!.Gameplay.Skills,f.F.Account.Selected.Gameplay.Progression});
        await f.Apply(new LocalQuestAcceptCommand(2672),LocalGameplayStatus.Accepted);
        var learn=new LocalSkillTrainCommand(new(0,1,[new(12,2,false)]));
        // Mode1 without a preceding accepted automatic reset cannot finish a quest.
        await f.Apply(learn,LocalGameplayStatus.Learned);Check.Equal(1u,f.Active(2672).Remaining[0]);
        await f.Apply(new LocalSkillResetCommand(0,1),LocalGameplayStatus.SkillsReset);
        await f.Apply(new LocalSkillResetCommand(0,1),LocalGameplayStatus.Unchanged);
        var pending=f.Automatic;Check.True(pending.Matches(f.F.Account,f.Catalog,0));
        Check.True(!pending.Matches(f.F.Account,f.Catalog,1));Check.Equal(1u,f.Active(2672).Remaining[0]);
        string facts=f.F.Facts();var assets=f.F.Assets;
        f.F.Sql("CREATE TRIGGER reject_lobby_auto BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'automatic allocation rollback'); END");
        try{await f.Apply(learn,LocalGameplayStatus.PersistenceFailure);await f.Unchanged(facts,assets);Check.Equal(pending,f.Automatic);Check.Equal(1u,f.Active(2672).Remaining[0]);}
        finally{f.F.Sql("DROP TRIGGER reject_lobby_auto");}
        await f.Apply(new LocalSkillTrainCommand(new(0,1,[new(999,1,false)])),LocalGameplayStatus.Rejected);
        await f.Unchanged(facts,assets);Check.Equal(pending,f.Automatic);
        await f.Apply(learn,LocalGameplayStatus.Learned);Check.Equal(0u,f.Active(2672).Remaining[0]);
        Check.Equal(LocalDuelAutoAllocation.Empty,f.Automatic);
        Check.Equal(ordinary,JsonSerializer.Serialize(new{f.F.Account.Selected!.Gameplay.Skills,f.F.Account.Selected.Gameplay.Progression}));
        await f.Apply(Trigger(2672,1),LocalGameplayStatus.Rejected);
        await f.Reconnect();Check.Equal(0u,f.Active(2672).Remaining[0]);Check.True(!pending.Matches(f.F.Account,f.Catalog,0));
        f.Channel=new(LocalChannelKind.RankedDuel,true,LocalDuelEntryRules.ArcadeEntrance);
        await f.ArcadeApply(new LocalArcadeCreateCommand(0,true,[0,2,0,0,0,65,73,0,0,0,1,0]){Kind=1},LocalArcadeStatus.Created);
        Check.Equal((byte)1,f.Room!.TrainingStage);
    }

    private static async Task SkillTransactions()
    {
        var f=await Fixture.Create("skills");string ordinary=Ordinary(f.F.Account.Selected!);
        await f.Apply(new LocalQuestAcceptCommand(2672),LocalGameplayStatus.Accepted);string acceptance=LocalQuestDuelTraining.AcceptanceKey(f.Active(2672));
        string facts=f.F.Facts();var assets=f.F.Assets;
        await f.Apply(new LocalSkillResetCommand(0,3),LocalGameplayStatus.SkillsReset);
        Check.True(f.Training!.Profile.DuelSkills is null);Check.Equal((ushort)10770,f.Training.Profile.Progression.Sp);await f.Unchanged(facts,assets);
        var reset=f.Training;
        var discarded=await f.Executor(Learn()).ExecuteAsync(Learn(),f.Context(),default);
        Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();await f.Unchanged(facts,assets);Check.True(ReferenceEquals(reset,f.Training));
        f.F.Sql("CREATE TRIGGER reject_duel_skill BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'training skill rollback'); END");
        try{await f.Apply(Learn(),LocalGameplayStatus.PersistenceFailure);await f.Unchanged(facts,assets);Check.True(ReferenceEquals(reset,f.Training));}
        finally{f.F.Sql("DROP TRIGGER reject_duel_skill");}
        await f.Apply(Learn(),LocalGameplayStatus.Learned);
        Check.Equal((byte)2,f.Training!.Profile.Skills.Single(s=>s.Id==12).Level);Check.Equal((ushort)10750,f.Training.Profile.Progression.Sp);
        Check.Equal(0u,f.Active(2672).Remaining[0]);Check.True(f.Active(2672).Receipts.Contains("duel-training:0"));
        Check.Equal(ordinary,Ordinary(f.F.Account.Selected!));Check.Equal(acceptance,LocalQuestDuelTraining.AcceptanceKey(f.Active(2672)));
        facts=f.F.Facts();assets=f.F.Assets;
        await f.Apply(Trigger(2672,0),LocalGameplayStatus.Progressed);await f.Apply(Trigger(2672,0),LocalGameplayStatus.Progressed);await f.Unchanged(facts,assets);
        await f.Apply(new LocalSkillSlotCommand(0,0,1,-1,2),LocalGameplayStatus.Slotted);await f.Unchanged(facts,assets);
        var stale=f.Context();await f.Reconnect();
        Check.Equal(0u,f.Active(2672).Remaining[0]);Check.Equal(acceptance,LocalQuestDuelTraining.AcceptanceKey(f.Active(2672)));
        Check.Equal(ordinary,Ordinary(f.F.Account.Selected!));Check.True(f.Training is null);
        facts=f.F.Facts();assets=f.F.Assets;
        var expired=await f.Executor(Learn()).ExecuteAsync(Learn(),stale,default);
        Check.True(expired.Prepared is null);Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)expired.Outcome!).Result);await f.Unchanged(facts,assets);
        await f.Apply(Learn(),LocalGameplayStatus.Rejected);await f.Unchanged(facts,assets);
        await f.Apply(new LocalSkillResetCommand(0,2),LocalGameplayStatus.SkillsReset);await f.Apply(Learn(),LocalGameplayStatus.Learned);
        await f.Unchanged(facts,assets);Check.Equal(ordinary,Ordinary(f.F.Account.Selected!));
    }

    private static async Task ChainAndManual()
    {
        var f=await Fixture.Create("chain");string ordinary=Ordinary(f.F.Account.Selected!);
        await f.Apply(new LocalQuestAcceptCommand(2673),LocalGameplayStatus.Rejected);
        await f.Apply(new LocalQuestAcceptCommand(2672),LocalGameplayStatus.Accepted);
        await f.Apply(new LocalQuestCompleteCommand(2672),LocalGameplayStatus.Rejected);
        await f.Apply(new LocalSkillResetCommand(0,3),LocalGameplayStatus.SkillsReset);await f.Apply(Learn(),LocalGameplayStatus.Learned);
        f.AdmitPractice(2672);await f.Apply(Trigger(2672,1),LocalGameplayStatus.Progressed);
        await f.StartBattle(2672);await f.Win(2672,1);await f.Win(2672,2);await f.Apply(Trigger(2672,2),LocalGameplayStatus.Progressed);
        await ClaimOnce(f,2672,25);Check.True(!f.Training!.Current(f.F.Account));
        await f.Apply(new LocalQuestAcceptCommand(2673),LocalGameplayStatus.Accepted);
        Check.True(f.Active(2673).Remaining.SequenceEqual(new uint[]{1,0,0}));await f.Apply(Trigger(2673,0),LocalGameplayStatus.Rejected);
        await f.StartBattle(2673);await f.Win(2673,1);await f.Win(2673,2);await f.Apply(Trigger(2673,0),LocalGameplayStatus.Progressed);
        await f.Reconnect();Check.True(f.Active(2673).Remaining.All(n=>n==0));await ClaimOnce(f,2673,50);
        await f.Apply(new LocalQuestAcceptCommand(2674),LocalGameplayStatus.Accepted);
        await f.Apply(new LocalSkillResetCommand(0,3),LocalGameplayStatus.SkillsReset);await f.Apply(Learn(),LocalGameplayStatus.Learned);
        f.AdmitPractice(2674);await f.Apply(Trigger(2674,1),LocalGameplayStatus.Progressed);
        await f.Apply(new LocalDuelTrainingManualCommand(),LocalGameplayStatus.Rejected);
        await f.StartBattle(2674);for(byte round=1;round<=3;round++)await f.Win(2674,round);
        Check.True(!f.Room!.TrainingQualified);await f.Apply(new LocalDuelTrainingManualCommand(),LocalGameplayStatus.Rejected);
        Check.Equal(0u,f.Manuals);Check.Equal(1u,f.Active(2674).Remaining[2]);
        await f.Win(2674,4);Check.True(f.Room!.TrainingQualified);
        string facts=f.F.Facts();var assets=f.F.Assets;
        f.F.Sql("CREATE TRIGGER reject_duel_manual BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'training manual rollback'); END");
        try{await f.Apply(new LocalDuelTrainingManualCommand(),LocalGameplayStatus.PersistenceFailure);await f.Unchanged(facts,assets);Check.Equal(0u,f.Manuals);Check.Equal(1u,f.Active(2674).Remaining[2]);}
        finally{f.F.Sql("DROP TRIGGER reject_duel_manual");}
        await f.Apply(new LocalDuelTrainingManualCommand(),LocalGameplayStatus.Progressed);
        Check.Equal(1u,f.Manuals);Check.True(f.Active(2674).Remaining.All(n=>n==0));Check.True(f.Active(2674).Receipts.Contains("duel-training:2"));
        string manualKey="duel-manual:2674:"+LocalQuestDuelTraining.AcceptanceKey(f.Active(2674));
        Check.Equal(Hash,f.F.Assets.Receipts[manualKey].Input);Check.Equal(ordinary,Ordinary(f.F.Account.Selected!));
        facts=f.F.Facts();assets=f.F.Assets;
        await f.Apply(new LocalDuelTrainingManualCommand(),LocalGameplayStatus.Progressed);await f.Apply(Trigger(2674,2),LocalGameplayStatus.Progressed);await f.Unchanged(facts,assets);Check.Equal(1u,f.Manuals);
        var staleManual=f.Context();await f.Reconnect();Check.Equal(1u,f.Manuals);Check.True(f.Active(2674).Remaining.All(n=>n==0));
        facts=f.F.Facts();assets=f.F.Assets;
        var expired=await f.Executor(new LocalDuelTrainingManualCommand()).ExecuteAsync(new LocalDuelTrainingManualCommand(),staleManual,default);
        Check.True(expired.Prepared is null);Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)expired.Outcome!).Result);await f.Unchanged(facts,assets);
        await f.Apply(new LocalDuelTrainingManualCommand(),LocalGameplayStatus.Progressed);await f.Unchanged(facts,assets);Check.Equal(1u,f.Manuals);
        f.F.Sql("CREATE TRIGGER reject_duel_claim BEFORE UPDATE OF receipts_json ON local_character_receipts WHEN NEW.receipts_json<>OLD.receipts_json BEGIN SELECT RAISE(ABORT,'training claim rollback'); END");
        try
        {
            await f.Apply(new LocalQuestCompleteCommand(2674),LocalGameplayStatus.PersistenceFailure);await f.Unchanged(facts,assets);
            Check.Equal(1u,f.Manuals);Check.Equal((ushort)9,f.F.Account.Selected!.Gameplay.Progression.Tp);
            Check.True(f.F.Account.Selected.Gameplay.Quests.Active.ContainsKey(2674)&&!f.F.Assets.Receipts.ContainsKey("quest:2674"));
        }
        finally{f.F.Sql("DROP TRIGGER reject_duel_claim");}
        var beforeReward=f.F.Account.Selected!;
        string rewarded=Ordinary(beforeReward with {Gameplay=beforeReward.Gameplay with {Progression=beforeReward.Gameplay.Progression with {Tp=11},DuelSkills=beforeReward.Gameplay.DuelSkills! with {Tp=6}}});
        await ClaimOnce(f,2674,75);Check.Equal(rewarded,Ordinary(f.F.Account.Selected!));
        Check.Equal((ushort)11,f.F.Account.Selected!.Gameplay.Progression.Tp);Check.Equal(0u,f.Manuals);
        Check.Equal(4,f.F.Assets.Receipts.Count);Check.True(f.Training?.Current(f.F.Account)!=true);
        await f.Reconnect();facts=f.F.Facts();assets=f.F.Assets;
        await f.Apply(new LocalQuestCompleteCommand(2674),LocalGameplayStatus.Completed);await f.Unchanged(facts,assets);
        Check.Equal(75UL,f.F.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal((ushort)11,f.F.Account.Selected.Gameplay.Progression.Tp);Check.Equal(0u,f.Manuals);Check.Equal(rewarded,Ordinary(f.F.Account.Selected!));
        foreach(ushort id in new ushort[]{2672,2673,2674})Check.Equal((byte)1,f.F.Account.Selected.Gameplay.Quests.Cleared[id]);
    }
    private static async Task ClaimOnce(Fixture f,ushort id,ulong experience)
    {
        await f.Apply(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);Check.Equal(experience,f.F.Account.Selected!.Gameplay.Progression.Experience);
        Check.True(!f.F.Account.Selected.Gameplay.Quests.Active.ContainsKey(id));Check.True(f.F.Assets.Receipts.ContainsKey("quest:"+id));
        string facts=f.F.Facts();var assets=f.F.Assets;
        await f.Apply(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);await f.Unchanged(facts,assets);
    }
}
