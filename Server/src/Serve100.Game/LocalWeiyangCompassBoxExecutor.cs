using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public partial interface ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangCompassBoxAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalWeiyangCompassBoxPlan plan,ILocalWeiyangCompassBoxCatalog boxes,ILocalWeiyangDungeonCatalog dungeons,
        ILocalWeiyangAssetCatalog templates,CancellationToken token)
        =>throw new NotSupportedException("Compass box opening requires its complete durable source and generation proof");
}
public sealed class LocalWeiyangCompassBoxExecutor(ILocalAssetsStore store,ILocalWeiyangCompassBoxCatalog boxes,
    ILocalWeiyangDungeonCatalog dungeons,ILocalWeiyangAssetCatalog templates,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null,Func<int,int>? random=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalCashPackageOpenCommand open)return await inner.ExecuteAsync(command,context,token);
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();var previous=context.Snapshot.Get<LocalCommerceReplay>();
        bool source=published is not null&&LocalItemRules.All(published).Any(r=>r.Location==0&&r.Slot==open.Slot&&boxes.Owns(r.Template.TemplateId));
        if(!source&&(previous is null||!boxes.Owns(previous.Result.OpenedBoxTemplate)))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(LocalCommerceStatus status,string reason)=>new("LocalCommerce",new LocalCommerceOutcome(status,account,published,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalCommerceStatus.LeaseLost,"Compass box owner is retired");
        try
        {
            var townScene=LocalChannelTownScene.CaptureTown(context,account);
            LocalEquipmentCraftRules.RequireTown(account,townScene);
            if(LocalChannelTownScene.RequiresScene(context)&&townScene is null
                ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
                return Reject(LocalCommerceStatus.Rejected,"Compass box requires a ready living town");
            string scene=$"town:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}:{townScene?.TownIdentity}";
            string request=JsonSerializer.Serialize(open);var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            if(previous is not null&&previous.Request==request&&previous.Scene==scene&&previous.Revision==before.Revision&&previous.AccountRevision==before.AccountRevision)
                return new("LocalCommerce",previous.Result with {Result=LocalCommerceStatus.Replayed,Account=account,Assets=before,Apply=false,Replay=previous});
            if(!LocalItemRules.All(before).Any(r=>r.Location==0&&r.Slot==open.Slot&&boxes.Owns(r.Template.TemplateId)))
                return await inner.ExecuteAsync(command,context,token);
            var at=(clock??(()=>DateTimeOffset.UtcNow))();
            var recipe=LocalWeiyangCompassBoxRules.Generate(account,before,open,boxes,dungeons,at,random??RandomNumberGenerator.GetInt32,townScene);
            var plan=LocalWeiyangCompassBoxRules.Plan(account,before,open,recipe,boxes,dungeons,templates,at,townScene);
            var write=await store.PrepareWeiyangCompassBoxAsync(account,before,plan,boxes,dungeons,templates,token);
            try{return new("LocalCommerce",Prepared:new Prepared(write,account,before,plan,request,scene));}catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalCommerceStatus.LeaseLost,"Compass box owner is retired");}
        catch(LocalEntryPersistenceException error){return Reject(LocalCommerceStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Reject(LocalCommerceStatus.Rejected,error.Message);}
        catch(OverflowException){return Reject(LocalCommerceStatus.Rejected,"Compass box quantity overflow");}
        catch(NotSupportedException){return Reject(LocalCommerceStatus.Rejected,"Compass box atomic storage is unavailable");}
    }
    private sealed class Prepared:IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;private readonly CommandEffect _failure;private int _disposed;
        public CommandEffect Success{get;}
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeiyangCompassBoxPlan plan,string request,string scene)
        {
            _write=write;LocalCommerceExecutor.ValidatePrepared(account,before,plan.Character,plan.Assets,write.ProposedAccount,write.ProposedAssets);
            var rows=plan.ResultSlots().Select(slot=>plan.Assets.Items.Single(r=>r.Location==48&&r.Slot==slot)).ToArray();
            if(!write.ProposedAssets.Receipts.TryGetValue(plan.Receipt.Key,out var receipt)||receipt.Grants.Length!=rows.Length
                ||receipt.Grants.Any(grant=>grant.Location!=LocalWeiyangAssetRules.CompassInventory||grant.Granted!=1
                    ||!rows.Any(row=>row.Slot==grant.Slot&&row.Template.TemplateId==grant.TemplateId)))
                throw new InvalidDataException("Prepared compass box result differs from its committed materialization");
            var outcome=new LocalCommerceOutcome(LocalCommerceStatus.PackageOpened,write.ProposedAccount,write.ProposedAssets,receipt.Grants,Apply:true)
                {OpenedBoxTemplate=plan.Source.Template.TemplateId,GiftRewardAttachTypes=rows.GroupBy(r=>r.Template.TemplateId).ToImmutableDictionary(g=>g.Key,g=>LocalWeiyangCompassBoxRules.RewardAttachType(g.First().Template)),
                    GiftRewards=rows.Select(row=>new LocalGiftBoxReward(row.Template.TemplateId,1,row.Template)
                        {AttachType=LocalWeiyangCompassBoxRules.RewardAttachType(row.Template)}).ToImmutableArray()};
            var replay=new LocalCommerceReplay(request,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,outcome){Scene=scene};
            Success=new("LocalCommerce",outcome with {Replay=replay});
            _failure=new("LocalCommerce",new LocalCommerceOutcome(LocalCommerceStatus.PersistenceFailure,account,before,Reason:"Compass box commit rolled back"));
        }
        public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}
