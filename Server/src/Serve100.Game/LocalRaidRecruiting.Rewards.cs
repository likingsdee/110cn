using System.Collections.Immutable;

namespace Serve100.Game;

public sealed class LocalRaidSharedCommittedReward
{
    private LocalRaidSharedCommittedReward(LocalRaidRewardCompletionRequest request,LocalRaidRewardCompletion completion)
    {Request=request;Completion=completion;}
    public LocalRaidRewardCompletionRequest Request {get;}
    public LocalRaidRewardCompletion Completion {get;}
    public static LocalRaidSharedCommittedReward Commit(LocalRaidRewardCompletionRequest request,ILocalRaidSourceRewardCatalog catalog,
        IPreparedLocalRaidRewardCompletion prepared)
    {
        var verified=LocalRaidRewardRules.VerifiedCompletion(request,catalog,prepared.Completion);
        prepared.Commit();return new(request,verified);
    }
    public static async Task<LocalRaidSharedCommittedReward?> ResolveAsync(LocalRaidRewardCompletionRequest request,
        ILocalRaidSourceRewardCatalog catalog,ILocalRaidRewardStore store,CancellationToken token=default)
    {
        var saved=await store.ReadSharedRaidCompletionAsync(request.Runtime.RaidId,request.StageIndex,token);
        if(saved is null)return null;
        return new(request,LocalRaidRewardRules.VerifiedCompletion(request,catalog,saved));
    }
}
public sealed class LocalRaidSharedClosedAttempt
{
    private LocalRaidSharedClosedAttempt(LocalRaidSharedRuntime runtime,string manifest){Runtime=runtime;Manifest=manifest;}
    public LocalRaidSharedRuntime Runtime {get;}
    public string Manifest {get;}
    public static LocalRaidSharedClosedAttempt Commit(LocalRaidSharedRuntime runtime,IPreparedLocalRaidAttemptClose prepared)
    {
        string expected=LocalRaidRewardRules.FailureManifest(runtime);
        if(prepared.RaidId!=runtime.RaidId||prepared.Manifest!=expected)throw new InvalidDataException("Prepared failure close differs from exact terminal attempt");
        prepared.Commit();return new(runtime,expected);
    }
    public static async Task<LocalRaidSharedClosedAttempt?> ResolveAsync(LocalRaidSharedRuntime runtime,ILocalRaidRewardStore store,CancellationToken token=default)
    {
        string? saved=await store.ReadSharedRaidFailureAsync(runtime,token);
        if(saved is null)return null;
        if(saved!=LocalRaidRewardRules.FailureManifest(runtime))throw new InvalidDataException("Failure close differs from the terminal attempt");
        return new(runtime,saved);
    }
}

