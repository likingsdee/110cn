using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalMidsummer2021State(uint ClaimedMask=0,byte Chance=0,bool CompleteClaimed=false,byte ResetCount=0)
{
    public static LocalMidsummer2021State Empty {get;}=new();
}
public sealed partial record LocalAccountSnapshot
{public LocalMidsummer2021State Summer2021 {get;init;}=LocalMidsummer2021State.Empty;}
public sealed partial record LocalAssetsSnapshot
{public LocalMidsummer2021State Summer2021 {get;init;}=LocalMidsummer2021State.Empty;}

public sealed record LocalMidsummer2021Command(ushort Seq,int Action):LocalCommerceCommand(Seq);
public sealed record LocalMidsummer2021Reward(byte Index,byte Type,LocalItemTemplate Template,uint Count);
public sealed record LocalMidsummer2021CompleteReward(LocalItemTemplate Template,uint Count);
public sealed record LocalMidsummer2021Definition(string ResourceHash,LocalItemTemplate Ticket,uint TicketCount,
    uint OrdinaryWeight,uint SpecialWeight,byte GainChanceType,byte ChanceRewardType,byte ChanceLimit,
    ImmutableArray<LocalMidsummer2021Reward> Rewards,LocalItemTemplate CompleteReward,uint CompleteCount)
{
    public bool IsClient110Event2024 {get;init;}
    public ImmutableDictionary<byte,uint> CategoryWeights {get;init;}=ImmutableDictionary<byte,uint>.Empty;
    public ImmutableDictionary<byte,byte> ChancePointGains {get;init;}=ImmutableDictionary<byte,byte>.Empty;
    public ImmutableArray<LocalMidsummer2021CompleteReward> CompleteRewards {get;init;}=[];
    public byte ResetLimit {get;init;}
}
public interface ILocalMidsummer2021Catalog
{LocalMidsummer2021Definition Get();}
public sealed record LocalMidsummer2021Plan(LocalMidsummer2021Command Request,long UsedAtMilliseconds,
    uint TypeRoll,uint SlotRoll,int ResultIndex,LocalCharacter Character,LocalAssetsSnapshot Assets,ILocalMidsummer2021Catalog Catalog)
{
    public bool MailDelivered {get;init;}
}
public interface ILocalMidsummer2021Store
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareMidsummer2021Async(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalMidsummer2021Plan plan,CancellationToken token);
}

public static class LocalMidsummer2021Rules
{
    public const uint FullMask=0x1FFFE,Event2024FullMask=0x1FFFFE,TicketId=490709161,CompleteRewardId=490709232;
    public const string Event2024ReceiptPrefix="client110:purchasepackage2024:";

    public static LocalMidsummer2021State ReadClient110State(LocalAssetsSnapshot? assets,LocalAccountSnapshot? account=null)
    {
        if(assets is not null&&!assets.Receipts.IsEmpty)
        {
            LocalRewardReceipt? latest=null;
            long latestSeq=-1;
            foreach(var kv in assets.Receipts)
            {
                if(!kv.Key.StartsWith(Event2024ReceiptPrefix,StringComparison.Ordinal))continue;
                long seq=kv.Value.Revision;
                if(long.TryParse(kv.Key.AsSpan(Event2024ReceiptPrefix.Length),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out long parsedSeq)&&parsedSeq>seq)
                    seq=parsedSeq;
                if(latest is null||seq>latestSeq||(seq==latestSeq&&kv.Value.Revision>latest.Revision))
                {
                    latest=kv.Value;
                    latestSeq=seq;
                }
            }
            if(latest is not null&&TryParseState2024(latest.Result,out var parsed))
                return parsed;
        }
        return assets?.Summer2021??account?.Summer2021??LocalMidsummer2021State.Empty;
    }

