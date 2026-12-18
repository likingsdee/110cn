using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalContainerCouponSource(LocalItemTemplate Template,bool Cargo,bool Village,bool Seria,bool ForbidScene8);
public interface ILocalContainerCouponCatalog { LocalContainerCouponSource? Source(uint id); }
public sealed record LocalContainerCouponCommand(ushort Sequence,ushort SourceSlot,bool Cargo):SessionCommand;
public sealed record LocalContainerCouponPlan(LocalContainerCouponCommand Request,long UsedAt,
    LocalCharacter Character,LocalAssetsSnapshot Assets,ILocalContainerCouponCatalog Catalog,
    LocalChannelTownScene? TownScene=null);
public enum LocalContainerCouponStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalContainerCouponReplay(Guid Owner,long Epoch,ushort CharacterId,LocalContainerCouponCommand Request,
    long Revision,long AccountRevision):IModuleState;
public sealed record LocalContainerCouponOutcome(LocalContainerCouponStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null,bool Apply=false,LocalContainerCouponReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>!Apply||Assets is null?[]:Replay is null?[Account,Assets]:[Account,Assets,Replay];
}
public static class LocalContainerCouponRules
{
    public static LocalContainerCouponPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalContainerCouponCommand request,ILocalContainerCouponCatalog catalog,long now,LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);
        var character=account.Selected??throw new InvalidDataException("Container coupon requires a selected character");
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||now<=0)
            throw new InvalidDataException("Container coupon requires the ordinary ready bag");
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)
            ??throw new InvalidDataException("Container coupon source is absent");
        var definition=catalog.Source(source.Template.TemplateId)??throw new InvalidDataException("Container coupon source is unsupported");
        if(definition.Cargo!=request.Cargo||!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Template)
            ||source.Attributes.Locked||!LocalItemRules.OrdinaryNew(source)||source.Count==0
            ||!LocalItemRules.Position(source,before)||!LocalItemQuickSlots.OpenInventory(source,before)
            ||LocalFixedExpirationPolicy.IsExpired(source,now)
            ||character.Level<source.Template.MinimumLevel||!LocalItemRules.PermitsJob(source.Template.UsableJobs,character.Job))
            throw new InvalidDataException("Container coupon identity, lifetime or qualification differs");
        var next=LocalAssetsRules.Consume(account,before,new LocalAssetDebit(source.InstanceId,1,source));
        if(request.Cargo)
        {
            if(before.PersonalCargoCapacity is <8 or >=264||(before.PersonalCargoCapacity-8)%16!=0)
                throw new InvalidDataException("Personal cargo cannot advance another native stage");
            next=next with {PersonalCargoCapacity=checked((ushort)(before.PersonalCargoCapacity+16))};
        }
        else
        {
            if(before.BagExpansion>=24||before.BagExpansion%8!=0)
                throw new InvalidDataException("Ordinary inventory is already at its native expansion limit");
            next=next with {BagExpansion=checked((ushort)(before.BagExpansion+8))};
        }
        LocalAssetsRules.Validate(next,account);
        return new(request,now,character,next,catalog,townScene);
    }
    public static LocalAssetsSnapshot RestoreCapacity(LocalAssetsSnapshot before,LocalAssetsSnapshot next)
        =>next with {BagExpansion=before.BagExpansion,PersonalCargoCapacity=before.PersonalCargoCapacity};
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalContainerCouponPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt,plan.TownScene);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Container coupon plan alters unrelated state");
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,RestoreCapacity(before,plan.Assets),townScene:plan.TownScene);
    }
}
public sealed class LocalContainerCouponExecutor(ILocalAssetsStore store,ILocalContainerCouponCatalog catalog,
    ILocalTownRoutes towns,ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalContainerCouponCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalContainerCouponStatus status,string? reason=null)=>new("LocalContainerCoupon",new LocalContainerCouponOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalContainerCouponStatus.LeaseLost);
        try
        {
            var townScene=LocalNativeItemSceneRules.RequireOrdinaryTownOrClient110Lobby(context,account,towns);
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            if(context.Snapshot.Get<LocalContainerCouponReplay>() is {} replay&&replay.Owner==account.OwnerGuid
                &&replay.Epoch==account.Epoch&&replay.CharacterId==account.Selected!.Id&&replay.Request==use
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalContainerCouponStatus.Replay);
            var source=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==use.SourceSlot);
            var definition=source is null?null:catalog.Source(source.Template.TemplateId);
            if(definition is null)throw new InvalidDataException("Container coupon source is unavailable");
            if(townScene is {IsClient110Scene:true})
            {
                if(!definition.Seria&&!definition.Village)throw new InvalidDataException("Container coupon is forbidden in this resource-backed place");
            }
            else
            {
                bool room=towns.IsRoom(account.Selected!.Town,account.Selected.Area);
                if(room?!definition.Seria:!definition.Village)throw new InvalidDataException("Container coupon is forbidden in this resource-backed place");
            }
            var plan=LocalContainerCouponRules.Plan(account,assets,use,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))(),townScene);
            var write=await store.PrepareContainerCouponAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var success=new CommandEffect("LocalContainerCoupon",new LocalContainerCouponOutcome(LocalContainerCouponStatus.Used,next,items,Apply:true,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,items.Revision,items.AccountRevision)));
                return new("LocalContainerCoupon",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalContainerCouponStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalContainerCouponStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalContainerCouponStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalContainerCouponStatus.Rejected,ex.Message);}
    }
}
