using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalCargoTransportStatus { Transferred,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalCargoTransportReplay(Guid Owner,long Epoch,ushort CharacterId,string Scene,
    LocalCargoTransportCommand Request,long Revision,long AccountRevision,ushort DestinationSlot,uint Remaining):IModuleState;
public sealed record LocalCargoTransportOutcome(LocalCargoTransportStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null,byte Error=7,bool Apply=false,
    LocalCargoTransportReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>!Apply||Assets is null?[]:Replay is null?[Account,Assets]:[Account,Assets,Replay];
}
public sealed class LocalCargoTransportExecutor(ILocalAssetsStore store,ILocalCargoTransportCatalog catalog,
    ILocalTownRoutes towns,ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalCargoTransportCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalCargoTransportStatus status,string? reason=null,byte error=7)
            =>new("LocalCargoTransport",new LocalCargoTransportOutcome(status,account,assets,reason,error));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalCargoTransportStatus.LeaseLost);
        try
        {
            var townScene=LocalNativeItemSceneRules.RequireOrdinaryTownOrClient110Lobby(context,account,towns);
            assets=await store.ReadAssetsAsync(account,assets?.BelongsTo(account)==true?assets:null,token);
            token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            string scene=townScene?.TownIdentity??$"{account.Selected!.Town}:{account.Selected.Area}";
            if(context.Snapshot.Get<LocalCargoTransportReplay>() is {} replay&&replay.Owner==account.OwnerGuid
                &&replay.Epoch==account.Epoch&&replay.CharacterId==account.Selected!.Id&&replay.Request==request)
            {
                if(replay.Scene==scene&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                    return new("LocalCargoTransport",new LocalCargoTransportOutcome(LocalCargoTransportStatus.Replay,account,assets,Replay:replay));
                return Reject(LocalCargoTransportStatus.Rejected,"The previous cargo transport request is stale; its source slots or scene may have changed");
            }
            if(request.NativeMode!=2)
            {
                var stone=LocalItemRules.All(assets).SingleOrDefault(row=>row.Location==0&&row.Slot==request.StoneSlot)
                    ??throw new LocalCargoTransportException(22,"Cargo transport stone is absent");
                var source=catalog.Source(stone.Template.TemplateId);
                if(source is null)throw new LocalCargoTransportException(7,"Cargo transport stone resource is unavailable");
                if(townScene is {IsClient110Scene:true})
                {
                    if(!source.Seria&&!source.Village)throw new LocalCargoTransportException(7,"Cargo transport stone cannot be used in this place");
                }
                else
                {
                    bool room=towns.IsRoom(account.Selected!.Town,account.Selected.Area);
                    if(room?!source.Seria:!source.Village)throw new LocalCargoTransportException(7,"Cargo transport stone cannot be used in this place");
                }
            }
            var plan=LocalCargoTransportRules.Plan(account,assets,request,catalog,(clock??(()=>DateTimeOffset.UtcNow))(),Guid.NewGuid(),towns,townScene);
            var write=await store.PrepareCargoTransportAsync(account,assets,plan,token);
            try
            {
                if(plan.Recipient is not null)LocalNpcCargoTransportRules.ValidatePrepared(account,assets,plan,write.ProposedAccount,write.ProposedAssets);
                else LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var after=write.ProposedAssets;
                var result=new LocalCargoTransportOutcome(LocalCargoTransportStatus.Transferred,next,after,Apply:true,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,scene,request,after.Revision,after.AccountRevision,plan.DestinationSlot,plan.Remaining));
                return new("LocalCargoTransport",Prepared:new LocalDungeonPreparedEffect(write,new("LocalCargoTransport",result),
                    Reject(LocalCargoTransportStatus.PersistenceFailure,"Cargo transport COMMIT rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalCargoTransportException ex){return Reject(LocalCargoTransportStatus.Rejected,ex.Message,ex.Error);}
        catch(LocalEntryLeaseException){return Reject(LocalCargoTransportStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalCargoTransportStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalCargoTransportStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalCargoTransportStatus.Rejected,"Cargo transport resource or quantity overflow");}
    }
}
