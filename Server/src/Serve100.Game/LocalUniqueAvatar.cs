using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public partial interface ILocalAssetsStore
{
    async Task<int> ReadUniqueAvatarGaugeAsync(LocalAccountSnapshot account,CancellationToken token)
        =>(await ReadAssetsAsync(account,token)).UniqueAvatarGauge;
}

public sealed record LocalUniqueAvatarCommand(ushort Sequence,int Mode,int Material,int First,int Second,int Target,uint Product,int Ability,int Season):SessionCommand;
public sealed record LocalUniqueAvatarReward(LocalItemTemplate Template,uint Count,uint Weight);
public sealed record LocalUniqueAvatarProduct(int Season,LocalAvatarBoxProduct Product,bool IsClone,ImmutableHashSet<uint> Targets);
public sealed record LocalUniqueAvatarDefinition(LocalItemTemplate Material,uint UpgradeCount,uint CompoundCount,int Gauge,
    ImmutableArray<int> Rates,ImmutableArray<LocalUniqueAvatarReward> MysticFail,ImmutableArray<LocalUniqueAvatarReward> AvatarFail,
    ImmutableArray<LocalUniqueAvatarProduct> Products);
public interface ILocalUniqueAvatarCatalog
{
    LocalUniqueAvatarDefinition? Definition(byte job);
    LocalAvatarCompoundInput? Input(uint id);
    bool Clone(uint id);
}
public sealed record LocalUniqueAvatarPlan(LocalUniqueAvatarCommand Request,long Time,int Roll,int RewardRoll,uint Seed,
    LocalCharacter Character,LocalAssetsSnapshot Assets,ILocalUniqueAvatarCatalog Catalog,bool Upgraded,uint Result,uint Count,
    LocalChannelTownScene? TownScene=null);
