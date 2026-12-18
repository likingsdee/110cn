using System.Collections.Immutable;
using System.Diagnostics;

namespace Serve100.Game;

public sealed record LocalEvildomChallengeLifeOutcome(LocalRevivalOutcome Personal,bool Subject,LocalDungeonRoom? ActualRoom) : IModuleOutcome
{
    public string Status=>Personal.Status;
    public ImmutableArray<IModuleState> StateChanges=>Subject?Personal.StateChanges:[];
}
public sealed record LocalEvildomChallengeLifeMember(LocalAccountSnapshot Expected,LocalAssetsSnapshot Before,
    LocalDungeonState BeforeRun,LocalEvildomChallengeContext Context,SessionCommand Command,LocalCharacter Character,
    LocalAssetsSnapshot Assets,LocalDungeonState Run)
{
    private LocalEvildomChallengeLifeMember? _source;
    internal static LocalEvildomChallengeLifeMember Freeze(LocalEvildomChallengeLifeMember source)=>source with {_source=source};
    public void Validate()
    {
        if(_source is not {} s||!ReferenceEquals(s.Expected,Expected)||!ReferenceEquals(s.Before,Before)||!ReferenceEquals(s.BeforeRun,BeforeRun)
            ||!ReferenceEquals(s.Context,Context)||!ReferenceEquals(s.Command,Command)||!ReferenceEquals(s.Character,Character)
            ||!ReferenceEquals(s.Assets,Assets)||!ReferenceEquals(s.Run,Run)||!BeforeRun.Current(Expected)||BeforeRun.EvildomChallengeProof is not {} proof
            ||Command is not (LocalPlayerDeathCommand or LocalCoinRevivalCommand or LocalDungeonReturnCommand or LocalDeathExpiryCommand))
            throw new InvalidDataException("CN personal lifecycle requires the unchanged actual Game-planned operation");
        _=LocalEvildomChallengeEntryRules.Committed(Expected,Before,BeforeRun.Definition!,Context,proof.SelectionGeneration);
        LocalAssetsRules.ValidateGameplayPlan(Expected,Before,Character,Assets);
    }
}

