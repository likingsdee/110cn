using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalEmblemUpgradeCatalog
{
    bool TryResolve(uint embedded,uint material,out uint destination);
    int EmblemColor(uint template);
    ImmutableArray<ushort> EquipmentSocketTypes(ushort wornSlot);
    bool IsTicket(uint template);
}
public sealed record LocalEmblemUpgradeCommand(ushort Sequence,int TargetSlot,int Socket,int MaterialSlot,int TicketSlot):SessionCommand;
public enum LocalEmblemUpgradeStatus {Used,Rejected,LeaseLost,PersistenceFailure}
public sealed record LocalEmblemUpgradePlan(LocalEmblemUpgradeCommand Request,long UsedAt,LocalCharacter Character,
    LocalAssetsSnapshot Assets,ILocalEmblemUpgradeCatalog Catalog,uint OldEmblem,uint NewEmblem,LocalChannelTownScene? TownScene=null);
public sealed record LocalEmblemUpgradeOutcome(LocalEmblemUpgradeStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,short TargetSlot,uint OldEmblem=0,uint NewEmblem=0,string? Reason=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalEmblemUpgradeStatus.Used&&Assets is not null
        ?[Account,Assets]:[];
}
public static class LocalEmblemUpgradeRules
{
    public const uint TicketTemplate=490706394;
    public static LocalEmblemUpgradePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEmblemUpgradeCommand request,ILocalEmblemUpgradeCatalog catalog,long now,LocalChannelTownScene? townScene=null)
    {
        var character=LocalEmblemRules.RequireTownCharacter(account,before,now,"Emblem upgrade",townScene);
        if(request.TargetSlot is <0 or >short.MaxValue||request.MaterialSlot is <0 or >short.MaxValue
            ||request.TicketSlot is <0 or >short.MaxValue||request.Socket is <0 or >1
            ||request.TargetSlot==request.MaterialSlot||request.TargetSlot==request.TicketSlot
            ||request.MaterialSlot==request.TicketSlot)
            throw new InvalidDataException("Emblem upgrade slots or socket are invalid");
        var inventory=LocalItemRules.All(before).ToList();
        var target=inventory.SingleOrDefault(row=>row.Location==0&&row.Slot==request.TargetSlot)
            ??throw new InvalidDataException("Emblem upgrade target slot is empty");
        var material=inventory.SingleOrDefault(row=>row.Location==0&&row.Slot==request.MaterialSlot)
            ??throw new InvalidDataException("Emblem upgrade material slot is empty");
        var ticket=inventory.SingleOrDefault(row=>row.Location==0&&row.Slot==request.TicketSlot)
            ??throw new InvalidDataException("Emblem upgrade ticket slot is empty");
        if(target.Template.Kind!=LocalItemKind.Equipment||target.Raw119.Length!=119
            ||target.Attributes.Locked||LocalFixedExpirationPolicy.IsExpired(target,now))
            throw new InvalidDataException("Emblem upgrade target must be unlocked equipment");
        LocalEmblemRules.RequireEmblemSource(material,now);
        if(LocalFixedExpirationPolicy.EffectiveResourceExpiration(material.Template) is {} materialEnd&&materialEnd<=now
            ||!catalog.IsTicket(ticket.Template.TemplateId))
            throw new InvalidDataException("Emblem upgrade material or ticket is unavailable");
        if(ticket.Template.TemplateId!=TicketTemplate
            ||ticket.Template.Kind!=LocalItemKind.Stackable||ticket.Count==0||ticket.InstanceId==Guid.Empty
            ||ticket.Attributes.Locked||LocalFixedExpirationPolicy.IsExpired(ticket,now)
            ||character.Level<ticket.Template.MinimumLevel||!LocalItemRules.PermitsJob(ticket.Template.UsableJobs,character.Job))
            throw new InvalidDataException("Emblem upgrade ticket is locked, expired or ineligible");
        int sockets=target.Raw119[60];
        var types=catalog.EquipmentSocketTypes(target.Template.WornSlot);
        if(sockets is <1 or >2||types.Length!=sockets||request.Socket>=sockets)
            throw new InvalidDataException("Emblem upgrade target socket layout is unavailable");
        int embedded=BinaryPrimitives.ReadInt32LittleEndian(target.Raw119.AsSpan(61+request.Socket*4,4));
        if(embedded<=0||!catalog.TryResolve(checked((uint)embedded),material.Template.TemplateId,out uint destination)
            ||catalog.EmblemColor(destination)==0
            ||!LocalEmblemRules.Matches(types[request.Socket],catalog.EmblemColor(destination)))
            throw new InvalidDataException("Emblem upgrade source does not match the target socket");
        var raw=target.Raw119.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(61+request.Socket*4,4),checked((int)destination));
        inventory[inventory.IndexOf(target)]=target with {Raw119=raw.ToImmutableArray()};
        var staged=LocalItemRules.WithItems(before,inventory);
        var debits=ImmutableArray.Create(new LocalAssetDebit(material.InstanceId,1,material),
            new LocalAssetDebit(ticket.InstanceId,1,ticket));
        var next=LocalAssetMutations.PlanChange(account,staged,debits,[],new());
        return new(request,now,character,next,catalog,checked((uint)embedded),destination,townScene);
    }
    public static ImmutableHashSet<Guid> SocketedItems(LocalEmblemUpgradePlan plan)
    {
        var row=LocalItemRules.All(plan.Assets).SingleOrDefault(x=>x.Location==0&&x.Slot==plan.Request.TargetSlot);
        return row is null?ImmutableHashSet<Guid>.Empty:ImmutableHashSet.Create(row.InstanceId);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEmblemUpgradePlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt,plan.TownScene);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character})
            ||expected.OldEmblem!=plan.OldEmblem||expected.NewEmblem!=plan.NewEmblem)
            throw new InvalidDataException("Emblem upgrade plan alters unrelated assets or profile");
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets,socketedItems:SocketedItems(plan),townScene:plan.TownScene);
    }
}
public sealed class LocalEmblemUpgradeExecutor(ILocalAssetsStore store,ILocalEmblemUpgradeCatalog catalog,
    ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalEmblemUpgradeCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalEmblemUpgradeStatus status,string? reason=null)=>new("LocalEmblemUpgrade",
            new LocalEmblemUpgradeOutcome(status,account,assets,checked((short)use.TargetSlot),Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalEmblemUpgradeStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby?lobby:null;
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
            return Result(LocalEmblemUpgradeStatus.Rejected,"Emblem upgrade requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            var plan=LocalEmblemUpgradeRules.Plan(account,assets,use,catalog,
                (clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))(),townScene);
            var write=await store.PrepareEmblemUpgradeAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var nextAssets=write.ProposedAssets;
                var success=new CommandEffect("LocalEmblemUpgrade",new LocalEmblemUpgradeOutcome(LocalEmblemUpgradeStatus.Used,
                    next,nextAssets,checked((short)use.TargetSlot),plan.OldEmblem,plan.NewEmblem));
                return new("LocalEmblemUpgrade",Prepared:new LocalDungeonPreparedEffect(write,success,
                    Result(LocalEmblemUpgradeStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalEmblemUpgradeStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalEmblemUpgradeStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalEmblemUpgradeStatus.Rejected,ex.Message);}
        catch(OverflowException){return Result(LocalEmblemUpgradeStatus.Rejected,"Emblem upgrade value exceeds its bounds");}
    }
}
