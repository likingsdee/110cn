using System.Collections.Immutable;

namespace Serve100.Game;

// An internal calculation supplied by the existing raid owner after proving
// actual resources and event provenance. There is no wire Ready flag.
public sealed record LocalRaidActivationBlueprint(StageProgram Program,StageExecutionState Before,
    StageExecutionPlan Plan,StageRuntimeDependencies Dependencies,DateTimeOffset ActivatedAtUtc);
public sealed record LocalRaidExecutionState(ushort CharacterId,long SelectionGeneration,StageExecutionState Stage,
    LocalRaidMechanicsSnapshot Mechanics,LocalRaidAdmissionReceipt Admission) : IModuleState
{
    public LocalRaidRuntimeOrigin? Origin {get;init;}
    public bool Current(LocalAccountSnapshot account,LocalChannelState? channel,LocalRaidState? raid)
        =>raid?.Current(account,channel)==true&&raid.Phase==LocalRaidPhase.Running
        &&account.Selected is {} actor&&CharacterId==actor.Id&&actor.Revision>=Admission.RevisionAfter
        &&SelectionGeneration==channel?.SelectionGeneration
        &&Stage.Scope.Owner==account.OwnerGuid&&Stage.Scope.Epoch==account.Epoch&&Stage.Scope.RaidId==raid.RaidId
        &&Stage.Scope.RaidType==raid.RaidType&&Mechanics.Scope==Stage.Scope
        &&Admission.Scope.RaidId==raid.RaidId&&Admission.Scope.Owner==account.OwnerGuid&&Admission.Scope.Epoch==account.Epoch
        &&Admission.Scope.RaidType==Stage.Scope.RaidType&&Admission.Scope.SourceIdentity==Stage.Scope.SourceIdentity
        &&Stage.Scope.PhaseGeneration>=Admission.Scope.PhaseGeneration
        &&Admission.CharacterId==CharacterId&&Admission.SelectionGeneration==SelectionGeneration
        &&Admission.OriginRaid.SourceHash==raid.SourceHash&&Mechanics.Members.SequenceEqual(raid.Members);
}
public enum LocalRaidActivationStatus { Activated,Replay,Rejected }
public sealed record LocalRaidActivationOutcome(LocalRaidActivationStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,LocalRaidState? Raid,LocalRaidExecutionState? Execution,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply?[Account,Assets!,Raid!,Execution!]:[];
}

/// <summary>Prepares one existing gameplay write and one complete publication.
/// This helper grants no resource coverage, actor facts or client start success.
/// The route owner must build the complete real activation before calling it.</summary>
public static class LocalRaidActivation
{
    public static async ValueTask<CommandEffect> PrepareAsync(ILocalEntryStore entries,ILocalAssetsStore assets,
        CommandContext context,LocalRaidLobbyDefinition lobby,LocalRaidActivationBlueprint blueprint,CancellationToken token=default)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var raid=context.Snapshot.Get<LocalRaidState>();var channel=context.Snapshot.Get<LocalChannelState>();
        var execution=context.Snapshot.Get<LocalRaidExecutionState>();
        CommandEffect Reject(string reason)=>new("LocalRaidActivation",new LocalRaidActivationOutcome(LocalRaidActivationStatus.Rejected,account,null,raid,null,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var durable=await entries.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);token.ThrowIfCancellationRequested();
        if(durable.Selected?.Id!=account.Selected?.Id||durable.Selected?.Revision!=account.Selected?.Revision)
            throw new LocalEntryLeaseException();
        if(raid is null||channel is null||!raid.Current(account,channel)||account.Selected is null)
            return Reject("Activation requires its unchanged current raid and selected character");
        if(blueprint.Dependencies.Domain is not LocalRaidMechanicsPlanner planner)
            return Reject("Activation requires the real registered raid mechanics materializer");
        try
        {
            var stock=await assets.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            var original=execution?.Current(account,channel,raid)==true?execution.Admission:null;
            var plan=LocalRaidAdmissionRules.Plan(new(account,stock,channel,raid,lobby,blueprint.Program,
                blueprint.Before,blueprint.Plan,blueprint.Dependencies,blueprint.ActivatedAtUtc),original,token);
            if(plan.Replay)
            {
                if(execution is null)throw new InvalidDataException("Committed replay has no current execution owner");
                return new("LocalRaidActivation",new LocalRaidActivationOutcome(LocalRaidActivationStatus.Replay,account,stock,raid,execution));
            }
            // A new activation must still belong to the original actual
            // preparing command/party/no-run observation after fresh reads.
            // Exact committed replay above uses its original durable proof.
            planner.RevalidateOccupancy(context,blueprint.Program,token);
            var domain=planner.Materialize(blueprint.Plan,blueprint.Dependencies,token);
            if(domain.Scope!=blueprint.Plan.After.Scope||!domain.Members.SequenceEqual(raid.Members))
                throw new InvalidDataException("Activation domain does not retain its exact scope and actual roster");
            var write=await assets.PrepareGameplayChangeAsync(account,stock,account.Selected,plan.Assets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,stock,account.Selected,plan.Assets);
                var receipt=LocalRaidAdmissionRules.ReadCommitted(write.ProposedAccount,write.ProposedAssets,raid.RaidId,plan.Receipt);
                var initialized=blueprint.Plan.OrderedRequests.OfType<StageInitializedRequest>().Single().Initialization;
                var running=new LocalRaidExecutionState(account.Selected.Id,raid.SelectionGeneration,blueprint.Plan.After,domain,receipt)
                    {Origin=new(initialized.TimestampFrequency,initialized.ClockTick,initialized.ActivatedAtUtc,initialized.OwnerSeed)};
                if(!running.Current(write.ProposedAccount,channel,plan.Raid))throw new InvalidDataException("Proposed activation lost its owner binding");
                var success=new CommandEffect("LocalRaidActivation",new LocalRaidActivationOutcome(LocalRaidActivationStatus.Activated,
                    write.ProposedAccount,write.ProposedAssets,plan.Raid,running,true));
                return new("LocalRaidActivation",Prepared:new Prepared(write,success,Reject("Challenge activation commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException error){return Reject(error.Message);}
        catch(StageRuntimeException error){return Reject(error.Message);}
        catch(LocalEntryPersistenceException){return Reject("Challenge activation preparation rolled back");}
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,CommandEffect success,CommandEffect rolledBack) : IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=success;
        public CommandEffect? Commit()
        {try{write.Commit();return null;}catch(LocalEntryPersistenceException){write.Dispose();return rolledBack;}}
        public void Dispose()=>write.Dispose();
    }
}
