using System.Text.Json;

namespace Serve100.Game;

// No game-wire parser constructs this command. The controlled Host operator endpoint supplies its stable identity.
public sealed record LocalGmCeraGrantCommand(string Account,ushort Character,long Amount,Guid OperationId,string Reason) : SessionCommand;
public sealed record LocalGmCeraAuditInput(string Source,string Version,string Account,ushort Character,
    Guid OperationId,long Amount,string Reason);
public sealed record LocalGmCeraAuditResult(long Before,long After,long Amount,Guid Owner,long Epoch,
    long CharacterRevision,long AccountRevision,Guid ExecutorBuild);

internal static class LocalGmCeraExecution
{
    internal const string Source="LocalOperator",Version="AuthorizedCeraGrant/v1";
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,LocalGmPolicy policy,
        LocalGmCeraGrantCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGmStatus status,string? reason=null)=>new("LocalGm",
            new LocalGmOutcome(status,account,assets,LocalGmOperation.Cera,Count:command.Amount is >0 and <=int.MaxValue?(uint)command.Amount:0,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGmStatus.LeaseLost);
        if(!policy.CanUse(account.Account))return Result(LocalGmStatus.Forbidden,"Account is not authorized for operator CERA grants");
        if(command.Account!=LocalAccountSnapshot.LocalAccount||command.Character!=1)
            return Result(LocalGmStatus.Rejected,"This operator grant is limited to the authorized local account and audit character1");
        if(command.Account!=account.Account||account.Selected is not {Gameplay.Initialized:true} character
            ||command.Character!=character.Id)return Result(LocalGmStatus.Rejected,"Operator target is not the currently selected account and character");
        if(command.OperationId==Guid.Empty||command.Amount is <=0 or >int.MaxValue||string.IsNullOrWhiteSpace(command.Reason)
            ||command.Reason.Length>256||command.Reason.Any(char.IsControl))return Result(LocalGmStatus.Rejected,"Invalid bounded CERA grant intent");
        var run=context.Snapshot.Get<LocalDungeonState>();
        if(account.Phase!=LocalEntryPhase.TownReady||!LocalAssetsRules.CanMove(account,run,context.Snapshot.Get<LocalTownRecovery>()))
            return Result(LocalGmStatus.Rejected,"Operator CERA grants require a ready town owner");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            string key=$"gm-cera:{command.OperationId:N}";
            string input=JsonSerializer.Serialize(new LocalGmCeraAuditInput(Source,Version,command.Account,command.Character,
                command.OperationId,command.Amount,command.Reason));
            if(assets.Receipts.TryGetValue(key,out var prior))
            {
                if(prior.Key!=key||prior.Input!=input||prior.Revision<=0||prior.Revision>assets.Revision
                    ||prior.Grants.IsDefault||!prior.Grants.IsEmpty)throw new InvalidDataException("CERA operation conflicts with its committed intent");
                var result=JsonSerializer.Deserialize<LocalGmCeraAuditResult>(prior.Result)
                    ??throw new InvalidDataException("CERA grant result is absent");
                if(result.Before is <0 or >int.MaxValue||result.After is <0 or >int.MaxValue
                    ||result.Amount!=command.Amount||checked(result.Before+result.Amount)!=result.After
                    ||result.Owner==Guid.Empty||result.Epoch<=0||result.CharacterRevision<0||result.AccountRevision<0
                    ||result.ExecutorBuild==Guid.Empty||prior.Revision!=checked(result.CharacterRevision+1)
                    ||prior.Result!=JsonSerializer.Serialize(result))throw new InvalidDataException("CERA receipt has an invalid committed wallet result");
                return Result(LocalGmStatus.Replay);
            }
            long after=checked(assets.Cera+command.Amount);
            if(after>int.MaxValue)throw new InvalidDataException("CERA grant exceeds the native signed wallet limit");
            string audit=JsonSerializer.Serialize(new LocalGmCeraAuditResult(assets.Cera,after,command.Amount,
                account.OwnerGuid,account.Epoch,assets.Revision,assets.AccountRevision,typeof(LocalGmExecutor).Assembly.ManifestModule.ModuleVersionId));
            var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(Cera:command.Amount),new(key,input,audit),character)
                with {LastMove=assets.LastMove};
            var write=await store.PrepareGameplayChangeAsync(account,assets,character,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,character,planned);
                var success=new CommandEffect("LocalGm",new LocalGmOutcome(LocalGmStatus.Granted,write.ProposedAccount,
                    write.ProposedAssets,LocalGmOperation.Cera,Count:(uint)command.Amount,Apply:true));
                return new("LocalGm",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalGmStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGmStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalGmStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalGmStatus.Rejected,ex.Message);}
        catch(JsonException){return Result(LocalGmStatus.Rejected,"CERA receipt JSON is invalid");}
        catch(OverflowException){return Result(LocalGmStatus.Rejected,"CERA value exceeds its native limit");}
    }
}
