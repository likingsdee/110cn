namespace Serve100.Game;

// Called by the existing shared Host pump. This coordinator owns no VM, player, clock or asset snapshot.
// MySQL is awaited outside the central GameSession, then an opaque confirmed fact returns to that owner.
public sealed class LocalRaidSharedRewardCoordinator(LocalRaidRecruiting recruiting,ILocalRaidRewardStore store,
    ILocalRaidSourceRewardCatalog catalog,LocalRaidBiddingCoordinator? bidding=null)
{
    public async Task<LocalRaidSharedRuntime?> SettleAsync(Guid raidId,CancellationToken token=default)
    {
        if(!recruiting.Snapshot.Runtimes.TryGetValue(raidId,out var runtime)||runtime.Admission is null)return null;
        foreach(byte phase in runtime.CompletedPhases.Keys.Order())
        {
            if(runtime.SettledRewardPhases.ContainsKey(phase))continue;
            var request=new LocalRaidRewardCompletionRequest(runtime,phase);
            using var prepared=await store.PrepareSharedRaidCompletionAsync(request,token);
            LocalRaidSharedCommittedReward proof;
            try{proof=LocalRaidSharedCommittedReward.Commit(request,catalog,prepared);}
            catch{try{prepared.Dispose();}catch(Exception){}throw;}
            if(bidding is not null)await bidding.ObserveCommittedCompletionAsync(raidId,token);
            var result=await recruiting.ConfirmRuntimeRewardAsync(raidId,proof,token);
            if(result.Result is not (LocalRaidSharedRuntimeStatus.RewardSettled or LocalRaidSharedRuntimeStatus.RewardReplay))
                throw new InvalidDataException(result.Reason??"Confirmed reward was not accepted by its central owner");
            runtime=result.Runtime!;
        }
        if(runtime.Phase==LocalRaidSharedRuntimePhase.Ended&&runtime.AttemptCloseManifest is null)
        {
            using var prepared=await store.PrepareSharedRaidFailureAsync(runtime,token);
            LocalRaidSharedClosedAttempt proof;
            try{proof=LocalRaidSharedClosedAttempt.Commit(runtime,prepared);}
            catch{try{prepared.Dispose();}catch(Exception){}throw;}
            var result=await recruiting.ConfirmRuntimeAttemptCloseAsync(raidId,proof,token);
            if(result.Result is not (LocalRaidSharedRuntimeStatus.AttemptClosed or LocalRaidSharedRuntimeStatus.AttemptCloseReplay))
                throw new InvalidDataException(result.Reason??"Confirmed retry close was not accepted by its central owner");
            runtime=result.Runtime!;
        }
        return runtime;
    }
    // The caller chooses this explicit path after an uncertain COMMIT. Null means still pending, never rollback.
    public async Task<LocalRaidSharedRuntime?> ResolveAsync(Guid raidId,CancellationToken token=default)
    {
        if(!recruiting.Snapshot.Runtimes.TryGetValue(raidId,out var runtime)||runtime.Admission is null)return null;
        foreach(byte phase in runtime.CompletedPhases.Keys.Order())
        {
            if(runtime.SettledRewardPhases.ContainsKey(phase))continue;
            var request=new LocalRaidRewardCompletionRequest(runtime,phase);
            var proof=await LocalRaidSharedCommittedReward.ResolveAsync(request,catalog,store,token);
            if(proof is null)return runtime;
            if(bidding is not null)await bidding.ObserveCommittedCompletionAsync(raidId,token);
            var result=await recruiting.ConfirmRuntimeRewardAsync(raidId,proof,token);
            if(result.Result is not (LocalRaidSharedRuntimeStatus.RewardSettled or LocalRaidSharedRuntimeStatus.RewardReplay))
                throw new InvalidDataException(result.Reason??"Durable reward resolution was not accepted");
            runtime=result.Runtime!;
        }
        if(runtime.Phase==LocalRaidSharedRuntimePhase.Ended&&runtime.AttemptCloseManifest is null)
        {
            var proof=await LocalRaidSharedClosedAttempt.ResolveAsync(runtime,store,token);
            if(proof is null)return runtime;
            var result=await recruiting.ConfirmRuntimeAttemptCloseAsync(raidId,proof,token);
            if(result.Result is not (LocalRaidSharedRuntimeStatus.AttemptClosed or LocalRaidSharedRuntimeStatus.AttemptCloseReplay))
                throw new InvalidDataException(result.Reason??"Durable retry resolution was not accepted");
            runtime=result.Runtime!;
        }
        return runtime;
    }
}
