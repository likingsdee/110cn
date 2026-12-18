using System.Collections.Immutable;

namespace Serve100.Game;

public delegate LocalAradRoster LocalAradRosterReader(LocalAccountSnapshot account,LocalAradAccountState state);
public sealed record LocalAradEconomyCommand(LocalAradEconomyInput Input,long Position,bool IsNew,DateTimeOffset Now,
    LocalAradEconomyCatalog Catalog,Func<LocalAccountSnapshot,LocalAradRosterReader> Freeze):SessionCommand;
public sealed record LocalAradEconomyOutcome(ushort Error,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets=null,
    LocalAradRoster? Roster=null,ImmutableArray<LocalAradRecruitResult> Results=default,bool Changed=false):IModuleOutcome
{
    public string Status=>Error==0?"Accepted":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>Changed?[Account,Assets!]:[];
}

public static class LocalAradEconomyCommands
{
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalEntryStore store,LocalAradEconomyCommand request,CommandContext context,CancellationToken token)
    {
        const string module="LocalAradEconomy";
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        CommandEffect Reject(ushort error)=>new(module,new LocalAradEconomyOutcome(error,account));
        if(store is not ILocalAradStore writer||store is not ILocalAssetsStore assetStore)return Reject(3);
        await store.ValidateLocalOwnerAsync(account,token);
        bool allowSpecialLobby=LocalAradDailyRules.IsSpecialLobbyReady(account,context.Snapshot);
        if((account.Phase!=LocalEntryPhase.TownReady&&!allowSpecialLobby)||account.Selected==null||context.Snapshot.Get<LocalDungeonState>()?.Current(account)==true
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return Reject(3);
        var assets=await assetStore.ReadAssetsAsync(account,context.Snapshot.Get<LocalAssetsSnapshot>(),token);
        LocalAssetsRules.Validate(assets,account);
        var roster=request.Freeze(account);
        try
        {
            var rolls=request.Input.Opcode==1801&&request.IsNew?LocalAradRecruitment.Roll(request.Catalog,request.Input.Amount):[];
            LocalAradEconomyPlan Evaluate(LocalAccountSnapshot current,LocalAssetsSnapshot balances)=>LocalAradRecruitment.Plan(current,balances.Gold,
                roster(current,current.Adventure.Arad),request.Input,request.Position,request.IsNew,request.Now,request.Catalog,rolls,allowSpecialLobby);
            var plan=Evaluate(account,assets);
            var next=assets with {Gold=plan.Gold};
            CommandEffect Success(LocalAccountSnapshot current,LocalAssetsSnapshot saved)=>new(module,new LocalAradEconomyOutcome(0,current,saved,
                roster(current,current.Adventure.Arad),plan.Results,!plan.Replay));
            if(plan.Replay)return Success(account,assets);
            void Validate(LocalAccountSnapshot current,LocalAssetsSnapshot balances)
            {
                var actual=Evaluate(current,balances);
                if(actual.Replay||!actual.Adventure.Same(plan.Adventure)||!actual.Results.SequenceEqual(plan.Results)
                    ||!LocalItemRules.SameAssets(balances with {Gold=actual.Gold},next))throw new LocalEntryLeaseException();
            }
            var mutation=new LocalAradMutation(plan.Adventure,account.Selected,next,Validate);
            var write=await writer.PrepareAradAsync(account,assets,mutation,token);
            try
            {
                var expected=LocalAssetsRules.ProposedGameplayAccount(account,assets,account.Selected,write.ProposedAssets) with {Adventure=plan.Adventure};
                if(!LocalAssetsRules.SameAccountFacts(expected,write.ProposedAccount)||!expected.Adventure.Same(write.ProposedAccount.Adventure)
                    ||!LocalAssetsRules.MatchesMaterialization(assets,next,write.ProposedAssets))
                    throw new InvalidDataException("Prepared Arad account or gold differs from recruitment plan");
                return new(module,Prepared:new Prepared(write,Success(write.ProposedAccount,write.ProposedAssets),Reject(3)));
            }
            catch {write.Dispose();throw;}
        }
        catch(LocalAradEconomyRejected rejected){return Reject(rejected.Error);}
        catch(LocalEntryPersistenceException){return Reject(3);}
    }

    private sealed class Prepared(IPreparedLocalAssetsWrite write,CommandEffect success,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){return failure;}}
        public void Dispose()=>write.Dispose();
    }
}
