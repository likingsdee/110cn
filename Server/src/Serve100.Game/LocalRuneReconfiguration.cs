using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public interface ILocalRuneReconfigurationCatalog { LocalItemTemplate? GetSource(uint template); }
public abstract record LocalTalismanUseCommand(ushort Sequence,ushort SourceSlot):SessionCommand
{
    public abstract uint TargetSlot {get;}
}
public sealed record LocalRuneReconfigurationCommand(ushort Sequence,ushort SourceSlot,byte List,uint Reserved,
    uint Action,uint Argument0,uint Argument1):LocalTalismanUseCommand(Sequence,SourceSlot)
{
    public override uint TargetSlot=>Argument0;
}
public sealed record LocalTalismanRerollCommand(ushort Sequence,ushort SourceSlot,ushort Slot,uint ExpectedTemplate)
    :LocalTalismanUseCommand(Sequence,SourceSlot)
{
    public override uint TargetSlot=>Slot;
}
public readonly record struct LocalTalismanCamps(byte First,byte Second,byte Third);
public sealed record LocalRuneReconfigurationPlan(LocalTalismanUseCommand Request,long UsedAt,LocalTalismanCamps Camps,
    LocalCharacter Character,LocalAssetsSnapshot Assets,ILocalRuneReconfigurationCatalog Catalog)
{
    public LocalChannelTownScene? TownScene {get;init;}
}
public enum LocalRuneReconfigurationStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalRuneReconfigurationReplay(Guid Owner,long Epoch,int CharacterId,LocalTalismanUseCommand Request,
    long Revision,long AccountRevision):IModuleState
{
    public string Scene {get;init;}="";
}
public sealed record LocalRuneReconfigurationOutcome(LocalRuneReconfigurationStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null,LocalRuneReconfigurationReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalRuneReconfigurationStatus.Used&&Assets is not null&&Replay is not null
        ?[Account,Assets,Replay]:[];
}
public static class LocalRuneReconfigurationRules
{
    public static LocalRuneReconfigurationPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalRuneReconfigurationCommand request,ILocalRuneReconfigurationCatalog catalog,long now,byte newCamp,LocalChannelTownScene? townScene=null)
    {
        var rune=Target(account,request).Rune??throw new InvalidDataException("Target has no talisman detail");
        var camps=request.Argument1>>16==0?new LocalTalismanCamps(newCamp,rune.Second,rune.Third)
            :new LocalTalismanCamps(rune.First,newCamp,rune.Third);
        return Plan(account,before,request,catalog,now,camps,townScene);
    }
    internal static LocalSpecialAsset Target(LocalAccountSnapshot account,LocalTalismanUseCommand request)
        =>account.Selected?.Gameplay.SpecialAssets.Items.SingleOrDefault(row=>row.Location==46&&row.Slot==request.TargetSlot)
            ??throw new InvalidDataException("Talisman reconfiguration target is not in the talisman bag");
    public static LocalRuneReconfigurationPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalTalismanUseCommand request,ILocalRuneReconfigurationCatalog catalog,long now,LocalTalismanCamps camps,LocalChannelTownScene? townScene=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var character=account.Selected??throw new InvalidDataException("Talisman reconfiguration requires a selected character");
        townScene?.RequireTown(account);
        if(!LocalChannelTownScene.ReadyTown(account,townScene)||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0||now<=0)
            throw new InvalidDataException("Talisman reconfiguration requires a living town character");
        // Native C507 carries the target list46 slot in argument0 and the first or second
        // camp selector in argument1's high word. The low word is a client UI choice;
        // the resource defines a random result, so it never authorizes a requested camp.
        if(request.TargetSlot>LocalRuneAssetsRules.LastBagSlot||camps.First is <1 or >5
            ||camps.Second is <1 or >5||camps.Third is <1 or >5
            ||!LocalRuneAssetsRules.DistinctCamps(camps.First,camps.Second,camps.Third))
            throw new InvalidDataException("Talisman reconfiguration arguments are invalid");
        var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==request.SourceSlot)
            ??throw new InvalidDataException("Talisman reconfiguration source slot is empty");
        var prepared=catalog.GetSource(source.Template.TemplateId)
            ??throw new InvalidDataException("Talisman reconfiguration source resource is unavailable");
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,prepared)||source.Template.FirstBagSlot!=65
            ||!LocalItemQuickSlots.OpenInventory(source,before)||source.Count==0||source.InstanceId==Guid.Empty
            ||source.Attributes.Locked||!LocalItemRules.OrdinaryNew(source)||!source.Detail.IsEmpty
            ||LocalFixedExpirationPolicy.IsExpired(source,now)
            ||character.Level<source.Template.MinimumLevel||!LocalItemRules.PermitsJob(source.Template.UsableJobs,character.Job))
            throw new InvalidDataException("Talisman reconfiguration source identity or qualification changed");
        LocalSpecialAssetsRules.Validate(character.Gameplay.SpecialAssets);
        var target=Target(account,request);
        var rune=target.Rune;var facts=target.Template.Rune;
        if(target.Template.Kind!=LocalSpecialItemKind.RuneTotem||rune is null||facts is null
            ||facts.Job!=character.Job||facts.GrowType!=(character.Gameplay.Progression.GrowType&15)
            ||character.Level<target.Template.MinimumLevel||target.Attributes.Locked
            ||LocalFixedExpirationPolicy.IsExpired(target,now))
            throw new InvalidDataException("Talisman reconfiguration target is locked, expired or from another profession");
        switch(request)
        {
            case LocalTalismanRerollCommand window when window.ExpectedTemplate==target.Template.TemplateId:
                break;
            case LocalRuneReconfigurationCommand {List:0,Reserved:0,Action:180} use when (use.Argument1&0xffff)<=8
                &&camps.Third==rune.Third && (use.Argument1>>16) switch
                {
                    0=>camps.First!=rune.First&&camps.Second==rune.Second,
                    1=>camps.First==rune.First&&camps.Second!=rune.Second,
                    _=>false
                }:
                break;
            default:throw new InvalidDataException("Talisman reconfiguration target or selector changed");
        }
        var changed=target with {Rune=rune with {First=camps.First,Second=camps.Second,Third=camps.Third},
            Core153=target.Core153.SetItem(114,camps.First).SetItem(115,camps.Second).SetItem(116,camps.Third)};
        var profile=character.Gameplay with {SpecialAssets=character.Gameplay.SpecialAssets with
            {Items=character.Gameplay.SpecialAssets.Items.Select(row=>row.InstanceId==target.InstanceId?changed:row).ToImmutableArray()}};
        var nextCharacter=character with {Gameplay=profile};
        var next=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:nextCharacter);
        return new(request,now,camps,nextCharacter,next,catalog){TownScene=townScene};
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalRuneReconfigurationPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt,plan.Camps,plan.TownScene);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Talisman reconfiguration plan changes unrelated assets or character facts");
        LocalAssetsRules.ValidateGameplayPlan(account,before,LocalAvatarDyeRules.RestoreDetails(plan.Character,account.Selected!),plan.Assets);
    }
}
public sealed class LocalRuneReconfigurationExecutor(ILocalAssetsStore store,ILocalRuneReconfigurationCatalog catalog,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalTalismanUseCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalRuneReconfigurationStatus status,string? reason=null)
            =>new("LocalRuneReconfiguration",new LocalRuneReconfigurationOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalRuneReconfigurationStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account);
        if(LocalChannelTownScene.RequiresScene(context)&&townScene is null
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
            return Reject(LocalRuneReconfigurationStatus.Rejected,"Talisman reconfiguration requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            string scene=townScene is {} lobby?$"{lobby.Kind}:{lobby.TownIdentity}":$"town:{account.Selected!.Town}:{account.Selected.Area}";
            if(context.Snapshot.Get<LocalRuneReconfigurationReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&replay.Request==use&&replay.Revision==assets.Revision
                &&replay.AccountRevision==assets.AccountRevision&&replay.Scene==scene)
                return Reject(LocalRuneReconfigurationStatus.Replay,"Talisman reconfiguration already applied");
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            LocalRuneReconfigurationPlan plan;
            if(use is LocalRuneReconfigurationCommand selected)
            {
                var rune=LocalRuneReconfigurationRules.Target(account,use).Rune;
                byte old=(selected.Argument1>>16) switch {0=>rune?.First??0,1=>rune?.Second??0,_=>0};
                if(old is <1 or >5)return Reject(LocalRuneReconfigurationStatus.Rejected,"Talisman camp selector is invalid");
                var current=rune!;
                var excluded=(selected.Argument1>>16)==0
                    ?new byte[]{current.First,current.Second,current.Third}
                    :new byte[]{current.Second,current.First,current.Third};
                byte next=LocalRuneAssetsRules.DrawAvailableCamp(excluded);
                plan=LocalRuneReconfigurationRules.Plan(account,assets,selected,catalog,now,next,townScene);
            }
            else
            {
                byte first=LocalRuneAssetsRules.DrawAvailableCamp([]);
                byte second=LocalRuneAssetsRules.DrawAvailableCamp([first]);
                byte third=LocalRuneAssetsRules.DrawAvailableCamp([first,second]);
                plan=LocalRuneReconfigurationRules.Plan(account,assets,use,catalog,now,new LocalTalismanCamps(first,second,third),townScene);
            }
            var write=await store.PrepareRuneReconfigurationAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var success=new CommandEffect("LocalRuneReconfiguration",new LocalRuneReconfigurationOutcome(LocalRuneReconfigurationStatus.Used,next,items,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,items.Revision,items.AccountRevision){Scene=scene}));
                return new("LocalRuneReconfiguration",Prepared:new LocalDungeonPreparedEffect(write,success,
                    Reject(LocalRuneReconfigurationStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalRuneReconfigurationStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalRuneReconfigurationStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalRuneReconfigurationStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalRuneReconfigurationStatus.Rejected,"Talisman reconfiguration values exceed supported bounds");}
    }
}