public sealed record LocalUniqueAvatarReplay(Guid Owner,long Epoch,int Character,LocalUniqueAvatarCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalUniqueAvatarOutcome(LocalAvatarCompoundStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    bool Upgraded=false,uint Product=0,uint Count=0,string? Reason=null,LocalUniqueAvatarReplay? Replay=null,int Ability=-1):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAvatarCompoundStatus.Used&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalUniqueAvatarRules
{
    public static LocalUniqueAvatarCommand Normalize(LocalUniqueAvatarCommand r)=>r.Mode switch
    {0=>r with {First=-1,Second=-1},2=>r with {Target=-1},_=>r};
    public static LocalUniqueAvatarPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalUniqueAvatarCommand r,
        ILocalUniqueAvatarCatalog catalog,long time,int roll,int rewardRoll,uint seed,LocalChannelTownScene? townScene=null)
    {
        r=Normalize(r);
        var c=account.Selected??throw new InvalidDataException("Unique avatar requires a character");
        var d=catalog.Definition(c.Job)??throw new InvalidDataException("Unique avatar PVF rules are unavailable");
        if(!before.Current(account)||!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0||c.Job>16||time<=0||r.Mode is <0 or >2
            ||r.Ability is <0 or >=255||roll is <0 or >=10000||rewardRoll<0||d.Gauge<=0||before.UniqueAvatarGauge>d.Gauge
            ||d.Rates.Length!=4)throw new InvalidDataException("Invalid unique avatar state or request");
        var state=c.Gameplay.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        LocalSpecialAsset Avatar(int slot,byte grade)
        {
            var row=state.Items.SingleOrDefault(x=>x.Location==1&&x.Slot==slot)??throw new InvalidDataException("Unique avatar material slot is absent");
            var input=catalog.Input(row.Template.TemplateId)??throw new InvalidDataException("Unique avatar material resource is absent");
            if(!input.Allowed||input.Grade!=grade||row.Template.ResourceHash!=input.Template.ResourceHash||row.Template.Kind!=LocalSpecialItemKind.Avatar||row.Template.WornSlot>7||row.Template.WornSlot!=input.Template.WornSlot||row.Avatar is null
                ||row.Attributes.Locked||row.Attributes.Binding!=0||row.Attributes.ExpiresAt is not null||row.Template.InitialSealed
                ||row.Template.ResourceExpiration is not null||row.Template.RelativeLifetimeSeconds!=0||row.Template.DailyDeletion
                ||row.Template.WeeklyDeletionDay is not null||!LocalItemRules.PermitsJob(row.Template.UsableJobs,c.Job))
                throw new InvalidDataException("Unique avatar requires unlocked permanent PVF permitted materials");
            return row;
        }
        var removed=new HashSet<Guid>();LocalSpecialAsset primary;
        if(r.Mode==2)
        {
            primary=Avatar(r.First,3);var second=Avatar(r.Second,3);
            if(primary.InstanceId==second.InstanceId||primary.Template.WornSlot!=second.Template.WornSlot)
                throw new InvalidDataException("Unique compound requires two different rare avatars of the same part");
            removed.Add(primary.InstanceId);removed.Add(second.InstanceId);
        }
        else
        {
            primary=Avatar(r.Target,3);
            if(r.Mode==1)
            {
                if(r.Material!=-1)throw new InvalidDataException("Avatar-material upgrade cannot name a crystal slot");
                var first=Avatar(r.First,2);var second=Avatar(r.Second,2);
                if(first.InstanceId==second.InstanceId)throw new InvalidDataException("Unique upgrade repeats a material");
                removed.Add(first.InstanceId);removed.Add(second.InstanceId);
            }
        }
        var product=d.Products.SingleOrDefault(x=>x.Season==r.Season&&x.Product.Template.TemplateId==r.Product)
            ??throw new InvalidDataException("Unique product is not in the selected PVF season");
        var rareInputs=r.Mode==2?state.Items.Where(x=>removed.Contains(x.InstanceId)).ToArray():[primary];
        if(product.Product.Template.WornSlot!=primary.Template.WornSlot||product.IsClone!=rareInputs.Any(x=>catalog.Clone(x.Template.TemplateId))
            ||rareInputs.Any(x=>!product.Targets.IsEmpty&&!product.Targets.Contains(x.Template.TemplateId))
            ||!product.Product.Abilities.TryGetValue((byte)r.Ability,out ushort jobs)||!LocalItemRules.PermitsJob(jobs,c.Job))
            throw new InvalidDataException("Unique product part, clone type, season material or ability differs from PVF");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        if(r.Mode!=1)
        {
            var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==r.Material)
                ??throw new InvalidDataException("Unique crystal source is absent");
            uint count=r.Mode==2?d.CompoundCount:d.UpgradeCount;
            if(!LocalItemRules.SameBoxSourceTemplate(source.Template,d.Material)||source.Count<count||source.Attributes.Locked
                ||c.Level<source.Template.MinimumLevel||!LocalItemRules.PermitsJob(source.Template.UsableJobs,c.Job)
                ||!LocalItemQuickSlots.OpenInventory(source,before)||!LocalItemRules.OrdinaryNew(source)||!source.Detail.IsEmpty
                ||LocalFixedExpirationPolicy.IsExpired(source,time))
                throw new InvalidDataException("Unique crystal quantity, identity or expiration changed");
            debits.Add(new(source.InstanceId,count,source));
        }
        int rate=r.Mode==2?100:d.Rates[r.Mode*2+(before.UniqueAvatarGauge==d.Gauge?1:0)];
        if(rate is <0 or >100)throw new InvalidDataException("Unique PVF probability exceeds percent bounds");
        bool success=roll<rate*100;var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        uint result=r.Product,resultCount=1;
        var profile=c.Gameplay;
        if(success)
        {
            if(r.Mode!=2)removed.Add(primary.InstanceId);
            var grant=LocalGiftSpecialRewards.Avatar(product.Product,(byte)r.Ability,DateTimeOffset.FromUnixTimeSeconds(time),seed);
            profile=LocalSpecialAssetsRules.PlanGrant(profile with {SpecialAssets=state with {Items=state.Items.Where(x=>!removed.Contains(x.InstanceId)).ToImmutableArray()}},[grant]);
            // Validate ordinary creation before applying this operation's inherited
            // details. The dedicated unique-avatar proof revalidates this exact copy.
            if(r.Mode!=2)profile=profile with {SpecialAssets=profile.SpecialAssets with
                {Items=profile.SpecialAssets.Items.Select(x=>x.InstanceId==Guid.Empty?x with
                    {Avatar=x.Avatar! with {Sockets=primary.Avatar!.Sockets,Colors=primary.Avatar.Colors,Option=primary.Avatar.Option}}:x).ToImmutableArray()}};
        }
        else
        {
            var pool=r.Mode==0?d.MysticFail:d.AvatarFail;
            uint total=checked((uint)pool.Sum(x=>(long)x.Weight));
            if(total==0||rewardRoll>=total)throw new InvalidDataException("Unique failure reward roll is outside the frozen PVF pool");
            uint at=(uint)rewardRoll;var reward=pool.First(x=>{if(at<x.Weight)return true;at-=x.Weight;return false;});
            result=reward.Template.TemplateId;resultCount=reward.Count;
            grants.Add(LocalGiftBoxRules.Grant(reward.Template,reward.Count,DateTimeOffset.FromUnixTimeSeconds(time),seed));
            profile=profile with {SpecialAssets=state with {Items=state.Items.Where(x=>!removed.Contains(x.InstanceId)).ToImmutableArray()}};
        }
        var character=c with {Gameplay=profile};
        var next=LocalAssetsRules.PlanChange(account,before,debits.ToImmutable(),grants.ToImmutable(),new(),nextCharacter:character);
        // Four failed upgrades charge the next attempt's PVF bonus column; the
        // bonus attempt is spent regardless of outcome. A successful upgrade resets it.
        int gauge=r.Mode==2?before.UniqueAvatarGauge:success||before.UniqueAvatarGauge==d.Gauge?0:before.UniqueAvatarGauge+1;
        next=next with {UniqueAvatarGauge=gauge};
        return new(r,time,roll,rewardRoll,seed,character,next,catalog,success,result,resultCount,townScene);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalUniqueAvatarPlan plan)
    {
        var actual=Plan(account,before,plan.Request,plan.Catalog,plan.Time,plan.Roll,plan.RewardRoll,plan.Seed,plan.TownScene);
        if(!LocalItemRules.SameAssets(actual.Assets,plan.Assets)||actual.Upgraded!=plan.Upgraded||actual.Result!=plan.Result||actual.Count!=plan.Count
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=actual.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Unique avatar plan differs from its frozen complete facts");
    }
}

