using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

public enum LocalRaidBiddingDividendPolicy {ExcludeBuyer,IncludeBuyer}
public enum LocalRaidBiddingPhase {Waiting,Active,Break,Complete}
public enum LocalRaidBiddingCreditKind {Refund,Prize,Dividend}
public sealed record LocalRaidBiddingMember(string Account,ushort Uid,string Name,bool Eligible);
public sealed record LocalRaidBiddingLot(byte Index,LocalRaidBiddingPrize Prize,LocalRaidFrozenReward Reward)
{
    public ushort? HighestUid {get;init;}
    public uint HighestPrice {get;init;}
    public bool Settled {get;init;}
}
public sealed record LocalRaidBiddingIntent(Guid RaidId,int LotIndex,long Revision,string Account,ushort Uid,
    byte KindRaw,uint Price,Guid Owner,long Epoch,long SelectionGeneration,ushort Sequence,long DispatchOrdinal);
public sealed record LocalRaidBiddingBidReceipt(LocalRaidBiddingIntent Intent,string Name,long Debit,DateTimeOffset AcceptedAt);
public sealed record LocalRaidBiddingCredit(string Key,Guid RaidId,int LotIndex,string Account,ushort Uid,
    LocalRaidBiddingCreditKind Kind,LocalRaidFrozenReward Reward,string Manifest,bool Claimed=false);
public sealed record LocalRaidBiddingAuction(Guid RaidId,byte RaidType,byte StageIndex,string SourceIdentity,string CompletionManifest,
    LocalRaidBiddingConfiguration Configuration,LocalRaidBiddingDividendPolicy DividendPolicy,
    ImmutableArray<LocalRaidBiddingMember> Members,ImmutableArray<LocalRaidBiddingLot> Lots,int CurrentLot,long Revision,
    LocalRaidBiddingPhase Phase,DateTimeOffset DueAt,DateTimeOffset CreatedAt,
    ImmutableArray<LocalRaidBiddingBidReceipt> Intents,LocalRaidBiddingBidReceipt? LastBid)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalRaidBiddingLot Current=>Lots[CurrentLot];
}
public sealed record LocalRaidBiddingTransition(LocalRaidBiddingAuction Before,LocalRaidBiddingAuction After,
    ImmutableArray<LocalRaidBiddingCredit> Credits,long Debit=0,LocalRaidBiddingBidReceipt? Receipt=null,bool Replay=false);
public sealed class LocalRaidBiddingRejectedException(string message):Exception(message);

