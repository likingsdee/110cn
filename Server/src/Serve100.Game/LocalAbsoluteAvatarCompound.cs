using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalAbsoluteAvatarInput(ushort Slot,uint TemplateId);
public sealed record LocalAbsoluteAvatarCompoundCommand(ushort Sequence,ushort Source,uint Product,ushort Ability,
    ImmutableArray<LocalAbsoluteAvatarInput> Inputs):SessionCommand;
public sealed record LocalAbsoluteAvatarDefinition(LocalItemTemplate Source,byte Count,byte Grade,ImmutableArray<LocalAvatarBoxProduct> Products);
public interface ILocalAbsoluteAvatarCatalog
{
    LocalAbsoluteAvatarDefinition? Definition(byte job,uint source);
    LocalAvatarCompoundInput? Input(uint id);
}
public sealed record LocalAbsoluteAvatarPlan(LocalAbsoluteAvatarCompoundCommand Request,long Time,uint Seed,
    LocalCharacter Character,LocalAssetsSnapshot Assets,ILocalAbsoluteAvatarCatalog Catalog,LocalChannelTownScene? TownScene=null);
public sealed record LocalAbsoluteAvatarReplay(Guid Owner,long Epoch,int Character,LocalAbsoluteAvatarCompoundCommand Request,
    long Revision,long AccountRevision):IModuleState;
