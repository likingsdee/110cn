using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

public sealed record LocalRaidBiddingCreation(LocalRaidSharedRuntime Runtime,LocalRaidRewardCompletion Completion,
    LocalRaidBiddingDividendPolicy DividendPolicy);
public interface IPreparedLocalRaidBiddingWrite:IDisposable
{
    LocalRaidBiddingAuction Auction {get;}
    bool Replay {get;}
    void Commit();
}
public interface IPreparedLocalRaidBiddingBidWrite:IPreparedLocalAssetsWrite
{
    LocalRaidBiddingTransition Transition {get;}
}
public interface ILocalRaidBiddingStore
{
    ValueTask<IPreparedLocalRaidBiddingWrite> PrepareRaidBiddingCreationAsync(LocalRaidBiddingCreation creation,CancellationToken token);
    Task<LocalRaidBiddingAuction?> ReadRaidBiddingAsync(Guid raidId,CancellationToken token);
    Task<ImmutableArray<LocalRaidBiddingAuction>> ReadActiveRaidBiddingsPageAsync(Guid? afterRaidId,CancellationToken token);
    ValueTask<IPreparedLocalRaidBiddingBidWrite> PrepareRaidBiddingBidAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalRaidBiddingAuction expected,LocalRaidBiddingIntent intent,CancellationToken token);
    ValueTask<IPreparedLocalRaidBiddingWrite> PrepareRaidBiddingAdvanceAsync(LocalRaidBiddingAuction expected,CancellationToken token);
    Task<bool> HasPendingRaidBiddingCreditAsync(LocalAccountSnapshot account,CancellationToken token);
    Task<ImmutableArray<LocalRaidBiddingCredit>> ReadRaidBiddingCreditsPageAsync(LocalAccountSnapshot expected,string? afterKey,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareRaidBiddingCreditClaimAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalRaidBiddingCredit credit,CancellationToken token);
}
public sealed class LocalRaidBiddingCapacityException(string message,Exception cause):Exception(message,cause);

