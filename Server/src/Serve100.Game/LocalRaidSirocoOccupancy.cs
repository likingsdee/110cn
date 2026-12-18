using System.Collections.Immutable;
namespace Serve100.Game;

/// <summary>One command's single-party consistency capsule. No persisted roster,
/// lease, kill proof, or publication authority is created.</summary>
public sealed partial class LocalRaidSirocoOccupancy
{
    private enum Presence {Empty,Selecting,Admitted,Terminal}
    private readonly CommandContext original;
    private readonly StageProgram program;
    private readonly StageExecutionState stage;
    private readonly LocalRaidOwnerWitness? owner;
    private readonly LocalRaidRunWitness? witness;
    private readonly LocalRaidDungeonDefinition? prepared;
    private readonly ushort member;
    private readonly Presence presence;
    private readonly bool initial;
    private LocalRaidSirocoOccupancy(CommandContext original,StageProgram program,StageExecutionState stage,LocalRaidSirocoOccupancyDefinition definition,
        ushort member,bool initial,LocalRaidOwnerWitness? owner,LocalRaidRunWitness? witness,LocalRaidDungeonDefinition? prepared,Presence presence)
    {this.original=original;this.program=program;this.stage=stage;Definition=definition;this.member=member;this.initial=initial;this.owner=owner;this.witness=witness;this.prepared=prepared;this.presence=presence;}
    public LocalRaidSirocoOccupancyDefinition Definition {get;}
    private static InvalidDataException Invalid(string message)=>new(message);
    private static bool CanonicalRecovery(SessionSnapshot s)=>s.Get<LocalTownRecovery>() is not {} r||ReferenceEquals(r,LocalTownRecovery.Empty);
    private static void Stage(StageProgram p,StageExecutionState s,LocalRaidSirocoOccupancyDefinition d)
    {
        if(s?.Scope is not {} scope||scope.RaidType!=6||scope.StageIndex!=0||scope.PhaseGeneration<=0||scope.Owner==Guid.Empty||scope.Epoch<=0
            ||scope.RaidId==Guid.Empty||scope.SourceIdentity!=d.SourceIdentity||s.Version<0||s.ClockTick<0||s.Symbols is null||s.Dungeons is null
            ||scope.SourceIdentity!=StageRuntimeKernel.SourceIdentity(p))throw Invalid("Occupancy needs the exact ordinary Siroco phase0 VM/source scope.");
    }
    private static ushort Initial(CommandContext c,StageProgram p,StageExecutionState s,LocalRaidSirocoOccupancyDefinition d)
    {
        Stage(p,s,d);var snapshot=c.Snapshot;var account=snapshot.Get<LocalAccountSnapshot>();var channel=snapshot.Get<LocalChannelState>();
        var raid=snapshot.Get<LocalRaidState>();var party=snapshot.Get<LocalRaidSubpartyState>();var run=snapshot.Get<LocalDungeonState>();
        if(!snapshot.Active||c.SessionId==Guid.Empty||account?.Selected is not {} actor||!LocalEntryRules.Owns(account,c.SessionId)
            ||account.Phase!=LocalEntryPhase.TownReady||channel is not {Ready:true}||channel.SelectionGeneration<=0||raid is null||!raid.Current(account,channel)
            ||raid.RaidType!=6||raid.Mode!=LocalRaidMode.Normal||raid.Phase is not (LocalRaidPhase.Recruiting or LocalRaidPhase.Preparing)
            ||raid.Members.IsDefaultOrEmpty||!raid.Members.SequenceEqual(new[]{actor.Id})||party is null||!party.Current(account,channel,raid)||party.CharacterId!=actor.Id
            ||party.PartyId==raid.RaidId||snapshot.Get<LocalRaidExecutionState>() is not null||snapshot.Get<LocalRaidDungeonState>() is not null
            ||run is not null&&!ReferenceEquals(run,LocalDungeonState.Empty)||!CanonicalRecovery(snapshot)
            ||s.Scope.Owner!=c.SessionId||s.Scope.Epoch!=account.Epoch||s.Scope.RaidId!=raid.RaidId||s.Version!=0||s.Cleared)
            throw Invalid("Initial occupancy requires the actual preparing single party, no execution/binding/recovery and absent or canonical empty run.");
        var expected=StageRuntimeKernel.Create(p,s.Scope);
        if(s.ClockTick!=expected.ClockTick||!s.Symbols.IsEmpty||!s.Timers.IsEmpty||!s.DeferredStates.IsEmpty||s.Dungeons.Count!=expected.Dungeons.Count
            ||s.Dungeons.Any(pair=>!expected.Dungeons.TryGetValue(pair.Key,out var value)||value!=pair.Value))throw Invalid("Injected initial VM baseline.");
        return actor.Id;
    }
    public static LocalRaidSirocoOccupancy CaptureInitial(CommandContext context,StageProgram program,StageExecutionState initialStage,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();var d=LocalRaidSirocoOccupancyDefinition.Freeze(program,token);ushort m=Initial(context,program,initialStage,d);
        token.ThrowIfCancellationRequested();return new(context,program,initialStage,d,m,true,null,null,null,Presence.Empty);
    }
    public static LocalRaidSirocoOccupancy CaptureCurrent(CommandContext context,StageProgram program,LocalRaidDungeonDefinition? prepared=null,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();var d=LocalRaidSirocoOccupancyDefinition.Freeze(program,token);var o=LocalRaidOwnerWitness.Capture(context,program,token);
        var s=o.Execution.Stage;Stage(program,s,d);
        var run=context.Snapshot.Get<LocalDungeonState>();var b=context.Snapshot.Get<LocalRaidDungeonState>();
        if(ReferenceEquals(run,LocalDungeonState.Empty))
        {
            if(b is not null&&(prepared is null||b.Scope!=o.Scope||b.SelectionGeneration!=o.SelectionGeneration||b.PartyId!=o.PartyId||b.PartyIndex!=o.PartyIndex
                ||b.GroupNumber!=o.GroupNumber||b.RunId!=Guid.Empty||b.Entered||b.CommittedEntry is not null||b.StageVersion<=0||b.StageVersion>s.Version||b.Dungeon is 0 or >int.MaxValue
                ||prepared.RaidType!=6||prepared.StageIndex!=0||prepared.Dungeon!=b.Dungeon||prepared.SourceHash!=b.SourceHash||prepared.Layout is null
                ||prepared.Layout.ResourceHash!=b.LayoutHash||!d.Types.ContainsKey(new(checked((int)b.Dungeon)))))throw Invalid("Unknown or foreign retired binding.");
            if(b is not null)Returned(context);
            else if(!CanonicalRecovery(context.Snapshot)||context.Snapshot.Get<LocalRaidPreyReturnRecovery>() is not null)
                throw Invalid("An unbound empty run cannot ignore a pending or foreign return proof.");
            return new(context,program,s,d,o.CharacterId,false,o,null,prepared,Presence.Empty);
        }
        if(!CanonicalRecovery(context.Snapshot))throw Invalid("A live run cannot coexist with pending or foreign recovery.");
        if(run is null||run.Phase is not (LocalDungeonPhase.Selecting or LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)||prepared is null)
            throw Invalid("Current occupancy needs canonical Empty or its actual prepared selector/entered run.");
        var w=run.Phase==LocalDungeonPhase.Selecting?LocalRaidRunWitness.CaptureSelectingForOccupancy(o,context,prepared,token):o.CaptureRun(context,prepared,run.Phase,token);
        if(!d.Types.ContainsKey(new(checked((int)w.Dungeon))))throw Invalid("Undeclared actual run.");
        var presence=run.Phase==LocalDungeonPhase.Selecting?Presence.Selecting:Presence.Admitted;
        if(run.DungeonCleared)
        {
            if(run.Phase!=LocalDungeonPhase.Ready||w.Assets is null)throw Invalid("Only actual Ready can possess a committed clear.");
            _=LocalRaidStageBattleClear.ReadCommitted(context,program,prepared,w.Assets,token);presence=Presence.Terminal;
        }
        else if(context.Snapshot.Get<LocalDungeonSettlementState>() is {ResultSent:true} result&&result.Current(o.Account,run))throw Invalid("Result flag alone cannot remove an admitted run.");
        token.ThrowIfCancellationRequested();return new(context,program,s,d,o.CharacterId,false,o,w,prepared,presence);
    }
    private static void Returned(CommandContext context)
    {
        // The existing private owner proof pins the actual retired binding,
        // original runtime origin, scope/selection, UID and pending barrier.
        // A structurally similar Empty/binding pair is not an empty-set proof.
        bool pending=!CanonicalRecovery(context.Snapshot);
        if(context.Snapshot.Get<LocalRaidPreyReturnRecovery>() is not {} proof||!proof.Current(context,pending))
            throw Invalid("Retired occupancy requires its exact private same-owner return proof.");
    }
    public void Revalidate(CommandContext context,StageProgram program,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();if(context.SessionId!=original.SessionId||!ReferenceEquals(context.Snapshot,original.Snapshot)||!ReferenceEquals(program,this.program))
            throw Invalid("Occupancy cannot leave its original command snapshot and exact program reference.");
        if(initial){_=Initial(original,this.program,StageRuntimeKernel.Create(this.program,stage.Scope),Definition);}
        else{owner!.Revalidate(context,program,token);witness?.Revalidate(context,program,prepared!,token);if(witness is null&&context.Snapshot.Get<LocalRaidDungeonState>() is not null)Returned(context);}
    }
    public LocalRaidSirocoOccupancy ForStep(StageExecutionState exactStage,CancellationToken token=default)
    {
        Revalidate(original,program,token);Stage(program,exactStage,Definition);
        if(exactStage.Scope!=stage.Scope||exactStage.Version<stage.Version||exactStage.ClockTick<stage.ClockTick||exactStage.Version==stage.Version&&!ReferenceEquals(exactStage,stage))
            throw Invalid("Old or substituted occupancy VM step.");
        return new(original,program,exactStage,Definition,member,initial,owner,witness,prepared,presence);
    }
    private void Actual(LocalRaidRunWitness actual,LocalDungeonPhase phase,CancellationToken token)
    {
        Revalidate(original,program,token);if(witness is null||actual is null||prepared is null||!ReferenceEquals(actual.Run,witness.Run)||!ReferenceEquals(actual.Binding,witness.Binding)
            ||!ReferenceEquals(actual.Owner.Execution,witness.Owner.Execution)||!ReferenceEquals(actual.Owner.Account,witness.Owner.Account)||actual.Phase!=phase)
            throw Invalid("Proposal must name this command's exact actual run and owner.");
        actual.Revalidate(original,program,prepared,token);
    }
    public LocalRaidSirocoOccupancy ProposeEntered(LocalRaidRunWitness selector,LocalDungeonState loading,LocalDungeonActorSpace actors,CancellationToken token=default)
    {
        Actual(selector,LocalDungeonPhase.Selecting,token);if(presence!=Presence.Selecting||loading is null||actors is null)throw Invalid("Only actual selector may propose Loading occupancy.");
        var layout=prepared!.Layout;var oldActors=original.Snapshot.Get<LocalDungeonActorSpace>()??new(original.SessionId);
        var scenes=LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(layout)).ToArray();int count=Math.Max(1,scenes.Sum(s=>checked(s.Monsters.Length+s.Companions.Length)));long first=oldActors.NextActor;
        if(oldActors.Owner!=original.SessionId||first is <402 or >ushort.MaxValue)throw Invalid("Foreign actor allocator.");
        foreach(uint code in scenes.SelectMany(s=>s.PassiveObjectCodes).Distinct().Order()){if(code<first)continue;if(code>=first+count)break;first=checked((long)code+1);}long end=checked(first+count);
        var expected=selector.Run with {Phase=LocalDungeonPhase.Loading,ActorFirst=loading.ActorFirst,Seed=loading.Seed,RewardLevel=owner!.Account.Selected!.Level,
            StartedAtTimestamp=loading.StartedAtTimestamp,Room=layout.Start,RequestedDungeon=selector.Dungeon,Visited=loading.Visited};
        if(end>ushort.MaxValue||loading.ActorFirst!=first||actors.Owner!=original.SessionId||actors.NextActor!=end||loading!=expected||loading.Visited is null
            ||!loading.Visited.SetEquals(new[]{(layout.Start.X,layout.Start.Y)})||loading.StartedAtTimestamp<owner.Execution.Origin!.StartedAtTick||loading.StartedAtTimestamp<stage.ClockTick)
            throw Invalid("Entered occupancy must join exact proposed Loading run and complete source actor range.");
        token.ThrowIfCancellationRequested();return new(original,program,stage,Definition,member,false,owner,witness,prepared,Presence.Admitted);
    }
    public LocalRaidSirocoOccupancy ProposeGaveUp(LocalRaidRunWitness ready,CancellationToken token=default)
    {
        Actual(ready,LocalDungeonPhase.Ready,token);if(presence!=Presence.Admitted||!ready.IsBattleActive||ready.Binding.CommittedClear is not null)throw Invalid("GaveUp needs an actual active run.");
        return new(original,program,stage,Definition,member,false,owner,witness,prepared,Presence.Terminal);
    }
    public LocalRaidSirocoOccupancy ProposeClear(LocalRaidQualifiedClearTransition qualified,CancellationToken token=default)
    {
        if(witness is null||prepared is null||qualified is null||presence!=Presence.Admitted)throw Invalid("Clear needs an admitted run and qualified transition.");
        Actual(witness,LocalDungeonPhase.Ready,token);qualified.Validate(original,program,prepared,witness);token.ThrowIfCancellationRequested();
        return new(original,program,stage,Definition,member,false,owner,witness,prepared,Presence.Terminal);
    }
    internal void ValidateBinding(StageProgram program,StageExecutionState exactStage,ImmutableArray<ushort> members)
    {
        Revalidate(original,program);Stage(program,exactStage,Definition);if(!ReferenceEquals(exactStage,stage)||members.IsDefaultOrEmpty||!members.SequenceEqual(new[]{member}))throw Invalid("Mechanics needs exact capsule VM and one real UID roster.");
    }
    internal int Count(StageProgram program,StageExecutionState exactStage,StageDomainPlanningContext context,string type,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();ValidateBinding(program,exactStage,[member]);
        if(type!=LocalRaidSirocoOccupancyDefinition.Type||context is null||context.Scope!=stage.Scope||context.InputVersion!=stage.Version||context.ClockTick<stage.ClockTick
            ||context.Symbols is null||context.Dungeons is null||context.PlannedDomainRequests is null)throw Invalid("Foreign occupancy source/phase/current VM prefix/type query.");
        return presence==Presence.Admitted&&witness is not null&&Definition.Types[new(checked((int)witness.Dungeon))]==type?1:0;
    }
}
