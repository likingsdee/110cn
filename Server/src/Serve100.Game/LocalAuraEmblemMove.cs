using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAuraEmblemMoveDefinition(LocalItemTemplate Template,ImmutableArray<string> Places);
public interface ILocalAuraEmblemMoveCatalog
{
    LocalAuraEmblemMoveDefinition? Source {get;}
    LocalAuraEmblemMoveDefinition? SourceFor(uint templateId)=>templateId==LocalAuraEmblemMoveRules.SourceTemplate?Source:null;
    LocalSpecialTemplate? Aura(uint template);
    int EmblemColor(uint template);
}
public interface ILocalAuraEmblemMoveStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareAuraEmblemMoveAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAuraEmblemMovePlan plan,CancellationToken token);
}
// Native1647 carries three slot/reference pairs. References remain opaque, as in native201.
public sealed record LocalAuraEmblemMoveCommand(ushort Sequence,ushort CouponSlot,uint CouponReference,ushort SourceSlot,uint SourceReference,
    ushort DestinationSlot,uint DestinationReference,bool Client110Bridge=false):SessionCommand;
public sealed record LocalAuraEmblemMovePlan(LocalAuraEmblemMoveCommand Request,long UsedAt,LocalCharacter Character,LocalAssetsSnapshot Assets,
    ILocalAuraEmblemMoveCatalog Catalog,ILocalTownRoutes Towns,LocalChannelTownScene? TownScene=null);
