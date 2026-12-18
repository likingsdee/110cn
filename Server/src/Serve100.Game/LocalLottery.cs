using System.Collections.Immutable;
namespace Serve100.Game;

public sealed record LocalLotteryDefinition(LocalGiftBoxDefinition Gift,uint GoldCost=0)
{public bool ForbidScene8 {get;init;}}
public interface ILocalLotteryCatalog { LocalLotteryDefinition? FindLottery(uint template); }
public sealed record LocalLotteryOpenCommand(ushort Sequence,ushort SourceSlot,bool DoubleReward=false):SessionCommand;
public enum LocalLotteryStatus { Opened,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalLotteryReplay(Guid Owner,long Epoch,int Character,LocalLotteryOpenCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalLotteryOutcome(LocalLotteryStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalItemAsset? Reward=null,string? Reason=null,LocalLotteryReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalLotteryStatus.Opened&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalLotteryRules
{
    public static bool SupportsReward(LocalItemTemplate template)=>template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment
        ||template is {Kind:LocalItemKind.Stackable,AccountCommonInventory:false,PetConsumable:false}
            && (template is {FirstBagSlot:121,LastBagSlot:176} or {FirstBagSlot:65,LastBagSlot:120});
    public static LocalGiftBoxPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalLotteryOpenCommand request,
        ILocalLotteryCatalog catalog,DateTimeOffset now,Func<ulong,ulong>? random=null,ILocalClient110GrowthCatalog? growth110=null,
        LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);if(!before.Current(account))throw new LocalEntryLeaseException();
        LocalEquipmentCraftRules.RequireTown(account,townScene);
        if(request.DoubleReward)throw new InvalidDataException("Double lottery requires its separate service1 owner");
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)
            ??throw new InvalidDataException("Lottery source is absent");
        var definition=catalog.FindLottery(source.Template.TemplateId)??throw new InvalidDataException("Complete lottery resources are unavailable");
        var gift=definition.Gift;
        if(definition.GoldCost>int.MaxValue||before.Gold<definition.GoldCost)
            throw new InvalidDataException("Lottery use gold is invalid or insufficient");
        if(!gift.RandomUse||gift.RandomPools.IsDefaultOrEmpty||gift.RandomPools.Length!=1||gift.RandomPools[0].DrawCount!=1
            ||gift.Materials.IsDefault||gift.Materials.Length>255||gift.Usage is not null||gift.RandomPools[0].Entries.IsDefaultOrEmpty
            ||gift.RandomPools[0].Entries.Any(x=>x.Reward.Count==0||x.Reward.Template is not {} reward||!SupportsReward(reward)
                ||(reward.Kind!=LocalItemKind.Stackable&&x.Reward.Count!=1)
                ||x.Reward.SpecialProduct is not null||x.Reward.Wallet is not null
                ||!x.Reward.Upgrades.IsEmpty||x.Reward.UnavailableReason is not null))
            throw new InvalidDataException("Lottery requires one complete ordinary item pool; unknown outcomes cannot be filtered");
        var plan=LocalGiftBoxRules.Plan(account,before,request.SourceSlot,[],gift,now,random:random,growth110:growth110);
        // Fee preflight precedes the draw; source/materials/reward/gold publish in the same prepared transaction.
        if(definition.GoldCost!=0)plan=plan with {Assets=plan.Assets with {Gold=checked(plan.Assets.Gold-definition.GoldCost)}};
        // Gift grants are intentionally pending (no persisted serial yet). The existing
        // prepared writer validates/materializes them before validating saved assets.
        return plan;
    }
}
public sealed class LocalLotteryExecutor(ILocalAssetsStore store,ILocalLotteryCatalog catalog,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null,Func<ulong,ulong>? random=null,ILocalTownRoutes? towns=null,
    ILocalClient110GrowthCatalog? growth110=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalLotteryOpenCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalLotteryStatus status,string? reason=null)=>new("LocalLottery",new LocalLotteryOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalLotteryStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account);
        if(LocalChannelTownScene.RequiresScene(context)&&townScene is null
            ||context.Snapshot.Get<LocalTownRecovery>() is {} recovery&&recovery.Current(account)
            ||context.Snapshot.Get<LocalFateState>() is {} fate&&fate.Current(account)
            ||context.Snapshot.Get<LocalDungeonState>() is {} run&&run.Current(account)&&run.Phase is not (LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting))
            return Reject(LocalLotteryStatus.Rejected,"Lottery currently requires the ordinary town owner");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            var source=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot);
            if(source is not null&&catalog.FindLottery(source.Template.TemplateId) is {ForbidScene8:true})
                _=LocalNativeItemSceneRules.RequireOrdinaryTownOrClient110Lobby(context,account,towns);
            if(context.Snapshot.Get<LocalLotteryReplay>() is {} old&&old.Owner==account.OwnerGuid&&old.Epoch==account.Epoch
                &&old.Character==account.Selected!.Id&&old.Request==request&&old.Revision==assets.Revision&&old.AccountRevision==assets.AccountRevision)
                return Reject(LocalLotteryStatus.Replay);
            var plan=LocalLotteryRules.Plan(account,assets,request,catalog,(clock??(()=>DateTimeOffset.UtcNow))(),random,growth110,townScene);
            // A material may merge into an existing stack. Locate the one-unit increase
            // after accounting for the source and material debits in this same plan.
            var drawn=plan.Rewards.Single();
            var priorCounts=LocalItemRules.All(assets).ToDictionary(row=>row.InstanceId,row=>(long)row.Count);
            foreach(var debit in plan.Debits)priorCounts[debit.InstanceId]-=debit.Count;
            var granted=LocalItemRules.All(plan.Assets).Where(row=>row.Location==0&&row.Template.TemplateId==drawn.TemplateId
                &&row.Count-priorCounts.GetValueOrDefault(row.InstanceId)==drawn.Count).ToArray();
            if(granted.Length!=1)throw new InvalidDataException("Lottery must publish one ordinary reward");
            var write=townScene is null
                ?await store.PrepareGameplayChangeAsync(account,assets,plan.Character,plan.Assets,token)
                :await store.PrepareTownSceneGameplayChangeAsync(account,assets,plan.Character,plan.Assets,townScene,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var rows=write.ProposedAssets;
                // The prepared writer assigns the pending grant's UUID/native serial.
                // Its frozen destination and complete template identify this result;
                // an older copy of the same template must never supply the ACK core.
                var expected=granted[0];
                var reward=LocalItemRules.All(rows).Single(x=>x.Location==expected.Location&&x.Slot==expected.Slot
                    &&x.Template==expected.Template&&x.Count==expected.Count);
                var success=new CommandEffect("LocalLottery",new LocalLotteryOutcome(LocalLotteryStatus.Opened,next,rows,reward,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,request,rows.Revision,rows.AccountRevision)));
                return new("LocalLottery",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalLotteryStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalLotteryStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalLotteryStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalLotteryStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalLotteryStatus.Rejected,"Lottery quantity or weight overflow");}
    }
}
