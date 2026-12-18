using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidBiddingOwnerTests
{public static IEnumerable<(string,Func<Task>)> Cases()=>LocalRaidSharedPartyTests.BiddingCases();}

internal static partial class LocalRaidSharedPartyTests
{
    public static IEnumerable<(string,Func<Task>)> BiddingCases()
    {
        yield return("Raid bidding shares the real recruiting owner and publishes only exact durable bid proof",BiddingOwner);
        yield return("Raid bidding pending unknown result survives disconnect and rebinds only original account UID",BiddingReconnect);
    }
    private static LocalRaidBiddingAuction OwnerAuction(LocalPlayerIdentity[] players)
    {
        var now=DateTimeOffset.UtcNow;
        return RaidBiddingRulesTests.Auction() with {RaidType=6,Phase=LocalRaidBiddingPhase.Active,Revision=1,CreatedAt=now,
            DueAt=now.AddMinutes(5),Members=players.Select(player=>new LocalRaidBiddingMember(player.Account,player.Uid,
                player.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Name,true)).ToImmutableArray()};
    }
    private static async Task BiddingOwner()
    {
        await using var f=new Fixture();var players=new[]{await f.Player(1),await f.Player(2)};
        var db=new BiddingProofStore{Saved=OwnerAuction(players)};
        var proof=(await LocalRaidBiddingStoredProof.ReadAsync(db,db.Saved.RaidId))!;
        var imported=await f.Raids.RegisterBiddingAsync(proof);Check.Equal(LocalRaidBiddingStatus.Registered,imported.Status);
        Check.Equal(LocalRaidBiddingStatus.Replay,(await f.Raids.RegisterBiddingAsync(proof)).Status);
        var before=f.Raids.Snapshot;
        var reserved=await f.Raids.ReserveBiddingBidAsync(players[0],0,100,1,1,50000);
        Check.Equal(LocalRaidBiddingStatus.Reserved,reserved.Status);Check.Equal(1,f.Raids.Snapshot.BiddingPending.Count);
        Check.True(ReferenceEquals(before.Auctions[db.Saved.RaidId],f.Raids.Snapshot.Auctions[db.Saved.RaidId]));
        Check.Equal(LocalRaidBiddingStatus.Busy,(await f.Raids.ReserveBiddingBidAsync(players[1],0,100,1,1,50000)).Status);
        Check.Equal(LocalRaidBiddingStatus.Busy,(await f.Raids.ReserveBiddingClockAsync(db.Saved.RaidId)).Status);
        var claim=reserved.Reservation!;
        // An unchanged durable snapshot does not prove that an intended bid committed.
        var unchanged=(await LocalRaidBiddingStoredProof.ReadAsync(db,db.Saved.RaidId))!;
        Check.Equal(LocalRaidBiddingStatus.Rejected,(await f.Raids.ConfirmBiddingAsync(claim,unchanged)).Status);
        Check.Equal(1,f.Raids.Snapshot.BiddingPending.Count);
        db.Saved=LocalRaidBiddingRules.Bid(claim.Before,claim.Intent!,50000,DateTimeOffset.UtcNow).After;
        var committed=(await LocalRaidBiddingStoredProof.ReadAsync(db,db.Saved.RaidId))!;
        var confirmed=await f.Raids.ConfirmBiddingAsync(claim,committed);Check.Equal(LocalRaidBiddingStatus.Committed,confirmed.Status);
        Check.Equal(0,f.Raids.Snapshot.BiddingPending.Count);Check.Equal(100u,f.Raids.Snapshot.Auctions[db.Saved.RaidId].Current.HighestPrice);
        Check.Equal(LocalRaidBiddingStatus.Replay,(await f.Raids.ConfirmBiddingAsync(claim,committed)).Status);
        var abandoned=await f.Raids.ReserveBiddingBidAsync(players[1],0,10100,2,2,50000);
        Check.Equal(LocalRaidBiddingStatus.Reserved,abandoned.Status);
        var rollback=LocalRaidBiddingRollback.BeforeStorage(abandoned.Reservation!);
        Check.Equal(LocalRaidBiddingStatus.RolledBack,(await f.Raids.AbortBiddingAsync(rollback)).Status);
        Check.Equal(0,f.Raids.Snapshot.BiddingPending.Count);Check.Equal(100u,f.Raids.Snapshot.Auctions[db.Saved.RaidId].Current.HighestPrice);
    }
    private static async Task BiddingReconnect()
    {
        await using var f=new Fixture();var players=new[]{await f.Player(1),await f.Player(2)};var db=new BiddingProofStore{Saved=OwnerAuction(players)};
        await f.Raids.RegisterBiddingAsync((await LocalRaidBiddingStoredProof.ReadAsync(db,db.Saved.RaidId))!);
        var pending=(await f.Raids.ReserveBiddingBidAsync(players[0],0,100,1,1,50000)).Reservation!;
        f.Participants.Players.Remove(players[0].Session);await f.Raids.RetireAsync(players[0]);
        var replacement=await f.Player(1);
        Check.True(replacement.OwnerGuid!=players[0].OwnerGuid);Check.Equal(players[0].Uid,replacement.Uid);
        Check.Equal(LocalRaidBiddingStatus.Busy,(await f.Raids.ReserveBiddingBidAsync(replacement,0,100,1,1,50000)).Status);
        db.Saved=LocalRaidBiddingRules.Bid(pending.Before,pending.Intent!,50000,DateTimeOffset.UtcNow).After;
        Check.Equal(LocalRaidBiddingStatus.Committed,(await f.Raids.ConfirmBiddingAsync(pending,(await LocalRaidBiddingStoredProof.ReadAsync(db,db.Saved.RaidId))!)).Status);
        var next=await f.Raids.ReserveBiddingBidAsync(replacement,0,10100,2,2,50000);
        Check.Equal(LocalRaidBiddingStatus.Reserved,next.Status);Check.Equal(replacement.OwnerGuid,next.Reservation!.Intent!.Owner);
        Check.Equal(replacement.Uid,next.Reservation.Intent.Uid);Check.Equal(replacement.Account,next.Reservation.Intent.Account);
        var outsider=await f.Player(3);
        Check.Equal(LocalRaidBiddingStatus.Rejected,(await f.Raids.ReserveBiddingBidAsync(outsider,0,10100,3,3,50000)).Status);
        Check.Equal(LocalRaidBiddingStatus.Rejected,(await f.Raids.ReserveBiddingBidAsync(players[0],0,10100,3,3,50000)).Status);
        await f.Raids.AbortBiddingAsync(LocalRaidBiddingRollback.BeforeStorage(next.Reservation));
    }
    private sealed class BiddingProofStore:ILocalRaidBiddingStore
    {
        public LocalRaidBiddingAuction Saved=null!;
        public Task<LocalRaidBiddingAuction?> ReadRaidBiddingAsync(Guid id,CancellationToken token)=>Task.FromResult<LocalRaidBiddingAuction?>(Saved.RaidId==id?Saved:null);
        public ValueTask<IPreparedLocalRaidBiddingWrite> PrepareRaidBiddingCreationAsync(LocalRaidBiddingCreation c,CancellationToken t)=>throw new NotSupportedException();
        public Task<ImmutableArray<LocalRaidBiddingAuction>> ReadActiveRaidBiddingsPageAsync(Guid? a,CancellationToken t)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalRaidBiddingBidWrite> PrepareRaidBiddingBidAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalRaidBiddingAuction c,LocalRaidBiddingIntent i,CancellationToken t)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalRaidBiddingWrite> PrepareRaidBiddingAdvanceAsync(LocalRaidBiddingAuction a,CancellationToken t)=>throw new NotSupportedException();
        public Task<bool> HasPendingRaidBiddingCreditAsync(LocalAccountSnapshot a,CancellationToken t)=>throw new NotSupportedException();
        public Task<ImmutableArray<LocalRaidBiddingCredit>> ReadRaidBiddingCreditsPageAsync(LocalAccountSnapshot a,string? k,CancellationToken t)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareRaidBiddingCreditClaimAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalRaidBiddingCredit c,CancellationToken t)=>throw new NotSupportedException();
    }
}
