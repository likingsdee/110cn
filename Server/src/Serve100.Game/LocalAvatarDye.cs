using System.Collections.Immutable;
using System.Buffers.Binary;

namespace Serve100.Game;

public sealed record LocalAvatarDyeDefinition(LocalItemTemplate Source,byte Grade,short Color);
public sealed record LocalAvatarDyeTarget(uint TemplateId,string ResourceHash,byte Grade,bool Enabled);
public interface ILocalAvatarDyeCatalog
{
    LocalAvatarDyeDefinition? GetDye(uint template);
    LocalAvatarDyeTarget? GetTarget(uint template);
}
public sealed record LocalAvatarDyeCommand(ushort Sequence,ushort SourceSlot,ushort AvatarSlot):SessionCommand;
public sealed record LocalAvatarDyePlan(LocalAvatarDyeCommand Request,long UsedAt,LocalCharacter Character,
    LocalAssetsSnapshot Assets,ILocalAvatarDyeCatalog Catalog,LocalChannelTownScene? TownScene=null);
public enum LocalAvatarDyeStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalAvatarDyeReplay(Guid Owner,long Epoch,int CharacterId,LocalAvatarDyeCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalAvatarDyeOutcome(LocalAvatarDyeStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalAvatarDyeReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAvatarDyeStatus.Used&&Assets is not null&&Replay is not null
        ?[Account,Assets,Replay]:[];
}
public static class LocalAvatarDyeRules
{
    public static LocalAvatarDyePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarDyeCommand request,
        ILocalAvatarDyeCatalog catalog,long now,LocalChannelTownScene? townScene=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var character=account.Selected??throw new InvalidDataException("Dye requires a selected character");
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0||now<=0)
            throw new InvalidDataException("Dye requires a living town character");
        if(request.SourceSlot is not (>=3 and <=8 or >=65 and <=120))
            throw new InvalidDataException("Dye source slot is outside the consumable inventory");
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)
            ??throw new InvalidDataException("Dye source slot is empty");
        var definition=catalog.GetDye(source.Template.TemplateId)??throw new InvalidDataException("Dye resource is unavailable");
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Source)||source.Template.FirstBagSlot!=65||!LocalItemQuickSlots.OpenInventory(source,before)
            ||source.Count==0||source.InstanceId==Guid.Empty||source.Attributes.Locked||!LocalItemRules.OrdinaryNew(source)
            ||!source.Detail.IsEmpty||LocalFixedExpirationPolicy.IsExpired(source,now)
            ||definition.Color is <0 or >47||definition.Grade>3
            ||character.Level<source.Template.MinimumLevel||!LocalItemRules.PermitsJob(source.Template.UsableJobs,character.Job))
            throw new InvalidDataException("Dye source identity or qualification changed");
        LocalSpecialAssetsRules.Validate(character.Gameplay.SpecialAssets);
        var target=character.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==1&&x.Slot==request.AvatarSlot)
            ??throw new InvalidDataException("Dye target is not in the avatar bag");
        var rule=catalog.GetTarget(target.Template.TemplateId)??throw new InvalidDataException("Avatar dye qualification is unavailable");
        if(target.Template.Kind!=LocalSpecialItemKind.Avatar||target.Avatar is not {} detail||target.Attributes.Locked
            ||LocalFixedExpirationPolicy.IsExpired(target,now)||rule.TemplateId!=target.Template.TemplateId
            ||rule.ResourceHash!=target.Template.ResourceHash||!rule.Enabled||detail.Option!=0
            ||detail.Colors.Length is not (0 or 4)
            ||detail.Colors.Length==4&&BinaryPrimitives.ReadInt16LittleEndian(detail.Colors.AsSpan(2,2))!=0
            ||definition.Grade==1&&rule.Grade is not (1 or 2)||definition.Grade==2&&rule.Grade!=3)
            throw new InvalidDataException("Avatar dye target color layers, native grade or permission is unsupported");
        if(definition.Color==0&&(detail.Colors.IsEmpty||BinaryPrimitives.ReadInt16LittleEndian(detail.Colors.AsSpan(0,2))==0))
            throw new InvalidDataException("A color remover requires an existing first-layer color");
        // C490 selects no layer. The verified single-layer family keeps the
        // independent second layer zero; nonzero second layers stay unavailable.
        var color=new byte[4];BinaryPrimitives.WriteInt16LittleEndian(color,definition.Color);
        var changed=target with {Avatar=detail with {Colors=color.ToImmutableArray()}};
        var profile=character.Gameplay with {SpecialAssets=character.Gameplay.SpecialAssets with
            {Items=character.Gameplay.SpecialAssets.Items.Select(x=>x.InstanceId==target.InstanceId?changed:x).ToImmutableArray()}};
        var nextCharacter=character with {Gameplay=profile};
        var next=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:nextCharacter);
        return new(request,now,nextCharacter,next,catalog,townScene);
    }
    public static LocalCharacter RestoreDetails(LocalCharacter changed,LocalCharacter original)=>changed with
        {Gameplay=changed.Gameplay with {SpecialAssets=original.Gameplay.SpecialAssets}};
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarDyePlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt,plan.TownScene);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Dye plan alters unrelated assets, avatar identity or profile");
        LocalAssetsRules.ValidateGameplayPlan(account,before,RestoreDetails(plan.Character,account.Selected!),plan.Assets,townScene:plan.TownScene);
    }
}
public sealed class LocalAvatarDyeExecutor(ILocalAssetsStore store,ILocalAvatarDyeCatalog catalog,ICommandExecutor inner,
    Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAvatarDyeCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAvatarDyeStatus status,string? reason=null)=>new("LocalAvatarDye",new LocalAvatarDyeOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAvatarDyeStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby?lobby:null;
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
            return Reject(LocalAvatarDyeStatus.Rejected,"Dye requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalAvatarDyeReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&replay.Request==use&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalAvatarDyeStatus.Replay,"Dye already applied");
            var plan=LocalAvatarDyeRules.Plan(account,assets,use,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))(),townScene);
            var write=await store.PrepareAvatarDyeAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var success=new CommandEffect("LocalAvatarDye",new LocalAvatarDyeOutcome(LocalAvatarDyeStatus.Used,next,items,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,items.Revision,items.AccountRevision)));
                return new("LocalAvatarDye",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAvatarDyeStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAvatarDyeStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAvatarDyeStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalAvatarDyeStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalAvatarDyeStatus.Rejected,"Dye values exceed supported bounds");}
    }
}
