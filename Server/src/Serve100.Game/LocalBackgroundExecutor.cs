using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalBackgroundStatus { Unlocked,Selected,Unchanged,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalBackgroundReplay(string Scene,LocalBackgroundUnlockCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalBackgroundOutcome(LocalBackgroundStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets=null,
    bool Apply=false,string? Reason=null,LocalBackgroundReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>!Apply?[]:Assets is null?[Account]:Replay is null?[Account,Assets]:[Account,Assets,Replay];
}
public sealed class LocalBackgroundExecutor(ILocalEntryStore accounts,ILocalAssetsStore assetsStore,ILocalBackgroundStore store,
    ILocalBackgroundCatalog catalog,ILocalTownRoutes towns,ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not(LocalBackgroundUnlockCommand or LocalBackgroundSelectCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        LocalAssetsSnapshot? before=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalBackgroundStatus status,string? reason=null)=>new("LocalBackground",new LocalBackgroundOutcome(status,account,before,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalBackgroundStatus.LeaseLost);
        try
        {
            if(command is LocalBackgroundSelectCommand selection)
            {
                if(account.Phase!=LocalEntryPhase.CharacterList||account.Selected is not null)return Reject(LocalBackgroundStatus.Rejected,"Background selection requires the roster");
                var current=await accounts.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);
                if(!LocalAssetsRules.SameAccountFacts(current,account))throw new LocalEntryLeaseException();
                var selected=LocalBackgroundRules.Select(account,selection.Group,selection.Id,catalog);
                if(LocalBackgroundRules.Same(selected,account.Backgrounds))return new("LocalBackground",new LocalBackgroundOutcome(LocalBackgroundStatus.Unchanged,account));
                var write=await store.PrepareBackgroundSelectionAsync(account,selection.Group,selection.Id,catalog,token);
                try
                {
                    var expected=account with{Backgrounds=selected,AssetRevision=checked(account.AssetRevision+1)};
                    if(!LocalAssetsRules.SameAccountFacts(expected,write.Proposed))throw new InvalidDataException("Background account writer changed unrelated facts");
                    return new("LocalBackground",Prepared:new SelectionPrepared(write,new("LocalBackground",new LocalBackgroundOutcome(LocalBackgroundStatus.Selected,write.Proposed,Apply:true)),Reject(LocalBackgroundStatus.PersistenceFailure,"Commit")));
                }
                catch{write.Dispose();throw;}
            }
            var request=(LocalBackgroundUnlockCommand)command;
            if(account.Phase!=LocalEntryPhase.TownReady||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
                ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return Reject(LocalBackgroundStatus.Rejected,"Background token requires the ready town owner");
            before=await assetsStore.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            string scene=LocalFatigueItemRules.Scene(account);
            if(context.Snapshot.Get<LocalBackgroundReplay>() is {} replay&&replay.Scene==scene&&replay.Request==request&&replay.Revision==before.Revision&&replay.AccountRevision==before.AccountRevision)
                return Reject(LocalBackgroundStatus.Replay,"Background token already committed");
            var readClock=clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var plan=LocalBackgroundRules.PlanUnlock(account,before,request,catalog,towns,readClock());
            var assetsWrite=await store.PrepareBackgroundUnlockAsync(account,before,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(assetsWrite,account,before,plan.Character,plan.Assets);
                var outcome=new LocalBackgroundOutcome(LocalBackgroundStatus.Unlocked,assetsWrite.ProposedAccount,assetsWrite.ProposedAssets,true,
                    Replay:new(scene,request,assetsWrite.ProposedAssets.Revision,assetsWrite.ProposedAssets.AccountRevision));
                var source=LocalItemRules.All(before).Single(row=>row.Location==0&&row.Slot==request.Slot);
                long[] deadlines=new[]{LocalFixedExpirationPolicy.EffectiveExpiry(source),LocalFixedExpirationPolicy.EffectiveResourceExpiration(source.Template)}
                    .Where(value=>value.HasValue).Select(value=>value!.Value).ToArray();
                long deadline=deadlines.Length==0?long.MaxValue:deadlines.Min();
                var durable=new LocalDungeonPreparedEffect(assetsWrite,new("LocalBackground",outcome),Reject(LocalBackgroundStatus.PersistenceFailure,"Commit"));
                return new("LocalBackground",Prepared:new SourcePrepared(durable,readClock,plan.UsedAt,deadline,
                    Reject(LocalBackgroundStatus.Rejected,"Background source expired before commit")));
            }
            catch{assetsWrite.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalBackgroundStatus.LeaseLost);}
        catch(LocalEntryPersistenceException error){return Reject(LocalBackgroundStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Reject(LocalBackgroundStatus.Rejected,error.Message);}
        catch(OverflowException){return Reject(LocalBackgroundStatus.Rejected,"Background account revision exceeds its supported range");}
    }
    private sealed class SelectionPrepared(IPreparedLocalEntryWrite write,CommandEffect success,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return failure;}}
        public void Dispose()=>write.Dispose();
    }
    private sealed class SourcePrepared(IPreparedCommandEffect inner,Func<long> clock,long usedAt,long deadline,CommandEffect expired):IPreparedCommandEffect
    {
        public CommandEffect Success=>inner.Success;
        public CommandEffect? Commit()
        {
            long now=clock();if(now<usedAt||now/1000>=deadline){Dispose();return expired;}
            return inner.Commit();
        }
        public void Dispose()=>inner.Dispose();
    }
}
