using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalEvildomWarCoordinator
{
    private async Task<LocalEvildomWarResult> PlanRewardClaimAsync(LocalEvildomWarRuntime runtime,Participant[] participants,
        List<SessionReservation> reservations,SessionReservation owner,LocalEvildomWarWorldState state,CancellationToken token)
    {
        if(runtime.Progress is not {Completed:true} progress)return Rejected(runtime.Roster,"The actual final challenge is not complete");
        var before=new LocalAssetsSnapshot[participants.Length];
        for(int index=0;index<participants.Length;index++)
            before[index]=await assetsStore.ReadAssetsAsync(participants[index].Account!,participants[index].Snapshot.Get<LocalAssetsSnapshot>(),token);
        string key=LocalEvildomWarRewardClaimRules.Key(runtime.ChallengeId);
        int prior=before.Count(assets=>assets.Receipts.ContainsKey(key));
        if(prior!=0&&prior!=participants.Length)return Rejected(runtime.Roster,"The cohort contains conflicting permanent reward claim facts");
        var projections=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberProjection>();
        if(prior==participants.Length)
        {
            try
            {
                for(int index=0;index<participants.Length;index++)
                {
                    var p=participants[index];
                    var bundle=LocalEvildomWarRewardClaimRules.ReadCommitted(p.Account!,before[index],runtime.Mode,progress,p.Run,p.Member.Slot,p.Member.Identity.SelectionGeneration);
                    projections.Add(new(p.Member.Identity,new LocalEvildomWarRewardOutcome("RewardsReplay",p.Account!,before[index],p.Run,
                        Member(runtime.ChallengeId,runtime.Roster,p),bundle,progress.CompletedElapsedMilliseconds,false)));
                }
                var next=runtime with {RewardsReleased=true};
                if(!runtime.RewardsReleased)Publish(reservations,owner,state with {Challenges=state.Challenges.SetItem(runtime.Roster.Generation,next)},projections.ToImmutable(),null,token);
                return new(true,runtime.RewardsReleased?"RewardsReplay":"Rewards",null,runtime.Roster,projections.ToImmutable(),next);
            }
            catch(InvalidDataException error){return Rejected(runtime.Roster,error.Message);}
        }
        var plans=ImmutableArray.CreateBuilder<LocalEvildomWarRewardClaimMember>();
        try
        {
            for(int index=0;index<participants.Length;index++)
            {
                var p=participants[index];plans.Add(LocalEvildomWarRewardClaimRules.Plan(p.Account!,before[index],runtime.Mode,progress,p.Run,
                    p.Member.Slot,p.Member.Identity.SelectionGeneration));
            }
            LocalEvildomWarRewardClaimRules.ValidateMembers(plans.ToImmutable());
        }
        catch(InvalidDataException error){return Rejected(runtime.Roster,error.Message);}
        IPreparedLocalPartyDungeonWrite write;
        try{write=await warStore.PrepareRewardClaimsAsync(plans.ToImmutable(),token);}
        catch(LocalEntryPersistenceException){return Rejected(runtime.Roster,"Preparing complete cohort rewards rolled back");}
        using(write)
        {
            if(write.ProposedMembers.Length!=participants.Length)throw new InvalidDataException("Evildom reward writer omitted a real member");
            for(int index=0;index<participants.Length;index++)
            {
                var plan=plans[index];var actual=write.ProposedMembers[index];var p=participants[index];
                LocalPreparedGameplayProof.Validate(new ProposedWrite(actual),plan.Expected,plan.Before,plan.Character,plan.Assets);
                var bundle=LocalEvildomWarRewardClaimRules.ReadCommitted(actual.Account,actual.Assets,runtime.Mode,progress,p.Run,
                    p.Member.Slot,p.Member.Identity.SelectionGeneration);
                projections.Add(new(p.Member.Identity,new LocalEvildomWarRewardOutcome("Rewards",actual.Account,actual.Assets,p.Run,
                    Member(runtime.ChallengeId,runtime.Roster,p),bundle,progress.CompletedElapsedMilliseconds)));
            }
            var next=runtime with {RewardsReleased=true};
            if(!Publish(reservations,owner,state with {Challenges=state.Challenges.SetItem(runtime.Roster.Generation,next)},
                projections.ToImmutable(),write,token))return Rejected(runtime.Roster,"Committing complete cohort rewards rolled back");
            return new(true,"Rewards",null,runtime.Roster,projections.ToImmutable(),next);
        }
    }
}