public sealed partial class LocalEvildomChallengeCoordinator
{
    private async Task<LocalEvildomChallengeResult> ReturnCohortAsync(LocalEvildomChallengeRuntime runtime,Participant[] participants,
        List<SessionReservation> held,SessionReservation owner,LocalEvildomChallengeWorldState state,byte option,CancellationToken token)
    {
        var plans=ImmutableArray.CreateBuilder<LocalEvildomChallengeLifeMember>();
        foreach(var p in participants.Where(p=>p.Run.Phase==LocalDungeonPhase.Ready))
        {
            var planning=new LocalPartyDungeonPlanningStore(assetsStore);var command=new LocalDungeonReturnCommand();
            var effect=await new LocalRevivalExecutor(planning,new FoundationExecutor(),LifeTimestamp).ExecuteAsync(command,new(p.Member.Identity.Session.Id,p.Snapshot),token);
            using var captured=effect.Prepared;
            if(captured?.Success.Outcome is not LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} outcome||planning.Plan is not {} plan)
                return Rejected(runtime.Roster,"A real CN member has no qualified common return plan");
            // Do not save a healthy zero-change return solely for its temporary
            // planner revision. The native scene teardown is still published.
            if(plan.Character.State==plan.Expected.Selected!.State&&LocalItemRules.SameProfile(plan.Character.Gameplay,plan.Expected.Selected.Gameplay)
                &&LocalItemRules.SameAssets(plan.Before,plan.Assets))continue;
            plans.Add(LocalEvildomChallengeLifeMember.Freeze(new(plan.Expected,plan.Before,p.Run,runtime.Entry!,command,plan.Character,plan.Assets,outcome.Run)));
        }
        IPreparedLocalPartyDungeonWrite? write=null;
        try
        {
            if(plans.Count>0)
                try{write=await store.PrepareReturnAsync(plans.ToImmutable(),token);}
                catch(LocalEntryPersistenceException){return Rejected(runtime.Roster,"CN complete return preparation rolled back");}
            if(write is not null&&write.ProposedMembers.Length!=plans.Count)throw new InvalidDataException("CN return writer omitted a changed actual member");
            var changes=new Dictionary<Guid,LocalPartyDungeonMemberResult>();
            for(int i=0;i<plans.Count;i++)
            {
                var plan=plans[i];var actual=write!.ProposedMembers[i];
                LocalPreparedGameplayProof.Validate(new Proposed(actual),plan.Expected,plan.Before,plan.Character,plan.Assets);changes.Add(plan.Expected.OwnerGuid,actual);
            }
            var projections=participants.Select(p=>
            {
                changes.TryGetValue(p.Account!.OwnerGuid,out var actual);
                return new LocalPartyDungeonMemberProjection(p.Member.Identity,new LocalEvildomChallengeOutcome("Exited",actual?.Account??p.Account,
                    LocalDungeonState.Empty,actual?.Assets,ExitOption:option));
            }).ToImmutableArray();
            if(!Publish(held,owner,state with {Runs=state.Runs.Remove(runtime.Roster.Generation)},projections,write,token))
                return Rejected(runtime.Roster,"CN complete return commit rolled back");
            return new(true,"Exited",null,runtime.Roster,projections);
        }
        finally{write?.Dispose();}
    }
    // The common self-forfeit and one-person/one-coin policy is explicit local
    // behavior. Native coin-info6 and char-coin-time10000 remain source metadata;
    // no unsupported party-wide counter is inferred from those fields.
    private long LifeTimestamp()=>checked((long)(_clock.GetTimestamp()*(double)Stopwatch.Frequency/_clock.TimestampFrequency));
    public bool PersonalExpiryDue(LocalDungeonState run)=>run.Phase==LocalDungeonPhase.Ready&&!run.DungeonCleared
        &&LocalRevivalRules.Due(run,LifeTimestamp(),Stopwatch.Frequency);
    private async Task<LocalEvildomChallengeResult> LifeAsync(LocalPartyIdentity sender,SessionCommand command,
        LocalEvildomChallengeRuntime runtime,Participant[] participants,List<SessionReservation> held,SessionReservation owner,
        LocalEvildomChallengeWorldState state,CancellationToken token)
    {
        var subject=participants.Single(p=>p.Member.Identity==sender);var run=subject.Run;
        if(run.Phase!=LocalDungeonPhase.Ready||run.Scene is null||!run.InitializedRooms.Contains((run.Scene.X,run.Scene.Y)))
            return Rejected(runtime.Roster,"CN personal lifecycle requires this member's actual loaded room");
        if(run.DungeonCleared)
        {
            if(command is not LocalPlayerDeathCommand)return Rejected(runtime.Roster,"The completed CN scene is already awaiting its native result board");
            var saved=await assetsStore.ReadAssetsAsync(subject.Account!,subject.Snapshot.Get<LocalAssetsSnapshot>(),token);RequireMaterials(saved,run);
            return new(true,"LifeIgnored",null,runtime.Roster,[],runtime);
        }
        if(command is LocalDeathExpiryCommand expiry&&(expiry.Run!=run.RunId||expiry.Cycle!=run.DeathCycle||!PersonalExpiryDue(run)))
            return new(true,"LifeIgnored",null,runtime.Roster,[],runtime);
        if(command is LocalCoinRevivalCommand&&PersonalExpiryDue(run))
            return Rejected(runtime.Roster,"The personal revival window has expired");
        if(command is LocalDeathExpiryCommand||command is LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand&&run.Death is not null)
        {
            if(participants.All(p=>p.Run.Phase==LocalDungeonPhase.Idle||PersonalExpiryDue(p.Run)&&p.Account!.Selected!.Gameplay.Progression.Hp==0
                &&p.Snapshot.Get<LocalAssetsSnapshot>() is {} assets&&assets.BelongsTo(p.Account)&&LocalRevivalRules.HasCommittedPlayerDeath(assets,p.Run)))
                return await ReturnCohortAsync(runtime,participants,held,owner,state,0,token);
            return command is LocalDeathExpiryCommand?new(true,"LifeIgnored",null,runtime.Roster,[],runtime):
                Rejected(runtime.Roster,"A personal death return cannot move the party");
        }
        var planning=new LocalPartyDungeonPlanningStore(assetsStore);
        var executor=new LocalRevivalExecutor(planning,new FoundationExecutor(),LifeTimestamp);
        var effect=await executor.ExecuteAsync(command,new(sender.Session.Id,subject.Snapshot),token);
        using var captured=effect.Prepared;
        var outcome=(captured?.Success.Outcome??effect.Outcome) as LocalRevivalOutcome;
        if(outcome is null||outcome.Result==LocalRevivalStatus.Rejected)return Rejected(runtime.Roster,outcome?.Reason??"CN personal lifecycle planner is absent");
        if(captured is null||planning.Plan is null)
            return new(true,"Life"+outcome.Result,null,runtime.Roster,[new(sender,new LocalEvildomChallengeLifeOutcome(outcome,true,run.Scene))],runtime);
        var plan=planning.Plan;
        var qualified=LocalEvildomChallengeLifeMember.Freeze(new(plan.Expected,plan.Before,run,runtime.Entry!,command,plan.Character,plan.Assets,outcome.Run));
        IPreparedLocalPartyDungeonWrite write;
        try{write=await store.PrepareLifeAsync(qualified,token);}
        catch(LocalEntryPersistenceException){return Rejected(runtime.Roster,"CN personal lifecycle preparation rolled back");}
        using(write)
        {
            if(write.ProposedMembers.Length!=1)throw new InvalidDataException("CN personal writer changed more than the actual subject");
            var actual=write.ProposedMembers[0];LocalPreparedGameplayProof.Validate(new Proposed(actual),plan.Expected,plan.Before,plan.Character,plan.Assets);
            var committed=outcome with {Account=actual.Account,Assets=actual.Assets,Recovery=null,Apply=true};
            var next=runtime with {Runs=runtime.Runs.SetItem(sender.Session.Id,committed.Run),LoadingStarted=runtime.LoadingStarted.Remove(sender.Session.Id)};
            var projections=participants.Select(p=>new LocalPartyDungeonMemberProjection(p.Member.Identity,
                new LocalEvildomChallengeLifeOutcome(committed,p.Member.Identity==sender,run.Scene))).ToImmutableArray();
            if(!Publish(held,owner,state with {Runs=state.Runs.SetItem(runtime.Roster.Generation,next)},projections,write,token))
                return Rejected(runtime.Roster,"CN personal lifecycle commit rolled back");
            return new(true,"Life"+committed.Result,null,runtime.Roster,projections,next);
        }
    }
}
