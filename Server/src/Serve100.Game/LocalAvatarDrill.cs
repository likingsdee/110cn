using System.Collections.Immutable;
using System.Buffers.Binary;

namespace Serve100.Game;

public sealed record LocalAvatarDrillDefinition(LocalItemTemplate Source,byte NativeRestriction);
public sealed record LocalAvatarDrillTarget(LocalSpecialTemplate Template,byte Grade);
public interface ILocalAvatarDrillCatalog
{
    LocalAvatarDrillDefinition? GetDrill(uint template);
    LocalAvatarDrillTarget? GetTarget(uint template);
}
public sealed record LocalAvatarDrillCommand(ushort Sequence,ushort SourceSlot,ushort AvatarSlot,uint AvatarTemplate):SessionCommand
{
    // Only the C44 ticket route can request batch use. C206 remains a single rare-avatar drill.
    public (long Assets,long Account)? TicketSnapshot {get;init;}
    public bool ArtifactTicket => TicketSnapshot.HasValue;
}
public sealed record LocalAvatarDrillPlan(LocalAvatarDrillCommand Request,long UsedAt,LocalCharacter Character,
    LocalAssetsSnapshot Assets,ILocalAvatarDrillCatalog Catalog,LocalChannelTownScene? TownScene=null);
public enum LocalAvatarDrillStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalAvatarDrillReplay(Guid Owner,long Epoch,int CharacterId,LocalAvatarDrillCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalAvatarDrillOutcome(LocalAvatarDrillStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalAvatarDrillReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAvatarDrillStatus.Used&&Assets is not null&&Replay is not null
        ?[Account,Assets,Replay]:[];
}
public static class LocalAvatarDrillRules
{
    public const uint ArtifactTicketId=499951100;

    public static bool NeedsSocketLayout(LocalSpecialAsset row) =>
        row is {Location:1,Template:{Kind:LocalSpecialItemKind.Avatar,WornSlot:<=7},Avatar:{} detail,
            Attributes:{Locked:false,UnlockAt:null}}
        && !detail.Sockets.IsDefault && detail.Sockets.All(b=>b==0);

    private static LocalSpecialAssetsState FillArtifacts(LocalSpecialAssetsState before,ILocalAvatarDrillCatalog catalog,long now)
    {
        var items=before.Items.ToBuilder();
        int changed=0;
        for(int i=0;i<items.Count;i++)
        {
            var target=items[i];
            if(!NeedsSocketLayout(target)||LocalFixedExpirationPolicy.IsExpired(target,now))continue;
            var rule=catalog.GetTarget(target.Template.TemplateId);
            if(rule is not {Grade:4})continue;
            if(rule.Template.TemplateId!=target.Template.TemplateId||rule.Template.ResourceHash!=target.Template.ResourceHash
                ||rule.Template.WornSlot!=target.Template.WornSlot||rule.Template.Kind!=LocalSpecialItemKind.Avatar
                ||rule.Template.InitialAvatarSocketCount is not (2 or 3))
                throw new InvalidDataException("Artifact avatar layout changed");
            var sockets=LocalSpecialAssetsRules.InitialAvatarSockets(rule.Template);
            if(sockets.Length!=30)throw new InvalidDataException("Artifact avatar has no complete socket layout");
            items[i]=target with {Avatar=target.Avatar! with {Sockets=sockets}};
            changed++;
        }
        if(changed==0)throw new InvalidDataException("No eligible artifact avatar");
        return before with {Items=items.ToImmutable()};
    }

    public static LocalAvatarDrillPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarDrillCommand request,
        ILocalAvatarDrillCatalog catalog,long now,LocalChannelTownScene? townScene=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var character=account.Selected??throw new InvalidDataException("Drill requires a selected character");
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0||now<=0)
            throw new InvalidDataException("Drill requires a living town character");
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)
            ??throw new InvalidDataException("Drill source slot is empty");
        var definition=catalog.GetDrill(source.Template.TemplateId)??throw new InvalidDataException("Drill resource is unavailable");
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Source)||source.Template.FirstBagSlot!=65||!LocalItemQuickSlots.OpenInventory(source,before)
            ||source.Count==0||source.InstanceId==Guid.Empty||source.Attributes.Locked||!LocalItemRules.OrdinaryNew(source)
            ||!source.Detail.IsEmpty||LocalFixedExpirationPolicy.IsExpired(source,now)
            ||request.ArtifactTicket!=(source.Template.TemplateId==ArtifactTicketId)
            ||definition.NativeRestriction!=(request.ArtifactTicket?4:2)
            ||character.Level<source.Template.MinimumLevel||!LocalItemRules.PermitsJob(source.Template.UsableJobs,character.Job))
            throw new InvalidDataException("Drill source identity or qualification changed");
        LocalSpecialAssetsRules.Validate(character.Gameplay.SpecialAssets);
        LocalAvatarDrillPlan Complete(LocalSpecialAssetsState special)
        {
            var nextCharacter=character with {Gameplay=character.Gameplay with {SpecialAssets=special}};
            var next=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:nextCharacter);
            return new(request,now,nextCharacter,next,catalog,townScene);
        }
        if(request.ArtifactTicket)
        {
            if(request.AvatarTemplate!=0||request.AvatarSlot!=0||request.TicketSnapshot!=(before.Revision,before.AccountRevision))
                throw new InvalidDataException("Artifact ticket does not take a target");
            return Complete(FillArtifacts(character.Gameplay.SpecialAssets,catalog,now));
        }
        var target=character.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==1&&x.Slot==request.AvatarSlot)
            ??throw new InvalidDataException("Drill target is not in the avatar bag");
        var rule=catalog.GetTarget(target.Template.TemplateId)??throw new InvalidDataException("Avatar drill qualification is unavailable");
        if(target.Template.Kind!=LocalSpecialItemKind.Avatar||target.Avatar is not {} detail||target.Attributes.Locked
            ||LocalFixedExpirationPolicy.IsExpired(target,now)||request.AvatarTemplate!=target.Template.TemplateId
            ||rule.Template.ResourceHash!=target.Template.ResourceHash||rule.Template.WornSlot!=target.Template.WornSlot
            ||rule.Grade!=3||target.Template.WornSlot>7
            ||rule.Template.InitialAvatarSocketCount is <1 or >5)
            throw new InvalidDataException("Drill requires a matching unlocked rare avatar and its PVF socket layout");
        if(!detail.Sockets.IsEmpty&&detail.Sockets.Any(x=>x!=0))
            throw new InvalidDataException("Avatar already has sockets or emblems");
        var sockets=LocalSpecialAssetsRules.InitialAvatarSockets(rule.Template);
        if(sockets.Length!=30)throw new InvalidDataException("Drill target has no complete native socket layout");
        var changed=target with {Avatar=detail with {Sockets=sockets}};
        return Complete(character.Gameplay.SpecialAssets with
            {Items=character.Gameplay.SpecialAssets.Items.Select(x=>x.InstanceId==target.InstanceId?changed:x).ToImmutableArray()});
    }
    public static LocalCharacter RestoreDetails(LocalCharacter changed,LocalCharacter original)=>changed with
        {Gameplay=changed.Gameplay with {SpecialAssets=original.Gameplay.SpecialAssets}};
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarDrillPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt,plan.TownScene);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Drill plan alters unrelated assets, avatar identity or profile");
        LocalAssetsRules.ValidateGameplayPlan(account,before,RestoreDetails(plan.Character,account.Selected!),plan.Assets,townScene:plan.TownScene);
    }
}
public sealed class LocalAvatarDrillExecutor(ILocalAssetsStore store,ILocalAvatarDrillCatalog catalog,ICommandExecutor inner,
    Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAvatarDrillCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAvatarDrillStatus status,string? reason=null)=>new("LocalAvatarDrill",new LocalAvatarDrillOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAvatarDrillStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby?lobby:null;
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
            return Reject(LocalAvatarDrillStatus.Rejected,"Drill requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalAvatarDrillReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&replay.Request==use&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalAvatarDrillStatus.Replay,"Drill already applied");
            var plan=LocalAvatarDrillRules.Plan(account,assets,use,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))(),townScene);
            var write=await store.PrepareAvatarDrillAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var success=new CommandEffect("LocalAvatarDrill",new LocalAvatarDrillOutcome(LocalAvatarDrillStatus.Used,next,items,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,items.Revision,items.AccountRevision)));
                return new("LocalAvatarDrill",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAvatarDrillStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAvatarDrillStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAvatarDrillStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalAvatarDrillStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalAvatarDrillStatus.Rejected,"Drill values exceed supported bounds");}
    }
}
