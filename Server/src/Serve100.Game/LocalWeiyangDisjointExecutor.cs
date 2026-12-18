using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public partial interface ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangDisjointAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalWeiyangDisjointPlan plan,LocalWeiyangOddPlanner planner,ILocalWeiyangAssetCatalog assets,
        ILocalItemTemplates materials,ILocalCommerceCatalog commerce,CancellationToken token)
        =>throw new NotSupportedException("Jade disjoint requires its complete durable source NPC and material proof");
}
public sealed class LocalWeiyangDisjointExecutor(ILocalAssetsStore store,LocalWeiyangOddPlanner planner,
    ILocalWeiyangAssetCatalog assets,ILocalItemTemplates materials,ILocalCommerceCatalog commerce,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalDisassembleCommand {List:LocalWeiyangAssetRules.OddInventory} disjoint)
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalCommerceStatus status,string reason)=>new("LocalCommerce",new LocalCommerceOutcome(status,account,published,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalCommerceStatus.LeaseLost,"Jade disjoint owner is retired");
        try
        {
            var channelScene=LocalChannelTownScene.CaptureTown(context,account);
            if(LocalChannelTownScene.RequiresScene(context)&&channelScene is null)
                return Reject(LocalCommerceStatus.Rejected,"Jade disjoint requires a confirmed lobby position");
            LocalWeiyangDisjointRules.RequireRequest(disjoint);
            if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),channelScene))
                return Reject(LocalCommerceStatus.Rejected,"Jade disjoint requires a ready living town");
            string scene=channelScene is not null?JsonSerializer.Serialize(channelScene):$"town:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}";
            string request=JsonSerializer.Serialize(disjoint);var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            LocalWeiyangDisjointRules.RequireNpc(account,disjoint.Npc,commerce,channelScene);
            if(context.Snapshot.Get<LocalCommerceReplay>() is {} replay&&replay.Request==request&&replay.Scene==scene
                &&replay.Revision==before.Revision&&replay.AccountRevision==before.AccountRevision)
                return new("LocalCommerce",replay.Result with {Result=LocalCommerceStatus.Replayed,Account=account,Assets=before,Apply=false,Replay=replay});
            var plan=LocalWeiyangDisjointRules.Plan(account,before,disjoint,planner,assets,materials,commerce,channelScene);
            var write=await store.PrepareWeiyangDisjointAsync(account,before,plan,planner,assets,materials,commerce,token);
            try{return new("LocalCommerce",Prepared:new Prepared(write,account,before,plan,request,scene));}catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalCommerceStatus.LeaseLost,"Jade disjoint owner is retired");}
        catch(LocalEntryPersistenceException error){return Reject(LocalCommerceStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Reject(LocalCommerceStatus.Rejected,error.Message);}
        catch(OverflowException){return Reject(LocalCommerceStatus.Rejected,"Jade disjoint material quantity overflow");}
        catch(NotSupportedException){return Reject(LocalCommerceStatus.Rejected,"Jade disjoint atomic storage is unavailable");}
    }
    private sealed class Prepared:IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;private readonly CommandEffect _failure;private int _disposed;
        public CommandEffect Success{get;}
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeiyangDisjointPlan plan,string request,string scene)
        {
            _write=write;LocalCommerceExecutor.ValidatePrepared(account,before,plan.Character,plan.Assets,write.ProposedAccount,write.ProposedAssets);
            if(!write.ProposedAssets.Receipts.TryGetValue(plan.Receipt.Key,out var receipt)||receipt.Grants.IsDefaultOrEmpty
                ||receipt.Grants.Any(g=>g.Location!=0)||plan.Sources.Any(s=>LocalItemRules.All(write.ProposedAssets).Any(r=>r.InstanceId==s.InstanceId)))
                throw new InvalidDataException("Prepared jade disjoint lacks its complete material grants and source removal");
            var outcome=new LocalCommerceOutcome(LocalCommerceStatus.Disassembled,write.ProposedAccount,write.ProposedAssets,receipt.Grants,Apply:true);
            var replay=new LocalCommerceReplay(request,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,outcome){Scene=scene};
            Success=new("LocalCommerce",outcome with {Replay=replay});_failure=new("LocalCommerce",new LocalCommerceOutcome(LocalCommerceStatus.PersistenceFailure,account,before,Reason:"Jade disjoint commit rolled back"));
        }
        public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}
