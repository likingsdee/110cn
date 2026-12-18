using System.Collections.Immutable;
using System.Buffers.Binary;

namespace Serve100.Game;

public sealed record LocalAvatarConversionDefinition(LocalItemTemplate Source,ImmutableDictionary<uint,uint> Replacements)
{
    public bool AllowsGradeUpgrade {get;init;}
}
public sealed record LocalAvatarConversionTarget(LocalSpecialTemplate Template,byte Grade,bool IsClone=false);
public interface ILocalAvatarConversionCatalog
{
    LocalAvatarConversionDefinition? GetConversion(uint template);
    LocalAvatarConversionTarget? GetTarget(uint template);
}
public sealed record LocalAvatarConversionCommand(ushort Sequence,ushort SourceSlot,ushort AvatarSlot,byte List=0,uint Reserved=0,uint Action=65,uint TargetList=1):SessionCommand;
public sealed record LocalAvatarConversionPlan(LocalAvatarConversionCommand Request,long UsedAt,LocalCharacter Character,
    LocalAssetsSnapshot Assets,ILocalAvatarConversionCatalog Catalog,LocalChannelTownScene? TownScene=null);
public enum LocalAvatarConversionStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalAvatarConversionReplay(Guid Owner,long Epoch,int CharacterId,LocalAvatarConversionCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalAvatarConversionOutcome(LocalAvatarConversionStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalAvatarConversionReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAvatarConversionStatus.Used&&Assets is not null&&Replay is not null
        ?[Account,Assets,Replay]:[];
}
public static class LocalAvatarConversionRules
{
    public static LocalAvatarConversionPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarConversionCommand request,
        ILocalAvatarConversionCatalog catalog,long now,LocalChannelTownScene? townScene=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var character=account.Selected??throw new InvalidDataException("Conversion requires a selected character");
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0||now<=0)
            throw new InvalidDataException("Conversion requires a living town character");
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)
            ??throw new InvalidDataException("Conversion source slot is empty");
        var definition=catalog.GetConversion(source.Template.TemplateId)??throw new InvalidDataException("Conversion resource is unavailable");
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Source)||source.Template.FirstBagSlot!=65||!LocalItemQuickSlots.OpenInventory(source,before)
            ||source.Count==0||source.InstanceId==Guid.Empty||source.Attributes.Locked||!LocalItemRules.OrdinaryNew(source)
            ||!source.Detail.IsEmpty||LocalFixedExpirationPolicy.IsExpired(source,now)
            ||LocalFixedExpirationPolicy.EffectiveResourceExpiration(source.Template) is {} resourceEnd&&resourceEnd<=now
            ||request.List!=0||request.Reserved!=0||request.Action!=65||request.TargetList!=1
            ||character.Level<source.Template.MinimumLevel||!LocalItemRules.PermitsJob(source.Template.UsableJobs,character.Job))
            throw new InvalidDataException("Conversion source identity or qualification changed");
        LocalSpecialAssetsRules.Validate(character.Gameplay.SpecialAssets);
        var target=character.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==1&&x.Slot==request.AvatarSlot)
            ??throw new InvalidDataException("Conversion target is not in the avatar bag");
        if(!definition.Replacements.TryGetValue(target.Template.TemplateId,out uint replacement))
            throw new InvalidDataException("Conversion input is not listed by this ticket's PVF");
        var rule=catalog.GetTarget(target.Template.TemplateId)??throw new InvalidDataException("Conversion input resource is unavailable");
        var output=catalog.GetTarget(replacement)??throw new InvalidDataException("Conversion output resource is unavailable");
        if(target.Template.Kind!=LocalSpecialItemKind.Avatar||target.Avatar is not {} detail||target.Attributes.Locked
            ||target.Attributes.ExpiresAt is not null||detail.Option!=0&&(!rule.IsClone||output.IsClone)||target.Template.WornSlot>7
            ||rule.Template.ResourceHash!=target.Template.ResourceHash||rule.Template.WornSlot!=target.Template.WornSlot
            ||rule.Grade is not (3 or 4)||(output.Grade!=rule.Grade&&!(definition.AllowsGradeUpgrade&&rule.Grade==3&&output.Grade==4))||output.Template.WornSlot!=target.Template.WornSlot
            ||output.Template.Kind!=LocalSpecialItemKind.Avatar||output.Template.ResourceExpiration is not null
            ||output.Template.RelativeLifetimeSeconds!=0||output.Template.DailyDeletion||output.Template.WeeklyDeletionDay is not null
            ||!LocalItemRules.PermitsJob(output.Template.UsableJobs,character.Job)||character.Level<output.Template.MinimumLevel)
            throw new InvalidDataException("Conversion requires a matching permanent unlocked avatar and permanent same-part result");
        // Keep selected ability, sockets, emblems, colors and identity. A clone's
        // copied appearance is not a property of the concrete output avatar.
        var changed=target with {Template=output.Template,Avatar=detail with {Option=output.IsClone?detail.Option:0}};
        var profile=character.Gameplay with {SpecialAssets=character.Gameplay.SpecialAssets with
            {Items=character.Gameplay.SpecialAssets.Items.Select(x=>x.InstanceId==target.InstanceId?changed:x).ToImmutableArray()}};
        var nextCharacter=character with {Gameplay=profile};
        var next=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:nextCharacter,debitTime:DateTimeOffset.FromUnixTimeSeconds(now));
        return new(request,now,nextCharacter,next,catalog,townScene);
    }
    public static LocalCharacter RestoreDetails(LocalCharacter changed,LocalCharacter original)=>changed with
        {Gameplay=changed.Gameplay with {SpecialAssets=original.Gameplay.SpecialAssets}};
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarConversionPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt,plan.TownScene);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Conversion plan alters unrelated assets, avatar identity or profile");
        LocalAssetsRules.ValidateGameplayPlan(account,before,RestoreDetails(plan.Character,account.Selected!),plan.Assets,townScene:plan.TownScene);
    }
}
public sealed class LocalAvatarConversionExecutor(ILocalAssetsStore store,ILocalAvatarConversionCatalog catalog,ICommandExecutor inner,
    Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAvatarConversionCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAvatarConversionStatus status,string? reason=null)=>new("LocalAvatarConversion",new LocalAvatarConversionOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAvatarConversionStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby?lobby:null;
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
            return Reject(LocalAvatarConversionStatus.Rejected,"Conversion requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalAvatarConversionReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&replay.Request==use&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalAvatarConversionStatus.Replay,"Conversion already applied");
            var plan=LocalAvatarConversionRules.Plan(account,assets,use,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))(),townScene);
            var write=await store.PrepareAvatarConversionAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var success=new CommandEffect("LocalAvatarConversion",new LocalAvatarConversionOutcome(LocalAvatarConversionStatus.Used,next,items,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,items.Revision,items.AccountRevision)));
                return new("LocalAvatarConversion",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAvatarConversionStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAvatarConversionStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAvatarConversionStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalAvatarConversionStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalAvatarConversionStatus.Rejected,"Conversion values exceed supported bounds");}
    }
}
