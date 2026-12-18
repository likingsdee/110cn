using System.Collections.Immutable;
using System.Diagnostics;

namespace Serve100.Game;

public sealed partial class LocalEvildomWarCoordinator
{
    private long DeathTimestamp()=>checked((long)(_clock.GetTimestamp()*(decimal)Stopwatch.Frequency/_clock.TimestampFrequency));
    private bool DeathDue(Participant p)=>LocalRevivalRules.Due(p.Run,DeathTimestamp(),Stopwatch.Frequency);
    private static bool ConfirmedDeath(Participant p)=>p.Run.Phase==LocalDungeonPhase.Ready&&p.Account!.Selected!.Gameplay.Progression.Hp==0
        &&p.Snapshot.Get<LocalAssetsSnapshot>() is {} assets&&assets.BelongsTo(p.Account)&&LocalRevivalRules.HasCommittedPlayerDeath(assets,p.Run);
    private bool PartyDeathExpired(Participant[] participants)=>participants.All(p=>DeathDue(p)&&ConfirmedDeath(p));

    private async Task<(LocalRevivalOutcome Outcome,LocalEvildomWarLifeMember? Plan)> PlanLifeAsync(Participant p,SessionCommand command,CancellationToken token)
    {
        var captured=new LocalPartyDungeonPlanningStore(assetsStore);
        var executor=new LocalRevivalExecutor(captured,new FoundationExecutor(),DeathTimestamp);
        var effect=await executor.ExecuteAsync(command,new(p.Member.Identity.Session.Id,p.Snapshot),token);
        using var prepared=effect.Prepared;
        var outcome=(prepared?.Success.Outcome??effect.Outcome) as LocalRevivalOutcome
            ??throw new InvalidDataException("Evildom player lifecycle lost its actual revival operation");
        var plan=captured.Plan;
        return(outcome with {Recovery=null},plan is null?null:LocalEvildomWarLifeMember.Freeze(new(plan.Expected,plan.Before,p.Run,
            command,plan.Character,plan.Assets,outcome.Run)));
    }

    private async Task<LocalEvildomWarResult> PlanPlayerAsync(LocalPartyIdentity sender,SessionCommand command,LocalEvildomWarRuntime runtime,
        Participant[] participants,List<SessionReservation> reservations,SessionReservation owner,LocalEvildomWarWorldState state,CancellationToken token)
    {
        var target=participants.Single(p=>p.Member.Identity==sender);
        if(runtime.Run.Phase!=LocalDungeonPhase.Ready||runtime.Loaded.Count!=participants.Length)
            return Rejected(runtime.Roster,"Player death and revival require the actual completely loaded shared scene");
        if(runtime.Progress!.Completed)
        {
            if(command is not LocalPlayerDeathCommand death||death.RelatedActor!=0&&death.RelatedActor!=target.Account!.Selected!.Id)
                return Rejected(runtime.Roster,"The completed challenge cannot start another revival cycle");
            var assets=await assetsStore.ReadAssetsAsync(target.Account!,target.Snapshot.Get<LocalAssetsSnapshot>(),token);
            // A late self-report cannot change the actual committed final clear.
            var final=runtime.Progress.Dungeons.Single(row=>row.Attribute==LocalEvildomWarDungeonAttribute.Final);
            if(final.ClearReceipt is null||!assets.Receipts.TryGetValue(final.ClearReceipt,out var receipt))return Rejected(runtime.Roster,"Final clear receipt is absent");
            var input=System.Text.Json.JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
            _=LocalDungeonCombatRules.ReadCommittedDeath(target.Account!,assets,target.Run,target.Run.Scene!,input.Actor);
            return new(true,"PlayerDeathIgnored",null,runtime.Roster,[],runtime);
        }
        if(command is LocalCoinRevivalCommand&&DeathDue(target))
            return Rejected(runtime.Roster,"The personal revival window has expired");
        var (outcome,plan)=await PlanLifeAsync(target,command,token);
        if(outcome.Result is LocalRevivalStatus.Rejected or LocalRevivalStatus.Returned)
            return Rejected(runtime.Roster,outcome.Reason??"This player operation has no current revival qualification");
        if(plan is null)
            return new(true,"Player"+outcome.Result,null,runtime.Roster,[new(sender,new LocalEvildomWarLifeOutcome(outcome,false))],runtime);
        IPreparedLocalPartyDungeonWrite write;
        try {write=await warStore.PrepareLifecycleAsync([plan],token);}
        catch(LocalEntryPersistenceException){return Rejected(runtime.Roster,"Player lifecycle preparation rolled back");}
        using(write)
        {
            if(write.ProposedMembers.Length!=1)throw new InvalidDataException("Evildom personal operation changed an unrelated player");
            var actual=write.ProposedMembers[0];LocalPreparedGameplayProof.Validate(new ProposedWrite(actual),plan.Expected,plan.Before,plan.Character,plan.Assets);
            outcome=outcome with {Account=actual.Account,Assets=actual.Assets,Apply=true};
            var members=participants.Select(p=>new LocalPartyDungeonMemberProjection(p.Member.Identity,
                new LocalEvildomWarLifeOutcome(outcome,p.Member.Identity==sender))).ToImmutableArray();
            if(!Publish(reservations,owner,state,members,write,token))return Rejected(runtime.Roster,"Player lifecycle commit rolled back");
            return new(true,"Player"+outcome.Result,null,runtime.Roster,members,runtime);
        }
    }

