using System.Collections.Immutable;
using System.Buffers.Binary;

namespace Serve100.Game;

public sealed record LocalAvatarAbilityChangeDefinition(LocalItemTemplate Source,byte Grade,bool Inclusive);
public sealed record LocalAvatarAbilityChangeTarget(uint TemplateId,string ResourceHash,byte Grade,ImmutableHashSet<byte> Abilities)
{
    public ImmutableDictionary<byte,ushort> Jobs {get;init;}=ImmutableDictionary<byte,ushort>.Empty;
    public ImmutableDictionary<byte,ushort> Skills {get;init;}=ImmutableDictionary<byte,ushort>.Empty;
}
public interface ILocalAvatarAbilityChangeCatalog
{
    LocalAvatarAbilityChangeDefinition? GetSource(uint template);
    LocalAvatarAbilityChangeTarget? GetTarget(uint template);
    LocalSkillDefinition? GetSkill(byte job,ushort skill)=>null;
}
// Composes already-prepared skill definitions with the resource-only option
// catalog. It owns no player state, cache, or persistence.
public sealed class LocalAvatarAbilityChangeSkillCatalog(ILocalAvatarAbilityChangeCatalog options,ILocalSkillCatalog skills):ILocalAvatarAbilityChangeCatalog
{
    public LocalAvatarAbilityChangeDefinition? GetSource(uint template)=>options.GetSource(template);
    public LocalAvatarAbilityChangeTarget? GetTarget(uint template)=>options.GetTarget(template);
    public LocalSkillDefinition? GetSkill(byte job,ushort skill)=>skills.Get(job,skill);
}
public sealed record LocalAvatarAbilityChangeCommand(ushort Sequence,ushort SourceSlot,uint SourceTemplate,ushort AvatarSlot,uint AvatarTemplate,byte Ability):SessionCommand;
public sealed record LocalAvatarAbilityChangePlan(LocalAvatarAbilityChangeCommand Request,long UsedAt,LocalCharacter Character,
    LocalAssetsSnapshot Assets,ILocalAvatarAbilityChangeCatalog Catalog,LocalChannelTownScene? TownScene=null);
public enum LocalAvatarAbilityChangeStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalAvatarAbilityChangeReplay(Guid Owner,long Epoch,int CharacterId,LocalAvatarAbilityChangeCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalAvatarAbilityChangeOutcome(LocalAvatarAbilityChangeStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalAvatarAbilityChangeReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAvatarAbilityChangeStatus.Used&&Assets is not null&&Replay is not null
        ?[Account,Assets,Replay]:[];
}
public static class LocalAvatarAbilityChangeRules
{
    public static LocalAvatarAbilityChangePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarAbilityChangeCommand request,
        ILocalAvatarAbilityChangeCatalog catalog,long now,LocalChannelTownScene? townScene=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var character=account.Selected??throw new InvalidDataException("Avatar ability change requires a selected character");
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0||now<=0)
            throw new InvalidDataException("Avatar ability change requires a living town character");
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)
            ??throw new InvalidDataException("Avatar ability change source slot is empty");
        var definition=catalog.GetSource(source.Template.TemplateId)??throw new InvalidDataException("Avatar ability change resource is unavailable");
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Source)||source.Template.FirstBagSlot!=65||!LocalItemQuickSlots.OpenInventory(source,before)
            ||source.Count==0||source.InstanceId==Guid.Empty||source.Attributes.Locked||!LocalItemRules.OrdinaryNew(source)
            ||!source.Detail.IsEmpty||LocalFixedExpirationPolicy.IsExpired(source,now)
            ||source.Template.TemplateId!=request.SourceTemplate||definition.Grade>4||request.Ability==255
            ||character.Level<source.Template.MinimumLevel||!LocalItemRules.PermitsJob(source.Template.UsableJobs,character.Job))
            throw new InvalidDataException("Avatar ability change source identity or qualification changed");
        LocalSpecialAssetsRules.Validate(character.Gameplay.SpecialAssets);
        var target=character.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==1&&x.Slot==request.AvatarSlot)
            ??throw new InvalidDataException("Avatar ability change target is not in the avatar bag");
        var rule=catalog.GetTarget(target.Template.TemplateId)??throw new InvalidDataException("Avatar ability change qualification is unavailable");
        if(target.Template.Kind!=LocalSpecialItemKind.Avatar||target.Avatar is null||target.Attributes.Locked
            ||LocalFixedExpirationPolicy.IsExpired(target,now)
            ||rule.TemplateId!=target.Template.TemplateId||request.AvatarTemplate!=target.Template.TemplateId
            ||rule.ResourceHash!=target.Template.ResourceHash||!rule.Abilities.Contains(request.Ability)
            ||!LocalItemRules.PermitsJob(target.Template.UsableJobs,character.Job)
            ||!rule.Jobs.IsEmpty&&(!rule.Jobs.TryGetValue(request.Ability,out ushort jobs)||!LocalItemRules.PermitsJob(jobs,character.Job))
            ||rule.Skills.TryGetValue(request.Ability,out ushort skill)&&!SkillAvailable(character,catalog,skill)
            ||definition.Grade!=0&&(definition.Inclusive?rule.Grade>definition.Grade:rule.Grade!=definition.Grade)
            ||target.Attributes.Durability==request.Ability
            ||BinaryPrimitives.ReadUInt16LittleEndian(target.Core153.AsSpan(11,2))!=target.Attributes.Durability)
            throw new InvalidDataException("Avatar ability target resource, grade, selection or instance is unavailable");
        // AF044 03AFE8D0 updates instance core+28. The existing avatar core decoder
        // maps that selected ability to wire offset11; Option is an unrelated detail.
        byte[] core=target.Core153.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(11,2),request.Ability);
        var changed=target with {Attributes=target.Attributes with {Durability=request.Ability},Core153=core.ToImmutableArray()};
        var profile=character.Gameplay with {SpecialAssets=character.Gameplay.SpecialAssets with
            {Items=character.Gameplay.SpecialAssets.Items.Select(x=>x.InstanceId==target.InstanceId?changed:x).ToImmutableArray()}};
        var nextCharacter=character with {Gameplay=profile};
        var next=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:nextCharacter);
        return new(request,now,nextCharacter,next,catalog,townScene);
    }
    private static bool SkillAvailable(LocalCharacter character,ILocalAvatarAbilityChangeCatalog catalog,ushort skill)
    {
        var definition=catalog.GetSkill(character.Job,skill);
        // Selecting an avatar option is not skill training. Check the class /
        // advancement cap independently of allocated points or current level.
        if(definition is not null)return definition.Cap(byte.MaxValue,character.Gameplay.Progression.GrowType)>0;
        // Old resource-only callers retain their independently known learned
        // choices; missing metadata never authorizes a new unlearned skill.
        return character.Gameplay.Skills.Any(x=>x.Id==skill&&x.Level>0);
    }
    public static LocalCharacter RestoreDetails(LocalCharacter changed,LocalCharacter original)=>changed with
        {Gameplay=changed.Gameplay with {SpecialAssets=original.Gameplay.SpecialAssets}};
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarAbilityChangePlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt,plan.TownScene);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Avatar ability change plan alters unrelated assets, avatar identity or profile");
        LocalAssetsRules.ValidateGameplayPlan(account,before,RestoreDetails(plan.Character,account.Selected!),plan.Assets,townScene:plan.TownScene);
    }
}
public sealed class LocalAvatarAbilityChangeExecutor(ILocalAssetsStore store,ILocalAvatarAbilityChangeCatalog catalog,ICommandExecutor inner,
    Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAvatarAbilityChangeCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAvatarAbilityChangeStatus status,string? reason=null)=>new("LocalAvatarAbilityChange",new LocalAvatarAbilityChangeOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAvatarAbilityChangeStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby?lobby:null;
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
            return Reject(LocalAvatarAbilityChangeStatus.Rejected,"Avatar ability change requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalAvatarAbilityChangeReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&replay.Request==use&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalAvatarAbilityChangeStatus.Replay,"Avatar ability change already applied");
            var plan=LocalAvatarAbilityChangeRules.Plan(account,assets,use,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))(),townScene);
            var write=await store.PrepareAvatarAbilityChangeAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var success=new CommandEffect("LocalAvatarAbilityChange",new LocalAvatarAbilityChangeOutcome(LocalAvatarAbilityChangeStatus.Used,next,items,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,items.Revision,items.AccountRevision)));
                return new("LocalAvatarAbilityChange",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAvatarAbilityChangeStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAvatarAbilityChangeStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAvatarAbilityChangeStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalAvatarAbilityChangeStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalAvatarAbilityChangeStatus.Rejected,"Avatar ability change values exceed supported bounds");}
    }
}
