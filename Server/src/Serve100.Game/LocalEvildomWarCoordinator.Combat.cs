using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed partial class LocalEvildomWarCoordinator
{
    private async Task<LocalEvildomWarResult> PlanCombatAsync(LocalPartyIdentity sender,LocalDungeonDeathCommand report,
        LocalEvildomWarRuntime runtime,Participant[] participants,List<SessionReservation> reservations,
        SessionReservation owner,LocalEvildomWarWorldState state,CancellationToken token)
    {
        if(combat is null||runtime.Run is not {Phase:LocalDungeonPhase.Ready,Scene:{}} run
            ||runtime.Loaded.Count!=participants.Length||!LocalDungeonCombatRules.BodyMatches(report))
            return Rejected(runtime.Roster,"Combat requires the complete loaded scene and its prepared combat services");
        var reporter=participants.Single(p=>p.Member.Identity==sender);
        if(report.ActorKey==0&&report.ReportedOwnerKey==ushort.MaxValue&&report.CompleteBody.Length==74
            &&report.CompleteBody[30]==0&&report.CompleteBody.AsSpan(6,24).IndexOfAnyExcept((byte)0)<0)
            return new(true,"ScriptRemovalObserved",null,runtime.Roster,[],runtime);
        if(reporter.Account!.Selected!.Gameplay.Progression.Hp==0||reporter.Run.Death is not null)
            return Rejected(runtime.Roster,"Only a living loaded real member can report this combat event");
        bool objectSource=run.Definition?.EvildomClearCondition is {DestroyObject:true} objective&&objective.Code==report.ActorKey;
        if(!objectSource&&report.ActorKey is 0 or >=ushort.MaxValue)return Rejected(runtime.Roster,"This report is not a generated monster actor");
        ushort actor=objectSource?(ushort)0:checked((ushort)report.ActorKey);var room=run.Scene;
        var members=ImmutableArray.CreateBuilder<LocalEvildomWarCombatMember>();
        var projections=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberProjection>();
        var admitted=participants.Select(p=>new LocalEvildomWarAdmissionPartyMember(p.Account!.Account,p.Account.OwnerGuid,
            p.Account.Epoch,p.Account.Selected!.Id,p.Member.Identity.SelectionGeneration)).ToImmutableArray();
        var witness=new LocalEvildomWarCombatWitness(runtime.ChallengeId,runtime.Roster.Generation,runtime.Roster.Version,
            runtime.RoomGeneration,checked((uint)Math.Min(3000000,_clock.GetElapsedTime(run.StartedAtTimestamp,_clock.GetTimestamp()).TotalMilliseconds)),sender.Owner,sender.Character,admitted);
        bool repeated=objectSource?run.DeadPassiveObjects.Contains((room.X,room.Y,report.ActorKey)):run.DeadActors.Contains(actor);
        if(repeated)
        {
            try
            {
                foreach(var p in participants)
                {
                    var assets=await assetsStore.ReadAssetsAsync(p.Account!,p.Snapshot.Get<LocalAssetsSnapshot>(),token);
                    if(objectSource)LocalEvildomWarObjectClearProof.ReadCommitted(p.Account!,assets,p.Run,report);
                    else
                    {
                        _=LocalDungeonCombatRules.ReadCommittedDeath(p.Account!,assets,p.Run,room,actor);
                        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(assets.Receipts[LocalDungeonCombatRules.DeathKey(p.Run,room,actor)].Input)!;
                        if(input.Body!=Convert.ToBase64String(report.CompleteBody.AsSpan()))throw new InvalidDataException("Repeated death differs from its complete original report");
                    }
                    projections.Add(new(p.Member.Identity,new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Replay,p.Account!,assets,p.Run,actor)
                        {PassiveObjectCode=objectSource?report.ActorKey:null}));
                }
                return new(true,"CombatReplay",null,runtime.Roster,projections.ToImmutable(),runtime);
            }
            catch(InvalidDataException error){return Rejected(runtime.Roster,error.Message);}
        }
        foreach(var p in participants)
        {
            if(objectSource)
            {
                try
                {
                    var before=await assetsStore.ReadAssetsAsync(p.Account!,p.Snapshot.Get<LocalAssetsSnapshot>(),token);
                    bool returnsToWaiting=run.Definition!.Id!=runtime.Mode.Dungeons.Single(d=>d.RawFlag==1).DungeonId;
                    var objectPlan=LocalEvildomWarObjectClearProof.Plan(p.Account!,before,p.Run,report,witness,combat.Quests,returnsToWaiting);
                    var proof=new LocalBattlePassCombatProof(p.Run,objectPlan.Run,room,0,combat.Quests)
                        {EvildomObject=new(p.Run,objectPlan.Run,report,witness,combat.Quests){RecoverDeadOnClear=returnsToWaiting}};
                    var objectOutcome=new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,p.Account!,objectPlan.Assets,objectPlan.Run,0,
                        QuestChanged:!LocalItemRules.SameProfile(p.Account!.Selected!.Gameplay,objectPlan.Character.Gameplay),Apply:true)
                        {PassiveObjectCode=report.ActorKey,DungeonClearCommitted=true,ProvenanceVersion=LocalEvildomWarObjectClearProof.Policy};
                    members.Add(LocalEvildomWarCombatMember.Freeze(new(p.Account!,before,objectPlan.Character,objectPlan.Assets,objectOutcome,proof,null)));continue;
                }
                catch(InvalidDataException error){return Rejected(runtime.Roster,error.Message);}
            }
            var planning=new LocalPartyDungeonPlanningStore(assetsStore);
            var planner=new LocalDungeonCombatExecutor(planning,combat.Quests,combat.Progression,combat.Experience,new FoundationExecutor(),
                enabled:true,skills:combat.Skills,questItems:combat.QuestItems,timeProvider:_clock,
                enableServerQuestDropRolls:false,petGrowth:combat.PetGrowth);
            var effect=await planner.ExecuteAsync(report with {EvildomParty=witness},new(p.Member.Identity.Session.Id,p.Snapshot),token);
            using var preparation=effect.Prepared;
            var outcome=(preparation?.Success.Outcome??effect.Outcome) as LocalDungeonCombatOutcome;
            if(outcome is null||outcome.Result is not (LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay))
                return Rejected(runtime.Roster,outcome?.Reason??"A complete member combat plan is unavailable");
            if(outcome.Result!=LocalDungeonCombatStatus.Accepted||planning.Plan is not {} plan||planning.BattlePass is null)
                return Rejected(runtime.Roster,"A first shared death must carry its complete captured gameplay plan");
            members.Add(LocalEvildomWarCombatMember.Freeze(new(plan.Expected,plan.Before,plan.Character,plan.Assets,outcome,planning.BattlePass,planning.PetGrowth)));
        }
        // A nonfinal clear returns everyone to the waiting area. Recover the
        // dead member in this same combat transaction, before removing its run.
        bool finalScene=run.Definition!.Id==runtime.Mode.Dungeons.Single(d=>d.RawFlag==1).DungeonId;
        if(!finalScene)
            for(int index=0;index<members.Count;index++)
            {
                var member=members[index];
                if(!member.Outcome.Run.DungeonCleared||member.Expected.Selected!.Gameplay.Progression.Hp!=0&&member.Outcome.Run.Death is null)continue;
                var character=member.Character with {Gameplay=member.Character.Gameplay with {Progression=member.Character.Gameplay.Progression with
                    {Hp=checked((uint)member.Character.Stats.Get("hp_max")),Mp=checked((uint)member.Character.Stats.Get("mp_max"))}}};
                members[index]=LocalEvildomWarCombatMember.Freeze(new(member.Expected,member.Before,character,member.Assets,
                    member.Outcome,member.BattlePass,member.PetGrowth));
            }
        var plans=members.ToImmutable();
        try {LocalEvildomWarCombatRules.ValidateMembers(plans);}
        catch(InvalidDataException error){return Rejected(runtime.Roster,error.Message);}
        LocalDungeonState canonical=plans[0].Outcome.Run;
        if(plans.Any(m=>Fingerprint(m.Outcome.Run)!=Fingerprint(canonical)))
            return Rejected(runtime.Roster,"The complete member plans disagree about the canonical scene transition");
        var progress=runtime.Progress!;
        long qualifiedAt=_clock.GetTimestamp();
        if(LocalEvildomWarProgressRules.RemainingSeconds(progress,qualifiedAt)==0)
            return await AbortRejectedAsync(runtime,owner,state,reservations,"ChallengeExpired","The challenge deadline expired during combat preparation",token);
        if(canonical.DungeonCleared)
        {
            // Complete is internal to Game. The only live caller supplies an
            // accepted, validated first death plan, then publishes it only after
            // the whole cohort's durable COMMIT has been confirmed.
            string key=objectSource?LocalEvildomWarObjectClearProof.Key(canonical,report.ActorKey):LocalDungeonCombatRules.DeathKey(canonical,room,actor);
            progress=LocalEvildomWarProgressRules.Complete(progress,run.RunId,run.Definition!.Id,key,qualifiedAt);
        }
        if(progress.Completed)
        {
            var combined=ImmutableArray.CreateBuilder<LocalEvildomWarCombatMember>(plans.Length);
            try
            {
                for(int index=0;index<plans.Length;index++)
                {
                    var member=plans[index];var admission=LocalEvildomWarAdmissionRules.Committed(member.Expected,member.Before,runtime.ChallengeId);
                    combined.Add(admission.Rewards is null?member:LocalEvildomWarRewardClaimRules.CombineFinal(member,runtime.Mode,progress,
                        participants[index].Member.Slot,participants[index].Member.Identity.SelectionGeneration));
                }
                plans=combined.ToImmutable();LocalEvildomWarCombatRules.ValidateMembers(plans);
            }
            catch(InvalidDataException error){return Rejected(runtime.Roster,error.Message);}
        }
        IPreparedLocalPartyDungeonWrite write;
        try {write=await warStore.PrepareCombatAsync(plans,token);}
        catch(LocalEntryPersistenceException){return Rejected(runtime.Roster,"Shared combat preparation rolled back");}
        using(write)
        {
            if(write.ProposedMembers.Length!=participants.Length)throw new InvalidDataException("Shared combat writer omitted a real member");
            for(int i=0;i<participants.Length;i++)
            {
                var actual=write.ProposedMembers[i];var plan=plans[i];var p=participants[i];
                LocalPreparedGameplayProof.Validate(new ProposedWrite(actual),plan.Expected,plan.Before,plan.Character,plan.Assets);
                plan.BattlePass!.ValidateMaterialized(plan.Expected,plan.Before,actual.Assets);
                plan.FinalRewards?.ValidateMaterialized(actual.Account,actual.Assets);
                var committed=plan.Outcome with {Account=actual.Account,Assets=actual.Assets,Run=plan.Outcome.Run,Apply=true};
                projections.Add(new(p.Member.Identity,canonical.DungeonCleared
                    ?new LocalEvildomWarSceneClearOutcome(committed,Member(runtime.ChallengeId,runtime.Roster,p),!progress.Completed):committed));
            }
            var next=runtime with {Run=canonical.DungeonCleared&&!progress.Completed?LocalDungeonState.Empty:canonical,Progress=progress,
                Loaded=canonical.DungeonCleared&&!progress.Completed?ImmutableHashSet<Guid>.Empty:runtime.Loaded,
                LastClearedRuns=canonical.DungeonCleared?projections.ToImmutableDictionary(p=>p.Identity.Session.Id,
                    p=>((LocalEvildomWarSceneClearOutcome)p.Outcome).Combat.Run):runtime.LastClearedRuns};
            if(!Publish(reservations,owner,state with {Challenges=state.Challenges.SetItem(runtime.Roster.Generation,next)},
                projections.ToImmutable(),write,token))return Rejected(runtime.Roster,"Shared combat commit rolled back");
            return new(true,canonical.DungeonCleared?"SceneCleared":"CombatAccepted",null,runtime.Roster,projections.ToImmutable(),next);
        }
    }
}