    private async Task<LocalEvildomWarResult> RetreatPlayersAsync(LocalEvildomWarRuntime runtime,Participant[] participants,
        List<SessionReservation> reservations,SessionReservation owner,LocalEvildomWarWorldState state,string status,bool close,CancellationToken token)
    {
        var plans=ImmutableArray.CreateBuilder<LocalEvildomWarLifeMember>();
        foreach(var p in participants.Where(p=>p.Run.Phase==LocalDungeonPhase.Ready&&(p.Run.Death is not null||p.Account!.Selected!.Gameplay.Progression.Hp==0)))
        {
            var (outcome,plan)=await PlanLifeAsync(p,new LocalDungeonReturnCommand(),token);
            if(outcome.Result!=LocalRevivalStatus.Returned||plan is null)return Rejected(runtime.Roster,"The actual dead member could not return safely");
            plans.Add(plan);
        }
        IPreparedLocalPartyDungeonWrite? write=null;
        try
        {
            if(plans.Count!=0)
            {
                try {write=await warStore.PrepareLifecycleAsync(plans.ToImmutable(),token);}
                catch(LocalEntryPersistenceException){return Rejected(runtime.Roster,"Shared retreat recovery preparation rolled back");}
                if(write.ProposedMembers.Length!=plans.Count)throw new InvalidDataException("Evildom retreat omitted a real player recovery");
                for(int index=0;index<plans.Count;index++)LocalPreparedGameplayProof.Validate(new ProposedWrite(write.ProposedMembers[index]),
                    plans[index].Expected,plans[index].Before,plans[index].Character,plans[index].Assets);
            }
            var members=participants.Select(p=>
            {
                var actual=write?.ProposedMembers.SingleOrDefault(row=>row.Account.OwnerGuid==p.Account!.OwnerGuid);
                return new LocalPartyDungeonMemberProjection(p.Member.Identity,new LocalEvildomWarOutcome(status,actual?.Account??p.Account!,actual?.Assets,
                    LocalDungeonState.Empty,close?LocalEvildomWarMemberState.Empty:Member(runtime.ChallengeId,runtime.Roster,p)));
            }).ToImmutableArray();
            var progress=runtime.Progress!;
            if(!close&&progress.SelectedDungeon is not null)progress=LocalEvildomWarProgressRules.Retreat(progress,runtime.Run.RunId,_clock.GetTimestamp());
            var next=runtime with {Progress=progress,Run=LocalDungeonState.Empty,Loaded=ImmutableHashSet<Guid>.Empty,LoadingStarted=0};
            var nextState=state with {Challenges=close?state.Challenges.Remove(runtime.Roster.Generation):state.Challenges.SetItem(runtime.Roster.Generation,next)};
            if(!Publish(reservations,owner,nextState,members,write,token))return Rejected(runtime.Roster,"Shared retreat recovery commit rolled back");
            return new(true,status,null,runtime.Roster,members,close?null:next);
        }
        finally {write?.Dispose();}
    }
}
