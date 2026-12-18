using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalMileageItemDefinition(LocalItemTemplate Template,int Amount,ImmutableArray<string> Places);
public interface ILocalMileageItemCatalog { LocalMileageItemDefinition? GetMileageItem(uint id); }
public interface ILocalMileageStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareMileageItemAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalMileageItemPlan plan,CancellationToken token);
}
public sealed record LocalMileageItemCommand(ushort Sequence,ushort Slot,byte List,uint Reserved=0,uint Action=72,uint Argument0=0,uint Argument1=0):SessionCommand;
public sealed record LocalMileageItemPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,LocalMileageItemCommand Request,
    LocalMileageItemDefinition Definition,ILocalTownRoutes Towns,long UsedAt)
{public ILocalMileageItemCatalog? Catalog {get;init;}}
public enum LocalMileageItemStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalMileageItemReplay(string Scene,LocalMileageItemCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalMileageItemOutcome(LocalMileageItemStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    bool Apply=false,string? Reason=null,LocalMileageItemReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalMileageItemRules
{
    public static LocalMileageItemPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalMileageItemCommand request,
        LocalMileageItemDefinition definition,ILocalTownRoutes towns,long now)
    {
        LocalAssetsRules.Validate(before,account);
        var c=account.Selected!;var template=definition.Template;
        if(account.Phase!=LocalEntryPhase.TownReady||now<=0||request.List!=0||request.Action!=72||request.Reserved!=0
            ||request.Argument0!=0||request.Argument1!=0||definition.Amount<=0
            ||!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65||template.LastBagSlot!=120
            ||c.Level<template.MinimumLevel||!LocalItemRules.PermitsJob(template.UsableJobs,c.Job)
            ||!towns.AllowsPosition(c,LocalTownRules.Point(c))||definition.Places.IsDefaultOrEmpty
            ||definition.Places.Any(place=>place is not ("village" or "seria room" or "dont use assult"))
            ||!definition.Places.Contains(towns.IsRoom(c.Town,c.Area)?"seria room":"village"))
            throw new InvalidDataException("Mileage item source action or town qualification is invalid");
        var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==request.Slot)
            ??throw new InvalidDataException("Mileage item source slot is empty");
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,template)||source.InstanceId==Guid.Empty||source.Count==0
            ||source.Attributes.Locked||!LocalItemQuickSlots.OpenInventory(source,before)||!LocalItemRules.OrdinaryNew(source)
            ||LocalFixedExpirationPolicy.IsExpired(source,now/1000)
            ||LocalFixedExpirationPolicy.EffectiveResourceExpiration(template) is {} end&&end<=now/1000)
            throw new InvalidDataException("Mileage item source is locked expired or differs from its frozen resource");
        var next=LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new())
            with {Mileage=LocalMileageRules.AddItem(before.Mileage,definition.Amount)};
        return new(c,next,request,definition,towns,now);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalMileageItemPlan plan)
    {
        var definition=plan.Catalog?.GetMileageItem(plan.Definition.Template.TemplateId)
            ??throw new InvalidDataException("Mileage item proof lacks its frozen resource catalog");
        if(definition.Amount!=plan.Definition.Amount||!definition.Places.SequenceEqual(plan.Definition.Places)
            ||!LocalItemRules.SameBoxSourceTemplate(definition.Template,plan.Definition.Template))
            throw new InvalidDataException("Mileage item proof changes its frozen action source");
        var expected=Plan(account,before,plan.Request,definition,plan.Towns,plan.UsedAt);
        if(!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character})
            ||!LocalItemRules.SameAssets(expected.Assets,plan.Assets))
            throw new InvalidDataException("Mileage item proof changes unrelated assets");
    }
}

public sealed class LocalMileageItemExecutor(ILocalAssetsStore assetsStore,ILocalMileageStore store,ILocalMileageItemCatalog catalog,
    ILocalTownRoutes towns,ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalMileageItemCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var before=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalMileageItemStatus result,string? reason=null)=>new("LocalMileageItem",new LocalMileageItemOutcome(result,account,before,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalMileageItemStatus.LeaseLost);
        if(account.Phase!=LocalEntryPhase.TownReady||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)
            return Reject(LocalMileageItemStatus.Rejected,"Mileage item requires the current ready town owner");
        try
        {
            before=await assetsStore.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            string scene=LocalFatigueItemRules.Scene(account);
            if(context.Snapshot.Get<LocalMileageItemReplay>() is {} replay&&replay.Scene==scene&&replay.Request==request
                &&replay.Revision==before.Revision&&replay.AccountRevision==before.AccountRevision)
                return Reject(LocalMileageItemStatus.Replay,"Mileage item already committed");
            var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==request.Slot)
                ??throw new InvalidDataException("Mileage item source is empty");
            var definition=catalog.GetMileageItem(source.Template.TemplateId)??throw new InvalidDataException("Mileage item resource is unavailable");
            var plan=LocalMileageItemRules.Plan(account,before,request,definition,towns,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))()) with {Catalog=catalog};
            var write=await store.PrepareMileageItemAsync(account,before,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,plan.Character,plan.Assets);
                var result=new LocalMileageItemOutcome(LocalMileageItemStatus.Used,write.ProposedAccount,write.ProposedAssets,true,
                    Replay:new(scene,request,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision));
                return new("LocalMileageItem",Prepared:new LocalDungeonPreparedEffect(write,new("LocalMileageItem",result),Reject(LocalMileageItemStatus.PersistenceFailure,"Mileage item commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalMileageItemStatus.LeaseLost);}
        catch(LocalEntryPersistenceException error){return Reject(LocalMileageItemStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Reject(LocalMileageItemStatus.Rejected,error.Message);}
        catch(OverflowException){return Reject(LocalMileageItemStatus.Rejected,"Mileage exceeds its supported range");}
    }
}
