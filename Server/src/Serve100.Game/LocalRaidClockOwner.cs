using System.Collections.Immutable;
namespace Serve100.Game;
public sealed record LocalRaidClockCommand(StageExecutionScope Scope,long ExpectedVmVersion,long SelectionGeneration):SessionCommand;
public enum LocalRaidClockStatus {Advanced,Skipped,Rejected}
public sealed record LocalRaidClockOutcome(LocalRaidClockStatus Result,LocalRaidExecutionState? Execution=null,
    StageExecutionPlan? Plan=null,string? Reason=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalRaidClockStatus.Advanced?[Execution!]:[];
}
public static class LocalRaidClockRules
{
    // This is a consumer allow-list, not plan authentication. The executor
    // calls the actual matching materializer before using this classification.
    public static bool CanPublish(StageExecutionPlan plan)=>!plan.IgnoredAfterClear&&!plan.After.Cleared
        &&plan.OrderedRequests.All(request=>request is StageSymbolChangedRequest or StageSymbolPresenceRecordedRequest or StageDungeonStateChangedRequest
            or StageTimerScheduledRequest or StageTimerResetRequest or StageDungeonStateReservedRequest
            or LocalRaidShipEffect or LocalRaidSanityEffect or LocalRaidSirocoFormEffect or LocalRaidPreyAreaEffect or LocalRaidSirocoSharedHpEffect
            or StageDomainSymbolValueRequest or StageDomainDungeonStateValueRequest or StageStorageOnlySymbolRequest);
    public static long? NextDue(StageExecutionState stage)
    {
        if(stage.Cleared)return null;
        long? next=null;
        foreach(var timer in stage.Timers.Values)if(next is null||timer.DueTick<next)next=timer.DueTick;
        foreach(var deferred in stage.DeferredStates)if(next is null||deferred.DueTick<next)next=deferred.DueTick;
        return next;
    }
    public static LocalRaidClockCommand? Due(SessionSnapshot snapshot,TimeProvider time)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();var channel=snapshot.Get<LocalChannelState>();
        var raid=snapshot.Get<LocalRaidState>();var execution=snapshot.Get<LocalRaidExecutionState>();
        if(!snapshot.Active||account is null||channel is null||raid is null||execution is null
            ||account.Phase!=LocalEntryPhase.TownReady||!execution.Current(account,channel,raid)
            ||execution.Origin is not {} origin||origin.TimestampFrequency!=time.TimestampFrequency
            ||NextDue(execution.Stage) is not {} due||due>time.GetTimestamp())return null;
        return new(execution.Stage.Scope,execution.Stage.Version,channel.SelectionGeneration);
    }
}
public sealed class LocalRaidClockExecutor(ILocalEntryStore entries,ILocalRaidStageCatalog stages,ICommandExecutor inner,
    TimeProvider? time=null,SirocoBossFormSourceBindings? sirocoForms=null,ILocalRaidDungeonCatalog? raidDungeons=null):ICommandExecutor
{
    private readonly TimeProvider clock=time??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(command is not LocalRaidClockCommand tick)return await inner.ExecuteAsync(command,context,token);
        CommandEffect Result(LocalRaidClockStatus status,string reason)=>new("LocalRaidClock",new LocalRaidClockOutcome(status,Reason:reason));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account is null||!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var durable=await entries.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);token.ThrowIfCancellationRequested();
        if(!LocalEntryRules.Owns(durable,context.SessionId)||durable.Epoch!=account.Epoch
            ||durable.Selected?.Id!=account.Selected?.Id||durable.Selected?.Revision!=account.Selected?.Revision)
            throw new LocalEntryLeaseException();
        var channel=context.Snapshot.Get<LocalChannelState>();var raid=context.Snapshot.Get<LocalRaidState>();
        var execution=context.Snapshot.Get<LocalRaidExecutionState>();
        if(!context.Snapshot.Active||channel is null||raid is null||execution is null||account.Phase!=LocalEntryPhase.TownReady
            ||!execution.Current(account,channel,raid)||tick.Scope!=execution.Stage.Scope||tick.ExpectedVmVersion!=execution.Stage.Version
            ||tick.SelectionGeneration!=channel.SelectionGeneration)
            return Result(LocalRaidClockStatus.Skipped,"Clock fence is no longer current");
        if(execution.Origin is not {} origin||origin.TimestampFrequency is <1 or >1_000_000_000
            ||origin.TimestampFrequency!=clock.TimestampFrequency||origin.StartedAtTick<0||origin.StartedAtUtc.Offset!=TimeSpan.Zero
            ||!stages.TryGetOrdinary(raid.RaidType,out var program)||program.RaidType!=raid.RaidType
            ||StageRuntimeKernel.SourceIdentity(program)!=execution.Stage.Scope.SourceIdentity)
            return Result(LocalRaidClockStatus.Rejected,"Clock needs the unchanged committed origin, source and unit frequency");
        long now=clock.GetTimestamp();var utc=clock.GetUtcNow();
        if(now<origin.StartedAtTick||now<execution.Stage.ClockTick||utc.Offset!=TimeSpan.Zero||utc<origin.StartedAtUtc)
            return Result(LocalRaidClockStatus.Rejected,"Clock moved before its committed origin/current VM");
        if(LocalRaidClockRules.NextDue(execution.Stage) is not {} due||due>now)
            return Result(LocalRaidClockStatus.Skipped,"No declared timer or deferred state is due");
        try
        {
            LocalRaidSirocoOccupancy? occupancy=null;
            if(raid.RaidType==6&&execution.Stage.Scope.StageIndex==0&&LocalRaidSirocoOccupancyDefinition.Requires(program))
            {
                LocalRaidDungeonDefinition? prepared=null;
                if(context.Snapshot.Get<LocalRaidDungeonState>() is {} bound
                    &&(raidDungeons is null||!raidDungeons.TryGetOrdinary(6,bound.Scope.StageIndex,bound.Dungeon,out prepared)))
                    return Result(LocalRaidClockStatus.Rejected,"Clock cannot resolve actual prepared occupancy resource");
                occupancy=LocalRaidSirocoOccupancy.CaptureCurrent(context,program,prepared,token);
            }
            var planner=new LocalRaidMechanicsPlanner(program,execution.Stage,execution.Mechanics,Guid.NewGuid(),
                origin.TimestampFrequency,utc.ToUnixTimeSeconds(),raid.RaidType==6?sirocoForms:null,occupancy);
            var dependencies=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(program,origin.TimestampFrequency),
                [StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
            var plan=new StageRuntimeKernel().Plan(program,execution.Stage,new(tick.Scope,tick.ExpectedVmVersion,now,
                planner.EvidenceId,new StageClockFact()),dependencies,cancellationToken:token);
            var mechanics=planner.Materialize(plan,dependencies,token);
            if(!LocalRaidClockRules.CanPublish(plan))
                return Result(LocalRaidClockStatus.Rejected,"Clock plan requires an unregistered phase/run/asset/external effect consumer");
            var next=execution with {Stage=plan.After,Mechanics=mechanics};
            if(!next.Current(account,channel,raid))throw new InvalidDataException("Clock publication lost its current execution owner");
            token.ThrowIfCancellationRequested();
            return new("LocalRaidClock",new LocalRaidClockOutcome(LocalRaidClockStatus.Advanced,next,plan));
        }
        catch(InvalidDataException error){return Result(LocalRaidClockStatus.Rejected,error.Message);}
        catch(StageRuntimeException error){return Result(LocalRaidClockStatus.Rejected,error.Message);}
    }
}