public enum LocalAuraEmblemMoveStatus { Used,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalAuraEmblemMoveOutcome(LocalAuraEmblemMoveStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,string? Reason=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAuraEmblemMoveStatus.Used&&Assets is not null?[Account,Assets]:[];
}
public static class LocalAuraEmblemMoveRules
{
    public const uint SourceTemplate=490709660;
    public static LocalAuraEmblemMovePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAuraEmblemMoveCommand request,
        ILocalAuraEmblemMoveCatalog catalog,ILocalTownRoutes towns,long now,LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);
        var c=LocalEmblemRules.RequireTownCharacter(account,before,now,"Aura emblem transfer",townScene);
        if(request.CouponReference is 0 or uint.MaxValue||request.SourceReference is 0 or uint.MaxValue||request.DestinationReference is 0 or uint.MaxValue
            ||request.SourceSlot==request.DestinationSlot||(townScene is null&&!towns.AllowsPosition(c,LocalTownRules.Point(c))))
            throw new InvalidDataException("Aura transfer request has invalid identities or position");
        var coupon=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.CouponSlot)
            ??throw new InvalidDataException("Aura transfer ticket is absent");
        bool is110Scene=request.Client110Bridge||townScene is {IsClient110Scene:true};
        var definition=(is110Scene?catalog.SourceFor(coupon.Template.TemplateId):catalog.Source)
            ??throw new InvalidDataException("Aura transfer ticket resource is unavailable");
        var template=definition.Template;
        uint expectedTemplateId=is110Scene?coupon.Template.TemplateId:SourceTemplate;
        if(template.TemplateId!=expectedTemplateId||!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable
            ||template.FirstBagSlot!=65||template.LastBagSlot!=120||!LocalItemRules.SameBoxSourceTemplate(coupon.Template,template)
            ||coupon.InstanceId==Guid.Empty||coupon.Count==0||coupon.Attributes.Locked||!coupon.Detail.IsEmpty||!LocalItemRules.OrdinaryNew(coupon)
            ||!LocalItemQuickSlots.OpenInventory(coupon,before)||LocalFixedExpirationPolicy.IsExpired(coupon,now)
            ||LocalFixedExpirationPolicy.EffectiveResourceExpiration(template) is {} resourceEnd&&resourceEnd<=now||c.Level<template.MinimumLevel||!LocalItemRules.PermitsJob(template.UsableJobs,c.Job)
            ||definition.Places.IsDefaultOrEmpty||definition.Places.Any(x=>x is not ("village" or "seria room" or "dont use assult"))
            ||(townScene is {IsClient110Scene:true}?!definition.Places.Contains("village")&&!definition.Places.Contains("seria room"):!definition.Places.Contains(towns.IsRoom(c.Town,c.Area)?"seria room":"village")))
            throw new InvalidDataException("Aura transfer ticket is locked expired or unqualified");
        LocalSpecialAssetsRules.Validate(c.Gameplay.SpecialAssets);
        LocalSpecialAsset Require(ushort slot)
        {
            var item=c.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==1&&x.Slot==slot)
                ??throw new InvalidDataException("Aura transfer requires both items in the avatar bag");
            var resource=catalog.Aura(item.Template.TemplateId)??throw new InvalidDataException("Aura transfer item resource is unavailable");
            if(item.Template.Kind!=LocalSpecialItemKind.Avatar||item.Template.WornSlot!=9||item.Avatar is null
                ||item.Attributes.Locked||LocalFixedExpirationPolicy.IsExpired(item,now)
                ||resource.Kind!=LocalSpecialItemKind.Avatar||resource.WornSlot!=9||resource.ResourceHash!=item.Template.ResourceHash
                ||LocalFixedExpirationPolicy.EffectiveResourceExpiration(resource) is {} deadline&&deadline<=now||c.Level<resource.MinimumLevel||!LocalItemRules.PermitsJob(resource.UsableJobs,c.Job))
                throw new InvalidDataException("Aura transfer requires unlocked unexpired matching aura items");
            return item;
        }
        var source=Require(request.SourceSlot);var destination=Require(request.DestinationSlot);
        if(source.InstanceId==destination.InstanceId||source.Avatar!.DetailId==destination.Avatar!.DetailId)
            throw new InvalidDataException("Aura transfer cannot target its material");
        int SourceCount=ValidateSockets(source.Avatar.Sockets,catalog),destinationCount=ValidateSockets(destination.Avatar.Sockets,catalog);
        // Existing aura details own the actual opened layout; acquisition models are never reapplied.
        if(SourceCount==0||destinationCount!=SourceCount)throw new InvalidDataException("Aura transfer needs matching opened socket counts");
        var layout=destination.Avatar.Sockets.ToArray();bool hasEmblem=false;
        for(int i=0;i<SourceCount;i++)
        {
            int id=BinaryPrimitives.ReadInt32LittleEndian(source.Avatar.Sockets.AsSpan(i*6+2,4));
            ushort type=BinaryPrimitives.ReadUInt16LittleEndian(layout.AsSpan(i*6,2));
            if(id>0)
            {
                if(!LocalEmblemRules.Matches(type,catalog.EmblemColor((uint)id)))throw new InvalidDataException("Transferred emblem does not fit destination socket");
                hasEmblem=true;
            }
            BinaryPrimitives.WriteInt32LittleEndian(layout.AsSpan(i*6+2,4),id);
        }
        if(!hasEmblem)throw new InvalidDataException("Material aura has no embedded emblem");
        var changed=destination with {Avatar=destination.Avatar with {Sockets=layout.ToImmutableArray()}};
        var character=c with {Gameplay=c.Gameplay with {SpecialAssets=c.Gameplay.SpecialAssets with {Items=c.Gameplay.SpecialAssets.Items
            .Where(x=>x.InstanceId!=source.InstanceId).Select(x=>x.InstanceId==destination.InstanceId?changed:x).ToImmutableArray()}}};
        var assets=LocalAssetsRules.PlanChange(account,before,[new(coupon.InstanceId,1,coupon)],[],new(),nextCharacter:character);
        return new(request,now,character,assets,catalog,towns,townScene);
    }
    private static int ValidateSockets(ImmutableArray<byte> layout,ILocalAuraEmblemMoveCatalog catalog)
    {
        if(layout.IsDefault||layout.Length%6!=0||layout.Length>30)throw new InvalidDataException("Aura socket layout is malformed");
        int active=0;bool ended=false;
        for(int i=0;i<layout.Length/6;i++)
        {
            ushort type=BinaryPrimitives.ReadUInt16LittleEndian(layout.AsSpan(i*6,2));int id=BinaryPrimitives.ReadInt32LittleEndian(layout.AsSpan(i*6+2,4));
            if(type==0){if(id!=0)throw new InvalidDataException("Closed aura socket holds data");ended=true;continue;}
            if(ended||type is not (1 or 2 or 4 or 8 or 16 or 0xFFEF)||id is 0 or <-1||id>0&&!LocalEmblemRules.Matches(type,catalog.EmblemColor((uint)id)))
                throw new InvalidDataException("Aura socket type or embedded emblem is invalid");
            active++;
        }
        return active;
    }
    public static ImmutableArray<uint> Emblems(LocalSpecialAsset source,LocalSpecialAsset destination)=>new[]{source,destination}
        .Where(x=>x.Avatar is not null).SelectMany(x=>Enumerable.Range(0,x.Avatar!.Sockets.Length/6)
            .Select(i=>BinaryPrimitives.ReadInt32LittleEndian(x.Avatar!.Sockets.AsSpan(i*6+2,4))))
        .Where(x=>x>0).Select(x=>(uint)x).Distinct().ToImmutableArray();
    public static LocalCharacter RestoreDetails(LocalCharacter changed,LocalCharacter original)=>changed with
        {Gameplay=changed.Gameplay with {SpecialAssets=original.Gameplay.SpecialAssets}};
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAuraEmblemMovePlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.Towns,plan.UsedAt,plan.TownScene);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Aura transfer proof changes unrelated assets or destination facts");
        LocalAssetsRules.ValidateGameplayPlan(account,before,RestoreDetails(plan.Character,account.Selected!),plan.Assets,townScene:plan.TownScene);
    }
}
public sealed class LocalAuraEmblemMoveExecutor(ILocalAssetsStore assetsStore,ILocalAuraEmblemMoveStore store,ILocalAuraEmblemMoveCatalog catalog,
    ILocalTownRoutes towns,ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAuraEmblemMoveCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAuraEmblemMoveStatus status,string? reason=null)=>new("LocalAuraEmblemMove",new LocalAuraEmblemMoveOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAuraEmblemMoveStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby?lobby:null;
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
            return Reject(LocalAuraEmblemMoveStatus.Rejected,"Aura transfer requires a ready town");
        try
        {
            assets=await assetsStore.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            var plan=LocalAuraEmblemMoveRules.Plan(account,assets,request,catalog,towns,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))(),townScene);
            var write=await store.PrepareAuraEmblemMoveAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var success=new CommandEffect("LocalAuraEmblemMove",new LocalAuraEmblemMoveOutcome(LocalAuraEmblemMoveStatus.Used,write.ProposedAccount,write.ProposedAssets));
                return new("LocalAuraEmblemMove",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAuraEmblemMoveStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAuraEmblemMoveStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAuraEmblemMoveStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalAuraEmblemMoveStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalAuraEmblemMoveStatus.Rejected,"Aura transfer values exceed supported bounds");}
    }
}