    private static bool TryParseState2024(string text,out LocalMidsummer2021State state)
    {
        state=LocalMidsummer2021State.Empty;
        string[] parts=text.Split(',');
        if(parts.Length!=4
            ||!uint.TryParse(parts[0],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out uint mask)
            ||!byte.TryParse(parts[1],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out byte chance)
            ||!byte.TryParse(parts[2],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out byte claimed)
            ||!byte.TryParse(parts[3],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out byte reset))
            return false;
        if((mask&~Event2024FullMask)!=0||chance>100||claimed>1||reset>10)return false;
        state=new(mask,chance,claimed==1,reset);
        return true;
    }

    private static string FormatState2024(LocalMidsummer2021State state)
        =>$"{state.ClaimedMask},{state.Chance},{(state.CompleteClaimed?1:0)},{state.ResetCount}";

    public static void ValidateState(LocalMidsummer2021State state)
    {
        if(state is null||(state.ClaimedMask&~FullMask)!=0||state.Chance>4||state.CompleteClaimed&&state.ClaimedMask!=FullMask||state.ResetCount!=0)
            throw new InvalidDataException("Midsummer account collection state is invalid");
    }

    public static void ValidateState2024(LocalMidsummer2021State state,LocalMidsummer2021Definition definition)
    {
        uint fullMask=FullMaskFor(definition.Rewards.Length);
        if(state is null||(state.ClaimedMask&~fullMask)!=0||state.Chance>definition.ChanceLimit
            ||(state.CompleteClaimed&&state.ClaimedMask!=fullMask)||state.ResetCount>definition.ResetLimit)
            throw new InvalidDataException("Client110 festival lottery state is invalid");
    }

    public static uint FullMaskFor(int slotCount)
    {
        uint mask=0;
        for(int i=1;i<=slotCount;i++)mask|=1u<<i;
        return mask;
    }

