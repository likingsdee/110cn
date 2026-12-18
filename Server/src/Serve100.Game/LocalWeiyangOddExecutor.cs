using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalWeiyangOddReplay(string Request,long Revision,long AccountRevision,string Scene,
    LocalWeiyangOddOutcome Outcome):IModuleState;
public sealed record LocalWeiyangOddOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalWeiyangOddOperation Operation,ushort? ResultSlot=null,string? Reason=null,bool Apply=false,
    bool LeaseLost=false,LocalWeiyangOddReplay? Replay=null):IModuleOutcome
{
    public LocalAssetsSnapshot? BeforeAssets{get;init;}
    public LocalRewardReceipt? Receipt{get;init;}
    public string Status=>LeaseLost?"LeaseLost":ResultSlot is null?"Rejected":Operation==LocalWeiyangOddOperation.Seal?"Sealed":"Crafted";
    public ImmutableArray<IModuleState> StateChanges=>!Apply||Assets is null?[]:Replay is null?[Account,Assets]:[Account,Assets,Replay];
}
public sealed class LocalWeiyangOddExecutor(ILocalAssetsStore store,LocalWeiyangOddPlanner planner,
    ILocalWeiyangAssetCatalog assetCatalog,ILocalItemTemplates materialTemplates,ICommandExecutor inner,
    Func<int,int>? random=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalWeiyangOddCraftCommand craft)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(string reason,bool lease=false)=>new("LocalWeiyangOdd",new LocalWeiyangOddOutcome(account,published,craft.Operation,Reason:reason,LeaseLost:lease));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("Odd craft owner is retired",true);
        try
        {
            var channelScene=LocalWeiyangAssetScene.Capture(context,account);
            var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
            if(run is not null&&run.Current(account)&&run.Phase!=LocalDungeonPhase.Idle||recovery is not null&&recovery.Current(account))
                return Reject("Odd crafting is unavailable during dungeon selection or recovery");
            string scene=channelScene is null?$"{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}"
                :JsonSerializer.Serialize(channelScene);
            string request=JsonSerializer.Serialize(craft);
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            if(context.Snapshot.Get<LocalWeiyangOddReplay>() is {} replay&&replay.Request==request&&replay.Scene==scene
                &&replay.Revision==before.Revision&&replay.AccountRevision==before.AccountRevision)
                return new("LocalWeiyangOdd",replay.Outcome with {Account=account,Assets=before,Apply=false,Replay=replay});
            var recipe=LocalWeiyangOddMutationRules.CreateRecipe(account,before,craft,planner,random??RandomNumberGenerator.GetInt32,channelScene);
            var plan=LocalWeiyangOddMutationRules.Plan(account,before,craft,recipe,planner,assetCatalog,materialTemplates,channelScene);
            var write=await store.PrepareWeiyangOddAsync(account,before,plan,planner,assetCatalog,materialTemplates,token);
            try{return new("LocalWeiyangOdd",Prepared:new Prepared(write,account,before,plan,request,scene));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Odd craft owner is retired",true);}
        catch(LocalEntryPersistenceException error){return Reject("Odd craft transaction rolled back: "+error.Phase);}
        catch(InvalidDataException error){return Reject(error.Message);}
        catch(OverflowException){return Reject("Odd craft quantity or wallet overflow");}
        catch(NotSupportedException){return Reject("Odd craft atomic storage is unavailable");}
    }
    private sealed class Prepared:IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;private readonly CommandEffect _failure;private int _disposed;
        public CommandEffect Success{get;}
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalWeiyangOddMutationPlan plan,string request,string scene)
        {
            _write=write;
            LocalCommerceExecutor.ValidatePrepared(account,before,plan.Character,plan.Assets,write.ProposedAccount,write.ProposedAssets);
            var actual=LocalItemRules.All(write.ProposedAssets).SingleOrDefault(row=>row.Location==47&&row.Slot==plan.ResultSlot);
            if(actual is null||actual.InstanceId==Guid.Empty||actual.Template.TemplateId!=plan.Recipe.TemplateId
                ||actual.Attributes.WeiyangOdd!=plan.Recipe.State)throw new InvalidDataException("Prepared odd result differs from its complete recipe");
            if(!write.ProposedAssets.Receipts.TryGetValue(plan.Receipt.Key,out var receipt))throw new InvalidDataException("Prepared odd receipt is missing");
            var outcome=new LocalWeiyangOddOutcome(write.ProposedAccount,write.ProposedAssets,plan.Command.Operation,actual.Slot,Apply:true){BeforeAssets=before,Receipt=receipt};
            var replay=new LocalWeiyangOddReplay(request,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,scene,outcome);
            Success=new("LocalWeiyangOdd",outcome with {Replay=replay});
            _failure=new("LocalWeiyangOdd",new LocalWeiyangOddOutcome(account,before,plan.Command.Operation,Reason:"Odd craft commit rolled back"));
        }
        public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}
