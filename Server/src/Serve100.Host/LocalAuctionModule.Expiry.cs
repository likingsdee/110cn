using Serve100.Game;
using Microsoft.Extensions.Logging;

namespace Serve100.Host;

public sealed partial class LocalAuctionModule
{
    private long _expiryCursor;
    public async Task<int> ExpireAsync(IReadOnlyList<RouteContext> peers,CancellationToken token)
    {
        int completed=0;
        long cutoff=Now,afterCursor=Interlocked.Read(ref _expiryCursor);
        var due=await auctions.ReadDueAuctionListingsAsync(cutoff,afterCursor,token);
        if(due.IsEmpty&&afterCursor!=0)
        {
            Interlocked.Exchange(ref _expiryCursor,0);
            due=await auctions.ReadDueAuctionListingsAsync(cutoff,0,token);
        }
        foreach(var candidate in due)
        {
            Interlocked.Exchange(ref _expiryCursor,candidate.ListingId);
            token.ThrowIfCancellationRequested();
            var seller=await auctions.FindAuctionSellerAsync(candidate.CharacterId,token);if(seller is null)continue;
            LocalSocialOwners? owners=null;bool commitInvoked=false;
            try
            {
                var online=seller.Account.OwnerGuid==Guid.Empty||seller.Account.Phase==LocalEntryPhase.Exited?null:
                    peers.SingleOrDefault(p=>p.Session.Id==seller.Account.OwnerGuid&&p.Session.Snapshot.Active);
                // An online account can only be changed through its existing live owner.
                if(seller.Account.OwnerGuid!=Guid.Empty&&seller.Account.Phase!=LocalEntryPhase.Exited&&online is null)continue;
                LocalSocialParticipant current;
                if(online is null)current=await social.ReadSocialParticipantAsync(seller.Account,token);
                else
                {
                    owners=await LocalSocialOwners.AcquireAsync([online],token);
                    current=await ReadOwnerAsync(online,owners.Snapshot(online),token);
                }
                var listing=current.Account.Characters.Single(c=>c.Id==candidate.CharacterId).Gameplay.Auction.Listings.SingleOrDefault(l=>l.Id==candidate.ListingId);
                if(listing is not {Status:LocalAuctionStatus.Active}||listing.ExpiresAt>Now)continue;
                LocalSocialParticipant after;byte[][] frames=[];
                using(var write=await auctions.PrepareAuctionExpiryAsync(current,candidate.CharacterId,listing.Id,catalog,Now,token))
                {
                    after=write.Proposed;
                    if(online is null){commitInvoked=true;write.Commit();}
                    else
                    {
                        frames=RefreshFrames(online.Client110Bridge,0,after,candidate.CharacterId);
                        var effects=new Dictionary<GameSession,CommandEffect>{{online.Session,new("LocalAuctionExpired",new Publication(after))}};
                        var committed=owners!.TryCommit(effects,()=>{commitInvoked=true;try{write.Commit();return true;}catch(LocalEntryPersistenceException){return false;}},token);
                        if(committed is null)continue;
                    }
                }
                completed++;
                if(owners is not null)await owners.ReleaseReservationsAsync();
                if(online is not null)await Send(online,frames,token);
            }
            catch(LocalEntryLeaseException) when(!commitInvoked){/* A concurrent login or owner command invalidated this read. */}
            catch(LocalEntryPersistenceException error)
            {log?.LogWarning("LocalAuctionExpiryRolledBack Listing={Listing} Phase={Phase}",candidate.ListingId,error.Phase);}
            catch(InvalidDataException error) when(!commitInvoked)
            {log?.LogWarning("LocalAuctionExpiryRejected Listing={Listing} Reason={Reason}",candidate.ListingId,error.Message);}
            finally{if(owners is not null)await owners.DisposeAsync();}
        }
        return completed;
    }
}
