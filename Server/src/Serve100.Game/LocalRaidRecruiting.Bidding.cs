using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalRaidBiddingStatus {Registered,Reserved,Committed,Replay,RolledBack,Busy,Rejected,NotDue}
public sealed record LocalRaidBiddingReservation(Guid Id,LocalRaidBiddingAuction Before,LocalRaidBiddingIntent? Intent,
    LocalPlayerIdentity? Identity,bool Replay);
public sealed record LocalRaidBiddingOutcome(LocalRaidBiddingStatus Status,LocalRaidBiddingAuction? Auction=null,
    LocalRaidBiddingReservation? Reservation=null,string? Reason=null);
/// <summary>An exact store read, including its financial invariant check, is
/// the only source of a durable publication. It contains no player asset copy.</summary>
public sealed class LocalRaidBiddingStoredProof
{
    private LocalRaidBiddingStoredProof(LocalRaidBiddingAuction auction)=>Auction=auction;
    public LocalRaidBiddingAuction Auction {get;}
    public static async Task<LocalRaidBiddingStoredProof?> ReadAsync(ILocalRaidBiddingStore store,Guid id,CancellationToken token=default)
    {
        var auction=await store.ReadRaidBiddingAsync(id,token);if(auction is null)return null;
        LocalRaidBiddingRules.Validate(auction);return new(auction);
    }
    public static async Task<ImmutableArray<LocalRaidBiddingStoredProof>> ReadPageAsync(ILocalRaidBiddingStore store,Guid? after,CancellationToken token=default)
    {
        var rows=await store.ReadActiveRaidBiddingsPageAsync(after,token);
        if(rows.Length>64)throw new InvalidDataException("Auction recovery page exceeds its bounded contract");
        foreach(var row in rows)LocalRaidBiddingRules.Validate(row);
        return rows.Select(row=>new LocalRaidBiddingStoredProof(row)).ToImmutableArray();
    }
}
public sealed class LocalRaidBiddingRollback
{
    private LocalRaidBiddingRollback(LocalRaidBiddingReservation reservation)=>Reservation=reservation;
    public LocalRaidBiddingReservation Reservation {get;}
    internal static LocalRaidBiddingRollback BeforeStorage(LocalRaidBiddingReservation reservation)=>new(reservation);
    internal static LocalRaidBiddingRollback AfterRollback(LocalRaidBiddingReservation reservation,LocalEntryPersistenceException _)=>new(reservation);
}

