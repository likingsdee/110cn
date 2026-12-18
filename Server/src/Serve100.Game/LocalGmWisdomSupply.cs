using System.Buffers.Binary;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGmWisdomSupplyCommand(string Account,ushort Character,uint StoneCount,Guid OperationId,string Reason):SessionCommand;
public sealed record LocalGmWisdomSupplyInput(string Version,LocalGmWisdomSupplyCommand Intent,LocalItemTemplate Template);
public sealed record LocalGmWisdomSupplyResult(ushort FatigueBefore,ushort FatigueAfter,uint StoneCount,string ResourceHash,
    Guid Owner,long Epoch,long Revision,Guid ExecutorBuild);

internal static class LocalGmWisdomSupplyExecution
{
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,LocalGmPolicy policy,
        Func<uint,LocalItemTemplate?> items,LocalGmWisdomSupplyCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGmStatus status,string? reason=null)=>new("LocalGm",new LocalGmOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGmStatus.LeaseLost);
        if(!policy.CanUse(account.Account))return Result(LocalGmStatus.Forbidden,"Account has no operator permission");
        var identity=command.OperationId.ToByteArray();
        if(command.Account!=LocalAccountSnapshot.LocalAccount||command.Account!=account.Account
            ||account.Selected is not {Gameplay.Initialized:true} character||character.Id!=command.Character
            ||command.Character==0||BinaryPrimitives.ReadUInt16LittleEndian(identity)!=command.Character||identity[2]!=0x53||identity[3]!=0x31
            ||command.StoneCount is 0 or >10000||string.IsNullOrWhiteSpace(command.Reason)||command.Reason.Length>256||command.Reason.Any(char.IsControl))
            return Result(LocalGmStatus.Rejected,"Invalid character-bound Wisdom supply intent");
        if(account.Phase!=LocalEntryPhase.TownReady||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Result(LocalGmStatus.Rejected,"Wisdom supplies require a ready town owner");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            var template=items(LocalWisdomRules.Ticket)??throw new InvalidDataException("Time Guide Stone template is not prepared");
            if(template.TemplateId!=LocalWisdomRules.Ticket||template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(template))
                throw new InvalidDataException("Time Guide Stone template is invalid");
            string key=$"gm-wisdom-supply:{command.OperationId:N}";
            string input=JsonSerializer.Serialize(new LocalGmWisdomSupplyInput("AuthorizedWisdomSupply/v1",command,template));
            if(assets.Receipts.TryGetValue(key,out var prior))
            {
                if(prior.Key!=key||prior.Input!=input||prior.Revision<=0||prior.Revision>assets.Revision||prior.Grants.IsDefaultOrEmpty)
                    throw new InvalidDataException("Wisdom supply conflicts with its committed receipt");
                var result=JsonSerializer.Deserialize<LocalGmWisdomSupplyResult>(prior.Result)??throw new InvalidDataException("Supply result absent");
                if(result.FatigueBefore>result.FatigueAfter||result.FatigueAfter==0||result.StoneCount!=command.StoneCount
                    ||result.ResourceHash!=template.ResourceHash||result.Owner==Guid.Empty||result.Epoch<=0
                    ||result.Revision<0||prior.Revision!=checked(result.Revision+1)||result.ExecutorBuild==Guid.Empty
                    ||prior.Result!=JsonSerializer.Serialize(result)||prior.Grants.Any(g=>g.InstanceId==Guid.Empty||g.TemplateId!=LocalWisdomRules.Ticket
                        ||g.Location!=0||g.Slot is <121 or >176||g.Granted==0)
                    ||prior.Grants.Select(g=>g.InstanceId).Distinct().Count()!=prior.Grants.Length
                    ||prior.Grants.Sum(g=>(long)g.Granted)!=command.StoneCount)
                    throw new InvalidDataException("Invalid committed Wisdom supply result");
                return Result(LocalGmStatus.Replay);
            }

            var progression=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,DateTimeOffset.UtcNow);
            if(progression.FatigueLimit==0)throw new InvalidDataException("Character has no fatigue limit");
            var nextCharacter=character with {Gameplay=character.Gameplay with {Progression=progression with {Fatigue=progression.FatigueLimit}}};
            var audit=new LocalGmWisdomSupplyResult(character.Gameplay.Progression.Fatigue,progression.FatigueLimit,command.StoneCount,
                template.ResourceHash,account.OwnerGuid,account.Epoch,assets.Revision,typeof(LocalGmExecutor).Assembly.ManifestModule.ModuleVersionId);
            var planned=LocalAssetMutations.PlanChange(account,assets,[],[new(template,command.StoneCount,new(0,0))],new(),
                new(key,input,JsonSerializer.Serialize(audit)),nextCharacter) with {LastMove=assets.LastMove};
            var write=await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,planned);
                var success=new CommandEffect("LocalGm",new LocalGmOutcome(LocalGmStatus.Granted,write.ProposedAccount,write.ProposedAssets,Apply:true));
                return new("LocalGm",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalGmStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGmStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalGmStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalGmStatus.Rejected,ex.Message);}
        catch(JsonException){return Result(LocalGmStatus.Rejected,"Invalid supply receipt JSON");}
        catch(OverflowException){return Result(LocalGmStatus.Rejected,"Supply exceeds its bounds");}
    }
}
