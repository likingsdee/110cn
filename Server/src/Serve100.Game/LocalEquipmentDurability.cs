using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalEquipmentDurabilityCommand(ushort Sequence,byte Slot):SessionCommand;
public sealed record LocalEquipmentDurabilityPlan(LocalEquipmentDurabilityCommand Request,LocalDungeonState Run,
    Guid Target,LocalCharacter Character,LocalAssetsSnapshot Assets);
public enum LocalEquipmentDurabilityStatus { Applied,Empty,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalEquipmentDurabilityReplay(Guid Owner,long Epoch,ushort Character,Guid RunId,
    byte X,byte Y,uint Map,Guid Target,LocalEquipmentDurabilityCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalEquipmentDurabilityOutcome(LocalEquipmentDurabilityStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,ushort Slot,string? Reason=null,LocalEquipmentDurabilityReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalEquipmentDurabilityStatus.Applied&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalEquipmentDurabilityRules
{
    public const byte CharmWearSlot=31;
    public static LocalItemAsset? FindQuickSlotCharm(LocalAssetsSnapshot assets)
        =>LocalItemRules.All(assets)
            .Where(row=>row.Location==0&&row.Slot is >=3 and <=8&&row.Template.Kind==LocalItemKind.Equipment
                &&row.Template.WornSlotIsNative&&row.Template.WornSlot==CharmWearSlot
                &&!row.Template.CharmEnergy&&row.Template.MaximumDurability>0)
            .OrderBy(row=>row.Slot)
            .FirstOrDefault();
    public static LocalEquipmentDurabilityPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentDurabilityCommand request,LocalDungeonState run)
    {
        LocalAssetsRules.Validate(before,account);
        var character=account.Selected??throw new InvalidDataException("Durability requires a selected character");
        if(!before.Current(account))throw new LocalEntryLeaseException();
        if(!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready||run.RunId==Guid.Empty||run.Scene is null
            ||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0||run.Death is not null)
            throw new InvalidDataException("Durability requires the current living dungeon owner");
        if(request.Slot==CharmWearSlot)
        {
            var charm=FindQuickSlotCharm(before);
            if(charm is null)return new(request,run,Guid.Empty,character,before);
            if(charm.Count!=1||charm.InstanceId==Guid.Empty||!charm.Detail.IsEmpty)
                throw new InvalidDataException("Durability target is not a supported ordinary worn equipment instance");
            ushort charmRemaining=charm.Attributes.Durability==0?(ushort)0:checked((ushort)(charm.Attributes.Durability-1));
            var charmNext=charmRemaining==charm.Attributes.Durability?before:LocalItemRules.WithItems(before,LocalItemRules.All(before)
                .Select(row=>row.InstanceId==charm.InstanceId?row with {Attributes=row.Attributes with {Durability=charmRemaining}}:row));
            LocalAssetsRules.Validate(charmNext,account with {Selected=character with {Weapon=charmNext.Equipped,Worn=charmNext.Worn}});
            return new(request,run,charm.InstanceId,character,charmNext);
        }
        var target=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==3&&row.Slot==request.Slot)
            ??throw new InvalidDataException("Durability worn slot is empty");
        if(target.Template.Kind==LocalItemKind.Stackable||LocalItemRules.DurabilityFreeEquipment(target.Template)||target.Template.MaximumDurability==0
            ||target.Count!=1||target.InstanceId==Guid.Empty||!target.Detail.IsEmpty)
            throw new InvalidDataException("Durability target is not a supported ordinary worn equipment instance");
        // The native sender performs the wear-frequency roll. Each reported event
        // consumes one point (90CN authoritative-owner reference); never roll again.
        ushort remaining=target.Attributes.Durability==0?(ushort)0:checked((ushort)(target.Attributes.Durability-1));
        var next=remaining==target.Attributes.Durability?before:LocalItemRules.WithItems(before,LocalItemRules.All(before)
            .Select(row=>row.InstanceId==target.InstanceId?row with {Attributes=row.Attributes with {Durability=remaining}}:row));
        // Validate the planned absolute wear projection. The common prepared writer
        // publishes these same mirrors from the committed complete asset rows.
        LocalAssetsRules.Validate(next,account with {Selected=character with {Weapon=next.Equipped,Worn=next.Worn}});
        return new(request,run,target.InstanceId,character,next);
    }
    public static LocalAssetsSnapshot RestoreTarget(LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalEquipmentDurabilityPlan plan)
    {
        if(plan.Target==Guid.Empty)return next;
        var original=LocalItemRules.All(before).Single(row=>row.InstanceId==plan.Target);
        return LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==plan.Target?original:row));
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEquipmentDurabilityPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Run);
        if(expected.Target!=plan.Target||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Durability plan changes unrelated equipment, wallet or character facts");
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,RestoreTarget(before,plan.Assets,plan));
    }
}
public sealed class LocalEquipmentDurabilityExecutor(ILocalAssetsStore store,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalEquipmentDurabilityCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalEquipmentDurabilityStatus status,string? reason=null)=>new("LocalEquipmentDurability",new LocalEquipmentDurabilityOutcome(status,account,assets,use.Slot,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalEquipmentDurabilityStatus.LeaseLost);
        if(context.Snapshot.Get<LocalDungeonState>() is not {} run||context.Snapshot.Get<LocalTownRecovery>() is {} recovery&&recovery.Current(account))
            return Reject(LocalEquipmentDurabilityStatus.Rejected,"Durability has no ready dungeon owner");
        try
        {
            assets=await store.ReadAssetsAsync(account,assets?.BelongsTo(account)==true?assets:null,token);token.ThrowIfCancellationRequested();
            var plan=LocalEquipmentDurabilityRules.Plan(account,assets,use,run);
            var scene=run.Scene!;
            // One bounded immediate-replay marker. Different sequences on the same
            // slot are distinct native wear events, including consecutive requests.
            if(context.Snapshot.Get<LocalEquipmentDurabilityReplay>() is {} old&&old.Owner==account.OwnerGuid&&old.Epoch==account.Epoch
                &&old.Character==account.Selected!.Id&&old.RunId==run.RunId&&old.X==scene.X&&old.Y==scene.Y&&old.Map==scene.MapId
                &&old.Target==plan.Target&&old.Request==use&&old.Revision==assets.Revision&&old.AccountRevision==assets.AccountRevision)
                return Reject(LocalEquipmentDurabilityStatus.Replay);
            if(LocalItemRules.SameAssets(plan.Assets,assets))return Reject(LocalEquipmentDurabilityStatus.Empty);
            var write=await store.PrepareEquipmentDurabilityAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var rows=write.ProposedAssets;
                var replay=new LocalEquipmentDurabilityReplay(next.OwnerGuid,next.Epoch,next.Selected!.Id,run.RunId,scene.X,scene.Y,scene.MapId,plan.Target,use,rows.Revision,rows.AccountRevision);
                var success=new CommandEffect("LocalEquipmentDurability",new LocalEquipmentDurabilityOutcome(LocalEquipmentDurabilityStatus.Applied,next,rows,use.Slot,Replay:replay));
                return new("LocalEquipmentDurability",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalEquipmentDurabilityStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalEquipmentDurabilityStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalEquipmentDurabilityStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalEquipmentDurabilityStatus.Rejected,ex.Message);}
    }
}
