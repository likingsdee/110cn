using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed class LocalFateExchangeExecutor(ILocalAssetsStore store,ILocalFateExchangeCatalog catalog,ICommandExecutor inner,
    TimeProvider? time=null) : ICommandExecutor
{
    private readonly TimeProvider _clock=time??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalFateExchangeQueryCommand {Npc:not (400001285 or 400001286)})return await inner.ExecuteAsync(command,context,token);
        bool query=command is LocalFateExchangeQueryCommand;
        if(!query && command is not LocalNpcBuyCommand {Npc:400001285 or 400001286})
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Failure(LocalCommerceStatus status,string? reason=null)=>query
            ?new("LocalFateExchange",new LocalFateExchangeQueryOutcome(status switch
                {LocalCommerceStatus.LeaseLost=>LocalFateExchangeQueryStatus.LeaseLost,
                 LocalCommerceStatus.PersistenceFailure=>LocalFateExchangeQueryStatus.PersistenceFailure,_=>LocalFateExchangeQueryStatus.Rejected},account,[],reason))
            :new("LocalCommerce",new LocalCommerceOutcome(status,account,published,Reason:reason,Error:0));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalCommerceStatus.LeaseLost);
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>())
            || catalog.Definition is not {} definition)return Failure(LocalCommerceStatus.Rejected,"Activity exchange needs a ready town and frozen catalog");
        try
        {
            LocalFateExchangeRules.ValidateDefinition(definition);
            uint npc=query?((LocalFateExchangeQueryCommand)command).Npc:((LocalNpcBuyCommand)command).Npc;
            var shop=definition.Shops.SingleOrDefault(row=>row.Npc==npc);
            if(shop is null || account.Selected!.Town!=shop.Town || account.Selected.Area!=shop.Area || account.Selected.Level<100)
                return Failure(LocalCommerceStatus.Rejected,"Activity exchange NPC is outside the current confirmed town");
            var before=await store.ReadAssetsAsync(account,published?.BelongsTo(account)==true?published:null,token);
            token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            if(published?.Current(account)==true&&published.LastMove is {} move&&LocalItemRules.SameAssets(published,before))
                before=before with {LastMove=move};
            var now=_clock.GetUtcNow();
            if(query)return new("LocalFateExchange",new LocalFateExchangeQueryOutcome(LocalFateExchangeQueryStatus.Projected,account,Counts(before.Exchange,now)){Assets=before});
            var buy=(LocalNpcBuyCommand)command;
            if(!definition.Offers.TryGetValue(buy.Template,out var offer) || buy.Shop!=shop.Shop || buy.Count!=1)
                return Failure(LocalCommerceStatus.Rejected,"Activity exchange product, merchant or single-purchase quantity is invalid");
            string request=JsonSerializer.Serialize(buy);
            string scene=$"fate-exchange:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected.Id}:{npc}:{shop.Shop}:{definition.ResourceHash}:{LocalFateExchangeRules.Key(offer.Period,now)}";
            // Wire sequence alone is not a durable purchase ID. The permanent
            // account period receipt prevents a fresh owner buying twice.
            if(context.Snapshot.Get<LocalCommerceReplay>() is {} replay && replay.Request==request && replay.Scene==scene
                && replay.Revision==before.Revision && replay.AccountRevision==before.AccountRevision)
                return new("LocalCommerce",replay.Result with {Result=LocalCommerceStatus.Replayed,Account=account,Assets=before,Apply=true,
                    Replay=replay,ExchangeCounts=Counts(before.Exchange,now)});
            var planned=LocalFateExchangeRules.Plan(account,before,definition,buy,now);
            var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,account.Selected,planned);
                var grants=LocalAssetMutations.Granted(before,write.ProposedAssets);
                if(grants.Length!=1 || grants[0].TemplateId!=buy.Template || grants[0].Granted!=1)
                    throw new InvalidDataException("Activity exchange does not materialize its exact single purchase grant");
                var outcome=new LocalCommerceOutcome(LocalCommerceStatus.Bought,write.ProposedAccount,write.ProposedAssets,grants,Apply:true)
                    {ExchangeCounts=Counts(write.ProposedAssets.Exchange,now)};
                var nextReplay=new LocalCommerceReplay(request,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,outcome){Scene=scene};
                return new("LocalCommerce",Prepared:new Prepared(write,new("LocalCommerce",outcome with {Replay=nextReplay}),
                    Failure(LocalCommerceStatus.PersistenceFailure,"Activity exchange COMMIT rolled back or crossed its quota period"),
                    _clock,offer.Period,LocalFateExchangeRules.Key(offer.Period,now)));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Failure(LocalCommerceStatus.LeaseLost,"Activity exchange owner or complete shared facts changed");}
        catch(LocalEntryPersistenceException error){return Failure(LocalCommerceStatus.PersistenceFailure,error.Phase);}
        catch(Exception error) when(error is InvalidDataException or OverflowException)
        {return Failure(LocalCommerceStatus.Rejected,error.Message);}
    }
    private static ImmutableArray<LocalFateExchangeCount> Counts(LocalFateExchangeState state,DateTimeOffset now)
        =>LocalFateExchangeRules.Products.Keys.Order().Select(product=>new LocalFateExchangeCount(product,
            LocalFateExchangeRules.Purchased(state,product,now))).ToImmutableArray();
    private sealed class Prepared(IPreparedLocalAssetsWrite write,CommandEffect success,CommandEffect failure,
        TimeProvider clock,byte period,string key) : IPreparedCommandEffect
    {
        private int _disposed;
        public CommandEffect Success=>success;
        public CommandEffect? Commit()
        {
            if(LocalFateExchangeRules.Key(period,clock.GetUtcNow())!=key){Dispose();return failure;}
            try{write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return failure;}
        }
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)write.Dispose();}
    }
}