    public static void ValidateDefinition(LocalMidsummer2021Definition definition)
    {
        if(definition is null||definition.ResourceHash.Length!=64||!definition.ResourceHash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Midsummer requires a valid resource hash");
        if(definition.IsClient110Event2024)
        {
            if(definition.Ticket.TemplateId==0||!definition.Ticket.AccountCommonInventory||definition.TicketCount==0
                ||definition.CategoryWeights.IsEmpty||definition.CategoryWeights.Values.Any(w=>w==0)
                ||definition.ChanceLimit==0||definition.Rewards.IsDefaultOrEmpty||definition.Rewards.Length>30
                ||!definition.Rewards.Select(row=>(int)row.Index).Order().SequenceEqual(Enumerable.Range(1,definition.Rewards.Length))
                ||definition.Rewards.Any(row=>row.Count==0||row.Template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(row.Template))
                ||definition.CompleteRewards.IsDefaultOrEmpty
                ||definition.CompleteRewards.Any(r=>r.Count==0||r.Template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(r.Template)))
                throw new InvalidDataException("Client110 2024 festival lottery resource definition is incomplete");
            return;
        }
        if(definition.Ticket.TemplateId!=TicketId||!definition.Ticket.AccountCommonInventory||definition.TicketCount!=1
            ||definition.OrdinaryWeight!=9000||definition.SpecialWeight!=1000||definition.GainChanceType!=0
            ||definition.ChanceRewardType!=1||definition.ChanceLimit!=4||definition.Rewards.IsDefault||definition.Rewards.Length!=16
            ||!definition.Rewards.Select(row=>(int)row.Index).Order().SequenceEqual(Enumerable.Range(1,16))
            ||definition.Rewards.Any(row=>row.Type>1||row.Count==0||row.Template.Kind!=LocalItemKind.Stackable
                ||!LocalItemRules.ValidTemplate(row.Template))
            ||!definition.Rewards.Any(row=>row.Type==0)||!definition.Rewards.Any(row=>row.Type==1)
            ||definition.CompleteReward.TemplateId!=CompleteRewardId||definition.CompleteReward.Kind!=LocalItemKind.Stackable
            ||!LocalItemRules.ValidTemplate(definition.CompleteReward)||definition.CompleteCount!=1)
            throw new InvalidDataException("Midsummer requires its complete matched sixteen-slot resource definition");
    }

    public static LocalMidsummer2021Plan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalMidsummer2021Command request,ILocalMidsummer2021Catalog catalog,long usedAtMilliseconds,Func<uint,uint>? random=null)
    {
        LocalAssetsRules.Validate(before,account);ValidateState(before.Summer2021);
        if(before.Summer2021!=account.Summer2021)throw new InvalidDataException("Midsummer shared account snapshot differs");
        LocalEquipmentCraftRules.RequireTown(account);
        var definition=catalog.Get();ValidateDefinition(definition);
        if(definition.IsClient110Event2024)
            return PlanEvent2024(account,before,request,definition,catalog,usedAtMilliseconds,random);

        if(request.Action is not (0 or 1)||usedAtMilliseconds<=0)
            throw new InvalidDataException("Midsummer action is unavailable");
        var now=DateTimeOffset.FromUnixTimeMilliseconds(usedAtMilliseconds);
        var state=before.Summer2021;uint typeRoll=0,slotRoll=0;int resultIndex=-1;
        ImmutableArray<LocalAssetDebit> debits=[];LocalItemTemplate rewardTemplate;uint rewardCount;
        if(request.Action==1)
        {
            if(state.ClaimedMask!=FullMask||state.CompleteClaimed)
                throw new InvalidDataException("Midsummer completion reward requires all sixteen collected slots and an unclaimed account");
            rewardTemplate=definition.CompleteReward;rewardCount=definition.CompleteCount;
            state=state with {CompleteClaimed=true};
        }
        else
        {
            if(state.ClaimedMask==FullMask)throw new InvalidDataException("Midsummer collection is already complete");
            var sources=LocalItemRules.All(before).Where(row=>row.Location==LocalItemRules.CommonInventoryLocation
                &&row.Template.TemplateId==TicketId&&row.Count>0&&!row.Attributes.Locked
                &&(row.Attributes.ExpiresAt is null||row.Attributes.ExpiresAt>now.ToUnixTimeSeconds())
                &&LocalItemRules.SameBoxSourceTemplate(row.Template,definition.Ticket)).OrderBy(row=>row.Slot).ToArray();
            var source=sources.FirstOrDefault()??throw new InvalidDataException("Midsummer requires an unlocked unexpired account-common ticket");
            debits=[new(source.InstanceId,1,source)];
            uint Pick(uint bound)
            {uint value=(random??(maximum=>(uint)RandomNumberGenerator.GetInt32(checked((int)maximum))))(bound);if(value>=bound)throw new InvalidDataException("Midsummer random proof is outside its frozen range");return value;}
            typeRoll=Pick(checked(definition.OrdinaryWeight+definition.SpecialWeight));
            byte type=state.Chance>=definition.ChanceLimit?definition.ChanceRewardType:typeRoll<definition.OrdinaryWeight?(byte)0:(byte)1;
            var remaining=definition.Rewards.Where(row=>(state.ClaimedMask&(1u<<row.Index))==0).OrderBy(row=>row.Index).ToArray();
            var pool=remaining.Where(row=>row.Type==type).ToArray();
            if(pool.Length==0)pool=remaining.Where(row=>row.Type!=type).ToArray();
            if(pool.Length==0)throw new InvalidDataException("Midsummer has no remaining reward slot");
            slotRoll=Pick((uint)pool.Length);var reward=pool[checked((int)slotRoll)];resultIndex=reward.Index;
            rewardTemplate=reward.Template;rewardCount=reward.Count;
            state=state with {ClaimedMask=state.ClaimedMask|(1u<<reward.Index),
                Chance=reward.Type==definition.ChanceRewardType?(byte)0:checked((byte)Math.Min(definition.ChanceLimit,state.Chance+1))};
        }
        var grant=LocalGiftBoxRules.Grant(rewardTemplate,rewardCount,now);
        var next=LocalAssetMutations.PlanChange(account,before,debits,[grant],new()) with {Summer2021=state};
        ValidateState(state);
        return new(request,usedAtMilliseconds,typeRoll,slotRoll,resultIndex,account.Selected!,next,catalog);
    }

