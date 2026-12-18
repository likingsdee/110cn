using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalEquipmentCraftReplay(string Request,long Revision,long AccountRevision,string Scene,
    LocalEquipmentCraftOutcome Outcome) : IModuleState;
public sealed record LocalEquipmentCraftOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalEquipmentCraftResult? Result=null,string? Reason=null,bool Apply=false,bool LeaseLost=false,
    LocalEquipmentCraftReplay? Replay=null) : IModuleOutcome
{
    // Exact immutable transaction input for post-commit deltas and their immediate replay.
    public LocalAssetsSnapshot? BeforeAssets {get;init;}
    public LocalEquipmentSelectionPending? SelectionPending {get;init;}
    public bool Replayed {get;init;}
    public ushort? ErrorCode {get;init;}
    public string Status=>LeaseLost?"LeaseLost":Result is null?"Rejected":"Crafted";
    public ImmutableArray<IModuleState> StateChanges=>!Apply || Assets is null?[]
        :[..(Replay is null?new IModuleState[]{Account,Assets}:[Account,Assets,Replay]),..(SelectionPending is null?[]:new IModuleState[]{SelectionPending})];
}
public sealed class LocalEquipmentCraftExecutor(ILocalAssetsStore store,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,
    ICommandExecutor inner,Func<int>? draw=null,ILocalTownRoutes? towns=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalEquipmentCraftCommand craft)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        LocalAssetsSnapshot? before=null;
        CommandEffect Reject(string reason,bool lease=false,ushort? error=null)=>new("LocalEquipmentCraft",
            new LocalEquipmentCraftOutcome(account,published,Reason:reason,LeaseLost:lease){BeforeAssets=before,ErrorCode=error});
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("Equipment craft owner is retired",true);
        try
        {
            var townScene=LocalChannelTownScene.CaptureTown(context,account);
            if(LocalChannelTownScene.RequiresScene(context)&&townScene is null)
                return Reject("Equipment crafting requires a confirmed living channel town scene");
            LocalEquipmentCraftRules.RequireTown(account,townScene);
            if(craft.Method==LocalEquipmentCraftMethod.RaidItemConvert)_=LocalNativeItemSceneRules.RequireOrdinaryTownOrClient110Lobby(context,account,towns);
            var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
            if(run is not null && run.Current(account) && run.Phase!=LocalDungeonPhase.Idle || recovery is not null && recovery.Current(account))
                return Reject("Equipment crafting is unavailable during dungeon selection or town recovery");
            string scene=LocalEquipmentCraftRules.SelectionScene(account,townScene);
            var townCharacter=townScene?.TownCharacter(account)??account.Selected!;
            string request=JsonSerializer.Serialize(craft);
            var read=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(read,account);
            before=read;
            if(craft.Method is LocalEquipmentCraftMethod.Texture or LocalEquipmentCraftMethod.AmalgamationReroll or LocalEquipmentCraftMethod.Inheritance or LocalEquipmentCraftMethod.EpicExchange)
                catalog.RequireAccess(townCharacter,craft);
            LocalAmalgamationQuote? fusion=null;
            if(craft.Method==LocalEquipmentCraftMethod.Amalgamation)
            {
                fusion=catalog.QuoteAmalgamation(craft.MaterialTemplateId,craft.TemplateId);
                catalog.RequireAccess(townCharacter,craft with {Mode=fusion.Group});
            }
            if(context.Snapshot.Get<LocalEquipmentCraftReplay>() is {} replay && replay.Request==request && replay.Scene==scene
                && replay.Revision==before.Revision && replay.AccountRevision==before.AccountRevision)
                return new("LocalEquipmentCraft",replay.Outcome with {Account=account,Assets=before,Replay=replay,Replayed=true});
            if(craft.Method==LocalEquipmentCraftMethod.MythologyTransform&&craft.NativeRequestIsNew==false)
                return Reject("Old mythology transformation request has no current committed result");
            if(craft.Method==LocalEquipmentCraftMethod.Inheritance&&craft.NativeRequestIsNew==false)
                return Reject("Old inheritance request has no current committed result");
            if(craft.Method==LocalEquipmentCraftMethod.RaidItemConvert&&craft.NativeRequestIsNew==false)return Reject("Old raid converter request");
            if(craft.Method==LocalEquipmentCraftMethod.EpicExchange&&craft.NativeRequestIsNew==false)
                return Reject("Old soul exchange request has no current committed result");
            if(craft.Method==LocalEquipmentCraftMethod.AmalgamationReroll)
            {
                if(craft.NativeRequestIsNew==false)
                    return Reject("Old attribute change request has no current committed result");
                var target=LocalEquipmentCraftRules.AmalgamationRerollTarget(before,craft,catalog);
                fusion=catalog.QuoteAmalgamation(LocalAmalgamationCore.ScentTemplateId,target.Template.TemplateId);
            }
            if(craft.Method==LocalEquipmentCraftMethod.Selection&&craft.SelectionOperation==1)
                craft=craft with {SelectionPending=context.Snapshot.Get<LocalEquipmentSelectionPending>()};
            // The title table uses relative PVF weights. Draw directly inside
            // its full bound; reducing a fixed-range roll modulo it biases rows.
            var bead=craft.Method==LocalEquipmentCraftMethod.Enchant&&craft.SourceList==0
                ?LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==craft.SourceSlot):null;
            int bound=craft.Method==LocalEquipmentCraftMethod.EpicExchange?999999998:craft.Method==LocalEquipmentCraftMethod.Selection?1000000:bead is null?100000:catalog.FindEnchant(bead.Template.TemplateId)?.RandomTitle?.TotalWeight??100000;
            if(craft.Method==LocalEquipmentCraftMethod.MythologyTransform)
                bound=LocalEquipmentCraftRules.MythologyTransformPool(before,craft,catalog).Sum(row=>row.Weight);
            if(craft.Method==LocalEquipmentCraftMethod.RaidItemConvert)bound=LocalEquipmentCraftRules.RaidConverterPool(catalog,craft).Length;
            int first=fusion is not null||craft.Method==LocalEquipmentCraftMethod.Selection&&(craft.SelectionOperation!=0||craft.Mode!=0)
                ?0:draw?.Invoke()??RandomNumberGenerator.GetInt32(bound);
            if(craft.Method==LocalEquipmentCraftMethod.Selection&&craft.SelectionOperation==0&&craft.Mode==0)
                craft=craft with {SelectionRolls=new(first,RandomNumberGenerator.GetInt32(1000000),RandomNumberGenerator.GetInt32(1000000),RandomNumberGenerator.GetInt32(1000000))};
            int second=fusion is null?RandomNumberGenerator.GetInt32(int.MaxValue):0;
            if(craft.Method==LocalEquipmentCraftMethod.MythologyTransform)
            {
                var product=LocalEquipmentCraftRules.MythologyTransformProduct(before,craft,catalog,first);
                craft=craft with {MythologyRolls=product.Options.Select(options=>RandomNumberGenerator.GetInt32(options.Length)).ToImmutableArray()};
                second=RandomNumberGenerator.GetInt32(999999990);
            }
            if(craft.Method==LocalEquipmentCraftMethod.RaidItemConvert)second=RandomNumberGenerator.GetInt32(1,999999999);
            if(fusion is {Group:1})
            {
                first=draw?.Invoke()??RandomNumberGenerator.GetInt32(fusion.First.Sum(option=>option.Weight));
                second=draw?.Invoke()??RandomNumberGenerator.GetInt32(fusion.Second.Sum(option=>option.Weight));
            }
            var plan=LocalEquipmentCraftRules.Plan(account,before,craft,catalog,templates,first,second,townScene);
            var write=townScene is null?await store.PrepareEquipmentCraftAsync(account,before,plan.Assets,catalog,templates,token)
                :await store.PrepareEquipmentCraftAsync(account,before,plan.Assets,catalog,templates,token,townScene);
            try{return new("LocalEquipmentCraft",Prepared:new Prepared(write,account,before,plan,request,scene));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Equipment craft owner is retired",true);}
        catch(LocalEntryPersistenceException ex){return Reject("Equipment craft transaction rolled back: "+ex.Phase);}
        catch(InvalidDataException ex){return Reject(ex.Message,error:ex.Data[LocalEquipmentCraftRules.NativeErrorKey] as ushort?);}
        catch(OverflowException){return Reject("Equipment craft resource, quantity or wallet overflow");}
    }
    private sealed class Prepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;private readonly CommandEffect _failure;private int _disposed;
        public CommandEffect Success {get;}
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalEquipmentCraftPlan plan,string request,string scene)
        {
            _write=write;
            var planned=LocalBattlePassGameplayProgress.Normalize(write,account,before,account.Selected!,plan.Assets);
            LocalCommerceExecutor.ValidatePrepared(account,before,account.Selected!,planned,write.ProposedAccount,write.ProposedAssets);
            LocalEquipmentSelectionPending? pending=null;
            if(plan.Result.SelectionResult is {} selection)
            {
                var selected=LocalItemRules.All(before).Single(row=>row.InstanceId==selection.InstanceId);
                string receipt=plan.Assets.Receipts.Keys.Single(key=>!before.Receipts.ContainsKey(key));
                pending=new(account.OwnerGuid,account.Epoch,before.CharacterId,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,
                    selection.Pending?selection.InstanceId:Guid.Empty,selected.Location,selected.Slot,selected.Template.TemplateId,
                    selection.Pending?selection.Candidate:null,scene,selection.Pending?receipt:"");
            }
            var outcome=new LocalEquipmentCraftOutcome(write.ProposedAccount,write.ProposedAssets,plan.Result,Apply:true)
                {BeforeAssets=before,SelectionPending=pending};
            var replay=new LocalEquipmentCraftReplay(request,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,scene,outcome);
            Success=new("LocalEquipmentCraft",outcome with {Replay=replay});
            _failure=new("LocalEquipmentCraft",new LocalEquipmentCraftOutcome(account,before,Reason:"Equipment craft commit rolled back"){BeforeAssets=before});
        }
        public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}
