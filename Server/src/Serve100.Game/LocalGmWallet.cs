using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGmWalletGrantCommand(string Account,ushort Character,long CeraAmount,long GoldAmount,
    Guid OperationId,string Reason) : SessionCommand;
public sealed record LocalGmWalletAuditResult(long CeraBefore,long CeraAfter,long GoldBefore,long GoldAfter,
    Guid Owner,long Epoch,long CharacterRevision,long AccountRevision,Guid ExecutorBuild);
public sealed record LocalGmWalletAuditInput(string Source,string Version,LocalGmWalletGrantCommand Intent);

/// <summary>Operator-only combined wallet grant, using the current owner and one shared transaction.</summary>
internal static class LocalGmWalletExecution
{
    // The operation identity encodes its immutable receipt owner. Reusing it against another
    // character is rejected even though durable receipts live in the selected character's scope.
    public static bool Targets(Guid operation,ushort character)
    {
        Span<byte> bytes=stackalloc byte[16];operation.TryWriteBytes(bytes);
        return character!=0&&BinaryPrimitives.ReadUInt16LittleEndian(bytes)==character&&bytes[2]==0x57&&bytes[3]==0x31;
    }
    internal static bool IsExactOperatorCredit(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalCharacter? character)
    {
        // Only a complete operator receipt can exceed the ordinary carry table. Other
        // assets, character progression and normal reward transactions remain unchanged.
        if(!LocalAccountIdentity.IsValid(account.Account)||account.Selected is not {} selected
            ||character is not null&&!LocalAssetsRules.SameAccountFacts(account,account with {Selected=character,
                Characters=account.Characters.Select(c=>c.Id==character.Id?character:c).ToImmutableArray()})
            ||next.Receipts.Count!=before.Receipts.Count+1
            ||before.Receipts.Any(pair=>!next.Receipts.TryGetValue(pair.Key,out var prior)||!LocalItemRules.SameReceipt(pair.Value,prior))
            ||!LocalItemRules.SameAssets(before,next with {Gold=before.Gold,Cera=before.Cera,Receipts=before.Receipts}))return false;
        var added=next.Receipts.Where(pair=>!before.Receipts.ContainsKey(pair.Key)).ToArray();
        if(added.Length!=1)return false;
        var receipt=added[0].Value;
        try
        {
            var input=JsonSerializer.Deserialize<LocalGmWalletAuditInput>(receipt.Input);
            if(input is null||input.Source!="LocalOperator"||input.Version!="AuthorizedWalletGrant/v1")return false;
            if(input.Intent is not {} intent)return false;
            if(intent.Account!=account.Account||intent.Character!=selected.Id||!Targets(intent.OperationId,intent.Character)
                ||intent.GoldAmount<=0||intent.CeraAmount<0||intent.CeraAmount>int.MaxValue
                ||next.Gold>int.MaxValue||next.Cera>int.MaxValue
                ||checked(before.Gold+intent.GoldAmount)!=next.Gold||checked(before.Cera+intent.CeraAmount)!=next.Cera
                ||string.IsNullOrWhiteSpace(intent.Reason)||intent.Reason.Length>256||intent.Reason.Any(char.IsControl)
                ||receipt.Key!=$"gm-wallet:{intent.OperationId:N}"||added[0].Key!=receipt.Key
                ||receipt.Input!=JsonSerializer.Serialize(input)||receipt.Revision!=0||receipt.Grants.IsDefault||!receipt.Grants.IsEmpty)return false;
            Guid auditOwner=account.OwnerGuid;long auditEpoch=account.Epoch;
            if(auditOwner==Guid.Empty)
            {
                // An explicitly offline prepared grant audits the current writer authority,
                // while the account owner and scene remain empty/exited throughout.
                var audit=JsonSerializer.Deserialize<LocalGmWalletAuditResult>(receipt.Result);
                if(account.Phase!=LocalEntryPhase.Exited||audit is null||audit.Owner==Guid.Empty||audit.Epoch<=0)return false;
                auditOwner=audit.Owner;auditEpoch=audit.Epoch;
            }
            var expected=new LocalGmWalletAuditResult(before.Cera,next.Cera,before.Gold,next.Gold,auditOwner,
                auditEpoch,before.Revision,before.AccountRevision,typeof(LocalGmExecutor).Assembly.ManifestModule.ModuleVersionId);
            return receipt.Result==JsonSerializer.Serialize(expected);
        }
        catch(Exception error) when(error is JsonException or OverflowException or ArgumentException){return false;}
    }
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,LocalGmPolicy policy,
        LocalGmWalletGrantCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGmStatus status,string? reason=null)=>new("LocalGm",
            new LocalGmOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGmStatus.LeaseLost);
        if(!policy.CanOperate(account.Account))return Result(LocalGmStatus.Forbidden,"Account is not authorized for operator wallet grants");
        if(command.Account!=account.Account
            ||account.Selected is not {Gameplay.Initialized:true} character||command.Character!=character.Id)
            return Result(LocalGmStatus.Rejected,"Operator target is not the currently selected account and character");
        if(!Targets(command.OperationId,command.Character)||command.CeraAmount is <0 or >int.MaxValue
            ||command.GoldAmount is <0 or >int.MaxValue||command.CeraAmount==0&&command.GoldAmount==0
            ||string.IsNullOrWhiteSpace(command.Reason)||command.Reason.Length>256||command.Reason.Any(char.IsControl))
            return Result(LocalGmStatus.Rejected,"Invalid bounded wallet intent or character-bound operation identity");
        if(account.Phase!=LocalEntryPhase.TownReady||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Result(LocalGmStatus.Rejected,"Operator wallet grants require a ready town owner");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            string key=$"gm-wallet:{command.OperationId:N}";
            string input=JsonSerializer.Serialize(new LocalGmWalletAuditInput("LocalOperator","AuthorizedWalletGrant/v1",command));
            if(assets.Receipts.TryGetValue(key,out var prior))
            {
                if(prior.Key!=key||prior.Input!=input||prior.Revision<=0||prior.Revision>assets.Revision||prior.Grants.IsDefault||!prior.Grants.IsEmpty)
                    throw new InvalidDataException("Wallet operation conflicts with its committed intent");
                var result=JsonSerializer.Deserialize<LocalGmWalletAuditResult>(prior.Result)??throw new InvalidDataException("Wallet result is absent");
                if(result.CeraBefore is <0 or >int.MaxValue||result.CeraAfter is <0 or >int.MaxValue
                    ||result.GoldBefore is <0 or >int.MaxValue||result.GoldAfter is <0 or >int.MaxValue
                    ||checked(result.CeraBefore+command.CeraAmount)!=result.CeraAfter||checked(result.GoldBefore+command.GoldAmount)!=result.GoldAfter
                    ||result.Owner==Guid.Empty||result.Epoch<=0||result.CharacterRevision<0||result.AccountRevision<0
                    ||result.ExecutorBuild==Guid.Empty||prior.Revision!=checked(result.CharacterRevision+1)||prior.Result!=JsonSerializer.Serialize(result))
                    throw new InvalidDataException("Wallet receipt has an invalid committed result");
                return Result(LocalGmStatus.Replay);
            }
            long cera=checked(assets.Cera+command.CeraAmount),gold=checked(assets.Gold+command.GoldAmount);
            if(cera>int.MaxValue||gold>int.MaxValue)throw new InvalidDataException("Wallet grant exceeds the native signed limit");
            string audit=JsonSerializer.Serialize(new LocalGmWalletAuditResult(assets.Cera,cera,assets.Gold,gold,
                account.OwnerGuid,account.Epoch,assets.Revision,assets.AccountRevision,typeof(LocalGmExecutor).Assembly.ManifestModule.ModuleVersionId));
            var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(Gold:command.GoldAmount,Cera:command.CeraAmount),new(key,input,audit),character)
                with {LastMove=assets.LastMove};
            var write=await store.PrepareGameplayChangeAsync(account,assets,character,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,character,planned);
                var success=new CommandEffect("LocalGm",new LocalGmOutcome(LocalGmStatus.Granted,write.ProposedAccount,write.ProposedAssets,Apply:true));
                return new("LocalGm",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalGmStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGmStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalGmStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalGmStatus.Rejected,ex.Message);}
        catch(JsonException){return Result(LocalGmStatus.Rejected,"Wallet receipt JSON is invalid");}
        catch(OverflowException){return Result(LocalGmStatus.Rejected,"Wallet value exceeds its native limit");}
    }
}