public static partial class LocalRaidBiddingRules
{
    public static LocalRaidBiddingAuction? Create(LocalRaidBiddingCreation request,ILocalRaidBiddingSourceCatalog catalog)
    {
        var runtime=request.Runtime;var completion=request.Completion;LocalRaidRewardRules.Validate(completion);
        var mode=runtime.Reservation.Program.Mode;
        if(mode!=runtime.Reservation.Raid.Mode||mode!=completion.Mode
            ||mode is not (LocalRaidMode.Normal or LocalRaidMode.Hard)
            ||mode==LocalRaidMode.Hard&&completion.RaidType!=6)return null;
        if(runtime.Admission is null||completion.RaidId!=runtime.RaidId||completion.RaidType!=runtime.Reservation.Program.RaidType
            ||completion.RuntimeGeneration!=runtime.Generation||completion.StageIndex!=runtime.Reservation.Program.Stages.Max(stage=>stage.WireIndex)
            ||completion.AdmissionManifest!=runtime.Admission.ManifestSha256
            ||!runtime.CompletedPhases.TryGetValue(completion.StageIndex,out var captured)||!captured.Stage.Cleared
            ||completion.PhaseGeneration!=captured.Stage.Scope.PhaseGeneration||completion.RuntimeVersion!=captured.RuntimeVersion
            ||completion.EntropyHex!=captured.EntropyHex.ToUpperInvariant()||completion.CompletedAt!=captured.CompletedAt)
            throw new InvalidDataException("Auction requires the exact admitted final source-cleared permanent completion");
        var source=catalog.Get(completion.RaidType,mode,completion.StageIndex);if(source is null)return null;
        if(source.RuleIdentity!=runtime.Reservation.Program.Source.RuleEntrySha256)
            throw new InvalidDataException("Auction catalog differs from the actual admitted stage source");
        var members=runtime.Reservation.Raid.Members.Select(member=>
        {
            var result=completion.Members.Single(result=>result.Member.Account==member.Identity.Account&&result.Member.Uid==member.Identity.Uid);
            // Qualification remains the exact final phase minimum/count scope;
            // daily reward suppression does not change actual participation.
            return new LocalRaidBiddingMember(member.Identity.Account,member.Identity.Uid,member.Name,result.Eligible);
        }).ToImmutableArray();
        if(members.Length!=completion.Members.Length)throw new InvalidDataException("Auction roster differs from all-member completion");
        if(members.Count(member=>member.Eligible)<2)return null;
        int hard=source.RaidType==7?captured.Stage.Symbols.GetValueOrDefault(201):0;
        var random=new BiddingRandom(captured.EntropyHex);
        var drawn=Draw(source,hard,random.Next);if(drawn.IsEmpty)return null;
        var lots=drawn.Select((prize,index)=>
        {
            var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
            uint instances=prize.Template.Kind==LocalItemKind.Stackable?1:prize.Count;
            for(uint n=0;n<instances;n++)grants.Add(LocalGiftBoxRules.Grant(prize.Template,
                prize.Template.Kind==LocalItemKind.Stackable?prize.Count:1,captured.CompletedAt,
                prize.Template.Kind==LocalItemKind.Stackable?0:checked((uint)random.Next(999999998)+1)));
            return new LocalRaidBiddingLot(checked((byte)index),prize,new(grants.ToImmutable(),new(),[]));
        }).ToImmutableArray();
        var auction=new LocalRaidBiddingAuction(runtime.RaidId,source.RaidType,source.StageIndex,source.Identity,completion.Manifest,
            source.Configuration,request.DividendPolicy,members,lots,0,0,LocalRaidBiddingPhase.Waiting,
            captured.CompletedAt.AddSeconds(source.Configuration.StartDelaySeconds),captured.CompletedAt,[],null);
        Validate(auction);return auction;
    }
    public static LocalAssetsSnapshot Debit(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalRaidBiddingTransition transition)
    {
        if(!before.Current(account)||transition.Receipt is not {} receipt||receipt.Intent.Account!=account.Account||receipt.Intent.Uid!=account.Selected?.Id||transition.Debit<0)
            throw new LocalEntryLeaseException();
        // The current actor is fenced independently by the writer. A replay
        // retains the original owner's receipt after the same UID reconnects.
        if(transition.Replay)return before;
        if(receipt.Intent.Owner!=account.OwnerGuid||receipt.Intent.Epoch!=account.Epoch)throw new LocalEntryLeaseException();
        string key=$"raid-bid:v1:{transition.After.RaidId:N}:{transition.After.Revision}";
        return LocalAssetMutations.PlanChange(account,before,[],[],new(Gold:-transition.Debit),
            new(key,Hash(receipt),"escrowed"));
    }
    public static LocalAssetsSnapshot Claim(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalRaidBiddingCredit credit)
    {
        ValidateCredit(credit);
        if(account.Account!=credit.Account||account.Selected?.Id!=credit.Uid)throw new LocalEntryLeaseException();
        if(credit.Claimed&&!before.Receipts.ContainsKey(credit.Key))throw new InvalidDataException("Claimed auction entitlement lacks its permanent asset receipt");
        try{return LocalAssetMutations.PlanChange(account,before,[],credit.Reward.Grants,credit.Reward.Wallet,
            new(credit.Key,Hash(credit with {Claimed=false}),"claimed"));}
        catch(InvalidDataException error)when(error.Message==LocalAssetMutations.DestinationFullReason
            ||error.Message=="Wallet funds are insufficient or overflow"
            ||error.Data[nameof(LocalAssetLimitKind)] is LocalAssetLimitKind)
        {throw new LocalRaidBiddingCapacityException(error.Message,error);}
    }
    public static void ValidateCredit(LocalRaidBiddingCredit credit)
    {
        if(credit.RaidId==Guid.Empty||credit.Uid==0||credit.LotIndex is <0 or >4||credit.Key.Length>128||string.IsNullOrWhiteSpace(credit.Account)
            ||!Enum.IsDefined(credit.Kind)||credit.Manifest!=LocalRaidRewardRules.Freeze(credit with {Manifest="",Claimed=false})
            ||credit.Reward.Wallet is not {Coin:0,Cera:0,Gold:>=0}
            ||credit.Kind==LocalRaidBiddingCreditKind.Prize&&(credit.Reward.Grants.IsEmpty||credit.Reward.Wallet.Gold!=0)
            ||credit.Kind!=LocalRaidBiddingCreditKind.Prize&&(!credit.Reward.Grants.IsEmpty||credit.Reward.Wallet.Gold==0))
            throw new InvalidDataException("Invalid permanent auction entitlement manifest");
    }
    private sealed class BiddingRandom
    {
        private readonly byte[] _seed;private ulong _ordinal;
        public BiddingRandom(string entropy)=>_seed=SHA256.HashData(Encoding.UTF8.GetBytes("raid-bidding/v1\0").Concat(Convert.FromHexString(entropy)).ToArray());
        public ulong Next(ulong maximum)
        {
            if(maximum==0)throw new InvalidDataException("Auction random bound is zero");
            ulong threshold=unchecked(0UL-maximum)%maximum;
            Span<byte> input=stackalloc byte[40];_seed.CopyTo(input);
            while(true)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(input[32..],_ordinal++);
                ulong value=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input));if(value>=threshold)return value%maximum;
            }
        }
    }
}
