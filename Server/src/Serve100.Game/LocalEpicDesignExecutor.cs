using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalEpicDesignStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalEpicDesignReplay(Guid Owner,long Epoch,int CharacterId,LocalEpicDesignCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalEpicDesignOutcome(LocalEpicDesignStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalEpicDesignReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalEpicDesignStatus.Used&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public sealed class LocalEpicDesignExecutor(ILocalAssetsStore assetsStore,ILocalEpicDesignStore store,ILocalEpicDesignCatalog catalog,
    ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalEpicDesignCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalEpicDesignStatus status,string? reason=null)=>new("LocalEpicDesign",new LocalEpicDesignOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalEpicDesignStatus.LeaseLost);
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalEpicDesignStatus.Rejected,"Epic design requires a ready town");
        try
        {
            assets=await assetsStore.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalEpicDesignReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&replay.Request==use&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalEpicDesignStatus.Replay,"Epic design already applied");
            var plan=LocalEpicDesignRules.Plan(account,assets,use,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))());
            var write=await store.PrepareEpicDesignAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var success=new CommandEffect("LocalEpicDesign",new LocalEpicDesignOutcome(LocalEpicDesignStatus.Used,next,items,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,items.Revision,items.AccountRevision)));
                return new("LocalEpicDesign",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalEpicDesignStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalEpicDesignStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalEpicDesignStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalEpicDesignStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalEpicDesignStatus.Rejected,"Epic design values exceed supported bounds");}
    }
}
