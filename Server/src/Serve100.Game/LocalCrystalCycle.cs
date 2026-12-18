using System.Collections.Immutable;

namespace Serve100.Game;

// Explicit local PVE policy. The six verified hidden rules all use a 30000ms
// time/cooltime and one crystal. The native first-trigger phase is not restored:
// wait a complete ready-room interval, never bill entry or catch up lost time.
public sealed record LocalCrystalCycleClock(string Scene,long Timestamp,DateTimeOffset StartedAt):IModuleState
{
    public static LocalCrystalCycleClock Empty {get;}=new("",0,default);
    public bool Active=>Scene.Length!=0;
}
public sealed record LocalCrystalCycleTickCommand(ushort Character,long ExpectedTimestamp):SessionCommand;
public sealed record LocalCrystalCycleOutcome(string Status,LocalCrystalCycleClock? Clock=null,
    LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Clock is null?[]:Account is null||Assets is null
        ?[Clock]:[Account,Assets,Clock];
}
public sealed record LocalCrystalCyclePlan(LocalCrystalCycleClock Clock,LocalDungeonState Run,DateTimeOffset At,
    Guid Source,LocalAssetsSnapshot Assets);

public static class LocalCrystalCycleRules
{
    public static readonly TimeSpan Interval=TimeSpan.FromSeconds(30);
    // This single publication hook also observes coordinated shared-player
    // projections. It derives immutable clock invalidation before COMMIT; no
    // clock reads, SQL or canonical run mutations belong in materialization.
    public static ImmutableDictionary<Type,IModuleState> ResetOnSceneChange(SessionSnapshot previous,
        ImmutableDictionary<Type,IModuleState> modules,IReadOnlySet<Type> changed)
    {
        if(previous.Get<LocalCrystalCycleClock>() is not {Active:true}||changed.Contains(typeof(LocalCrystalCycleClock)))return modules;
        T? Get<T>() where T:class,IModuleState=>modules.GetValueOrDefault(typeof(T)) as T;
        var a=Get<LocalAccountSnapshot>();var run=Get<LocalDungeonState>();var old=previous.Get<LocalDungeonState>();
        var oldAccount=previous.Get<LocalAccountSnapshot>();var assets=Get<LocalAssetsSnapshot>();
        bool reset=a?.Selected is null||oldAccount?.Selected is null||run?.Scene is null||old?.Scene is null
            ||!run.Current(a)||!old.Current(oldAccount)||a.Phase!=oldAccount.Phase||run.Phase!=old.Phase
            ||run.InCinematicLayer!=old.InCinematicLayer||run.DeathCycle!=old.DeathCycle||(run.Death is null)!=(old.Death is null)
            ||run.ActorFirst!=old.ActorFirst||run.SharedPartyGeneration!=old.SharedPartyGeneration
            ||Scene(a,run)!=Scene(oldAccount,old)||a.Selected.Gameplay.Progression.Hp==0||!a.Selected.Gameplay.Initialized
            ||!run.InitializedRooms.Contains((run.Scene.X,run.Scene.Y))
            ||LocalSkillBuilds.IsDuel(Get<LocalChannelState>())
            ||Get<LocalTownRecovery>() is {} recovery&&recovery.Current(a)
            ||Get<LocalDungeonSettlementState>() is {} settlement&&settlement.Current(a,run)
            ||Source(a,assets)!=Source(oldAccount,previous.Get<LocalAssetsSnapshot>());
        return reset?modules.SetItem(typeof(LocalCrystalCycleClock),LocalCrystalCycleClock.Empty):modules;
    }
    private static Guid Source(LocalAccountSnapshot account,LocalAssetsSnapshot? assets)
    {
        byte selection=account.Selected!.Gameplay.CrystalContractSelection;
        if(selection>5||assets?.BelongsTo(account)!=true)return Guid.Empty;
        uint id=LocalCrystalContractRules.Crystals[selection];
        return LocalItemRules.All(assets).FirstOrDefault(row=>row.Template.TemplateId==id&&row.Count>0
            &&LocalSharedMaterialRules.IsShared(row)&&LocalSharedMaterialRules.Plain(row))?.InstanceId??Guid.Empty;
    }
    public static string Scene(LocalAccountSnapshot account,LocalDungeonState run)
    {
        var room=run.Scene!;
        return $"{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{run.RunId:N}:{room.X}:{room.Y}:{room.MapId}:{run.DeathCycle}:{account.Selected.Gameplay.CrystalContractSelection}:{account.Premium.CrystalExpiresAt}";
    }
    public static bool Eligible(LocalAccountSnapshot? account,LocalDungeonState? run,LocalAssetsSnapshot? assets,DateTimeOffset now)
    {
        if(account is not {Selected.Gameplay.Initialized:true}||account.Selected.Gameplay.Progression.Hp==0
            ||run is null||!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready||run.RunId==Guid.Empty
            ||run.Definition is null||run.InCinematicLayer||run.Death is not null||run.Scene is not {} room
            ||!run.InitializedRooms.Contains((room.X,room.Y))||assets?.BelongsTo(account)!=true
            ||account.Selected.Gameplay.CrystalContractSelection>5
            ||LocalPremiumRules.Remaining(account.Premium,LocalPremiumRules.Crystal,now)==0)return false;
        uint template=LocalCrystalContractRules.Crystals[account.Selected.Gameplay.CrystalContractSelection];
        return LocalItemRules.All(assets).Any(row=>row.Template.TemplateId==template&&row.Count>0
            &&LocalSharedMaterialRules.IsShared(row)&&LocalSharedMaterialRules.Plain(row));
    }
    public static bool Eligible(SessionSnapshot snapshot,DateTimeOffset now)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();var run=snapshot.Get<LocalDungeonState>();
        return !LocalSkillBuilds.IsDuel(snapshot.Get<LocalChannelState>())
            &&Eligible(account,run,snapshot.Get<LocalAssetsSnapshot>(),now)
            &&!(snapshot.Get<LocalTownRecovery>() is {} recovery&&recovery.Current(account!))
            &&!(snapshot.Get<LocalDungeonSettlementState>() is {} settlement&&settlement.Current(account!,run!))
            &&(run!.SharedPartyGeneration==Guid.Empty||LocalPartyDungeonGuardExecutor.CurrentSharedScene(snapshot,account!,run));
    }
    public static bool Due(SessionSnapshot snapshot,TimeProvider time)
    {
        var clock=snapshot.Get<LocalCrystalCycleClock>();
        if(!Eligible(snapshot,time.GetUtcNow()))return clock?.Active==true;
        return clock?.Active!=true||clock.Scene!=Scene(snapshot.Get<LocalAccountSnapshot>()!,snapshot.Get<LocalDungeonState>()!)
            ||time.GetElapsedTime(clock.Timestamp,time.GetTimestamp())>=Interval;
    }
    public static LocalCrystalCyclePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalDungeonState run,LocalCrystalCycleClock clock,ILocalItemTemplates templates,DateTimeOffset now)
    {
        LocalAssetsRules.Validate(before,account);
        if(!Eligible(account,run,before,now)||!clock.Active||clock.Scene!=Scene(account,run)||now-clock.StartedAt<Interval)
            throw new InvalidDataException("Crystal cycle has no complete current PVE interval");
        uint id=LocalCrystalContractRules.Crystals[account.Selected!.Gameplay.CrystalContractSelection];
        var source=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==id&&LocalSharedMaterialRules.IsShared(row));
        if(templates.Get(id) is not {} template||!LocalItemRules.SameBoxSourceTemplate(source.Template,template))
            throw new InvalidDataException("Crystal cycle source resource changed");
        return new(clock,run,now,source.InstanceId,
            LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new()));
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCrystalCyclePlan plan,ILocalItemTemplates templates)
    {
        var expected=Plan(account,before,plan.Run,plan.Clock,templates,plan.At);
        if(expected.Source!=plan.Source||!LocalSkillMaterialConsumeRules.SamePlan(expected.Assets,plan.Assets))
            throw new InvalidDataException("Crystal cycle differs from the exact selected crystal debit");
        LocalAssetsRules.ValidateGameplayPlan(account,before,account.Selected!,plan.Assets);
    }
}