public static partial class LocalRaidBiddingRules
{
    // Native 0022E5A0. Preserve the native UI's finite commercial range.
    public const uint MaximumBid=1200000000;
    public const int MaximumIntents=32768;
    public static LocalRaidBiddingTransition Bid(LocalRaidBiddingAuction auction,LocalRaidBiddingIntent intent,long gold,DateTimeOffset at)
    {
        Validate(auction);
        LocalRaidBiddingRejectedException Rejected(string reason)=>new(reason);
        if(intent.RaidId!=auction.RaidId||intent.LotIndex!=auction.CurrentLot||intent.Owner==Guid.Empty||intent.Epoch<=0
            ||intent.SelectionGeneration<=0||intent.DispatchOrdinal<=0||intent.KindRaw>1)
            throw Rejected("出价身份或拍品已变更，请刷新竞拍信息。");
        var member=auction.Members.SingleOrDefault(member=>member.Account==intent.Account&&member.Uid==intent.Uid&&member.Eligible)
            ??throw Rejected("该角色没有本次竞拍资格。");
        // The native command has no lot ID. A previously seen body never acquires
        // a new lot meaning, including after reconnect or sequence-number reuse.
        var same=auction.Intents.FirstOrDefault(old=>old.Intent.Account==intent.Account&&old.Intent.Uid==intent.Uid
            &&old.Intent.KindRaw==intent.KindRaw&&old.Intent.Price==intent.Price);
        if(same is not null)
        {
            if(same.Intent.LotIndex!=auction.CurrentLot)throw Rejected("相同出价已用于上一拍品，请输入新的金额。");
            if(auction.Phase!=LocalRaidBiddingPhase.Active)throw Rejected("该拍品出价已经结束。");
            return new(auction,auction,[],Receipt:same,Replay:true);
        }
        if(auction.Intents.Any(old=>old.Intent.Owner==intent.Owner&&old.Intent.Epoch==intent.Epoch
            &&old.Intent.Uid==intent.Uid&&old.Intent.Sequence==intent.Sequence))
            throw Rejected("重复序号不能改变原出价。");
        if(auction.Phase!=LocalRaidBiddingPhase.Active||auction.Current.Settled||intent.Revision!=auction.Revision
            ||at>=auction.DueAt||at<auction.CreatedAt||auction.LastBid is {} last&&at<last.AcceptedAt)
            throw Rejected("拍品价格或出价时间已变更，请重新出价。");
        if(auction.Intents.Length>=MaximumIntents)throw Rejected("本次竞拍已达到有界出价数量，请等待结算。");
        uint minimum=MinimumBid(auction.Configuration,auction.Current.Prize.StartPrice,auction.Current.HighestPrice);
        if(intent.Price<minimum||intent.Price>MaximumBid||intent.KindRaw==0&&intent.Price!=minimum)
            throw Rejected("出价不符合该拍品的当前最低价格。");
        long debit=intent.Price-(auction.Current.HighestUid==intent.Uid?auction.Current.HighestPrice:0);
        if(debit<=0||gold<debit)throw Rejected("持有金币不足。");
        var receipt=new LocalRaidBiddingBidReceipt(intent,member.Name,debit,at);
        var credits=ImmutableArray<LocalRaidBiddingCredit>.Empty;
        if(auction.Current.HighestUid is {} previous&&previous!=intent.Uid)
        {
            var prior=auction.Members.Single(member=>member.Uid==previous);
            credits=[Credit(auction,auction.Revision+1,prior,LocalRaidBiddingCreditKind.Refund,
                new([],new(Gold:auction.Current.HighestPrice),[]))];
        }
        var lot=auction.Current with {HighestUid=intent.Uid,HighestPrice=intent.Price};
        var next=auction with {Lots=auction.Lots.SetItem(auction.CurrentLot,lot),Revision=checked(auction.Revision+1),
            DueAt=at.AddSeconds(auction.Configuration.BidSeconds),Intents=auction.Intents.Add(receipt),LastBid=receipt};
        Validate(next);return new(auction,next,credits,debit,receipt);
    }
    public static LocalRaidBiddingTransition Advance(LocalRaidBiddingAuction auction,DateTimeOffset at)
    {
        Validate(auction);
        if(auction.Phase==LocalRaidBiddingPhase.Complete||at<auction.DueAt)return new(auction,auction,[]);
        var credits=ImmutableArray<LocalRaidBiddingCredit>.Empty;LocalRaidBiddingAuction next;
        long revision=checked(auction.Revision+1);
        if(auction.Phase==LocalRaidBiddingPhase.Waiting)
            next=auction with {Revision=revision,Phase=LocalRaidBiddingPhase.Active,DueAt=auction.DueAt.AddSeconds(auction.Configuration.BidSeconds)};
        else if(auction.Phase==LocalRaidBiddingPhase.Break)
            next=auction.CurrentLot+1==auction.Lots.Length?auction with {Revision=revision,Phase=LocalRaidBiddingPhase.Complete}
                :auction with {Revision=revision,CurrentLot=auction.CurrentLot+1,Phase=LocalRaidBiddingPhase.Active,
                    DueAt=auction.DueAt.AddSeconds(auction.Configuration.BidSeconds),LastBid=null};
        else
        {
            if(auction.Current.HighestUid is {} winner)
            {
                var member=auction.Members.Single(member=>member.Uid==winner&&member.Eligible);
                var recipients=auction.Members.Where(member=>member.Eligible
                    &&(auction.DividendPolicy==LocalRaidBiddingDividendPolicy.IncludeBuyer||member.Uid!=winner)).ToArray();
                if(recipients.Length==0)throw new InvalidDataException("No-tax auction has no qualified dividend recipient");
                var builder=ImmutableArray.CreateBuilder<LocalRaidBiddingCredit>();
                builder.Add(Credit(auction,revision,member,LocalRaidBiddingCreditKind.Prize,auction.Current.Reward));
                long share=auction.Current.HighestPrice/recipients.Length,remainder=auction.Current.HighestPrice%recipients.Length;
                foreach(var recipient in recipients)
                {
                    long amount=share+(remainder-->0?1:0);
                    if(amount>0)builder.Add(Credit(auction,revision,recipient,LocalRaidBiddingCreditKind.Dividend,new([],new(Gold:amount),[])));
                }
                credits=builder.ToImmutable();
            }
            next=auction with {Revision=revision,Lots=auction.Lots.SetItem(auction.CurrentLot,auction.Current with {Settled=true}),
                Phase=LocalRaidBiddingPhase.Break,DueAt=auction.DueAt.AddSeconds(auction.Configuration.BreakSeconds)};
        }
        Validate(next);return new(auction,next,credits);
    }
    public static void Validate(LocalRaidBiddingAuction auction)
    {
        if(auction.RaidId==Guid.Empty||auction.RaidType is not (0 or 1 or 2 or 3 or 6 or 7)||auction.SourceIdentity.Length!=64
            ||string.IsNullOrWhiteSpace(auction.CompletionManifest)||auction.Revision<0||!Enum.IsDefined(auction.Phase)||!Enum.IsDefined(auction.DividendPolicy)
            ||auction.Lots.IsDefaultOrEmpty||auction.Lots.Length>auction.Configuration.MaximumLots||auction.Lots.Length>5
            ||auction.CurrentLot<0||auction.CurrentLot>=auction.Lots.Length||auction.Members.IsDefaultOrEmpty||auction.Members.Length>64
            ||auction.Members.Any(member=>member.Uid==0||string.IsNullOrWhiteSpace(member.Account)||string.IsNullOrWhiteSpace(member.Name))
            ||auction.Members.Select(member=>member.Uid).Distinct().Count()!=auction.Members.Length
            ||auction.Members.Select(member=>member.Account).Distinct(StringComparer.Ordinal).Count()!=auction.Members.Length
            ||auction.Members.Count(member=>member.Eligible)<2
            ||auction.Intents.IsDefault||auction.Intents.Length>MaximumIntents
            ||auction.Phase==LocalRaidBiddingPhase.Waiting&&(auction.CurrentLot!=0||auction.Intents.Length!=0)
            ||auction.Phase==LocalRaidBiddingPhase.Active&&auction.Current.Settled
            ||auction.Phase is LocalRaidBiddingPhase.Break or LocalRaidBiddingPhase.Complete&&!auction.Current.Settled)
            throw new InvalidDataException("Invalid frozen auction identity, eligibility or bounds");
        for(int i=0;i<auction.Lots.Length;i++)
        {
            var lot=auction.Lots[i];
            if(lot.Index!=i||lot.Prize.TemplateId!=lot.Prize.Template.TemplateId||lot.Prize.Count==0||lot.Prize.StartPrice==0
                ||!LocalItemRules.ValidTemplate(lot.Prize.Template)||lot.HighestPrice>MaximumBid
                ||lot.Prize.ResourceHash!=lot.Prize.Template.ResourceHash||lot.Reward.Wallet!=new LocalWalletChange()
                ||lot.Reward.Grants.IsDefaultOrEmpty||lot.Reward.Grants.Any(grant=>LocalRaidRewardRules.Freeze(grant.Template)!=LocalRaidRewardRules.Freeze(lot.Prize.Template)
                    ||grant.Count==0||grant.PreserveIdentity!=Guid.Empty)
                ||lot.Reward.Grants.Sum(grant=>(long)grant.Count)!=lot.Prize.Count
                ||lot.HighestUid is null&&lot.HighestPrice!=0||lot.HighestUid is {} uid
                    &&(!auction.Members.Any(member=>member.Uid==uid&&member.Eligible)||lot.HighestPrice<lot.Prize.StartPrice)
                ||i<auction.CurrentLot&&!lot.Settled||i>auction.CurrentLot&&(lot.Settled||lot.HighestPrice!=0))
                throw new InvalidDataException("Auction lot differs from its complete frozen source or escrow");
            var bids=auction.Intents.Where(receipt=>receipt.Intent.LotIndex==i).ToArray();ushort? previous=null;uint price=0;
            foreach(var receipt in bids)
            {
                var intent=receipt.Intent;
                if(intent.RaidId!=auction.RaidId||intent.Revision<=0||intent.Revision>=auction.Revision||intent.Owner==Guid.Empty
                    ||intent.Epoch<=0||intent.SelectionGeneration<=0||intent.DispatchOrdinal<=0||intent.KindRaw>1
                    ||intent.Price<MinimumBid(auction.Configuration,lot.Prize.StartPrice,price)||intent.Price>MaximumBid
                    ||intent.KindRaw==0&&intent.Price!=MinimumBid(auction.Configuration,lot.Prize.StartPrice,price)
                    ||!auction.Members.Any(member=>member.Account==intent.Account&&member.Uid==intent.Uid&&member.Eligible&&member.Name==receipt.Name)
                    ||receipt.Debit!=intent.Price-(previous==intent.Uid?price:0)||receipt.AcceptedAt<auction.CreatedAt)
                    throw new InvalidDataException("Auction history changes its original admitted bid or exact escrow debit");
                previous=intent.Uid;price=intent.Price;
            }
            if(previous!=lot.HighestUid||price!=lot.HighestPrice)throw new InvalidDataException("Auction highest bid differs from its original intention history");
        }
    }
    private static LocalRaidBiddingCredit Credit(LocalRaidBiddingAuction auction,long revision,LocalRaidBiddingMember member,
        LocalRaidBiddingCreditKind kind,LocalRaidFrozenReward reward)
    {
        string key=$"raid-bidding:v1:{auction.RaidId:N}:{auction.CurrentLot}:{revision}:{(int)kind}:{member.Uid}";
        var credit=new LocalRaidBiddingCredit(key,auction.RaidId,auction.CurrentLot,member.Account,member.Uid,kind,reward,"");
        return credit with {Manifest=LocalRaidRewardRules.Freeze(credit)};
    }
    public static string Hash<T>(T value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(LocalRaidRewardRules.Freeze(value))));
}
