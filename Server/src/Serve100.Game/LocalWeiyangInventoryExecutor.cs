namespace Serve100.Game;

// Only the dedicated47/48 whole-instance moves receive channel69 permission.
// Ordinary inventories continue through their existing town/dungeon gates.
public sealed class LocalWeiyangInventoryExecutor(ILocalAssetsStore store,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        if(command is not LocalAssetsMoveCommand move||!LocalWeiyangMoveRules.Handles(move.Move)
            ||account.Phase!=LocalEntryPhase.Selected)
            return await inner.ExecuteAsync(command,context,token);
        var previous=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAssetsStatus status,string reason)=>new("LocalAssets",new LocalAssetsOutcome(status,account,previous,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAssetsStatus.LeaseLost,"Weiyang move owner is retired");
        try
        {
            var scene=LocalWeiyangAssetScene.Capture(context,account)
                ??throw new InvalidDataException("Weiyang channel move requires its dedicated scene");
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(before,account);
            if(previous is not null&&previous.Current(account)&&LocalItemRules.SameAssets(previous,before))
                before=before with {LastMove=previous.LastMove};
            var request=move.Move;
            if(before.LastMove is {} replay&&replay.Request.MatchesRequest(request)&&replay.Revision==before.Revision)
                return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Replayed,account,before,replay.Result,Apply:true));
            var plan=LocalWeiyangMoveRules.Plan(account,before,request,scene);
            var write=await store.PrepareWeiyangMoveAsync(account,before,plan,token);
            try{return new("LocalAssets",Prepared:new Prepared(write,account,before,plan));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAssetsStatus.LeaseLost,"Weiyang move owner or revision is stale");}
        catch(LocalEntryPersistenceException error){return Reject(LocalAssetsStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Reject(LocalAssetsStatus.Rejected,error.Message);}
        catch(NotSupportedException error){return Reject(LocalAssetsStatus.Rejected,error.Message);}
    }

    private sealed class Prepared:IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;private readonly CommandEffect _failure;private int _disposed;
        public CommandEffect Success {get;}
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeiyangMovePlan plan)
        {
            _write=write;
            var proposed=write.ProposedAccount;var assets=write.ProposedAssets;
            var expected=LocalAssetsRules.ProposedGameplayAccount(account,before,account.Selected!,assets);
            LocalAssetsRules.Validate(assets,proposed);
            plan.Scene!.Require(proposed);
            if(!LocalAssetsRules.SameAccountFacts(proposed,expected)||!assets.Current(expected)
                ||!LocalAssetsRules.MatchesMaterialization(before,plan.Assets,assets))
                throw new InvalidDataException("Prepared Weiyang move differs from its complete frozen instance and saved town");
            Success=new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Moved,proposed,assets,plan.Result,true,true));
            _failure=new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.PersistenceFailure,account,before,Reason:"Commit"));
        }
        public CommandEffect? Commit()
        {try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}
