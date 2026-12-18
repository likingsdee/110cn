using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGmAuditInput(string Source,string Version,string Account,Guid Owner,long Epoch,
    ushort Character,Guid OperationId,string Text,LocalGmRequest Request,string ResourceHash,LocalGmGrantIntent? Grant);
public sealed record LocalGmGrantIntent(LocalItemTemplate Template,uint Count,LocalItemAttributes Attributes);
public sealed record LocalGmAuditResult(LocalGmStatus Status,uint Id,uint Count,LocalActiveQuest? Active=null,byte Cleared=0);

/// <summary>GM intents use the existing session owner and shared prepared asset transaction.
/// OperationId identifies one accepted server intent and its audit; another typed //item is a new grant.</summary>
public sealed class LocalGmExecutor(ILocalAssetsStore store,ILocalQuestCatalog quests,Func<uint,LocalItemTemplate?> items,
    LocalGmPolicy policy,ICommandExecutor inner,Func<uint,LocalGiftSpecialProduct?>? specialItems=null,
    Func<uint,LocalGmApcDefinition?>? apcs=null,bool delegatedCombat=false,Func<DateTimeOffset>? clock=null,
    LocalGmWeiyangMailRules? weiyangMail=null,ILocalProgressionCatalog? progression=null,ILocalSkillCatalog? skills=null) : ICommandExecutor
{
    public const string Source="GameMaster",Version="AuthorizedLocalGm/v1";
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalGmMaintenanceCommand maintenance)
            return await LocalGmMaintenanceExecution.ExecuteAsync(store,policy,maintenance,context,token);
        if(command is LocalGmWisdomSupplyCommand supply)
            return await LocalGmWisdomSupplyExecution.ExecuteAsync(store,policy,items,supply,context,token);
        if(command is LocalGmWalletGrantCommand wallet)
            return await LocalGmWalletExecution.ExecuteAsync(store,policy,wallet,context,token);
        if(command is LocalGmMailGrantCommand mail)
            return await LocalGmMailExecution.ExecuteAsync(store,policy,items,mail,context,token,weiyangMail,specialItems);
        if(command is LocalGmCeraGrantCommand cera)
            return await LocalGmCeraExecution.ExecuteAsync(store,policy,cera,context,token);
        if(command is not (LocalGmCommand or LocalGmKillPlanCommand or LocalGmKillActorCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        LocalGmRequest? request=null;
        CommandEffect Result(LocalGmStatus status,string? reason=null)=>new("LocalGm",
            new LocalGmOutcome(status,account,assets,request?.Operation??LocalGmOperation.Kill,request?.Id??0,request?.Count??0,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGmStatus.LeaseLost);
        if(!policy.CanUse(account.Account))return Result(LocalGmStatus.Forbidden,"Account is not authorized for GM commands");
        if(account.Selected is not {Gameplay.Initialized:true} character)return Result(LocalGmStatus.Rejected,"No initialized selected character");
        if(command is LocalGmCommand text&&!LocalGmParser.TryParse(text.Text,out request,out string? issue))return Result(LocalGmStatus.Rejected,issue);
        bool kill=command is LocalGmKillPlanCommand or LocalGmKillActorCommand||request?.Operation==LocalGmOperation.Kill;
        bool apc=request?.Operation==LocalGmOperation.Apc;
        var run=context.Snapshot.Get<LocalDungeonState>();
        var recovery=context.Snapshot.Get<LocalTownRecovery>();
        if(kill||apc)
        {
            if(kill)request=new(LocalGmOperation.Kill);
            if(run is not {Phase:LocalDungeonPhase.Ready,Definition:not null,Room:not null}||!run.Current(account)
                ||run.RunId==Guid.Empty||run.Death is not null||character.Gameplay.Progression.Hp==0
                ||!run.InitializedRooms.Contains((run.Room.X,run.Room.Y))||recovery?.Current(account)==true
                ||context.Snapshot.Get<LocalDungeonSettlementState>()?.Current(account,run)==true)
                return Result(LocalGmStatus.Rejected,"请在副本房间加载完成且角色存活时使用此命令");
            if(apc&&(!delegatedCombat||run.InCinematicLayer))return Result(LocalGmStatus.Rejected,"APC召唤需要开启本地战斗委托，且不能在剧情层使用");
        }
        else
        {
            var channel=context.Snapshot.Get<LocalChannelState>();
            bool specialLobbyReady=request?.Operation==LocalGmOperation.Level
                &&LocalSpecialChannelRules.CanProjectAssets(account,channel)
                &&!(recovery is {SelectorOnly:false} pending&&pending.Current(account))
                &&(run is null||!run.Current(account)||run.Phase is LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting);
            if(!specialLobbyReady&&(run is {Phase:not LocalDungeonPhase.Idle}&&!run.Current(account)
                ||!LocalAssetsRules.CanMove(account,run,recovery)))
                return Result(LocalGmStatus.Rejected,"GM item and quest commands require a ready town");
        }
        try
        {
            // ReadAssets rechecks durable owner, epoch, selected character and revision even for a no-op or plan.
            var candidate=request?.Operation==LocalGmOperation.Item&&assets?.BelongsTo(account)==true?assets:null;
            assets=await store.ReadAssetsAsync(account,candidate,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(apc)return new("LocalGm",LocalGmApcRules.Spawn(account,assets,run!,context.Snapshot.Get<LocalDungeonActorSpace>(),request!,apcs?.Invoke(request!.Id)));
            if(kill)
            {
                ushort first=LocalDungeonNavigation.ActorBase(run!);
                bool memoryLand=run!.Definition!.Id==100000177;
                var live=run.Room!.Monsters.Select((monster,index)=>(monster,Actor:checked((ushort)(first+index))))
                    .Where(row=>(!memoryLand||row.monster.Code!=0)&&!run.DeadActors.Contains(row.Actor));
                if(run.DungeonCleared&&live.Any())
                    return Result(LocalGmStatus.Rejected,"The cleared run's death and reward facts are already frozen");
                if(command is LocalGmKillActorCommand actor)
                {
                    int index=actor.Actor-first;
                    if(actor.RunId!=run!.RunId||index<0||index>=run.Room!.Monsters.Length||run.DeadActors.Contains(actor.Actor))
                        return Result(LocalGmStatus.Rejected,"GM kill actor no longer belongs to this live room");
                    byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor.Actor);
                    BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),character.Id);
                    // The private marker can only be created in Game after the GM policy and owner fence.
                    return await inner.ExecuteAsync(new LocalDungeonDeathCommand(actor.Actor,character.Id,body.ToImmutableArray())
                        {GmAuthorized=true},context,token);
                }
                return new("LocalGm",new LocalGmOutcome(LocalGmStatus.KillPlanned,account,assets,LocalGmOperation.Kill)
                {KillRunId=run.RunId,KillActors=live.OrderBy(row=>row.monster.BlocksRoom).Select(row=>row.Actor).ToImmutableArray()});
            }
            var intent=(LocalGmCommand)command;
            if(!Guid.TryParse(intent.OperationId,out Guid operationId)||operationId==Guid.Empty)
                return Result(LocalGmStatus.Rejected,"GM command has no server intent identity");
            string key=$"gm:{operationId:N}";
            LocalAssetGrant? grant=null;LocalQuestDefinition? quest=null;string resourceHash;
            if(request!.Operation==LocalGmOperation.Item)
            {
                if(items(request.Id) is null && specialItems?.Invoke(request.Id) is {} special)
                    return await LocalGmSpecialExecution.ExecuteAsync(store,account,assets,intent,operationId,request,special,token);
                var template=items(request.Id)??throw new InvalidDataException("Unknown or unsupported prepared item template");
                if(template.TemplateId!=request.Id||!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Prepared item template is invalid");
                byte[] seed=SHA256.HashData(Encoding.UTF8.GetBytes($"gm:{operationId:N}:{request.Id}:{template.ResourceHash}"));
                uint quality=template.Kind==LocalItemKind.Stackable?0:1+BinaryPrimitives.ReadUInt32LittleEndian(seed)%999_999_997;
                // The committed audit owns relative deadlines and quality. Replaying an
                // intent must neither reroll them nor extend their lifetime (even after expiry).
                if(assets.Receipts.TryGetValue(key,out var committed))
                {
                    var saved=JsonSerializer.Deserialize<LocalGmAuditInput>(committed.Input)?.Grant
                        ??throw new InvalidDataException("GM item audit has no frozen grant");
                    grant=new(template,request.Count,saved.Attributes);
                }
                else grant=template.PvfGiftItem || template.CashPackage || template.CashPackageReward
                    ?LocalGiftBoxRules.Grant(template,request.Count,(clock??(()=>DateTimeOffset.UtcNow))(),quality)
                    :new(template,request.Count,new(quality,template.MaximumDurability));resourceHash=template.ResourceHash;
            }
            else if(request.Operation==LocalGmOperation.Level)
            {
                if(progression is null)throw new InvalidDataException("Character progression catalog is unavailable");
                byte targetLevel=checked((byte)request.Id);
                if(targetLevel<1||targetLevel>progression.EffectiveMaxLevel)
                    throw new InvalidDataException($"Target level must be between 1 and {progression.EffectiveMaxLevel}");
                resourceHash=$"gm-level:{targetLevel}:{progression.EffectiveMaxLevel}";
            }
            else
            {
                quest=quests.Get(checked((ushort)request.Id))??throw new InvalidDataException("Unknown quest");
                if(quest.Id!=request.Id)throw new InvalidDataException("Prepared quest identity differs from the requested task");
                LocalGmQuestRules.RequireBranch(character,quest);resourceHash=quest.Hash;
            }
            string input=JsonSerializer.Serialize(new LocalGmAuditInput(Source,Version,account.Account,account.OwnerGuid,account.Epoch,
                character.Id,operationId,intent.Text,request,resourceHash,grant is null?null:new(grant.Template,grant.Count,grant.Attributes)));
            if(assets.Receipts.TryGetValue(key,out var prior))
            {
                if(prior.Key!=key||prior.Input!=input||prior.Revision<=0||prior.Revision>assets.Revision)
                    throw new InvalidDataException("GM intent conflicts with its committed complete input");
                LocalGmStatus expected=request.Operation switch {LocalGmOperation.Item=>LocalGmStatus.Granted,
                    LocalGmOperation.Quest=>LocalGmStatus.QuestAccepted,LocalGmOperation.Level=>LocalGmStatus.LevelSet,_=>LocalGmStatus.QuestCleared};
                var raidAcceptedAt=request.Operation==LocalGmOperation.Quest&&quest?.Kind==LocalQuestKind.RaidPhaseClear
                    ?JsonSerializer.Deserialize<LocalGmAuditResult>(prior.Result)?.Active?.RaidAcceptedAt
                        ??throw new InvalidDataException("GM raid quest audit has no acceptance time")
                    :(DateTimeOffset?)null;
                var expectedResult=new LocalGmAuditResult(expected,request.Id,request.Count,
                    request.Operation==LocalGmOperation.Quest?LocalQuestsRules.InitialActive(quest!,raidAcceptedAt):null,
                    request.Operation==LocalGmOperation.QuestClear2?(byte)1:(byte)0);
                bool contractActivated=request.Operation==LocalGmOperation.Item&&LocalContractRegistry.TryGet(request.Id,out _);
                if(prior.Result!=JsonSerializer.Serialize(expectedResult)||prior.Grants.IsDefault
                    ||request.Operation!=LocalGmOperation.Item&&!prior.Grants.IsEmpty
                    ||request.Operation==LocalGmOperation.Item&&!(contractActivated&&prior.Grants.IsEmpty)&&(prior.Grants.Any(g=>g.InstanceId==Guid.Empty||g.TemplateId!=request.Id
                        ||g.Granted==0||g.Location!=(grant!.Template.AccountCommonInventory?LocalItemRules.CommonInventoryLocation:LocalItemRules.BagLocation(grant.Template))
                        ||!(grant.Template.AccountCommonInventory?g.Slot<LocalItemRules.CommonInventorySlotCount:LocalSharedMaterialRules.GrantSlot(grant.Template,g.Slot)))
                        ||prior.Grants.Select(g=>g.InstanceId).Distinct().Count()!=prior.Grants.Length
                        ||prior.Grants.Aggregate(0UL,(sum,g)=>checked(sum+g.Granted))!=request.Count))
                    throw new InvalidDataException("GM audit result differs from the committed intent");
                return new("LocalGm",new LocalGmOutcome(LocalGmStatus.Replay,account,assets,request.Operation,request.Id,request.Count)
                    {Grants=prior.Grants});
            }
            var nextCharacter=character;LocalGmStatus status;LocalActiveQuest? active=null;byte cleared=0;
            if(request.Operation==LocalGmOperation.Item)status=LocalGmStatus.Granted;
            else if(request.Operation==LocalGmOperation.Level)
            {
                nextCharacter=ApplyGmLevel(character,checked((byte)request.Id),progression!,skills);
                status=LocalGmStatus.LevelSet;
            }
            else if(request.Operation==LocalGmOperation.Quest)
            {
                nextCharacter=LocalGmQuestRules.Accept(character,quest!);status=LocalGmStatus.QuestAccepted;
                active=nextCharacter.Gameplay.Quests.Active.GetValueOrDefault(quest!.Id);
            }
            else
            {
                nextCharacter=LocalGmQuestRules.Clear(character,quest!);status=LocalGmStatus.QuestCleared;
                cleared=nextCharacter.Gameplay.Quests.Cleared[quest!.Id];
            }
            if(ReferenceEquals(nextCharacter,character)&&request.Operation!=LocalGmOperation.Item)
                return new("LocalGm",new LocalGmOutcome(LocalGmStatus.Unchanged,account,assets,request.Operation,request.Id,request.Count));
            string result=JsonSerializer.Serialize(new LocalGmAuditResult(status,request.Id,request.Count,active,cleared));
            var planned=LocalAssetMutations.PlanChange(account,assets,[],grant is null?[]:[grant],new(),new(key,input,result),nextCharacter);
            LocalContractGrantProof? contractGrant=null;
            if(request.Operation==LocalGmOperation.Item&&grant is not null)
                (planned,contractGrant)=LocalContractActivation.ActivateNewInventoryContracts(assets,planned,(clock??(()=>DateTimeOffset.UtcNow))());
            var write=contractGrant is not null
                ?await store.PrepareContractGrantAsync(account,assets,nextCharacter,planned,contractGrant,token)
                :await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,planned);
                var next=write.ProposedAccount;var committed=write.ProposedAssets;
                var replay=request.Operation is LocalGmOperation.Item or LocalGmOperation.Level?null:LocalQuestAcceptReplay.For(next,context.Snapshot.Get<LocalQuestAcceptReplay>()).Forget(quest!.Id);
                var success=new CommandEffect("LocalGm",new LocalGmOutcome(status,next,committed,request.Operation,request.Id,request.Count,Apply:true)
                    {Grants=committed.Receipts[key].Grants,QuestReplay=replay});
                return new("LocalGm",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalGmStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGmStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalGmStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalGmStatus.Rejected,ex.Message);}
        catch(JsonException){return Result(LocalGmStatus.Rejected,"GM audit result is invalid");}
        catch(OverflowException){return Result(LocalGmStatus.Rejected,"GM value exceeds native limits");}
    }

    private static LocalCharacter ApplyGmLevel(
        LocalCharacter character,
        byte targetLevel,
        ILocalProgressionCatalog progression,
        ILocalSkillCatalog? skills)
    {
        if(character.Level==targetLevel)return character;
        var before=character.Gameplay.Progression;
        ulong targetExp=targetLevel<=1?0UL:checked((ulong)Math.Max(0L,progression.ThresholdForNext((byte)(targetLevel-1))));
        long nextSp=before.Sp,nextTp=before.Tp;
        if(targetLevel>character.Level)
        {
            for(byte lv=(byte)(character.Level+1);lv<=targetLevel;lv++)
            {
                nextSp=Math.Min(ushort.MaxValue,nextSp+progression.SkillPointsAtLevel(lv));
                nextTp=Math.Min(ushort.MaxValue,nextTp+progression.TraitPointsAtLevel(lv));
            }
        }
        var nextStats=progression.Growth(character.Job,targetLevel,before.GrowType,character.Stats);
        uint fullHp=(uint)Math.Clamp(nextStats.Values.GetValueOrDefault("hp_max",Math.Max(1,before.Hp)),1,uint.MaxValue);
        uint fullMp=(uint)Math.Clamp(nextStats.Values.GetValueOrDefault("mp_max",Math.Max(1,before.Mp)),1,uint.MaxValue);
        var nextProg=before with
        {
            Experience=targetExp,
            Sp=(ushort)nextSp,
            Tp=(ushort)nextTp,
            Hp=fullHp,
            Mp=fullMp,
            ExperiencePresentation=progression.ExperiencePresentation??before.ExperiencePresentation
        };
        var nextProfile=LocalSkillBuilds.ApplyProgression(character.Gameplay,nextProg);
        byte branch=(byte)(nextProg.GrowType&15);
        if(skills is not null&&(character.Job is 9 or 10||(branch!=0&&skills.SupportsBranch(character.Job,branch))))
            nextProfile=LocalSkillsRules.Advance(character.Job,targetLevel,nextProfile,nextProg.GrowType,skills);
        return character with {Level=targetLevel,Stats=nextStats,Gameplay=nextProfile};
    }
}

