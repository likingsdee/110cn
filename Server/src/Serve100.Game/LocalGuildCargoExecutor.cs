namespace Serve100.Game;

public sealed class LocalGuildCargoExecutor(ILocalGuildCargoStore store,ILocalAssetsStore assetsStore,
    ILocalGuildCargoPolicy policy,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalGuildCargoCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Result(LocalGuildCargoStatus status,string? reason=null)=>new("LocalGuildCargo",new LocalGuildCargoOutcome(status,account,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGuildCargoStatus.LeaseLost);
        try
        {
            if(request.NativeRequestPosition is {} nativePosition&&(nativePosition<0||unchecked((ushort)nativePosition)!=request.Sequence))
                return Result(LocalGuildCargoStatus.Rejected,"Guild cargo native request position differs from its sequence");
            if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>())
                ||context.Snapshot.Get<LocalPlayerTradeState>() is {Active:true})
                return Result(LocalGuildCargoStatus.Rejected,"Guild cargo requires a ready town owner without an active trade");
            LocalGuildCargoRules.RequireMember(account,account.Selected?.Gameplay.Guild?.Id??0);
            var cargo=await store.ReadGuildCargoAsync(account,token);LocalGuildCargoRules.ValidateCargo(cargo,policy);
            LocalGuildCargoViewing View(LocalGuildCargoSnapshot snapshot)=>new(account.OwnerGuid,account.Epoch,account.Selected!.Id,snapshot);
            var replay=context.Snapshot.Get<LocalGuildCargoReplay>() is {} prior&&prior.Current(account,cargo.GuildId)
                ?prior:LocalGuildCargoReplay.Empty(account,cargo.GuildId);
            if(request.Opcode==261)return new("LocalGuildCargo",new LocalGuildCargoOutcome(LocalGuildCargoStatus.Read,account,Cargo:cargo,Apply:true,
                Viewing:View(cargo),Replay:replay));
            var receipt=replay.Find(request);
            if(receipt is not null)
            {
                if(!LocalGuildCargoReplay.SameRequest(receipt.Request,request))return Result(LocalGuildCargoStatus.Rejected,"Guild cargo sequence was reused with a different complete request");
                var currentAssets=await assetsStore.ReadAssetsAsync(account,token);
                if(context.Snapshot.Get<LocalAssetsSnapshot>() is {} previous&&previous.Current(account)&&LocalItemRules.SameAssets(previous,currentAssets))
                    currentAssets=currentAssets with{LastMove=previous.LastMove};
                return new("LocalGuildCargo",new LocalGuildCargoOutcome(LocalGuildCargoStatus.Replayed,account,currentAssets,cargo,
                    receipt.DestinationSlot,true,Viewing:View(cargo),Replay:replay));
            }
            if(request.NativeRequestIsNew==false)return Result(LocalGuildCargoStatus.Rejected,"Old native guild cargo frame has no committed receipt");
            if(!replay.CanAdvance(request))return Result(LocalGuildCargoStatus.Rejected,"Guild cargo request position is older than the retained success window");
            if(context.Snapshot.Get<LocalGuildCargoViewing>() is not {} viewing||viewing.Owner!=account.OwnerGuid||viewing.Epoch!=account.Epoch
                ||viewing.Character!=account.Selected!.Id||!LocalGuildCargoRules.Same(viewing.Cargo,cargo))
                return new("LocalGuildCargo",new LocalGuildCargoOutcome(LocalGuildCargoStatus.Rejected,account,Cargo:cargo,Apply:true,
                    Reason:"Guild cargo view changed; refresh before another transfer",Viewing:View(cargo),Replay:replay));
            var assets=await assetsStore.ReadAssetsAsync(account,token);
            policy.Prepare(LocalItemRules.All(assets).Concat(cargo.Items));
            var plan=LocalGuildCargoRules.Plan(account,assets,cargo,request,policy);
            var write=await store.PrepareGuildCargoAsync(account,assets,cargo,plan,policy,token);
            try
            {
                LocalGuildCargoRules.ValidatePrepared(account,assets,cargo,plan,write);
                var success=new CommandEffect("LocalGuildCargo",new LocalGuildCargoOutcome(LocalGuildCargoStatus.Changed,
                    write.ProposedAccount,write.ProposedAssets,write.Cargo,write.DestinationSlot,true,Viewing:View(write.Cargo),
                    Replay:replay.Added(request,write.DestinationSlot)));
                return new("LocalGuildCargo",Prepared:new LocalDungeonPreparedEffect(write,success,
                    Result(LocalGuildCargoStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGuildCargoStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalGuildCargoStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalGuildCargoStatus.Rejected,ex.Message);}
        catch(OverflowException){return Result(LocalGuildCargoStatus.Rejected,"Guild cargo value overflow");}
    }
}