public sealed partial class LocalRaidRecruiting
{
    public Task<LocalRaidSharedRuntimeOutcome> ConfirmRuntimeRewardAsync(Guid raidId,LocalRaidSharedCommittedReward proof,CancellationToken token=default)
        =>SubmitRuntime(new(RuntimeOperation.ConfirmReward,Id:raidId,RewardProof:proof),token);
    public Task<LocalRaidSharedRuntimeOutcome> ConfirmRuntimeAttemptCloseAsync(Guid raidId,LocalRaidSharedClosedAttempt proof,CancellationToken token=default)
        =>SubmitRuntime(new(RuntimeOperation.ConfirmAttemptClose,Id:raidId,AttemptProof:proof),token);
    private static bool PendingSettlement(LocalRaidSharedRuntime runtime)=>runtime.Admission is not null
        &&(runtime.Phase==LocalRaidSharedRuntimePhase.Ended&&runtime.AttemptCloseManifest is null
            ||runtime.CompletedPhases.Keys.Any(phase=>!runtime.SettledRewardPhases.ContainsKey(phase)));
    private CommandEffect ConfirmRuntimeReward(LocalRaidRecruitingState state,Guid raidId,LocalRaidSharedCommittedReward proof)
    {
        if(!state.Runtimes.TryGetValue(raidId,out var runtime)||runtime.Admission is null
            ||!ReferenceEquals(runtime.Reservation,proof.Request.Runtime.Reservation)
            ||runtime.Admission.ManifestSha256!=proof.Completion.AdmissionManifest
            ||proof.Completion.RaidId!=raidId||proof.Completion.RuntimeGeneration!=runtime.Generation
            ||!runtime.CompletedPhases.TryGetValue(proof.Request.StageIndex,out var captured)
            ||!ReferenceEquals(captured,proof.Request.Runtime.CompletedPhases.GetValueOrDefault(proof.Request.StageIndex)))
            throw RuntimeBad("Committed reward does not match its exact retained source phase publication");
        if(runtime.SettledRewardPhases.TryGetValue(proof.Request.StageIndex,out var old))
            return old==proof.Completion.Manifest?RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.RewardReplay,runtime)
                :throw RuntimeBad("Different reward receipt for an already settled source phase");
        bool final=proof.Request.StageIndex==runtime.Reservation.Program.Stages.Max(stage=>stage.WireIndex);
        var next=runtime with {SettledRewardPhases=runtime.SettledRewardPhases.Add(proof.Request.StageIndex,proof.Completion.Manifest),
            SettledCompletions=runtime.SettledCompletions.SetItem(proof.Request.StageIndex,proof.Completion),
            AttemptCloseManifest=final?proof.Completion.Manifest:runtime.AttemptCloseManifest};
        return PublishRuntime(state,next,LocalRaidSharedRuntimeStatus.RewardSettled);
    }
    private CommandEffect ConfirmRuntimeAttemptClose(LocalRaidRecruitingState state,Guid raidId,LocalRaidSharedClosedAttempt proof)
    {
        if(!state.Runtimes.TryGetValue(raidId,out var runtime)||runtime.Phase!=LocalRaidSharedRuntimePhase.Ended
            ||runtime.Admission is null||!ReferenceEquals(runtime.Reservation,proof.Runtime.Reservation)
            ||proof.Manifest!=LocalRaidRewardRules.FailureManifest(runtime))throw RuntimeBad("Failure close does not match the current exact terminal attempt");
        if(runtime.AttemptCloseManifest is {} prior)return prior==proof.Manifest
            ?RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.AttemptCloseReplay,runtime)
            :throw RuntimeBad("Different confirmed attempt close receipt");
        return PublishRuntime(state,runtime with {AttemptCloseManifest=proof.Manifest},LocalRaidSharedRuntimeStatus.AttemptClosed);
    }
    private static bool ValidSettlement(LocalRaidSharedRuntime? before,LocalRaidSharedRuntime after)
    {
        if(after.CompletedPhases.Count>after.Reservation.Program.Stages.Length
            ||after.CompletedPhases.Any(pair=>!pair.Value.Stage.Cleared||pair.Key!=pair.Value.Stage.Scope.StageIndex
                ||pair.Value.Stage.Scope.RaidId!=after.RaidId||pair.Value.Stage.Scope.Owner!=after.Stage.Scope.Owner
                ||pair.Value.Stage.Scope.Epoch!=after.Generation||pair.Value.Stage.Scope.SourceIdentity!=after.Stage.Scope.SourceIdentity
                ||pair.Value.Stage.Scope.PhaseGeneration>after.Stage.Scope.PhaseGeneration||pair.Value.RuntimeVersion>after.Version
                ||pair.Value.EntropyHex.Length!=64||!pair.Value.EntropyHex.All(Uri.IsHexDigit))
            ||after.SettledRewardPhases.Any(pair=>!after.CompletedPhases.ContainsKey(pair.Key)||string.IsNullOrWhiteSpace(pair.Value)))return false;
        if(before is null)return after.CompletedPhases.IsEmpty&&after.SettledRewardPhases.IsEmpty&&after.AttemptCloseManifest is null;
        return before.CompletedPhases.All(pair=>ReferenceEquals(pair.Value,after.CompletedPhases.GetValueOrDefault(pair.Key)))
            &&before.SettledRewardPhases.All(pair=>after.SettledRewardPhases.GetValueOrDefault(pair.Key)==pair.Value)
            &&(before.AttemptCloseManifest is null||before.AttemptCloseManifest==after.AttemptCloseManifest);
    }
}
