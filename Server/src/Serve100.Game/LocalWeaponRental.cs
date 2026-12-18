using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalWeaponRentalOffer(byte Job,int Section,uint TemplateId,uint Points,
    byte MinimumLevel,byte MaximumLevel,byte Reinforcement,byte Forge,LocalItemTemplate Template);
public interface ILocalWeaponRentalCatalog
{
    uint MaximumPoints {get;}
    uint GoldPerPoint {get;}
    uint DungeonClearPoints=>0;
    IReadOnlySet<uint> ExcludedDungeons=>ImmutableHashSet<uint>.Empty;
    LocalWeaponRentalOffer Resolve(byte job,byte level,uint template);
    LocalItemTemplate? Template(uint id);
}
public sealed record LocalWeaponRentalCommand(ushort Opcode,uint Value,uint Argument,string RequestKey):SessionCommand
{public ushort? NativeSequence {get;init;}}
public sealed record LocalWeaponRentalReplay(Guid Owner,long Epoch,ushort Character,ushort Opcode,uint Value,uint Argument,
    ushort Sequence,long Revision,long AccountRevision,long Until):IModuleState;
public sealed record LocalWeaponRentalReadCommand:SessionCommand;
public sealed record LocalWeaponRentalPlan(LocalWeaponRentalCommand Request,DateTimeOffset At,
    LocalAssetsSnapshot Assets,LocalChannelTownScene? TownScene=null);
public enum LocalWeaponRentalStatus { Accepted,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalWeaponRentalOutcome(LocalWeaponRentalStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null):IModuleOutcome
{
    public LocalWeaponRentalReplay? Replay {get;init;}
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result is LocalWeaponRentalStatus.Accepted or LocalWeaponRentalStatus.Replay
        &&Assets is not null?(Replay is null?[Account,Assets]:[Account,Assets,Replay]):[];
}

public static class LocalWeaponRentalRules
{
    public static LocalWeaponRentalPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalWeaponRentalCommand request,ILocalWeaponRentalCatalog catalog,DateTimeOffset now,LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);
        var character=account.Selected??throw new InvalidDataException("租赁需要已选择的角色");
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||!character.Gameplay.Initialized)
            throw new InvalidDataException("请进入城镇后再租赁");
        if(request.RequestKey.Length is <1 or >100||request.RequestKey.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='-'))
            throw new InvalidDataException("租赁请求编号无效");
        string key="weapon-rental:"+request.RequestKey;
        string input=JsonSerializer.Serialize(request);
        if(before.Receipts.TryGetValue(key,out var old))
        {
            if(old.Input!=input)throw new InvalidDataException("租赁请求编号冲突");
            return new(request,now,before,townScene);
        }
        LocalAssetsSnapshot next;
        if(request.Opcode==994)
        {
            // Native charge dialog sends payment kind1 and a positive point count.
            if(request.Value!=1||request.Argument==0||request.Argument>catalog.MaximumPoints
                ||before.RentalPoints>catalog.MaximumPoints-request.Argument)
                throw new InvalidDataException("幸运星充值数量无效或已达上限");
            long price=checked((long)request.Argument*catalog.GoldPerPoint);
            if(before.Gold<price)throw new InvalidDataException("金币不足，无法兑换幸运星");
            next=before with {Gold=before.Gold-price,RentalPoints=before.RentalPoints+request.Argument};
        }
        else if(request.Opcode==993)
        {
            if((request.Argument&0xffff)!=character.Job)throw new InvalidDataException("租赁职业与当前角色不符");
            var offer=catalog.Resolve(character.Job,character.Level,request.Value);
            if((request.Argument>>16)!=offer.Section)throw new InvalidDataException("租赁档位与当前角色等级不符");
            if(before.RentalPoints<offer.Points)throw new InvalidDataException("幸运星不足，无法租赁");
            if(LocalItemRules.All(before).Any(i=>i.Template.RentalWeapon&&i.Template.TemplateId==request.Value&&i.Attributes.ExpiresAt>now.ToUnixTimeSeconds()))
                throw new InvalidDataException("这把武器已在租赁中，请等待到期后再租赁");
            var grant=LocalGiftBoxRules.Grant(offer.Template,1,now,LocalQualityBoxRules.TopSeed);
            var raw=grant.Raw119.ToArray();raw[10]=offer.Reinforcement;raw[0x57]=offer.Forge;
            grant=grant with {Attributes=grant.Attributes with {Reinforcement=offer.Reinforcement,Forge=offer.Forge},Raw119=raw.ToImmutableArray()};
            next=LocalAssetMutations.PlanChange(account,before,[],[grant],new()) with {RentalPoints=before.RentalPoints-offer.Points};
        }
        else throw new InvalidDataException("未知租赁操作");
        var receipt=new LocalRewardReceipt(key,input,JsonSerializer.Serialize(new {Before=before.RentalPoints,After=next.RentalPoints,At=now.ToUnixTimeSeconds()}));
        return new(request,now,LocalReceiptChanges.Add(next,receipt),townScene);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeaponRentalPlan plan,
        ILocalWeaponRentalCatalog catalog)
    {
        var expected=Plan(account,before,plan.Request,catalog,plan.At,plan.TownScene);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets))
            throw new InvalidDataException("租赁计划与冻结的费用、期限及完整产物不一致");
    }
    public static bool SupportedNew(LocalItemAsset row)
    {
        if(!row.Template.RentalWeapon||row.Template.Kind!=LocalItemKind.Weapon||row.Attributes.Reinforcement!=7
            ||row.Attributes.Forge!=3||row.Raw119.Length!=119||row.Raw119[10]!=7||row.Raw119[0x57]!=3)return false;
        return LocalItemRules.OrdinaryNew(row with {Attributes=row.Attributes with {Reinforcement=0,Forge=0},
            Raw119=row.Raw119.SetItem(10,0).SetItem(0x57,0)});
    }
}