public sealed partial class LocalRaidRecruiting
{
    private enum BiddingOperation {Register,ReserveBid,ReserveClock,Confirm,Abort}
    private sealed record BiddingCommand(BiddingOperation Operation,LocalRaidBiddingStoredProof? Proof=null,LocalPlayerIdentity? Player=null,
        byte Kind=0,uint Price=0,ushort Sequence=0,long Ordinal=0,long Gold=0,Guid RaidId=default,
        LocalRaidBiddingReservation? Reservation=null,LocalRaidBiddingRollback? Rollback=null):SessionCommand;
    private sealed record BiddingPublication(LocalRaidBiddingOutcome Result,LocalRaidRecruitingState? Next):IModuleOutcome
    {public string Status=>Result.Status.ToString();public ImmutableArray<IModuleState> StateChanges=>Next is null?[]:[Next];}
    public Task<LocalRaidBiddingOutcome> RegisterBiddingAsync(LocalRaidBiddingStoredProof proof,CancellationToken token=default)
        =>SubmitBidding(new(BiddingOperation.Register,proof),token);
    public Task<LocalRaidBiddingOutcome> ReserveBiddingBidAsync(LocalPlayerIdentity player,byte kind,uint price,ushort sequence,long ordinal,long gold,CancellationToken token=default)
        =>SubmitBidding(new(BiddingOperation.ReserveBid,Player:player,Kind:kind,Price:price,Sequence:sequence,Ordinal:ordinal,Gold:gold),token);
    public Task<LocalRaidBiddingOutcome> ReserveBiddingClockAsync(Guid raid,CancellationToken token=default)
        =>SubmitBidding(new(BiddingOperation.ReserveClock,RaidId:raid),token);
    public Task<LocalRaidBiddingOutcome> ConfirmBiddingAsync(LocalRaidBiddingReservation reservation,LocalRaidBiddingStoredProof proof,CancellationToken token=default)
        =>SubmitBidding(new(BiddingOperation.Confirm,proof,Reservation:reservation),token);
    public Task<LocalRaidBiddingOutcome> AbortBiddingAsync(LocalRaidBiddingRollback proof,CancellationToken token=default)
        =>SubmitBidding(new(BiddingOperation.Abort,Rollback:proof),token);
    public LocalRaidBiddingAuction? BiddingFor(LocalPlayerIdentity player)=>!LocalRaidLobbyRules.IsGuideChannel(player.ChannelType)
        &&LocalRaidLobbyRules.TryGetType(player.Session.Snapshot.Get<LocalChannelState>()?.Kind??LocalChannelKind.Town,out byte currentRaidType)
        ?Snapshot.Auctions.Values.Where(auction=>auction.RaidType==currentRaidType
            &&auction.Members.Any(member=>member.Account==player.Account&&member.Uid==player.Uid))
        .OrderByDescending(auction=>auction.Phase!=LocalRaidBiddingPhase.Complete).ThenByDescending(auction=>auction.CreatedAt).FirstOrDefault():null;
    private async Task<LocalRaidBiddingOutcome> SubmitBidding(BiddingCommand command,CancellationToken token)
    {
        var result=await _owner.SubmitAsync(command,token);
        return result.Outcome is BiddingPublication publication?publication.Result:throw new InvalidOperationException("Shared raid owner omitted auction result");
    }
    private CommandEffect BiddingEffect(LocalRaidRecruitingState before,LocalRaidRecruitingState? next,LocalRaidBiddingOutcome result,Func<bool>? validate=null)
    {
        var success=new CommandEffect("LocalRaidBidding",new BiddingPublication(result,next));
        if(next is null)return success;
        var failure=new CommandEffect("LocalRaidBidding",new BiddingPublication(new(LocalRaidBiddingStatus.Rejected,Reason:"Auction publication fences changed"),null));
        return new("LocalRaidBidding",Prepared:new Prepared(success,failure,()=>ReferenceEquals(Snapshot,before)&&(validate?.Invoke()??true)));
    }
    private CommandEffect ExecuteBidding(LocalRaidRecruitingState state,BiddingCommand request)
    {
        CommandEffect Result(LocalRaidBiddingStatus status,LocalRaidBiddingAuction? auction=null,LocalRaidBiddingReservation? reservation=null,string? reason=null)
            =>BiddingEffect(state,null,new(status,auction,reservation,reason));
        try
        {
            if(request.Operation==BiddingOperation.Register)
            {
                var auction=request.Proof!.Auction;
                if(state.Auctions.TryGetValue(auction.RaidId,out var prior))return SameAuction(prior,auction)?Result(LocalRaidBiddingStatus.Replay,prior)
                    :Result(LocalRaidBiddingStatus.Rejected,prior,reason:"A live auction can only change through its reserved durable publication");
                if(auction.Phase==LocalRaidBiddingPhase.Complete)return Result(LocalRaidBiddingStatus.Replay,auction);
                var registeredAt=(_runtimeServices?.Time??TimeProvider.System).GetUtcNow();
                var retained=state.Auctions.RemoveRange(state.Auctions.Where(pair=>pair.Value.Phase==LocalRaidBiddingPhase.Complete
                    &&pair.Value.DueAt.AddMinutes(1)<=registeredAt&&!state.BiddingPending.ContainsKey(pair.Key)).Select(pair=>pair.Key));
                if(retained.Count>=_maximumParticipants)return Result(LocalRaidBiddingStatus.Rejected,reason:"Shared auction capacity is exhausted");
                if(retained.Values.Any(old=>old.Phase!=LocalRaidBiddingPhase.Complete&&old.Members.Any(member=>member.Eligible
                    &&auction.Members.Any(next=>next.Eligible&&next.Account==member.Account&&next.Uid==member.Uid))))
                    return Result(LocalRaidBiddingStatus.Rejected,reason:"A qualified character already owns another active auction");
                return BiddingEffect(state,state with {Version=checked(state.Version+1),Auctions=retained.Add(auction.RaidId,auction)},new(LocalRaidBiddingStatus.Registered,auction));
            }
            if(request.Operation==BiddingOperation.Abort)
            {
                var reserved=request.Rollback!.Reservation;
                if(!state.BiddingPending.TryGetValue(reserved.Before.RaidId,out var current))return Result(LocalRaidBiddingStatus.Replay,state.Auctions.GetValueOrDefault(reserved.Before.RaidId));
                if(!ReferenceEquals(current,reserved))return Result(LocalRaidBiddingStatus.Rejected,reason:"Rollback belongs to another auction reservation");
                return BiddingEffect(state,state with {Version=checked(state.Version+1),BiddingPending=state.BiddingPending.Remove(reserved.Before.RaidId)},new(LocalRaidBiddingStatus.RolledBack,current.Before));
            }
            if(request.Operation==BiddingOperation.Confirm)
            {
                var reservation=request.Reservation!;var saved=request.Proof!.Auction;
                if(!state.BiddingPending.TryGetValue(reservation.Before.RaidId,out var pending))
                    return state.Auctions.TryGetValue(saved.RaidId,out var old)&&SameAuction(old,saved)?Result(LocalRaidBiddingStatus.Replay,old)
                        :Result(LocalRaidBiddingStatus.Rejected,reason:"No matching pending auction publication");
                if(!ReferenceEquals(pending,reservation)||!state.Auctions.TryGetValue(saved.RaidId,out var before)||!ReferenceEquals(before,reservation.Before))
                    return Result(LocalRaidBiddingStatus.Rejected,reason:"Durable auction proof has the wrong reservation or original publication");
                LocalRaidBiddingAuction expected;
                if(reservation.Intent is {} intent)
                {
                    var receipt=saved.Intents.FirstOrDefault(receipt=>receipt.Intent==intent);
                    if(reservation.Replay)expected=before;
                    else if(receipt is null)return Result(LocalRaidBiddingStatus.Rejected,before,reservation,"Original bid commit is still unresolved");
                    else expected=LocalRaidBiddingRules.Bid(before,intent,long.MaxValue,receipt.AcceptedAt).After;
                }
                else expected=LocalRaidBiddingRules.Advance(before,DateTimeOffset.MaxValue).After;
                if(!SameAuction(expected,saved))return Result(LocalRaidBiddingStatus.Rejected,before,reservation,"Persisted auction differs from the exact original reserved action");
                var next=state with {Version=checked(state.Version+1),Auctions=state.Auctions.SetItem(saved.RaidId,saved),BiddingPending=state.BiddingPending.Remove(saved.RaidId)};
                return BiddingEffect(state,next,new(LocalRaidBiddingStatus.Committed,saved,reservation));
            }
            LocalRaidBiddingAuction? subject;
            if(request.Operation==BiddingOperation.ReserveBid)
            {
                var player=request.Player!;
                if(!_participants.IsCurrent(player)||player.Session.Snapshot.Get<LocalAccountSnapshot>() is not {} account
                    ||!LocalEntryRules.Owns(account,player.OwnerGuid)||account.Account!=player.Account||account.Epoch!=player.Epoch
                    ||account.Selected?.Id!=player.Uid||account.Phase!=LocalEntryPhase.TownReady
                    ||player.Session.Snapshot.Get<LocalChannelState>() is not {Ready:true} channel||channel.SelectionGeneration!=player.SelectionGeneration)
                    return Result(LocalRaidBiddingStatus.Rejected,reason:"Auction actor is not the current actual account and character binding");
                subject=!LocalRaidLobbyRules.IsGuideChannel(LocalRaidLobbyRules.ChannelType(channel.Kind))
                    &&LocalRaidLobbyRules.TryGetType(channel.Kind,out byte channelRaidType)
                    ?state.Auctions.Values.SingleOrDefault(auction=>auction.Phase!=LocalRaidBiddingPhase.Complete
                        &&auction.RaidType==channelRaidType
                        &&auction.Members.Any(member=>member.Account==player.Account&&member.Uid==player.Uid&&member.Eligible)):null;
                if(subject is null)return Result(LocalRaidBiddingStatus.Rejected,reason:"该角色没有当前竞拍资格。");
            }
            else subject=state.Auctions.GetValueOrDefault(request.RaidId);
            if(subject is null)return Result(LocalRaidBiddingStatus.Rejected,reason:"No retained source auction exists");
            if(state.BiddingPending.TryGetValue(subject.RaidId,out var busy))return Result(LocalRaidBiddingStatus.Busy,subject,busy,"上次竞拍事务尚未确认，请稍后重试。");
            var time=_runtimeServices?.Time??TimeProvider.System;var now=time.GetUtcNow();
            LocalRaidBiddingIntent? proposed=null;bool replay=false;
            if(request.Operation==BiddingOperation.ReserveBid)
            {
                var player=request.Player!;
                proposed=new(subject.RaidId,subject.CurrentLot,subject.Revision,player.Account,player.Uid,request.Kind,request.Price,
                    player.OwnerGuid,player.Epoch,player.SelectionGeneration,request.Sequence,request.Ordinal);
                replay=LocalRaidBiddingRules.Bid(subject,proposed,request.Gold,now).Replay;
            }
            else if(subject.Phase==LocalRaidBiddingPhase.Complete||now<subject.DueAt)return Result(LocalRaidBiddingStatus.NotDue,subject);
            var claim=new LocalRaidBiddingReservation(Guid.NewGuid(),subject,proposed,request.Player,replay);
            return BiddingEffect(state,state with {Version=checked(state.Version+1),BiddingPending=state.BiddingPending.Add(subject.RaidId,claim)},
                new(LocalRaidBiddingStatus.Reserved,subject,claim),request.Player is {} actor?()=>_participants.IsCurrent(actor):null);
        }
        catch(LocalRaidBiddingRejectedException error){return Result(LocalRaidBiddingStatus.Rejected,reason:error.Message);}
    }
    private static bool SameAuction(LocalRaidBiddingAuction first,LocalRaidBiddingAuction second)=>LocalRaidRewardRules.Freeze(first)==LocalRaidRewardRules.Freeze(second);
}
