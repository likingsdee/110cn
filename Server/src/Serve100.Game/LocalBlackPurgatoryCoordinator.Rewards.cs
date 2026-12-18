using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed partial class LocalBlackPurgatoryCoordinator
{
    private async Task<LocalBlackPurgatoryResult> ClaimReserved(Participant[] participants,List<SessionReservation> reservations,SessionReservation owner,
        LocalBlackPurgatoryWorldState state,LocalBlackPurgatoryCohort previous,CancellationToken token)
    {
        if(previous.Phase!=LocalBlackPurgatoryPhase.Cleared||!previous.Run.DungeonCleared||rewardCatalog is null)
            return Reject(previous.Roster,"Black Purgatory result requires the complete committed clear and reward source");
        if(previous.RewardsClaimed)return Result(previous,"RewardReplay",[]);
        if(previous.PendingRewards.IsEmpty)
        {
            // Validate every durable member clear before drawing. Publish the
            // bounded plan and its clock independently of the award transaction.
            var proofs=ImmutableDictionary.CreateBuilder<ushort,string>();
            foreach(var participant in participants)
            {
                var before=await assetsStore.ReadAssetsAsync(participant.Account,token);
                proofs.Add(participant.Member.Identity.Character,ClearProof(participant.Account,before,participant.Run,previous));
            }
            var source=catalog.Get(previous.Mode)!.Mazes.Single(maze=>maze.Dungeon.MazeIndex==previous.Run.Definition!.MazeIndex).Dungeon;
            var plannedAt=Now().ToUniversalTime();var rewards=ImmutableDictionary.CreateBuilder<ushort,LocalBlackExileRewardPlan>();
            foreach(var participant in participants)
                rewards.Add(participant.Member.Identity.Character,rewardCatalog.Plan(source,previous.Stage,
                    bound=>checked((uint)RandomNumberGenerator.GetInt32(checked((int)bound))),plannedAt)
                    with {UnlimitedChallenges=catalog.Get(previous.Mode)!.Rules.UnlimitedChallenges});
            var frozen=previous with {PendingRewards=rewards.ToImmutable(),PendingRewardPlannedAt=plannedAt,PendingRewardClearProofs=proofs.ToImmutable()};
            return Publish(reservations,owner,state,frozen,[],null,token)?Result(frozen,"RewardPlanned",[])
                :Reject(previous.Roster,"Black Purgatory reward plan publication was cancelled");
        }
        if(previous.PendingRewards.Count!=participants.Length||previous.PendingRewardClearProofs.Count!=participants.Length||previous.PendingRewardPlannedAt==default)
            return Reject(previous.Roster,"Black Purgatory reward plan lacks its complete frozen clock and clear proof");
        var commits=ImmutableArray.CreateBuilder<LocalBlackPurgatoryMemberCommit>();
        foreach(var participant in participants)
        {
            var run=participant.Run;var before=await assetsStore.ReadAssetsAsync(participant.Account,token);
            string proof=ClearProof(participant.Account,before,run,previous);
            if(!previous.PendingRewardClearProofs.TryGetValue(participant.Member.Identity.Character,out string? frozenProof)||frozenProof!=proof
                ||!previous.PendingRewards.TryGetValue(participant.Member.Identity.Character,out var reward))
                return Reject(previous.Roster,"Black Purgatory frozen reward clear identity changed");
            var claim=LocalBlackExileRewardRules.PlanClaim(participant.Account,before,previous.ChallengeId,run,
                reward,previous.PendingRewardPlannedAt,proof);
            if(claim.Ordinal==0||before.Receipts.ContainsKey(LocalBlackExileRewardRules.ClaimKey(previous.ChallengeId)))continue;
            commits.Add(new(participant.Account,before,claim.Character,claim.Assets,run));
        }
        var plans=commits.ToImmutable();using var write=plans.IsEmpty?null:await store.PrepareBlackPurgatoryAsync(plans,token);
        if(write is not null)ValidateProposed(write,plans);
        var next=previous with {RewardsClaimed=true};var members=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberProjection>();
        foreach(var participant in participants)
        {
            int index=Enumerable.Range(0,plans.Length).SingleOrDefault(i=>plans[i].Expected.OwnerGuid==participant.Account.OwnerGuid,-1);
            var result=index<0?null:write!.ProposedMembers[index];
            members.Add(new(participant.Member.Identity,new LocalBlackPurgatoryOutcome("RewardGranted",result?.Account??participant.Account,
                result?.Assets??participant.Snapshot.Get<LocalAssetsSnapshot>(),participant.Run,next,true)));
        }
        var projections=members.ToImmutable();return Publish(reservations,owner,state,next,projections,write,token)
            ?Result(next,"RewardGranted",projections):Reject(previous.Roster,"Black Purgatory reward transaction was rolled back; the same frozen draw is retained");
    }
    public string ClearProof(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,LocalBlackPurgatoryCohort state)
    {
        var admission=LocalBlackPurgatoryEntryRules.Require(account,assets,run);
        var mode=catalog.Get(state.Mode)??throw new InvalidDataException("Black Purgatory clear source mode is absent");
        var room=run.Room??throw new InvalidDataException("Black Purgatory terminal scene is absent");
        if(state.Phase!=LocalBlackPurgatoryPhase.Cleared||!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready||!run.DungeonCleared
            ||run.Death is not null&&!LocalRevivalRules.HasCommittedPlayerDeath(assets,run)
            ||room.MapId!=state.Layout.Maze.ClearMapId||room.X!=run.Definition!.BossX||room.Y!=run.Definition.BossY
            ||!run.InitializedRooms.Contains((room.X,room.Y))||!LocalDungeonCombatRules.RoomCleared(run,room)
            ||run.BlackPurgatoryEntry?.ChallengeId!=state.ChallengeId)throw new InvalidDataException("Black Purgatory reward lacks a loaded committed terminal map");
        var proofs=ImmutableArray.CreateBuilder<LocalRewardReceipt>();ushort first=LocalDungeonNavigation.ActorBase(run);
        bool boss=false;
        for(int at=0;at<room.Monsters.Length;at++)
        {
            var monster=room.Monsters[at];if(!monster.BlocksRoom)continue;ushort actor=checked((ushort)(first+at));
            var result=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
            proofs.Add(assets.Receipts[LocalDungeonCombatRules.DeathKey(run,room,actor)]);
            if(monster.Code==mode.Rules.BossMonsterId&&monster.Type==3&&result.DungeonCleared)boss=true;
        }
        if(!boss)throw new InvalidDataException("Black Purgatory final named boss has no permanent clear death proof");
        return JsonSerializer.Serialize(new {Policy="LocalBlackPurgatoryCommittedClear/v1",admission,Identity=run.BlackPurgatoryEntry,
            state.Stage,state.SourceHash,state.Layout.PolicyHash,TerminalDeaths=proofs.ToImmutable()});
    }
}