public static class LocalGmQuestRules
{
    public static void RequireBranch(LocalCharacter character,LocalQuestDefinition quest)
    {
        if(quest.UnsupportedReason is {} unsupported)throw new InvalidDataException(unsupported);
        if(quest.Kind==LocalQuestKind.Unsupported)throw new InvalidDataException("Quest has no fully prepared character eligibility");
        if(!character.Gameplay.Initialized||quest.Id is 0 or >=30000||quest.Hash is not {Length:64}||!quest.Hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Quest has no valid prepared identity");
        if(quest.Job>=0&&quest.Job!=character.Job||quest.Grow>=0&&quest.Grow!=(character.Gameplay.Progression.GrowType&15)
            ||!quest.Targets.IsEmpty&&!quest.Targets.Any(t=>t.Matches(character))||quest.NonTargets.Any(t=>t.Matches(character)))
            throw new InvalidDataException("Quest character branch does not match");
    }
    public static LocalCharacter Accept(LocalCharacter character,LocalQuestDefinition quest)
    {
        RequireBranch(character,quest);var state=character.Gameplay.Quests;
        if(state.Cleared.GetValueOrDefault(quest.Id)!=0)throw new InvalidDataException("Quest is already cleared");
        if(state.Active.TryGetValue(quest.Id,out var existing)){LocalQuestsRules.ValidateActive(quest,existing);return character;}
        if(state.Active.Count>=LocalQuestsRules.MaximumActiveWithGrowthGuide)throw new InvalidDataException("Active quest capacity is full");
        return character with {Gameplay=character.Gameplay with {Quests=state with {Active=state.Active.Add(quest.Id,LocalQuestsRules.InitialActive(quest))}}};
    }
    // Administrative clear flag only. It does not invent normal completion evidence or award EXP, materials, items or awakening.
    public static LocalCharacter Clear(LocalCharacter character,LocalQuestDefinition quest)
    {
        RequireBranch(character,quest);var state=character.Gameplay.Quests;
        if(state.Cleared.GetValueOrDefault(quest.Id)!=0)return character;
        return character with {Gameplay=character.Gameplay with {Quests=state with {Active=state.Active.Remove(quest.Id),Cleared=state.Cleared.SetItem(quest.Id,1)}}};
    }
}
