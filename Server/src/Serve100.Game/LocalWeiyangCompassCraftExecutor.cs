using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalWeiyangCompassCraftReplay(string Request,long Revision,long AccountRevision,string Scene,
    LocalWeiyangCompassCraftOutcome Outcome):IModuleState;
public sealed record LocalWeiyangCompassCraftOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    ushort Opcode,ushort? ResultSlot=null,string? Reason=null,bool Apply=false,
    bool LeaseLost=false,LocalWeiyangCompassCraftReplay? Replay=null):IModuleOutcome
{
    public LocalAssetsSnapshot? BeforeAssets{get;init;}
    public LocalRewardReceipt? Receipt{get;init;}
    public string Status=>LeaseLost?"LeaseLost":ResultSlot is null?"Rejected":Opcode==1822?"Crafted":"Fused";
    public ImmutableArray<IModuleState> StateChanges=>!Apply||Assets is null?[]:Replay is null?[Account,Assets]:[Account,Assets,Replay];
}
public sealed class LocalWeiyangCompassCraftExecutor(ILocalAssetsStore store,ILocalWeiyangDungeonCatalog dungeons,ILocalWeiyangOddCatalog odd,
    ILocalWeiyangAssetCatalog templates,ICommandExecutor inner,
    Func<int,int>? random=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalWeiyangCompassCraftCommand craft)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(string reason,bool lease=false)=>new("LocalWeiyangCompassCraft",new LocalWeiyangCompassCraftOutcome(account,published,craft.Opcode,Reason:reason,LeaseLost:lease));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("Compass craft owner is retired",true);
        try
        {
            var channelScene=LocalWeiyangAssetScene.Capture(context,account);
            var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
            if(run is not null&&run.Current(account)&&run.Phase!=LocalDungeonPhase.Idle||recovery is not null&&recovery.Current(account))
                return Reject("Compass crafting is unavailable during dungeon selection or recovery");
            string scene=channelScene is null?$"{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}"
                :JsonSerializer.Serialize(channelScene);
            string request=JsonSerializer.Serialize(craft);
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            if(context.Snapshot.Get<LocalWeiyangCompassCraftReplay>() is {} replay&&replay.Request==request&&replay.Scene==scene
                &&replay.Revision==before.Revision&&replay.AccountRevision==before.AccountRevision)
                return new("LocalWeiyangCompassCraft",replay.Outcome with {Account=account,Assets=before,Apply=false,Replay=replay});
            var plan=LocalWeiyangCompassCraftRules.Plan(account,before,craft,channelScene,dungeons,odd,templates,random??RandomNumberGenerator.GetInt32);
            var write=await store.PrepareWeiyangCompassCraftAsync(account,before,plan,dungeons,odd,templates,token);
            try{return new("LocalWeiyangCompassCraft",Prepared:new Prepared(write,account,before,plan,request,scene));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Compass craft owner is retired",true);}
        catch(LocalEntryPersistenceException error){return Reject("Compass craft transaction rolled back: "+error.Phase);}
        catch(InvalidDataException error){return Reject(error.Message);}
        catch(OverflowException){return Reject("Compass craft quantity or wallet overflow");}
        catch(NotSupportedException){return Reject("Compass craft atomic storage is unavailable");}
    }
    private sealed class Prepared:IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;private readonly CommandEffect _failure;private int _disposed;
        public CommandEffect Success{get;}
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalWeiyangCompassCraftPlan plan,string request,string scene)
        {
            _write=write;
            LocalCommerceExecutor.ValidatePrepared(account,before,account.Selected!,plan.Assets,write.ProposedAccount,write.ProposedAssets);
            var expected=plan.Assets.Items.Single(row=>row.Location==48&&row.Slot==plan.ResultSlot);
            var actual=LocalItemRules.All(write.ProposedAssets).SingleOrDefault(row=>row.Location==48&&row.Slot==plan.ResultSlot);
            if(actual is null||actual.InstanceId==Guid.Empty||actual.Template!=expected.Template
                ||actual.Attributes!=expected.Attributes||expected.InstanceId!=Guid.Empty&&actual.InstanceId!=expected.InstanceId)throw new InvalidDataException("Prepared compass result differs from its complete recipe");
            if(!write.ProposedAssets.Receipts.TryGetValue(plan.Receipt.Key,out var receipt))throw new InvalidDataException("Prepared compass receipt is missing");
            var outcome=new LocalWeiyangCompassCraftOutcome(write.ProposedAccount,write.ProposedAssets,plan.Command.Opcode,actual.Slot,Apply:true){BeforeAssets=before,Receipt=receipt};
            var replay=new LocalWeiyangCompassCraftReplay(request,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,scene,outcome);
            Success=new("LocalWeiyangCompassCraft",outcome with {Replay=replay});
            _failure=new("LocalWeiyangCompassCraft",new LocalWeiyangCompassCraftOutcome(account,before,plan.Command.Opcode,Reason:"Compass craft commit rolled back"));
        }
        public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}