public sealed class LocalUniqueAvatarExecutor(ILocalAssetsStore store,ILocalUniqueAvatarCatalog catalog,ICommandExecutor inner,
    Func<uint>? seed=null,Func<int,int>? random=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalUniqueAvatarCommand request)return await inner.ExecuteAsync(command,context,token);
        request=LocalUniqueAvatarRules.Normalize(request);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAvatarCompoundStatus status,string? reason=null)=>new("LocalUniqueAvatar",new LocalUniqueAvatarOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAvatarCompoundStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby?lobby:null;
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))return Reject(LocalAvatarCompoundStatus.Rejected,"Unique avatar requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalUniqueAvatarReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.Character==account.Selected!.Id&&replay.Request==request
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)return Reject(LocalAvatarCompoundStatus.Replay);
            var definition=catalog.Definition(account.Selected!.Job)??throw new InvalidDataException("Unique avatar rules are absent");
            var pool=request.Mode==0?definition.MysticFail:definition.AvatarFail;
            int Next(int n)=>(random??RandomNumberGenerator.GetInt32)(n);
            var plan=LocalUniqueAvatarRules.Plan(account,assets,request,catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),Next(10000),Next(checked((int)pool.Sum(x=>(long)x.Weight))),
                (seed??(()=>(uint)RandomNumberGenerator.GetInt32(1,999999999)))(),townScene);
            var write=await store.PrepareUniqueAvatarAsync(account,assets,plan,token);
            try
            {
                var actual=write.ProposedAccount.Selected??throw new InvalidDataException("Unique avatar omitted its character");
                if(!LocalSpecialAssetsRules.MatchesSpecialMaterialization(plan.Character.Gameplay,actual.Gameplay)
                    ||!LocalItemRules.SameProfile(actual.Gameplay with {SpecialAssets=plan.Character.Gameplay.SpecialAssets},plan.Character.Gameplay))
                    throw new InvalidDataException("Unique avatar changed its frozen materialization");
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character with {Gameplay=actual.Gameplay},plan.Assets);
                var next=write.ProposedAccount;var proposed=write.ProposedAssets;
                var success=new CommandEffect("LocalUniqueAvatar",new LocalUniqueAvatarOutcome(LocalAvatarCompoundStatus.Used,next,proposed,plan.Upgraded,plan.Result,plan.Count,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,request,proposed.Revision,proposed.AccountRevision),Ability:plan.Upgraded?plan.Request.Ability:-1));
                return new("LocalUniqueAvatar",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAvatarCompoundStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAvatarCompoundStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAvatarCompoundStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalAvatarCompoundStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalAvatarCompoundStatus.Rejected,"Unique avatar value exceeds bounds");}
    }
}
