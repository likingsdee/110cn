using System.Collections.Immutable;
namespace Serve100.Game;
public sealed record LocalAutomaticRepairCommand(ushort Sequence):SessionCommand;
public sealed record LocalAutomaticRepairPlan(LocalAutomaticRepairCommand Request,LocalDungeonState? Run,DateTimeOffset At,
    LocalCharacter Character,LocalAssetsSnapshot Assets,ImmutableArray<Guid> Targets,ILocalCommerceCatalog Catalog,
    LocalChannelTownScene? TownScene=null);
public enum LocalAutomaticRepairStatus { Repaired,Unchanged,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalAutomaticRepairReplay(Guid Owner,long Epoch,ushort Character,LocalAutomaticRepairCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalAutomaticRepairOutcome(LocalAutomaticRepairStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalAutomaticRepairReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAutomaticRepairStatus.Repaired&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalAutomaticRepairRules
{
    public static LocalAutomaticRepairPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAutomaticRepairCommand request,
        LocalDungeonState? run,ILocalCommerceCatalog catalog,DateTimeOffset now,LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);var character=account.Selected??throw new InvalidDataException("Automatic repair needs a selected character");
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)&&run?.CurrentSharedRoom(account)!=true
                &&!(run?.Current(account)==true&&run.Client110SpecialLobbyEntry)
            ||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0
            ||run is not null&&run.Phase!=LocalDungeonPhase.Idle&&(!run.Current(account)||run.Phase is not (LocalDungeonPhase.Ready or LocalDungeonPhase.Selecting)))
            throw new InvalidDataException("Automatic repair requires a ready ordinary town or dungeon");
        if(account.Premium.Services.Get(6)<=now.ToUnixTimeSeconds())throw new InvalidDataException("Automatic repair entitlement is inactive");
        var candidates=LocalItemRules.All(before).Where(row=>row.Location is 0 or 3&&row.Template.Kind!=LocalItemKind.Stackable
            &&!LocalItemRules.DurabilityFreeEquipment(row.Template)&&!row.Template.CharmEnergy&&row.Template.MaximumDurability>0).ToArray();
        // Native mode1 is requested only after worn or quick-slot equipment
        // reaches zero. Ordinary damaged bag items alone cannot claim a free use.
        if(!candidates.Any(row=>row.Attributes.Durability==0&&(row.Location==3||row.Location==0&&row.Slot<9)))
            return new(request,run,now,character,before,[],catalog,townScene);
        var targets=candidates.Where(row=>row.Attributes.Durability<row.Template.MaximumDurability).ToArray();
        foreach(var row in targets)
        {
            var resource=catalog.FindRepair(row.Template.TemplateId)??throw new InvalidDataException("Automatic repair target resource is unavailable");
            if(!resource.Matches(row.Template)||row.InstanceId==Guid.Empty||row.Count!=1||!row.Detail.IsEmpty
                ||row.Attributes.ExpiresAt is {} expiry&&expiry<=now.ToUnixTimeSeconds())
                throw new InvalidDataException("Automatic repair target identity or resource changed");
        }
        var usage=LocalCharacterServiceRules.Consume(account,character,6,LocalCharacterServiceRules.AutoRepairDailyLimit,now);
        var ids=targets.Select(row=>row.InstanceId).ToImmutableArray();
        var next=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>ids.Contains(row.InstanceId)
            ?row with {Attributes=row.Attributes with {Durability=row.Template.MaximumDurability}}:row));
        character=character with {Gameplay=character.Gameplay with {CharacterServices=usage}};
        LocalAssetsRules.Validate(next,account with {Selected=character with {Weapon=next.Equipped,Worn=next.Worn}});
        return new(request,run,now,character,next,ids,catalog,townScene);
    }
    public static LocalAssetsSnapshot RestoreTargets(LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalAutomaticRepairPlan plan)
    {
        var originals=LocalItemRules.All(before).Where(row=>plan.Targets.Contains(row.InstanceId)).ToDictionary(row=>row.InstanceId);
        return LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>originals.TryGetValue(row.InstanceId,out var old)?old:row));
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAutomaticRepairPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Run,plan.Catalog,plan.At,plan.TownScene);
        if(!expected.Targets.SequenceEqual(plan.Targets)||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Automatic repair must preserve all unrelated fields and consume exactly one character allowance");
        LocalAssetsRules.ValidateGameplayPlan(account,before,LocalCharacterServiceRules.RestoreUsage(plan.Character,account.Selected!),RestoreTargets(before,plan.Assets,plan),townScene:plan.TownScene);
    }
}
public sealed class LocalAutomaticRepairExecutor(ILocalAssetsStore store,ILocalCommerceCatalog catalog,ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAutomaticRepairCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAutomaticRepairStatus status,string? reason=null)=>new("LocalAutomaticRepair",new LocalAutomaticRepairOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAutomaticRepairStatus.LeaseLost);
        if(context.Snapshot.Get<LocalTownRecovery>() is {} recovery&&recovery.Current(account))return Reject(LocalAutomaticRepairStatus.Rejected,"Town recovery is pending");
        try
        {
            var townScene=LocalChannelTownScene.CaptureTown(context,account);
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            if(context.Snapshot.Get<LocalAutomaticRepairReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.Character==account.Selected!.Id&&replay.Request==request&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalAutomaticRepairStatus.Replay);
            var plan=LocalAutomaticRepairRules.Plan(account,assets,request,context.Snapshot.Get<LocalDungeonState>(),catalog,(clock??(()=>DateTimeOffset.UtcNow))(),townScene);
            if(plan.Targets.IsEmpty)return Reject(LocalAutomaticRepairStatus.Unchanged);
            var write=await store.PrepareAutomaticRepairAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);var next=write.ProposedAccount;var rows=write.ProposedAssets;
                var success=new CommandEffect("LocalAutomaticRepair",new LocalAutomaticRepairOutcome(LocalAutomaticRepairStatus.Repaired,next,rows,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,request,rows.Revision,rows.AccountRevision)));
                return new("LocalAutomaticRepair",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAutomaticRepairStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAutomaticRepairStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAutomaticRepairStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalAutomaticRepairStatus.Rejected,ex.Message);}
    }
}
