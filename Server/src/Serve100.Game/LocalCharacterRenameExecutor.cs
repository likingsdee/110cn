using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalCharacterRenameReplay(Guid Owner,long Epoch,ushort Character,long Revision,long AccountRevision,
    string Request):IModuleState;
public sealed class LocalCharacterRenameExecutor(ILocalAssetsStore assetsStore,ILocalEntryStore entryStore,
    ILocalCharacterRenameStore renameStore,ILocalCharacterRenameCatalog catalog,ICommandExecutor inner,
    ILocalTownRoutes? towns=null,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        bool purchase=command is LocalCashBuyCommand cash&&!cash.Commodities.IsDefault&&cash.Commodities.Contains(LocalCharacterRenameRules.Commodity);
        if(!purchase&&command is not (LocalCharacterRenameActivateCommand or LocalCharacterRenameCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Failure(LocalCharacterRenameStatus status,string? reason=null)=>purchase
            ?new("LocalCommerce",new LocalCommerceOutcome(status switch {LocalCharacterRenameStatus.LeaseLost=>LocalCommerceStatus.LeaseLost,
                LocalCharacterRenameStatus.PersistenceFailure=>LocalCommerceStatus.PersistenceFailure,_=>LocalCommerceStatus.Rejected},account,assets,Reason:reason,Error:20))
            :new("LocalCharacterRename",new LocalCharacterRenameOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalCharacterRenameStatus.LeaseLost);
        try
        {
            long now=(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))();
            if(command is LocalCharacterRenameCommand rename)
            {
                var current=LocalRosterLayoutRules.Align(await entryStore.ReadLocalEntryAsync(context.SessionId,account.Epoch,token),account.Characters);
                if(!LocalAssetsRules.SameAccountFacts(current with {EmptyRosterProbe=account.EmptyRosterProbe,LastSceneTransition=account.LastSceneTransition},account))
                    throw new LocalEntryLeaseException();
                string key=JsonSerializer.Serialize(rename);
                if(context.Snapshot.Get<LocalCharacterRenameReplay>() is {} old&&old.Owner==account.OwnerGuid&&old.Epoch==account.Epoch
                    &&old.Request==key&&old.AccountRevision==account.AssetRevision&&account.Characters.Any(c=>c.Id==old.Character&&c.Revision==old.Revision))
                    return new("LocalCharacterRename",new LocalCharacterRenameOutcome(LocalCharacterRenameStatus.Changed,account));
                var changed=LocalCharacterRenameRules.Complete(account,rename,now);
                var expected=account with {Characters=account.Characters.Select(c=>c.Id==changed.Id?changed:c).ToImmutableArray()};
                var write=await renameStore.PrepareCharacterRenameAsync(account,rename,now,token);
                try
                {
                    if(!LocalAssetsRules.SameAccountFacts(write.Proposed with {EmptyRosterProbe=expected.EmptyRosterProbe,LastSceneTransition=expected.LastSceneTransition},expected))
                        throw new InvalidDataException("Character rename writer returned unrelated account facts");
                    var applied=new LocalCharacterRenameOutcome(LocalCharacterRenameStatus.Changed,write.Proposed,Apply:true)
                        {Replay=new(account.OwnerGuid,account.Epoch,changed.Id,changed.Revision,account.AssetRevision,key)};
                    return new("LocalCharacterRename",Prepared:new Prepared(write,new("LocalCharacterRename",applied),Failure(LocalCharacterRenameStatus.PersistenceFailure,"Commit rolled back")));
                }
                catch{write.Dispose();throw;}
            }
            var townScene=LocalNativeItemSceneRules.RequireOrdinaryTownOrClient110Lobby(context,account,towns);
            if(townScene is null&&!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
                return Failure(LocalCharacterRenameStatus.Rejected,"Character rename requires a ready town");
            assets=await assetsStore.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            string request=JsonSerializer.Serialize(command,command.GetType());
            string scene=$"rename:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}";
            if(purchase&&context.Snapshot.Get<LocalCommerceReplay>() is {} prior&&prior.Request==request&&prior.Scene==scene
                &&prior.Revision==assets.Revision&&prior.AccountRevision==assets.AccountRevision)
                return new("LocalCommerce",prior.Result with {Account=account,Assets=assets,Apply=false,Replay=null});
            if(!purchase&&context.Snapshot.Get<LocalCharacterRenameReplay>() is {} replay&&replay.Owner==account.OwnerGuid
                &&replay.Epoch==account.Epoch&&replay.Character==account.Selected.Id&&replay.Request==request&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return new("LocalCharacterRename",new LocalCharacterRenameOutcome(LocalCharacterRenameStatus.Activated,account,assets));
            var plan=LocalCharacterRenameRules.Grant(account,assets,(command as LocalCharacterRenameActivateCommand)?.SourceSlot,command as LocalCashBuyCommand,catalog,now);
            var prepared=await assetsStore.PrepareCharacterRenameGrantAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(prepared,account,assets,plan.Character,plan.Assets);
                var next=prepared.ProposedAccount;var after=prepared.ProposedAssets;CommandEffect success;
                if(purchase)
                {
                    var result=new LocalCommerceOutcome(LocalCommerceStatus.CashBought,next,after,Apply:true);
                    result=result with {Replay=new(request,after.Revision,after.AccountRevision,result){Scene=scene}};
                    success=new("LocalCommerce",result);
                }
                else success=new("LocalCharacterRename",new LocalCharacterRenameOutcome(LocalCharacterRenameStatus.Activated,next,after,Apply:true)
                    {Replay=new(next.OwnerGuid,next.Epoch,next.Selected!.Id,after.Revision,after.AccountRevision,request)});
                return new("LocalCharacterRename",Prepared:new LocalDungeonPreparedEffect(prepared,success,Failure(LocalCharacterRenameStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{prepared.Dispose();throw;}
        }
        catch(LocalEntryNameTakenException){return Failure(LocalCharacterRenameStatus.NameTaken);}
        catch(LocalEntryLeaseException){return Failure(LocalCharacterRenameStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Failure(LocalCharacterRenameStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Failure(LocalCharacterRenameStatus.Rejected,ex.Message);}
        catch(OverflowException){return Failure(LocalCharacterRenameStatus.Rejected,"Character rename value overflow");}
    }
    private sealed class Prepared(IPreparedLocalEntryWrite write,CommandEffect success,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){write.Dispose();return failure;}}
        public void Dispose()=>write.Dispose();
    }
}
