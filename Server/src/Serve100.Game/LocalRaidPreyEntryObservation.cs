using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>One real C16 command's pure presence before-step. The current owner
/// supplies its actual context and fresh reads; this helper reads no store/clock
/// and publishes nothing. Its result must join the existing entry transaction.</summary>
public sealed class LocalRaidPreyEntryObservation
{
    private readonly LocalRaidOwnerWitness owner;
    private readonly LocalRaidRunWitness selector;
    private readonly LocalAccountSnapshot durable;
    private readonly LocalAssetsSnapshot stock;
    private LocalRaidPreyEntryObservation(LocalRaidOwnerWitness owner,LocalRaidRunWitness selector,
        LocalAccountSnapshot durable,LocalAssetsSnapshot stock,Guid evidence,Guid operation,
        PreyAreaPresence presence,PreyAreaSpawnPlan plan)
    {
        this.owner=owner;this.selector=selector;this.durable=durable;this.stock=stock;
        EvidenceId=evidence;OperationId=operation;Presence=presence;Plan=plan;
        Mechanics=owner.Execution.Mechanics with {PreyAreas=plan.After,PreyPresence=presence};
    }
    public LocalRaidMechanicsSnapshot Mechanics {get;}
    public PreyAreaSpawnPlan Plan {get;}
    public PreyAreaPresence Presence {get;}
    public Guid EvidenceId {get;}
    public Guid OperationId {get;}
    public long BeforeDomainVersion=>owner.Execution.Mechanics.PreyAreas!.Version;
    public long BeforeVmVersion=>owner.StageVersion;
    public static LocalRaidPreyEntryObservation Prepare(CommandContext context,StageProgram program,
        LocalRaidDungeonDefinition prepared,LocalAccountSnapshot durable,LocalAssetsSnapshot stock,
        Guid evidenceId,Guid operationId,long tick,long unixSeconds,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var owner=LocalRaidOwnerWitness.Capture(context,program,token);
        var selector=owner.CaptureRun(context,prepared,LocalDungeonPhase.Selecting,token);
        Fresh(owner,durable,stock);
        var stage=owner.Execution.Stage;var mechanics=owner.Execution.Mechanics;
        if(stage.Scope.RaidType!=3||evidenceId==Guid.Empty||operationId==Guid.Empty
            ||mechanics.PreyAreas is not {} areas||mechanics.PreyPresence is not {} before
            ||areas.Scope!=stage.Scope||before.Scope!=stage.Scope||areas.Areas is null
            ||before.Runs.IsDefault||before.PlacementHolds.IsDefault
            ||before.Runs.Any(run=>run is null||run.PartyId==owner.PartyId))
            throw new InvalidDataException("Prey entry requires explicit matching areas/presence and no previous same-party active run");
        var matches=areas.Areas.Where(pair=>pair.Value is not null&&pair.Value.Dungeon==checked((int)selector.Dungeon)).ToArray();
        if(matches.Length!=1)
            throw new InvalidDataException("Prey entry target must have exactly one current placed area");
        var actual=new PreyAreaRunBinding(matches[0].Key,new(checked((int)selector.Dungeon)),owner.PartyId,selector.RunId,[owner.CharacterId]);
        // Append only the selector's granted real run. In particular, neither an
        // old active run nor a terminal placement hold may be silently removed.
        var presence=before with {Version=checked(before.Version+1),Runs=before.Runs.Add(actual)};
        var definition=PreyAreaSpawnDefinition.Freeze(program,PreyDungeonTypeBindings.Freeze(program));
        var policy=PreyAreaSpawnPolicy.LocalV1(owner.Execution.Origin!.TimestampFrequency,0);
        var current=new StageDomainPlanningContext(stage.Scope,stage.Version,tick,stage.Symbols,stage.Dungeons,null);
        PreyAreaSpawnPlan plan;
        try
        {
            plan=PreyAreaSpawnPlanner.Plan(definition,areas,new(stage.Scope,areas.Version,operationId,areas.OwnerSeed,
                current,presence,new(tick,unixSeconds),new PreyAreaObservePresence(before,evidenceId)),policy,token);
        }
        catch(PreyAreaSpawnException error){throw new InvalidDataException("Prey entry observation rejected: "+error.Message,error);}
        if(plan.Replay||plan.Outcome is not null||!plan.Symbols.IsEmpty||!plan.Dungeons.IsEmpty||!plan.Areas.IsEmpty
            ||plan.After.Scope!=areas.Scope||plan.After.Version!=checked(areas.Version+1)
            ||!plan.After.Areas.SequenceEqual(areas.Areas)||!plan.After.Reservations.SequenceEqual(areas.Reservations)
            ||plan.After.DrawCounter!=areas.DrawCounter||plan.After.OwnerSeed!=areas.OwnerSeed
            ||plan.After.LastStageVersion!=stage.Version||plan.After.LastPresenceVersion!=presence.Version)
            throw new InvalidDataException("Prey entry observation must be a pure new presence operation without VM/layout/outcome effects");
        owner.Revalidate(context,program,token);selector.Revalidate(context,program,prepared,token);
        return new(owner,selector,durable,stock,evidenceId,operationId,presence,plan);
    }
    private static void Fresh(LocalRaidOwnerWitness owner,LocalAccountSnapshot durable,LocalAssetsSnapshot stock)
    {
        if(durable?.Selected is not {} actor||!LocalEntryRules.Owns(durable,owner.Context.SessionId)
            ||durable.Account!=owner.Account.Account||durable.Epoch!=owner.Account.Epoch||durable.Phase!=owner.Account.Phase
            ||actor.Id!=owner.CharacterId||actor.Revision!=owner.CharacterRevision||actor.Gameplay.Progression.Hp==0
            ||owner.Account.Selected!.Gameplay.Progression.Hp==0||stock is null||!stock.Current(owner.Account)||!stock.Current(durable))
            throw new LocalEntryLeaseException();
    }
    public void Revalidate(CommandContext context,StageProgram program,LocalRaidDungeonDefinition prepared,
        LocalAccountSnapshot durable,LocalAssetsSnapshot stock,CancellationToken token=default)
    {
        owner.Revalidate(context,program,token);selector.Revalidate(context,program,prepared,token);
        if(!ReferenceEquals(this.durable,durable)||!ReferenceEquals(this.stock,stock))
            throw new InvalidDataException("Prey entry observation cannot replace its exact fresh-read witnesses");
        Fresh(owner,durable,stock);
    }
}
