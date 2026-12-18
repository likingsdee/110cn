using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

public sealed record LocalFatigueItemDefinition(LocalItemTemplate Template,ushort Amount,byte MaximumLevel,
    uint CooldownMilliseconds,uint? CooldownGroup,ImmutableArray<string> UsablePlaces)
{
    public byte DailyLimit { get; init; }
    public bool ConsumeSource { get; init; }=true;
}
public sealed record LocalFatigueItemUse(long Day,byte Count);
public sealed partial record LocalGameplayProfile
{
    public ImmutableDictionary<uint,LocalFatigueItemUse> FatigueItemUses { get; init; }=ImmutableDictionary<uint,LocalFatigueItemUse>.Empty;
}
public interface ILocalFatigueItemCatalog { LocalFatigueItemDefinition? GetFatigueItem(uint template); }
public sealed record LocalFatigueItemCommand(ushort Sequence,ushort Slot,byte List,uint Reserved0=0,
    uint Action=58,uint Reserved1=0,uint Reserved2=0) : SessionCommand;
public enum LocalFatigueItemStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
// Diagnostic facts only: null means no selected source or no completed catalog lookup.
// A null catalog result cannot distinguish missing resources from another action owner.
public enum LocalFatigueItemDiagnosticCode { ValidationRejected,SourceSlotEmpty,CatalogDefinitionUnavailable }
public sealed record LocalFatigueItemDiagnostic(uint? ItemKeyId,uint Action,bool? DefinitionPresent,LocalFatigueItemDiagnosticCode Code)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SubReason { get; init; }
}
public sealed record LocalFatigueItemReplay(string Scene,LocalFatigueItemCommand Request,long Revision,long AccountRevision) : IModuleState;
public sealed record LocalFatigueItemOutcome(LocalFatigueItemStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null,bool Apply=false,LocalFatigueItemReplay? Replay=null) : IModuleOutcome
{
    public LocalFatigueItemDiagnostic? Diagnostic { get; init; }
    public bool RefreshDayOnRejection { get; init; }
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public sealed record LocalFatigueItemPlan(LocalCharacter Character,LocalAssetsSnapshot Assets);

public static class LocalFatigueItemRules
{
    public const ushort NativeMaximum=156;
    // Shared by use, discard and daily retirement so an already granted bottle
    // keeps all its lifecycle operations after this fatigue-only policy update.
    public static bool SameSource(LocalItemTemplate saved,LocalItemTemplate prepared,LocalFatigueItemDefinition? definition)
    {
        if(LocalItemRules.SameBoxSourceTemplate(saved,prepared))
            return true;
        if(definition is null||definition.Template!=prepared
            ||saved.ResourceHash is not {Length:64} oldHash||!oldHash.All(Uri.IsHexDigit))
            return false;
        // 100-cap unlimited refresh (DailyLimit==0 && Cooldown==0) or 110CN runtime (DisableFixedExpirations)
        // allows already-granted bottles of the exact same template to survive PVF ResourceHash updates,
        // while still forbidding any cross-template or structural field mismatch.
        if(definition is not {DailyLimit:0,CooldownMilliseconds:0}&&!LocalFixedExpirationPolicy.DisableFixedExpirations)
            return false;
        var normalized=saved with
        {
            ResourceHash=prepared.ResourceHash,
            TradePolicy=saved.TradePolicy is {} tp&&prepared.TradePolicy is not null
                ?tp with {ResourceHash=prepared.ResourceHash}:saved.TradePolicy
        };
        return LocalItemRules.SameBoxSourceTemplate(normalized,prepared);
    }
    internal static string? SourceQualificationFailure(LocalItemAsset source,LocalAssetsSnapshot before,
        LocalFatigueItemDefinition definition,long now)
    {
        var template=definition.Template;
        if(!SameSource(source.Template,template,definition))
            return "SourceTemplateMismatch";
        if(source.InstanceId==Guid.Empty||source.Count==0)
            return "EmptyOrUncommittedSource";
        if(!LocalItemQuickSlots.OpenInventory(source,before))
            return "SourceSlotNotOpen";
        if(source.Attributes.Locked)
            return "SourceLocked";
        if(LocalFixedExpirationPolicy.EffectiveExpiry(source) is {} expiry&&expiry<=now/1000)
            return "SourceExpired";
        if(LocalFixedExpirationPolicy.EffectiveResourceExpiration(template) is {} resourceExpiry&&resourceExpiry<=now/1000)
            return "ResourceExpired";
        bool lifetime=LocalFixedExpirationPolicy.EffectiveResourceExpiration(template) is not null||template.RelativeLifetimeSeconds!=0
            ||template.DailyDeletion||template.WeeklyDeletionDay is not null||LocalFixedExpirationPolicy.EffectiveMonthlyDeletion(template);
        bool legacyNoExpiry=lifetime&&source.Attributes.ExpiresAt is null
            &&LocalFixedExpirationPolicy.DisableFixedExpirations
            &&source.Raw119.Length==119
            &&source.Raw119[56]==0&&source.Raw119[57]==0&&source.Raw119[58]==0&&source.Raw119[59]==0;
        if(lifetime&&source.Attributes.ExpiresAt is null&&!legacyNoExpiry)
            return "MissingLifetimeExpiry";
        if(!source.Detail.IsEmpty)
            return "UnexpectedDetail";
        var coreCandidate=LocalInventorySortRules.WithoutBagSortLock(source);
        if(legacyNoExpiry)
            coreCandidate=coreCandidate with
            {
                Template=coreCandidate.Template with
                {
                    ResourceExpiration=null,
                    RelativeLifetimeSeconds=0,
                    DailyDeletion=false,
                    WeeklyDeletionDay=null,
                    FatigueTimeMonthlyDeletion=false
                }
            };
        if(!LocalItemRules.OrdinaryNew(coreCandidate))
            return "NonOrdinaryCore";
        return null;
    }
    public static bool CanUse(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery,LocalChannelTownScene? townScene=null)
        =>LocalChannelTownScene.ReadyTown(account,townScene)&&(run is null||run.Phase==LocalDungeonPhase.Idle)
            &&!(recovery is {SelectorOnly:false} pending&&pending.Current(account))&&account.Selected is {Gameplay.Initialized:true} c
            &&c.Gameplay.Progression.Hp>0;
    public static string Scene(LocalAccountSnapshot account)
        =>$"{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}";