public sealed record LocalAbsoluteAvatarOutcome(LocalAvatarCompoundStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalSpecialAsset? Product=null,string? Reason=null,LocalAbsoluteAvatarReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAvatarCompoundStatus.Used&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalAbsoluteAvatarRules
{
    public static bool SameRequest(LocalAbsoluteAvatarCompoundCommand a,LocalAbsoluteAvatarCompoundCommand b)
        =>a.Sequence==b.Sequence&&a.Source==b.Source&&a.Product==b.Product&&a.Ability==b.Ability&&a.Inputs.SequenceEqual(b.Inputs);
    public static LocalAbsoluteAvatarPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAbsoluteAvatarCompoundCommand request,
        ILocalAbsoluteAvatarCatalog catalog,long time,uint seed,LocalChannelTownScene? townScene=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var c=account.Selected??throw new LocalEntryLeaseException();
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0||c.Job>16||time<=0
            ||request.Ability>=255||request.Inputs.IsDefault||request.Inputs.Length is not (4 or 8)
            ||request.Inputs.Select(x=>x.Slot).Distinct().Count()!=request.Inputs.Length)
            throw new InvalidDataException("Absolute compound requires a living town character and distinct four/eight inputs");
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.Source)
            ??throw new InvalidDataException("Absolute compound source is absent");
        var definition=catalog.Definition(c.Job,source.Template.TemplateId)??throw new InvalidDataException("Absolute compound source catalog is unavailable");
        if(definition.Count!=request.Inputs.Length||definition.Grade is not (1 or 2)
            ||!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Source)||source.Count==0||source.InstanceId==Guid.Empty
            ||source.Attributes.Locked||!LocalItemQuickSlots.OpenInventory(source,before)||!LocalItemRules.OrdinaryNew(source)||!source.Detail.IsEmpty
            ||LocalFixedExpirationPolicy.IsExpired(source,time)
            ||c.Level<source.Template.MinimumLevel||!LocalItemRules.PermitsJob(source.Template.UsableJobs,c.Job))
            throw new InvalidDataException("Absolute compound source, quantity or permission changed");
        var state=c.Gameplay.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        var consumed=new HashSet<Guid>();
        foreach(var input in request.Inputs)
        {
            var row=state.Items.SingleOrDefault(x=>x.Location==1&&x.Slot==input.Slot)
                ??throw new InvalidDataException("Absolute compound input is absent");
            var expected=catalog.Input(input.TemplateId)??throw new InvalidDataException("Absolute compound input resource is unavailable");
            if(row.Template.TemplateId!=input.TemplateId||row.Template.ResourceHash!=expected.Template.ResourceHash||!expected.Allowed
                ||expected.Grade!=definition.Grade||row.Template.Kind!=LocalSpecialItemKind.Avatar||row.Template.WornSlot>7||row.Avatar is null
                ||row.Template.WornSlot!=expected.Template.WornSlot||row.Attributes.Locked||row.Attributes.Binding!=0||row.Attributes.ExpiresAt is not null
                ||row.Template.ResourceExpiration is not null||row.Template.RelativeLifetimeSeconds!=0||row.Template.InitialSealed
                ||row.Template.DailyDeletion||row.Template.WeeklyDeletionDay is not null||!LocalItemRules.PermitsJob(row.Template.UsableJobs,c.Job)
                ||!consumed.Add(row.InstanceId))throw new InvalidDataException("Absolute compound requires the PVF grade of unlocked permanent permitted avatars");
        }
        var product=definition.Products.SingleOrDefault(x=>x.Template.TemplateId==request.Product)
            ??throw new InvalidDataException("Absolute compound output is not in this source's job and generation table");
        if(product.Template.WornSlot>7||!LocalItemRules.PermitsJob(product.Template.UsableJobs,c.Job)||product.ResourcePeriod!=0
            ||product.Template.ResourceExpiration is not null||product.Template.RelativeLifetimeSeconds!=0
            ||!product.Abilities.TryGetValue((byte)request.Ability,out ushort jobs)||!LocalItemRules.PermitsJob(jobs,c.Job))
            throw new InvalidDataException("Absolute compound output ability, part or lifetime is unavailable");
        var remaining=state.Items.Where(x=>!consumed.Contains(x.InstanceId)).ToImmutableArray();
        var grant=LocalGiftSpecialRewards.Avatar(product,(byte)request.Ability,DateTimeOffset.FromUnixTimeSeconds(time),seed);
        var profile=LocalSpecialAssetsRules.PlanGrant(c.Gameplay with {SpecialAssets=state with {Items=remaining}},[grant]);
        var character=c with {Gameplay=profile};
        var next=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:character);
        return new(request,time,seed,character,next,catalog,townScene);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAbsoluteAvatarPlan plan)
    {
        var actual=Plan(account,before,plan.Request,plan.Catalog,plan.Time,plan.Seed,plan.TownScene);
        if(!LocalItemRules.SameAssets(actual.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=actual.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Absolute compound plan changes frozen inputs or output");
    }
}
public sealed class LocalAbsoluteAvatarExecutor(ILocalAssetsStore store,ILocalAbsoluteAvatarCatalog catalog,ICommandExecutor inner,
    Func<uint>? seed=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAbsoluteAvatarCompoundCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAvatarCompoundStatus status,string? reason=null)=>new("LocalAbsoluteAvatar",new LocalAbsoluteAvatarOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAvatarCompoundStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby?lobby:null;
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))return Reject(LocalAvatarCompoundStatus.Rejected,"Absolute compound requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalAbsoluteAvatarReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.Character==account.Selected!.Id&&LocalAbsoluteAvatarRules.SameRequest(replay.Request,request)
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)return Reject(LocalAvatarCompoundStatus.Replay);
            var plan=LocalAbsoluteAvatarRules.Plan(account,assets,request,catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                (seed??(()=>(uint)RandomNumberGenerator.GetInt32(1,999999999)))(),townScene);
            var write=await store.PrepareAbsoluteAvatarCompoundAsync(account,assets,plan,token);
            try
            {
                var actual=write.ProposedAccount.Selected??throw new InvalidDataException("Absolute compound omitted its character");
                if(!LocalSpecialAssetsRules.MatchesSpecialMaterialization(plan.Character.Gameplay,actual.Gameplay)
                    ||!LocalItemRules.SameProfile(actual.Gameplay with {SpecialAssets=plan.Character.Gameplay.SpecialAssets},plan.Character.Gameplay))
                    throw new InvalidDataException("Absolute compound changed its frozen materialization");
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character with {Gameplay=actual.Gameplay},plan.Assets);
                var old=account.Selected!.Gameplay.SpecialAssets.Items.Select(x=>x.InstanceId).ToHashSet();
                var product=actual.Gameplay.SpecialAssets.Items.Single(x=>!old.Contains(x.InstanceId));
                var next=write.ProposedAccount;var proposed=write.ProposedAssets;
                var success=new CommandEffect("LocalAbsoluteAvatar",new LocalAbsoluteAvatarOutcome(LocalAvatarCompoundStatus.Used,next,proposed,product,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,request,proposed.Revision,proposed.AccountRevision)));
                return new("LocalAbsoluteAvatar",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAvatarCompoundStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAvatarCompoundStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAvatarCompoundStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalAvatarCompoundStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalAvatarCompoundStatus.Rejected,"Absolute compound value exceeds bounds");}
    }
}
