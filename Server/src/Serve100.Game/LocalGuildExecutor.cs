namespace Serve100.Game;

public sealed class LocalGuildExecutor(ILocalGuildPanelStore store,ILocalAssetsStore assetsStore,ILocalGuildCatalog catalog,
    ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalGuildApplicationCommand application)return await LocalGuildApplications.ExecuteAsync(store,application,context,token);
        if(command is not LocalGuildCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Result(LocalGuildStatus status,string? reason=null)=>new("LocalGuild",new LocalGuildOutcome(status,account,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGuildStatus.LeaseLost);
        bool readOnly=request.Opcode is 339 or 67 or 140 or 737 or 1445 or 1446 or 1447 or 1761;
        if(account.Selected is null||account.Phase!=LocalEntryPhase.TownReady&&!readOnly)
            return Result(LocalGuildStatus.Rejected,"Guild requires a selected ready town character");
        try
        {
            if(request.Opcode==737)
            {
                if(!LocalGuildRules.ValidName(request.Name)||request.Argument>1)return Result(LocalGuildStatus.Rejected,"Invalid guild detail request");
                var detail=await store.FindGuildDetailAsync(account,request.Name!,token);
                return detail is null?Result(LocalGuildStatus.Rejected,"Guild name is absent"):
                    new("LocalGuild",new LocalGuildOutcome(LocalGuildStatus.Detail,account){Detail=detail});
            }
            if(request.Opcode is 1445 or 1446)
            {
                if(request.Opcode==1445 ? request.Search is not {Valid:true} : request.Search is not null)
                    return Result(LocalGuildStatus.Rejected,"Invalid guild directory filter");
                var directory=await store.ReadGuildDirectoryAsync(account,request.Search,token);
                return new("LocalGuild",new LocalGuildOutcome(LocalGuildStatus.Directory,account){Directory=directory});
            }
            var guild=await store.ReadGuildAsync(account,token);
            var empty=new LocalGuildPending(account.OwnerGuid,account.Epoch,account.Selected.Id,null);
            if(request.Opcode==158)return guild is null
                ?new("LocalGuild",new LocalGuildOutcome(LocalGuildStatus.Opened,account,Pending:empty,Apply:true))
                :Result(LocalGuildStatus.Rejected,"Character already belongs to a guild");
            if(request.Opcode==156)
            {
                if(guild is not null||!LocalGuildRules.ValidName(request.Name))return Result(LocalGuildStatus.Rejected,"Invalid guild name or existing membership");
                bool available=await store.GuildNameAvailableAsync(account,request.Name!,token);
                return new("LocalGuild",new LocalGuildOutcome(available?LocalGuildStatus.NameAvailable:LocalGuildStatus.NameTaken,
                    account,Pending:empty with{Name=available?request.Name:null},Apply:true));
            }
            if(request.Opcode==68)
            {
                if(guild is not null||request.Argument!=1||context.Snapshot.Get<LocalGuildPending>() is not {} pending
                    ||pending.Owner!=account.OwnerGuid||pending.Epoch!=account.Epoch||pending.Character!=account.Selected.Id||pending.Name is null)
                    return Result(LocalGuildStatus.Rejected,"Guild creation has no current checked name");
                var assets=await assetsStore.ReadAssetsAsync(account,token);
                var write=await store.PrepareGuildCreateAsync(account,assets,pending.Name,catalog.Definition,token);
                try
                {
                    var plan=LocalGuildRules.Create(account,assets,pending.Name,catalog.Definition,write.Guild.Id);
                    LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                    if(write.Guild.Name!=pending.Name||write.Guild.Members.Length!=1||write.Guild.Members[0].Id!=account.Selected.Id)
                        throw new InvalidDataException("Guild writer returned unrelated membership");
                    var success=new CommandEffect("LocalGuild",new LocalGuildOutcome(LocalGuildStatus.Created,write.ProposedAccount,
                        write.Guild,write.ProposedAssets,empty,true));
                    return new("LocalGuild",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalGuildStatus.PersistenceFailure,"Commit rolled back")));
                }
                catch{write.Dispose();throw;}
            }
            if(request.Opcode is 339 or 1761)return new("LocalGuild",new LocalGuildOutcome(LocalGuildStatus.Info,account,guild));
            if(request.Opcode is 67 or 140 or 1447)
            {
                if(guild is null)return request is {Opcode:140,Argument:0}
                    ?Result(LocalGuildStatus.EmptyMembers):Result(LocalGuildStatus.Rejected,"Character has no guild membership");
                if(request.Opcode==140&&request.Argument!=0&&request.Argument!=guild.Id)
                    return Result(LocalGuildStatus.Rejected,"Requested guild differs from the selected character's guild");
                return new("LocalGuild",new LocalGuildOutcome(LocalGuildStatus.Members,account,guild));
            }
            return Result(LocalGuildStatus.Rejected,"Guild command is unavailable");
        }
        catch(LocalEntryLeaseException){return Result(LocalGuildStatus.LeaseLost);}
        catch(LocalEntryNameTakenException){return Result(LocalGuildStatus.NameTaken);}
        catch(LocalEntryPersistenceException ex){return Result(LocalGuildStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalGuildStatus.Rejected,ex.Message);}
        catch(OverflowException){return Result(LocalGuildStatus.Rejected,"Guild value overflow");}
    }
}