    public static LocalFatigueItemPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalFatigueItemCommand use,LocalFatigueItemDefinition definition,ILocalTownRoutes towns,long now,
        LocalDungeonState? run=null,LocalTownRecovery? recovery=null,LocalChannelTownScene? townScene=null)
    {
        var c=account.Selected??throw new InvalidDataException("Fatigue item requires a selected character");
        if(!CanUse(account,run,recovery,townScene))throw new InvalidDataException("Fatigue item requires a living character in a ready town");
        var template=definition.Template;
        if(now<=0||use.List!=0||use.Action!=58||use.Reserved0!=0||use.Reserved1!=0||use.Reserved2!=0
            ||!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable
            ||template.FirstBagSlot!=65||template.LastBagSlot!=120||template.ResourceHash is not {Length:64}
            ||!template.ResourceHash.All(Uri.IsHexDigit)||definition.Amount is 0 or >NativeMaximum
            ||definition.CooldownMilliseconds>int.MaxValue||definition.MaximumLevel<template.MinimumLevel
            ||definition.MaximumLevel>110||c.Level<template.MinimumLevel||c.Level>definition.MaximumLevel
            ||!LocalItemRules.PermitsJob(template.UsableJobs,c.Job))
            throw new InvalidDataException("Fatigue item identity, arguments, level or job are not qualified");
        var placeCharacter=townScene?.TownCharacter(account)??c;
        string place=(townScene is null?towns.IsRoom(c.Town,c.Area):townScene.IsSeriaRoom)?"seria room":"village";
        if(!towns.AllowsPosition(placeCharacter,LocalTownRules.Point(placeCharacter))||definition.UsablePlaces.IsDefaultOrEmpty
            ||definition.UsablePlaces.Any(p=>p is not ("village" or "seria room"))||!definition.UsablePlaces.Contains(place))
            throw new InvalidDataException("Fatigue item cannot be used in this town scene");
        var source=LocalItemRules.All(before).SingleOrDefault(i=>i.Location==0&&i.Slot==use.Slot)
            ??throw new InvalidDataException("Fatigue item source slot is empty");
        // A fatigue-only PVF policy update may retire use limits without changing
        // the intact acquisition core. Keep already granted bottles and their UID,
        // binding and frozen expiry; no other template field may change.
        if(SourceQualificationFailure(source,before,definition,now) is not null)
            throw new InvalidDataException("Fatigue item source, frozen resource, lifetime, lock or core is not qualified");
        string key=definition.CooldownGroup is {} group?$"group:{group}":$"item:{template.TemplateId}";
        var cooldowns=c.Gameplay.PotionCooldowns;
        if(cooldowns is null||cooldowns.Count>4096||cooldowns.Any(p=>p.Value<0||p.Key.Length>32||!ValidKey(p.Key)))
            throw new InvalidDataException("Saved consumable cooldown state is invalid");
        if(definition.CooldownMilliseconds>0&&cooldowns.GetValueOrDefault(key)>now)
            throw new InvalidDataException("Fatigue item cooldown has not elapsed");
        // Refresh the existing daily owner and sync black-diamond effective fatigue limit
        // before applying the eligibility check. A rollover cannot turn a full bar into a paid use.
        var progression=LocalProgressionRules.SyncFatigue(c.Gameplay.Progression,before.Premium,DateTimeOffset.FromUnixTimeMilliseconds(now));
        uint cap=Math.Min((uint)LocalPremiumRules.BlackDiamondFatigueLimit,progression.FatigueLimit);
        uint restored=(uint)progression.Fatigue+definition.Amount;
        bool refillToCap=template.TemplateId==490000031u
            &&definition is {DailyLimit:0,CooldownMilliseconds:0}
            &&(definition.Amount==1||definition.Amount==NativeMaximum&&LocalFixedExpirationPolicy.DisableFixedExpirations);
        if(refillToCap)
        {
            if(progression.Fatigue>=cap)
                throw new InvalidDataException("Fatigue item would exceed the native maximum or saved fatigue limit");
            restored=cap;
        }
        else if(restored>cap||restored>progression.FatigueLimit)
            throw new InvalidDataException("Fatigue item would exceed the native maximum or saved fatigue limit");
        var uses=c.Gameplay.FatigueItemUses;
        if(definition.DailyLimit>0)
        {
            long day=LocalProgressionRules.DayKey(DateTimeOffset.FromUnixTimeMilliseconds(now));
            if(uses is null||uses.Count>4096||uses.Any(p=>p.Key is 0 or uint.MaxValue||p.Value is null||p.Value.Day<=0))
                throw new InvalidDataException("Saved fatigue item use counts are invalid");
            var old=uses.GetValueOrDefault(template.TemplateId);
            if(old is not null&&old.Day>day)throw new InvalidDataException("Fatigue item use day is ahead of the server calendar");
            byte count=old?.Day==day?old.Count:(byte)0;
            if(count>=definition.DailyLimit)throw new InvalidDataException("Fatigue item daily use limit has been reached");
            // Per-character/template daily policy shares the fatigue 06:00 boundary.
            // Keep future rows fail-closed; expired rows have no remaining entitlement.
            uses=uses.Where(p=>p.Value.Day>=day).ToImmutableDictionary();
            if(uses.Count>=4096&&!uses.ContainsKey(template.TemplateId))throw new InvalidDataException("Fatigue item use count capacity is full");
            uses=uses.SetItem(template.TemplateId,new(day,checked((byte)(count+1))));
        }
        cooldowns=cooldowns.Where(p=>p.Value>now).ToImmutableDictionary();
        if(definition.CooldownMilliseconds>0)
        {
            if(cooldowns.Count>=4096&&!cooldowns.ContainsKey(key))throw new InvalidDataException("Consumable cooldown capacity is full");
            cooldowns=cooldowns.SetItem(key,checked(now+definition.CooldownMilliseconds));
        }
        var next=c with {Gameplay=c.Gameplay with
            {Progression=progression with {Fatigue=(ushort)restored},PotionCooldowns=cooldowns,FatigueItemUses=uses}};
        var assets=LocalAssetMutations.PlanChange(account,before,
            definition.ConsumeSource?[new(source.InstanceId,1,source)]:[],[],new(),nextCharacter:next,
            debitTime:DateTimeOffset.FromUnixTimeMilliseconds(now));
        return new(next,assets);
    }
    private static bool ValidKey(string key)
    {
        int at=key.StartsWith("group:",StringComparison.Ordinal)?6:key.StartsWith("item:",StringComparison.Ordinal)?5:-1;
        return at>0&&uint.TryParse(key.AsSpan(at),NumberStyles.None,CultureInfo.InvariantCulture,out _);
    }
}