public sealed class LocalCrystalCycleExecutor(ILocalAssetsStore store,ILocalItemTemplates templates,ICommandExecutor inner,
    TimeProvider? timeProvider=null):ICommandExecutor
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalCrystalCycleTickCommand tick)return await inner.ExecuteAsync(command,context,token);
        CommandEffect Result(string status,LocalCrystalCycleClock? clock=null)=>new("LocalCrystalCycle",new LocalCrystalCycleOutcome(status,clock));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();var clock=context.Snapshot.Get<LocalCrystalCycleClock>();
        if(account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.SessionId)||tick.Character!=character.Id)
            return Result("Stale");
        if(tick.ExpectedTimestamp!=(clock?.Timestamp??0))return Result("Stale");
        if(!LocalCrystalCycleRules.Eligible(context.Snapshot,_time.GetUtcNow()))return Result("Stopped",LocalCrystalCycleClock.Empty);
        var run=context.Snapshot.Get<LocalDungeonState>()!;string scene=LocalCrystalCycleRules.Scene(account,run);
        long stamp=_time.GetTimestamp();var now=_time.GetUtcNow();
        if(clock?.Active!=true||clock.Scene!=scene)return Result("Started",new(scene,stamp,now));
        if(_time.GetElapsedTime(clock.Timestamp,stamp)<LocalCrystalCycleRules.Interval)return Result("Skipped");
        try
        {
            var published=context.Snapshot.Get<LocalAssetsSnapshot>();
            var before=await store.ReadAssetsAsync(account,published?.BelongsTo(account)==true?published:null,token);
            token.ThrowIfCancellationRequested();
            // The account-wide crystal balance may have changed on another character.
            // Stop without charging when the last committed source is gone.
            if(!LocalCrystalCycleRules.Eligible(account,run,before,now))
                return new("LocalCrystalCycle",new LocalCrystalCycleOutcome("Stopped",LocalCrystalCycleClock.Empty,account,before));
            var plan=LocalCrystalCycleRules.Plan(account,before,run,clock,templates,now);
            var write=await store.PrepareCrystalCycleAsync(account,before,plan,templates,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,character,plan.Assets);
                // A slow prepare or COMMIT must not leave a past deadline that
                // bills again on the next callback. A later valid owner tick
                // starts a complete fresh interval, after commit and projection.
                var result=new LocalCrystalCycleOutcome("Consumed",LocalCrystalCycleClock.Empty,write.ProposedAccount,write.ProposedAssets);
                var prepared=new LocalDungeonPreparedEffect(write,new("LocalCrystalCycle",result),Result("RolledBack"));
                return new("LocalCrystalCycle",Prepared:new ExpiryPrepared(prepared,_time,write.ProposedAccount.Premium,Result("Expired")));
            }
            catch {write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result("LeaseLost");}
        catch(LocalEntryPersistenceException){return Result("RolledBack");}
    }
    private sealed class ExpiryPrepared(IPreparedCommandEffect inner,TimeProvider time,LocalAccountPremium premium,CommandEffect expired):IPreparedCommandEffect
    {
        public CommandEffect Success=>inner.Success;
        public CommandEffect? Commit()
        {
            if(LocalPremiumRules.Remaining(premium,LocalPremiumRules.Crystal,time.GetUtcNow())==0)
            {Dispose();return expired;}
            return inner.Commit();
        }
        public void Dispose()=>inner.Dispose();
    }
}