public sealed class LocalWeaponRentalExecutor(ILocalAssetsStore store,ILocalWeaponRentalCatalog catalog,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalDungeonEnterCommand enter&&catalog.ExcludedDungeons.Contains(enter.Dungeon)
            &&context.Snapshot.Get<LocalAccountSnapshot>() is {} entry&&LocalEntryRules.Owns(entry,context.SessionId)
            &&context.Snapshot.Get<LocalAssetsSnapshot>() is {} held&&held.Current(entry)
            &&LocalItemRules.All(held).Any(i=>i.Location==3&&i.Template.RentalWeapon))
            return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,entry,
                context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty,Reason:"该副本不能使用租赁武器，请卸下后再进入"));
        if(command is not (LocalWeaponRentalCommand or LocalWeaponRentalReadCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalWeaponRentalStatus status,string? reason=null)=>new("LocalWeaponRental",new LocalWeaponRentalOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalWeaponRentalStatus.LeaseLost);
        if(account.Selected is null)return Result(LocalWeaponRentalStatus.Rejected,"请先选择角色");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            if(command is LocalWeaponRentalReadCommand)return Result(LocalWeaponRentalStatus.Replay);
            var townScene=LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby?lobby:null;
            if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
                return Result(LocalWeaponRentalStatus.Rejected,"请在普通城镇中操作");
            var request=(LocalWeaponRentalCommand)command;var now=(clock??(()=>DateTimeOffset.UtcNow))();
            if(request.NativeSequence is {} sequence&&context.Snapshot.Get<LocalWeaponRentalReplay>() is {} replay
                &&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch&&replay.Character==account.Selected.Id
                &&replay.Opcode==request.Opcode&&replay.Value==request.Value&&replay.Argument==request.Argument&&replay.Sequence==sequence
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision&&now.ToUnixTimeSeconds()<=replay.Until)
                return Result(LocalWeaponRentalStatus.Replay);
            var plan=LocalWeaponRentalRules.Plan(account,assets,request,catalog,now,townScene);
            if(ReferenceEquals(plan.Assets,assets))return Result(LocalWeaponRentalStatus.Replay);
            var write=await store.PrepareWeaponRentalAsync(account,assets,plan,catalog,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,account.Selected,plan.Assets);
                var recorded=request.NativeSequence is {} native?new LocalWeaponRentalReplay(account.OwnerGuid,account.Epoch,account.Selected.Id,
                    request.Opcode,request.Value,request.Argument,native,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,
                    now.AddSeconds(30).ToUnixTimeSeconds()):null;
                var success=new CommandEffect("LocalWeaponRental",new LocalWeaponRentalOutcome(LocalWeaponRentalStatus.Accepted,write.ProposedAccount,write.ProposedAssets){Replay=recorded});
                return new("LocalWeaponRental",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalWeaponRentalStatus.PersistenceFailure,"租赁保存失败，未扣除费用")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalWeaponRentalStatus.LeaseLost);}
        catch(LocalEntryPersistenceException e){return Result(LocalWeaponRentalStatus.PersistenceFailure,e.Phase);}
        catch(InvalidDataException e){return Result(LocalWeaponRentalStatus.Rejected,e.Message);}
    }
}
