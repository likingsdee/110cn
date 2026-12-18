using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Host;

/// <summary>One timer drives the bounded central raid owner. It never starts
/// another timer for each member or owns a writable gameplay snapshot.</summary>
public sealed class LocalRaidSharedClockService(LocalRaidRecruiting recruiting,LocalRaidRecruitDelivery delivery,
    LocalRaidSharedAdmissionCoordinator admission,LocalRaidSharedRevivalCoordinator revival,
    LocalRaidSharedRewardCoordinator rewards,ILogger<LocalRaidSharedClockService> log,LocalRaidBiddingCoordinator? bidding=null):BackgroundService
{
    private sealed record Recovery(Exception Original,ImmutableHashSet<byte> Phases,bool Close,bool Uncertain)
    {public long Next {get;set;}}
    private readonly Dictionary<Guid,Recovery> _recoveries=[];
    private readonly Dictionary<Guid,(long Next,string? Reason)> _clockRetries=[];
    // Keep only decisions from the previous poll. Multiple candidates can be examined for a party at one stop.
    private readonly record struct DeckLogKey(Guid Raid,Guid Party,int Waypoint);
    private sealed record DeckLogEntry(PreyDeckEntryDecision Decision,long LoggedAt);
    private Dictionary<DeckLogKey,DeckLogEntry> _previousDeckLog=[];
    private Dictionary<DeckLogKey,DeckLogEntry> _currentDeckLog=[];

    private void LogDeckDecisions(Guid raidId,LocalRaidSharedRuntimeOutcome result)
    {
        long now=Environment.TickCount64;
        foreach(var row in result.DeckDecisions)
        {
            var key=new DeckLogKey(raidId,row.PartyId,row.Waypoint);
            if(_previousDeckLog.TryGetValue(key,out var last)
                &&last.Decision with {Positions=row.Positions}==row
                &&(last.Decision.Positions==row.Positions||now-last.LoggedAt<2000))
            {
                _currentDeckLog[key]=last;
                continue;
            }
            log.LogInformation("PreyDeckEntry Raid={Raid} Phase={Phase} Party={Party} Positions={Positions} ShipFrom={ShipFrom} ShipTo={ShipTo} ArrivalUnix={ArrivalUnix} Waypoint={Waypoint} Target={Target} Dungeon={Dungeon} Reason={Reason}",
                raidId,result.Runtime?.Stage.Scope.StageIndex,row.PartyId,row.Positions,row.FromArea,row.ToArea,row.ArrivalUnixSeconds,
                row.Waypoint,row.Target,row.Dungeon,row.Reason);
            _currentDeckLog[key]=new(row,now);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while(await timer.WaitForNextTickAsync(stoppingToken))
            {
                bool admissionRecovered=await admission.RecoverPendingAsync(stoppingToken);
                bool revivalRecovered=await revival.RecoverPendingAsync(stoppingToken);
                if(admissionRecovered||revivalRecovered)delivery.Publish();
                if(bidding is not null)
                {
                    var auction=await bidding.TickAsync(stoppingToken);if(auction.Changed)delivery.Publish();
                    foreach(var error in auction.Errors)log.LogError(error.Cause,"RaidBiddingRecoveryPending Raid={Raid}",error.RaidId);
                }
                foreach(var runtime in recruiting.Snapshot.Runtimes.Values)
                {
                    if(runtime.Phase==LocalRaidSharedRuntimePhase.Running)
                        await AdvanceClockAsync(runtime,stoppingToken);
                    await SettleAsync(runtime.RaidId,stoppingToken);
                }
                (_previousDeckLog,_currentDeckLog)=(_currentDeckLog,_previousDeckLog);
                _currentDeckLog.Clear();
                foreach(Guid retired in _clockRetries.Keys.Where(id=>!recruiting.Snapshot.Runtimes.TryGetValue(id,out var raid)||raid.Phase!=LocalRaidSharedRuntimePhase.Running).ToArray())
                    _clockRetries.Remove(retired);
                foreach(Guid retired in _recoveries.Keys.Where(id=>!recruiting.Snapshot.Runtimes.ContainsKey(id)).ToArray())_recoveries.Remove(retired);
            }
        }
        catch(OperationCanceledException)when(stoppingToken.IsCancellationRequested){ }
    }
    private async Task AdvanceClockAsync(LocalRaidSharedRuntime runtime,CancellationToken token)
    {
        Guid id=runtime.RaidId;
        if(_clockRetries.TryGetValue(id,out var deferred)&&Environment.TickCount64<deferred.Next)return;
        LocalRaidSharedRuntimeOutcome result;
        try
        {
            result=await recruiting.AdvanceRuntimeClockAsync(id,token);
        }
        catch(Exception error)when(error is StageRuntimeException or OzmaDomainException or OzmaSanityException
            or SirocoSharedHpException or SirocoBossFormException or PreyShipException or PreyAreaSpawnException)
        {
            DeferClock(runtime,error.Message,error);
            return;
        }
        if(result.Result==LocalRaidSharedRuntimeStatus.Rejected)
        {
            DeferClock(runtime,result.Reason,null);
            return;
        }
        if(_clockRetries.Remove(id))
            log.LogInformation("SharedRaidClockResumed Raid={Raid} Generation={Generation} Phase={Phase}",id,runtime.Generation,runtime.Stage.Scope.StageIndex);
        LogDeckDecisions(id,result);
        if(result.Changed)delivery.Publish();
    }
    private void DeferClock(LocalRaidSharedRuntime runtime,string? reason,Exception? error)
    {
        long next=Environment.TickCount64+2000;
        if(!_clockRetries.TryGetValue(runtime.RaidId,out var previous)||previous.Reason!=reason)
            log.LogError(error,"SharedRaidClockDeferred Raid={Raid} Generation={Generation} Phase={Phase} Reason={Reason}",
                runtime.RaidId,runtime.Generation,runtime.Stage.Scope.StageIndex,reason);
        _clockRetries[runtime.RaidId]=(next,reason);
    }
    private static bool Pending(LocalRaidSharedRuntime runtime)=>runtime.Admission is not null
        &&(runtime.CompletedPhases.Keys.Any(phase=>!runtime.SettledRewardPhases.ContainsKey(phase))
            ||runtime.Phase==LocalRaidSharedRuntimePhase.Ended&&runtime.AttemptCloseManifest is null);
    private async Task SettleAsync(Guid id,CancellationToken token)
    {
        if(!recruiting.Snapshot.Runtimes.TryGetValue(id,out var current)||!Pending(current))return;
        var recovery=_recoveries.GetValueOrDefault(id);long now=Environment.TickCount64;
        if(recovery is not null&&now<recovery.Next)return;
        try
        {
            long before=recruiting.Snapshot.Version;
            if(recovery?.Uncertain==true)
            {
                var resolved=await rewards.ResolveAsync(id,token);
                if(resolved is null||recovery.Phases.All(resolved.SettledRewardPhases.ContainsKey)
                    &&(!recovery.Close||resolved.AttemptCloseManifest is not null))_recoveries.Remove(id);
                else recovery.Next=checked(now+1000);
            }
            else {await rewards.SettleAsync(id,token);_recoveries.Remove(id);}
            if(recruiting.Snapshot.Version!=before)delivery.Publish();
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
        catch(Exception error)
        {
            if(recovery is null)
            {
                // Never repeat a potentially committed completion write. Keep
                // its original failure and read the exact frozen facts instead.
                recovery=new(error,current.CompletedPhases.Keys.Where(phase=>!current.SettledRewardPhases.ContainsKey(phase)).ToImmutableHashSet(),
                    current.Phase==LocalRaidSharedRuntimePhase.Ended&&current.AttemptCloseManifest is null,
                    error is not LocalEntryPersistenceException);
                _recoveries.Add(id,recovery);
                log.LogError(error,"SharedRaidSettlementPending Raid={Raid} Uncertain={Uncertain}",id,recovery.Uncertain);
            }
            recovery.Next=checked(now+1000);
        }
    }
}