    private static LocalMidsummer2021Plan PlanEvent2024(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalMidsummer2021Command request,LocalMidsummer2021Definition definition,ILocalMidsummer2021Catalog catalog,
        long usedAtMilliseconds,Func<uint,uint>? random)
    {
        if(request.Action is not (0 or 1 or 2)||usedAtMilliseconds<=0)
            throw new InvalidDataException("Client110 2024 festival lottery action is unavailable");
        var now=DateTimeOffset.FromUnixTimeMilliseconds(usedAtMilliseconds);
        var state=ReadClient110State(before,account);
        ValidateState2024(state,definition);
        uint fullMask=FullMaskFor(definition.Rewards.Length);
        uint typeRoll=0,slotRoll=0;int resultIndex=-1;
        ImmutableArray<LocalAssetDebit> debits=[];
        ImmutableArray<LocalAssetGrant> grants=[];

        if(request.Action==2)
        {
            if(state.ClaimedMask!=fullMask||!state.CompleteClaimed||state.ResetCount>=definition.ResetLimit)
                throw new InvalidDataException("Client110 2024 festival lottery reset requires completed round and remaining resets");
            state=new(0,0,false,checked((byte)(state.ResetCount+1)));
        }
        else if(request.Action==1)
        {
            if(state.ClaimedMask!=fullMask||state.CompleteClaimed)
                throw new InvalidDataException("Client110 2024 festival lottery completion requires all slots claimed");
            int roundIdx=Math.Min(state.ResetCount,definition.CompleteRewards.Length-1);
            var complete=definition.CompleteRewards[roundIdx];
            grants=[LocalGiftBoxRules.Grant(complete.Template,complete.Count,now)];
            state=state with {CompleteClaimed=true};
        }
        else
        {
            if(state.ClaimedMask==fullMask)
                throw new InvalidDataException("Client110 2024 festival lottery round is already complete");
            long nowSec=now.ToUnixTimeSeconds();
            var allRows=LocalItemRules.All(before);
            var source=allRows.Where(row=>row.Location==LocalItemRules.CommonInventoryLocation
                    &&row.Template.TemplateId==definition.Ticket.TemplateId&&row.Count>=definition.TicketCount&&!row.Attributes.Locked
                    &&!LocalFixedExpirationPolicy.IsExpired(row,nowSec))
                .OrderBy(row=>row.Slot).FirstOrDefault()
                ??allRows.Where(row=>row.Location==0
                    &&row.Template.TemplateId==definition.Ticket.TemplateId&&row.Count>=definition.TicketCount&&!row.Attributes.Locked
                    &&!LocalFixedExpirationPolicy.IsExpired(row,nowSec))
                .OrderBy(row=>row.Slot).FirstOrDefault()
                ??throw new InvalidDataException("Client110 2024 festival lottery requires an unlocked ticket");
            debits=[new(source.InstanceId,definition.TicketCount,source)];

            uint Pick(uint bound)
            {uint value=(random??(maximum=>(uint)RandomNumberGenerator.GetInt32(checked((int)maximum))))(bound);if(value>=bound)throw new InvalidDataException("Client110 lottery random proof out of range");return value;}

            var orderedCategories=definition.CategoryWeights.OrderBy(kv=>kv.Key).ToArray();
            uint totalWeight=0;
            foreach(var kv in orderedCategories)totalWeight=checked(totalWeight+kv.Value);
            typeRoll=Pick(totalWeight);
            byte pickedType=orderedCategories[^1].Key;
            if(state.Chance>=definition.ChanceLimit)
            {
                pickedType=definition.ChanceRewardType;
            }
            else
            {
                uint cursor=typeRoll;
                foreach(var kv in orderedCategories)
                {
                    if(cursor<kv.Value){pickedType=kv.Key;break;}
                    cursor-=kv.Value;
                }
            }

            var remaining=definition.Rewards.Where(row=>(state.ClaimedMask&(1u<<row.Index))==0).OrderBy(row=>row.Index).ToArray();
            var pool=remaining.Where(row=>row.Type==pickedType).ToArray();
            if(pool.Length==0)pool=remaining;
            if(pool.Length==0)throw new InvalidDataException("Client110 2024 festival lottery has no remaining reward slot");
            slotRoll=Pick((uint)pool.Length);
            var reward=pool[checked((int)slotRoll)];
            resultIndex=reward.Index;
            grants=[LocalGiftBoxRules.Grant(reward.Template,reward.Count,now)];

            byte nextChance=reward.Type==definition.ChanceRewardType
                ?(byte)0
                :checked((byte)Math.Min(definition.ChanceLimit,state.Chance+definition.ChancePointGains.GetValueOrDefault(reward.Type,(byte)0)));
            state=state with {ClaimedMask=state.ClaimedMask|(1u<<reward.Index),Chance=nextChance};
        }

        ValidateState2024(state,definition);
        long maxSeq=before.Revision;
        foreach(var kv in before.Receipts)
        {
            if(!kv.Key.StartsWith(Event2024ReceiptPrefix,StringComparison.Ordinal))continue;
            if(kv.Value.Revision>maxSeq)maxSeq=kv.Value.Revision;
            if(long.TryParse(kv.Key.AsSpan(Event2024ReceiptPrefix.Length),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out long keySeq)&&keySeq>maxSeq)
                maxSeq=keySeq;
        }
        long nextSeq=checked(maxSeq+1);
        var receipt=new LocalRewardReceipt(Event2024ReceiptPrefix+nextSeq,$"action={request.Action}",FormatState2024(state))
        {
            NoAssetGrants=grants.IsEmpty
        };
        var nextCharacter=account.Selected!;
        bool mailDelivered=false;
        LocalAssetsSnapshot next;
        try
        {
            next=LocalAssetMutations.PlanChange(account,before,debits,grants,new(),receipt:receipt);
        }
        catch(InvalidDataException ex) when(!grants.IsEmpty&&ex.Message==LocalAssetMutations.DestinationFullReason)
        {
            // 背包空间不足时自动降级发送系统邮件，避免消耗抽卡券却无端卡死。
            var draft=new LocalSystemMailDraft("活动管理员","活动奖励邮件","因背包空间不足，您的抽奖奖励已发送至邮箱，请及时查收。",0,grants);
            var delivery=LocalMailboxRules.Deliver(nextCharacter.Id,nextCharacter.Gameplay.Mailbox,receipt.Key,draft,checked((uint)(usedAtMilliseconds/1000)));
            nextCharacter=nextCharacter with {Gameplay=nextCharacter.Gameplay with {Mailbox=delivery.Next}};
            mailDelivered=delivery.Created;
            var mailReceipt=receipt with {NoAssetGrants=true};
            next=LocalAssetMutations.PlanChange(account,before,debits,[],new(),receipt:mailReceipt,nextCharacter:nextCharacter);
        }
        return new(request,usedAtMilliseconds,typeRoll,slotRoll,resultIndex,nextCharacter,next,catalog){MailDelivered=mailDelivered};
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalMidsummer2021Plan plan)
    {
        var rolls=new Queue<uint>([plan.TypeRoll,plan.SlotRoll]);
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAtMilliseconds,_=>rolls.Dequeue());
        if(expected.ResultIndex!=plan.ResultIndex||expected.TypeRoll!=plan.TypeRoll||expected.SlotRoll!=plan.SlotRoll
            ||expected.Assets.Summer2021!=plan.Assets.Summer2021||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(
                account with {Characters=[expected.Character],Selected=expected.Character},
                account with {Characters=[plan.Character],Selected=plan.Character}))
            throw new InvalidDataException("Midsummer prepared proof differs from its exact frozen draw or completion grant");
    }
}
