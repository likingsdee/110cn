using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalRaidBiddingBidCommand(byte KindRaw,uint Price,ushort Sequence):SessionCommand;
public sealed record LocalRaidBiddingClaimNextCommand:SessionCommand;
public enum LocalRaidBiddingPlayerStatus {None,Accepted,Rejected,Busy,RolledBack,Claimed,CapacityBlocked,Stale}
public sealed record LocalRaidBiddingClaimCursor(Guid Owner,long Epoch,ushort Uid,long Selection,string? After):IModuleState;
public sealed record LocalRaidBiddingPlayerOutcome(LocalRaidBiddingPlayerStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets=null,LocalRaidBiddingReservation? Reservation=null,LocalRaidBiddingTransition? Transition=null,
    string? Reason=null,LocalRaidBiddingClaimCursor? Cursor=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result is LocalRaidBiddingPlayerStatus.Accepted or LocalRaidBiddingPlayerStatus.Claimed
        ?Cursor is {} cursor?[Account,Assets!,cursor]:[Account,Assets!]:Cursor is {} scan?[scan]:[];
}

public sealed class LocalRaidBiddingExecutor(ILocalEntryStore entries,ILocalAssetsStore assets,ILocalRaidBiddingStore store,
    LocalRaidRecruiting recruiting,LocalRaidBiddingCoordinator coordinator,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalRaidBiddingBidCommand or LocalRaidBiddingClaimNextCommand))return await inner.ExecuteAsync(command,context,token);
        var old=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Result(LocalRaidBiddingPlayerStatus status,string? reason=null,LocalRaidBiddingReservation? reservation=null,LocalRaidBiddingClaimCursor? cursor=null)
            =>new("LocalRaidBiddingPlayer",new LocalRaidBiddingPlayerOutcome(status,old,Reservation:reservation,Reason:reason,Cursor:cursor));
        if(!LocalEntryRules.Owns(old,context.SessionId)||old.Selected is null||old.Phase!=LocalEntryPhase.TownReady
            ||context.Snapshot.Get<LocalChannelState>() is not {Ready:true} channel)return Result(LocalRaidBiddingPlayerStatus.Rejected);
        LocalRaidBiddingReservation? reserved=null;
        try
        {
            if(command is LocalRaidBiddingClaimNextCommand && !await store.HasPendingRaidBiddingCreditAsync(old,token))
            {
                var cursor=new LocalRaidBiddingClaimCursor(context.SessionId,old.Epoch,old.Selected.Id,channel.SelectionGeneration,null);
                return Result(LocalRaidBiddingPlayerStatus.None,cursor:cursor);
            }
            var account=await entries.ReadLocalEntryAsync(context.SessionId,old.Epoch,token);
            if(account.Account!=old.Account||account.Selected?.Id!=old.Selected.Id||account.Phase!=LocalEntryPhase.TownReady)return Result(LocalRaidBiddingPlayerStatus.Stale);
            account=account with {EmptyRosterProbe=old.EmptyRosterProbe,LastSceneTransition=old.LastSceneTransition};
            var stock=await assets.ReadAssetsAsync(account,token);
            if(command is LocalRaidBiddingBidCommand bid)
            {
                if(!recruiting.TryGetIdentity(context.SessionId,out var identity))return Result(LocalRaidBiddingPlayerStatus.Rejected);
                var reservation=await recruiting.ReserveBiddingBidAsync(identity,bid.KindRaw,bid.Price,bid.Sequence,
                    checked(context.Snapshot.ProcessedCommands+1),stock.Gold,token);
                if(reservation.Status!=LocalRaidBiddingStatus.Reserved)return Result(reservation.Status==LocalRaidBiddingStatus.Busy
                    ?LocalRaidBiddingPlayerStatus.Busy:LocalRaidBiddingPlayerStatus.Rejected,reservation.Reason);
                reserved=reservation.Reservation!;
                try{coordinator.Track(reserved);}
                catch{await recruiting.AbortBiddingAsync(LocalRaidBiddingRollback.BeforeStorage(reserved),CancellationToken.None);reserved=null;throw;}
                var write=await store.PrepareRaidBiddingBidAsync(account,stock,reserved.Before,reserved.Intent!,token);
                try
                {
                    var planned=LocalRaidBiddingRules.Debit(account,stock,write.Transition);
                    LocalPreparedGameplayProof.Validate(write,account,stock,account.Selected!,planned);
                    coordinator.Prepared(reserved);
                    var success=new CommandEffect("LocalRaidBiddingPlayer",new LocalRaidBiddingPlayerOutcome(LocalRaidBiddingPlayerStatus.Accepted,
                        write.ProposedAccount,write.ProposedAssets,reserved,write.Transition));
                    var prepared=new BidPrepared(success,Result(LocalRaidBiddingPlayerStatus.RolledBack,reservation:reserved),write,reserved,coordinator);
                    reserved=null;return new("LocalRaidBiddingPlayer",Prepared:prepared);
                }
                catch{write.Dispose();throw;}
            }
            var prior=context.Snapshot.Get<LocalRaidBiddingClaimCursor>();
            string? after=prior is not null&&prior.Owner==context.SessionId&&prior.Epoch==account.Epoch&&prior.Uid==account.Selected!.Id
                &&prior.Selection==channel.SelectionGeneration?prior.After:null;
            var credits=await store.ReadRaidBiddingCreditsPageAsync(account,after,token);
            if(credits.IsEmpty&&after is not null)credits=await store.ReadRaidBiddingCreditsPageAsync(account,null,token);
            LocalRaidBiddingClaimCursor Cursor(string? key)=>new(context.SessionId,account.Epoch,account.Selected!.Id,channel.SelectionGeneration,key);
            bool blocked=false;
            foreach(var credit in credits)
            {
                LocalAssetsSnapshot planned;
                try{planned=LocalRaidBiddingRules.Claim(account,stock,credit);}catch(LocalRaidBiddingCapacityException){blocked=true;continue;}
                var write=await store.PrepareRaidBiddingCreditClaimAsync(account,stock,credit,token);
                try
                {
                    LocalPreparedGameplayProof.Validate(write,account,stock,account.Selected!,planned);
                    return new("LocalRaidBiddingClaim",Prepared:new ClaimPrepared(new("LocalRaidBiddingClaim",
                        new LocalRaidBiddingPlayerOutcome(LocalRaidBiddingPlayerStatus.Claimed,write.ProposedAccount,write.ProposedAssets,Cursor:Cursor(credit.Key))),
                        Result(LocalRaidBiddingPlayerStatus.RolledBack),write));
                }
                catch{write.Dispose();throw;}
            }
            return Result(blocked?LocalRaidBiddingPlayerStatus.CapacityBlocked:LocalRaidBiddingPlayerStatus.None,
                cursor:Cursor(credits.Length==64?credits[^1].Key:null));
        }
        catch(LocalEntryLeaseException){return Result(LocalRaidBiddingPlayerStatus.Stale);}
        catch(LocalRaidBiddingRejectedException error){return Result(LocalRaidBiddingPlayerStatus.Rejected,error.Message);}
        finally
        {
            if(reserved is not null)
            {coordinator.Abandoned(reserved);await coordinator.FlushAsync(reserved,CancellationToken.None);}
        }
    }
    private sealed class BidPrepared(CommandEffect success,CommandEffect rollback,IPreparedLocalRaidBiddingBidWrite write,
        LocalRaidBiddingReservation reservation,LocalRaidBiddingCoordinator coordinator):IPreparedCommandEffect
    {
        private bool _started;
        public CommandEffect Success=>success;
        public CommandEffect? Commit()
        {
            _started=true;
            try{write.Commit();coordinator.Committed(reservation);return null;}
            catch(LocalEntryPersistenceException error){coordinator.RolledBack(reservation,error);return rollback;}
            catch(Exception error){coordinator.Uncertain(reservation,error);throw;}
        }
        public void Dispose(){try{write.Dispose();}finally{if(!_started)coordinator.Abandoned(reservation);}}
    }
    private sealed class ClaimPrepared(CommandEffect success,CommandEffect rollback,IPreparedLocalAssetsWrite write):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){return rollback;}}
        public void Dispose()=>write.Dispose();
    }
}
