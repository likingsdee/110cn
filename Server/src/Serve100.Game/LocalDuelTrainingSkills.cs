using System.Collections.Immutable;

namespace Serve100.Game;

// This module owns a training projection. The selected character continues to
// own its ordinary saved ranks, shortcuts and point balances.
public sealed record LocalDuelTrainingSkills(Guid Owner,long Epoch,ushort CharacterId,ushort QuestId,
    string ObjectiveHash,string AcceptanceKey,LocalGameplayProfile Profile) : IModuleState
{
    public static LocalDuelTrainingSkills Empty {get;}=new(Guid.Empty,0,0,0,string.Empty,string.Empty,LocalGameplayProfile.Empty);
    public byte Tree {get;init;}
    public bool Current(LocalAccountSnapshot account)
    {
        if(account.Phase!=LocalEntryPhase.Selected||Owner!=account.OwnerGuid||Epoch!=account.Epoch||CharacterId!=account.Selected?.Id
            ||QuestId is not (2672 or 2674)||Tree>1||!Profile.Initialized
            ||account.Selected is not {} character||Profile.Progression.GrowType!=character.Gameplay.Progression.GrowType
            ||!character.Gameplay.Quests.Active.TryGetValue(QuestId,out var active)||active.ObjectiveHash!=ObjectiveHash
            ||active.Receipts is null||active.Remaining.IsDefault||active.Remaining.Length!=3)
            return false;
        try{return LocalQuestDuelTraining.AcceptanceKey(active)==AcceptanceKey;}
        catch(InvalidDataException){return false;}
    }
    public bool Current(LocalAccountSnapshot account,ILocalQuestCatalog quests)
    {
        if(!Current(account)||quests.Get(QuestId) is not {} quest||quest.Hash!=ObjectiveHash||!LocalQuestDuelTraining.Supported(quest))return false;
        try{LocalQuestDuelTraining.ValidateActive(quest,account.Selected!.Gameplay.Quests.Active[QuestId]);return true;}
        catch(InvalidDataException){return false;}
    }
}

public static class LocalDuelTrainingSkillRules
{
    public const ushort Budget=10770;
    public static byte Level(ushort questId)=>questId switch {2672=>35,2674=>50,_=>throw new InvalidDataException("Quest has no training skill scheme")};
    public static LocalGameplayProfile Reset(LocalCharacter character,ushort questId,ILocalSkillCatalog skills)
    {
        byte boundary=Level(questId);
        if(!character.Gameplay.Initialized||character.Job>16||character.Level<50)
            throw new InvalidDataException("Training skills require an initialized eligible character");
        var profile=character.Gameplay with {DuelSkills=null,SkillStyles=null,Skills=skills.Initial(character.Job).Where(row=>Admitted(skills,character.Job,row.Id,boundary)).ToImmutableArray(),
            Progression=character.Gameplay.Progression with {Sp=Budget,Tp=0}};
        LocalSkillsRules.Validate(profile.Skills);
        return LocalSkillsRules.Advance(character.Job,character.Level,profile,profile.Progression.GrowType,new TrainingGrants(skills,boundary));
    }
    public static LocalSkillTrainingPlan Train(byte job,byte characterLevel,ushort questId,LocalGameplayProfile profile,
        byte tree,LocalSkillTrainingRequest request,ILocalSkillCatalog skills)
    {
        byte boundary=Level(questId);
        // Native training compares the static skill requirement with this
        // exclusive boundary. Each rank still uses the real character level.
        if(characterLevel<50||tree>1||request.Tree!=tree||request.Mode!=3||request.Entries.IsDefaultOrEmpty
            ||request.Entries.Any(e=>e is null||skills.Get(job,e.Id) is {} definition&&(definition.UsesTp||definition.RequiredLevel>=boundary)))
            throw new LocalSkillRuleException("Training skills require the current style, mode3 and ordinary SP skills",7);
        var plan=LocalSkillsRules.Train(job,characterLevel,profile,request with {Mode=1},skills);
        if(plan.Tp!=0)throw new InvalidDataException("Training cannot create a TP balance");
        return plan with {Mode=3};
    }
    private static bool Admitted(ILocalSkillCatalog skills,byte job,ushort id,byte boundary)
    {
        var definition=skills.Get(job,id)??throw new LocalSkillRuleException("Initial training skill is absent from character job",21);
        return !definition.UsesTp&&definition.RequiredLevel<boundary;
    }
    private sealed class TrainingGrants(ILocalSkillCatalog source,byte boundary):ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>source.Get(job,id);
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>source.Initial(job);
        public bool SupportsBranch(byte job,byte grow)=>source.SupportsBranch(job,grow);
        public ImmutableArray<LocalSkillDefinition> AutomaticAwakeningSkills(byte job)=>
            source.AutomaticAwakeningSkills(job).Where(row=>Admitted(source,job,row.Id,boundary)).ToImmutableArray();
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)=>
            source.AdvancementGrants(job,level,growType).Where(row=>Admitted(source,job,row.Id,boundary)).ToImmutableArray();
    }
    public static LocalGameplayProfile Swap(byte job,LocalGameplayProfile profile,byte tree,LocalSkillSlotCommand command,ILocalSkillCatalog skills)
    {
        if(tree>1||command.Tree!=tree||command.Mode!=2||command.ContextIndex!=-1)
            throw new LocalSkillRuleException("Training shortcuts require the current style and no alternate context",7);
        return profile with {Skills=LocalSkillsRules.SwapSlots(job,profile,tree,command.Source,command.Destination,skills)};
    }
}

