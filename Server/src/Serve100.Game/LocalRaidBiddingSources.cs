using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalRaidBiddingConfiguration(int MaximumLots,int StartDelaySeconds,int BreakSeconds,int BidSeconds,
    int MailPreviewDays,uint MinimumStartPrice,decimal RaiseFactor,uint MinimumRaise);
public sealed record LocalRaidBiddingCountWeight(int Count,ulong Weight);
public sealed record LocalRaidBiddingPrize(uint TemplateId,uint Count,uint StartPrice,LocalItemTemplate Template,string ResourceHash);
public sealed record LocalRaidBiddingPrizeWeight(ulong Weight,LocalRaidBiddingPrize Prize);
public sealed record LocalRaidBiddingRoot(uint TemplateId,ulong Weight,ImmutableArray<LocalRaidBiddingPrizeWeight> Prizes);
public sealed record LocalRaidBiddingSource(byte RaidType,byte StageIndex,string Identity,string RuleIdentity,
    LocalRaidBiddingConfiguration Configuration,ImmutableDictionary<int,ImmutableArray<LocalRaidBiddingCountWeight>> CountWeights,
    ImmutableDictionary<int,ImmutableArray<LocalRaidBiddingRoot>> Roots);
public interface ILocalRaidBiddingSourceCatalog
{
    LocalRaidBiddingSource? Get(byte raidType,byte stageIndex);
    LocalRaidBiddingSource? Get(byte raidType,LocalRaidMode mode,byte stageIndex)
        =>mode==LocalRaidMode.Normal?Get(raidType,stageIndex):null;
}

public static partial class LocalRaidBiddingRules
{
    public const string SourceHardCountBiddingV1="SourceHardCountBiddingV1:source-hard-count:final-qualified-members:intact-lots";
    public static ImmutableArray<LocalRaidBiddingPrize> Draw(LocalRaidBiddingSource source,int hardCount,Func<ulong,ulong> random)
    {
        if(!source.Roots.TryGetValue(hardCount,out var roots))return [];
        if(!source.CountWeights.TryGetValue(hardCount,out var counts))
            throw new InvalidDataException("Auction source selector has no matching HARD count group");
        int count=Pick(counts,row=>row.Weight,random).Count;
        if(count<=0||count>source.Configuration.MaximumLots)throw new InvalidDataException("Auction lot count exceeds its frozen source");
        var result=ImmutableArray.CreateBuilder<LocalRaidBiddingPrize>(count);
        for(int i=0;i<count;i++)
        {
            var root=Pick(roots,row=>row.Weight,random);
            result.Add(Pick(root.Prizes,row=>row.Weight,random).Prize);
        }
        return result.ToImmutable();
    }
    public static uint MinimumBid(LocalRaidBiddingConfiguration configuration,uint initial,uint current)
    {
        if(current==0)return Math.Max(configuration.MinimumStartPrice,initial);
        if(configuration.RaiseFactor<=1||configuration.MinimumRaise==0)throw new InvalidDataException("Invalid auction increment source");
        decimal minimum=Math.Max(decimal.Ceiling(current*configuration.RaiseFactor),(decimal)current+configuration.MinimumRaise);
        if(minimum>uint.MaxValue)throw new InvalidDataException("Auction minimum exceeds the native wallet range");
        return (uint)minimum;
    }
    private static T Pick<T>(ImmutableArray<T> rows,Func<T,ulong> weight,Func<ulong,ulong> random)
    {
        if(rows.IsDefaultOrEmpty)throw new InvalidDataException("Empty auction source pool");
        ulong total=0;foreach(var row in rows)total=checked(total+weight(row));
        if(total==0)throw new InvalidDataException("Auction source pool has no positive weight");
        ulong value=random(total);if(value>=total)throw new InvalidDataException("Auction entropy exceeded its frozen bound");
        foreach(var row in rows){ulong w=weight(row);if(value<w)return row;value-=w;}
        throw new InvalidDataException("Auction draw exceeded its frozen source pool");
    }
}