public sealed class LocalFatigueItemExecutor(ILocalAssetsStore store,ILocalFatigueItemCatalog catalog,
    ILocalTownRoutes towns,ICommandExecutor inner,Func<long>? clock=null) : ICommandExecutor
{
    private long Now()=>clock?.Invoke()??DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private async ValueTask<CommandEffect> RefreshDayAsync(LocalHeartbeatCommand heartbeat,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account?.Selected is not {Gameplay.Initialized:true} character||heartbeat.FatigueCharacter!=character.Id
            ||!LocalEntryRules.Owns(account,context.SessionId))
            return await inner.ExecuteAsync(heartbeat,context,token);
        var now=DateTimeOffset.FromUnixTimeMilliseconds(Now());
        var progression=character.Gameplay.Progression;
        bool limitOutOfSync=progression.FatigueLimit!=LocalPremiumRules.EffectiveFatigueLimit(account.Premium,now);
        if(progression.FatigueDay>=LocalProgressionRules.DayKey(now)&&!limitOutOfSync)
            return await inner.ExecuteAsync(heartbeat,context,token);

        var cached=context.Snapshot.Get<LocalAssetsSnapshot>();
        var before=await store.ReadAssetsAsync(account,cached?.BelongsTo(account)==true?cached:null,token);
        var synced=LocalProgressionRules.SyncFatigue(progression,before.Premium,now);
        if(synced==progression)
            return await inner.ExecuteAsync(heartbeat,context,token);
        var restored=character with {Gameplay=character.Gameplay with {Progression=synced}};
        var write=await store.PrepareGameplayChangeAsync(account,before,restored,before,token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,before,restored,before);
            var committed=new LocalEntryOutcome(LocalEntryStatus.Heartbeat,write.ProposedAccount,true)
                {RefreshedFatigueAssets=write.ProposedAssets};
            return new("LocalDailyFatigue",Prepared:new LocalDungeonPreparedEffect(write,new("LocalDailyFatigue",committed),
                new("LocalDailyFatigue",new LocalEntryOutcome(LocalEntryStatus.PersistenceFailure,account))));
        }
        catch{write.Dispose();throw;}
    }

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalHeartbeatCommand {FatigueCharacter:not null} heartbeat)return await RefreshDayAsync(heartbeat,context,token);
        if(command is not LocalFatigueItemCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
        var diagnostic=new LocalFatigueItemDiagnostic(null,use.Action,null,LocalFatigueItemDiagnosticCode.ValidationRejected);
        bool refreshDay=false;
        CommandEffect Reject(LocalFatigueItemStatus status,string? reason=null)=>new("LocalFatigueItem",
            new LocalFatigueItemOutcome(status,account,assets,reason)
                {Diagnostic=status==LocalFatigueItemStatus.Rejected?diagnostic:null,
                    RefreshDayOnRejection=status==LocalFatigueItemStatus.Rejected&&refreshDay});
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalFatigueItemStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account);
        if(LocalChannelTownScene.RequiresScene(context)&&townScene is null
            ||!LocalFatigueItemRules.CanUse(account,run,recovery,townScene))return Reject(LocalFatigueItemStatus.Rejected,"Fatigue item requires a living character in a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,assets?.BelongsTo(account)==true?assets:null,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            string scene=LocalFatigueItemRules.Scene(account)+":"+townScene?.TownIdentity;
            if(context.Snapshot.Get<LocalFatigueItemReplay>() is {} replay&&replay.Scene==scene&&replay.Request==use
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalFatigueItemStatus.Replay,"Already applied; return authoritative fatigue without debiting the native source twice");
            var source=LocalItemRules.All(assets).SingleOrDefault(i=>i.Location==0&&i.Slot==use.Slot);
            if(source is null)
            {
                diagnostic=diagnostic with {Code=LocalFatigueItemDiagnosticCode.SourceSlotEmpty};
                throw new InvalidDataException("Fatigue item source slot is empty");
            }
            diagnostic=diagnostic with {ItemKeyId=source.Template.TemplateId};
            var definition=catalog.GetFatigueItem(source.Template.TemplateId);
            diagnostic=diagnostic with {DefinitionPresent=definition is not null};
            if(definition is null)
            {
                diagnostic=diagnostic with {Code=LocalFatigueItemDiagnosticCode.CatalogDefinitionUnavailable};
                throw new InvalidDataException("Fatigue item resource is unavailable or requires another action owner");
            }
            long now=Now();
            var nowUtc=DateTimeOffset.FromUnixTimeMilliseconds(now);
            diagnostic=diagnostic with {SubReason=LocalFatigueItemRules.SourceQualificationFailure(source,assets,definition,now)};
            refreshDay=account.Selected!.Gameplay.Progression.FatigueDay<LocalProgressionRules.DayKey(nowUtc)
                ||account.Selected.Gameplay.Progression.FatigueLimit!=LocalPremiumRules.EffectiveFatigueLimit(assets.Premium,nowUtc);
            var plan=LocalFatigueItemRules.Plan(account,assets,use,definition,towns,now,run,recovery,townScene);
            var write=townScene is null?await store.PrepareGameplayChangeAsync(account,assets,plan.Character,plan.Assets,token)
                :await store.PrepareTownSceneGameplayChangeAsync(account,assets,plan.Character,plan.Assets,townScene,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var replayed=new LocalFatigueItemReplay(scene,use,items.Revision,items.AccountRevision);
                var success=new CommandEffect("LocalFatigueItem",new LocalFatigueItemOutcome(LocalFatigueItemStatus.Used,
                    next,items,Apply:true,Replay:replayed));
                return new("LocalFatigueItem",Prepared:new LocalDungeonPreparedEffect(write,success,
                    Reject(LocalFatigueItemStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalFatigueItemStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalFatigueItemStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalFatigueItemStatus.Rejected,ex.Message);}
        catch(ArgumentOutOfRangeException){return Reject(LocalFatigueItemStatus.Rejected,"Fatigue item clock is outside the supported calendar");}
        catch(OverflowException){return Reject(LocalFatigueItemStatus.Rejected,"Fatigue item values exceed supported bounds");}
    }
}