public sealed class LocalDuelTrainingSkillsExecutor(ILocalAssetsStore store,ILocalSkillCatalog skills,
    ILocalQuestCatalog quests,ICommandExecutor inner,bool delegatedCombat) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        bool handled=command is LocalSkillResetCommand {Action:2 or 3}
            or LocalSkillTrainCommand {Request.Mode:3} or LocalSkillSlotCommand {Mode:2};
        if(!handled)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();var previous=context.Snapshot.Get<LocalDuelTrainingSkills>();
        CommandEffect Reject(LocalGameplayStatus status,string? reason=null,ushort error=7)=>new("LocalDuelTrainingSkills",
            new LocalGameplayOutcome(status,account,assets,Error:error,Reason:reason)
            {TrainingSkills=previous?.Current(account,quests)==true?previous:null});
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalGameplayStatus.LeaseLost);
        if(!delegatedCombat||!LocalQuestDuelTraining.Ready(account,context.Snapshot.Get<LocalChannelState>(),
            context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>())
            ||context.Snapshot.Get<LocalArcadeState>() is {Closed:false,Finished:false})
            return Reject(LocalGameplayStatus.Rejected,"Training skills require an idle ready ranked training scene");
        try
        {
            var selected=account.Selected!;
            var candidates=selected.Gameplay.Quests.Active.Where(row=>LocalQuestDuelTraining.IsKnown(row.Key)).ToArray();
            if(candidates.Length!=1||candidates[0].Key is not (2672 or 2674))
                throw new InvalidDataException("Training skills require exactly one supported skill-training quest");
            ushort id=candidates[0].Key;var active=candidates[0].Value;
            var quest=quests.Get(id)??throw new InvalidDataException("Training quest resource is absent");
            LocalQuestDuelTraining.ValidateActive(quest,active);
            string acceptance=LocalQuestDuelTraining.AcceptanceKey(active);
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            LocalDuelTrainingSkills next;LocalSkillTrainingPlan? training=null;LocalGameplayStatus status;var character=selected;
            if(command is LocalSkillResetCommand reset)
            {
                if(reset.Tree>1)throw new LocalSkillRuleException("Unknown training skill style",19);
                var profile=LocalDuelTrainingSkillRules.Reset(selected,id,skills);
                next=new(account.OwnerGuid,account.Epoch,selected.Id,id,quest.Hash,acceptance,profile){Tree=reset.Tree};
                status=LocalGameplayStatus.SkillsReset;
            }
            else
            {
                if(previous is null||!previous.Current(account,quests)||previous.QuestId!=id)
                    throw new InvalidDataException("Training skills must be initialized for this quest acceptance");
                var profile=previous.Profile with {Quests=selected.Gameplay.Quests};
                if(command is LocalSkillTrainCommand train)
                {
                    training=LocalDuelTrainingSkillRules.Train(selected.Job,selected.Level,id,profile,previous.Tree,train.Request,skills);
                    profile=profile with {Skills=training.Skills,Progression=profile.Progression with {Sp=training.Sp,Tp=training.Tp}};
                    character=LocalQuestDuelTraining.Advance(selected,quest,0);
                    status=LocalGameplayStatus.Learned;
                }
                else
                {
                    profile=LocalDuelTrainingSkillRules.Swap(selected.Job,profile,previous.Tree,(LocalSkillSlotCommand)command,skills);
                    status=LocalGameplayStatus.Slotted;
                }
                next=previous with {Profile=profile with {Quests=character.Gameplay.Quests}};
            }
            var write=await store.PrepareGameplayChangeAsync(account,before,character,before,token);
            try{return new("LocalDuelTrainingSkills",Prepared:new LocalGameplayPrepared(write,account,before,character,before,
                (saved,items)=>new LocalGameplayOutcome(status,saved,items,training,QuestId:id,Apply:true)
                    {TrainingSkills=next,AutoAllocation=LocalDuelAutoAllocation.Empty}));}
            catch{write.Dispose();throw;}
        }
        catch(LocalSkillRuleException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message,ex.Code);}
        catch(LocalEntryLeaseException){return Reject(LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalGameplayStatus.Rejected,"Training skills exceed native limits");}
    }
}
