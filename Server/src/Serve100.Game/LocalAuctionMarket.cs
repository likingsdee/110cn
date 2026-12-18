using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalAuctionSale(long ListingId,long ListingRevision,ushort BuyerCharacter,uint ItemId,byte Subtype,
    uint Quantity,long UnitPrice,long Fee,long OccurredAt,LocalItemAttributes Attributes)
{
    public long Gross=>checked(UnitPrice*Quantity);
}
public sealed record LocalAuctionDailyPrice(uint ItemId,byte Subtype,byte Reinforcement,byte Forge,byte AmplificationType,
    long Day,long Quantity,long Gross);
public sealed record LocalAuctionMarketState(ImmutableArray<LocalAuctionSale> Sales,ImmutableArray<LocalAuctionDailyPrice> Daily)
{
    public static LocalAuctionMarketState Empty {get;}=new([],[]);
}
public interface ILocalAuctionMarketStore
{
    Task<LocalAuctionMarketSnapshot> ReadAuctionMarketAsync(uint itemId,byte subtype,CancellationToken token);
}
public sealed record LocalAuctionMarketSnapshot(ImmutableArray<LocalAuctionSale> Sales,ImmutableArray<LocalAuctionDailyPrice> Daily);
public sealed record LocalAuctionBook(ImmutableArray<LocalAuctionListingView> Listings,ImmutableArray<LocalAuctionSale> Sales);

public readonly record struct LocalAuctionPriceKey(uint ItemId,byte Subtype,byte Reinforcement,byte AmplificationType,byte Forge)
{
    public static LocalAuctionPriceKey From(LocalAuctionListing listing)
        =>ForAttributes(listing.ItemId,listing.Subtype,listing.Item?.Attributes);
    public static LocalAuctionPriceKey From(LocalAuctionSale sale)
        =>ForAttributes(sale.ItemId,sale.Subtype,sale.Attributes);
    private static LocalAuctionPriceKey ForAttributes(uint itemId,byte subtype,LocalItemAttributes? attributes)
        =>subtype==1?new(itemId,subtype,0,0,0):new(itemId,subtype,(byte)(attributes!.Reinforcement&31),
            attributes.VisibleAmplificationType,attributes.Forge);
}

public static class LocalAuctionMarketRules
{
    public const int SamplesPerPriceGroup=20;
    public static long Day(long unixSeconds)=>checked((unixSeconds+8*3600)/86400);
    public static void Validate(LocalAuctionMarketState state,ushort? seller=null)
    {
        if(state is null||state.Sales.IsDefault||state.Daily.IsDefault||state.Sales.Any(s=>s is null)||state.Daily.Any(d=>d is null)
            ||state.Sales.Select(s=>(s.ListingId,s.ListingRevision)).Distinct().Count()!=state.Sales.Length
            ||state.Daily.Select(d=>(d.ItemId,d.Subtype,d.Reinforcement,d.Forge,d.AmplificationType,d.Day)).Distinct().Count()!=state.Daily.Length)
            throw new InvalidDataException("Auction market history is absent or repeats an identity");
        foreach(var sale in state.Sales)
        {
            ValidateSale(sale);
            if(seller is {} id&&LocalAuctionRules.SellerCharacter(sale.ListingId)!=id)
                throw new InvalidDataException("Auction history belongs to a different seller");
        }
        if(state.Sales.GroupBy(Key).Any(g=>g.Count()>SamplesPerPriceGroup)
            ||state.Daily.Any(d=>d.ItemId is 0 or >int.MaxValue||d.Subtype>1||d.Reinforcement>31||d.Forge>31||d.Day<0||d.Quantity<=0||d.Gross<=0))
            throw new InvalidDataException("Auction price groups or daily aggregates are invalid");
    }
    public static int Average(IEnumerable<LocalAuctionSale> sales,uint itemId,byte subtype,long now,
        byte? reinforcement=null,byte? forge=null,byte? amplificationType=null)
    {
        if(itemId is 0 or >int.MaxValue||subtype>1||now<=0)throw new InvalidDataException("Auction price query is invalid");
        return RecentAverage(sales.Where(s=>s.ItemId==itemId&&s.Subtype==subtype
            &&(reinforcement is null||(s.Attributes.Reinforcement&31)==reinforcement)
            &&(forge is null||s.Attributes.Forge==forge)
            &&(amplificationType is null||s.Attributes.VisibleAmplificationType==amplificationType)),now);
    }
    public static int RecentAverage(IEnumerable<LocalAuctionSale> matchingSales,long now)
    {
        var recent=Newest(matchingSales.Where(s=>s.OccurredAt<=now)).Take(SamplesPerPriceGroup).ToArray();
        if(recent.Length==0)return -1;
        long gross=0,quantity=0;
        foreach(var sample in recent){ValidateSale(sample);gross=checked(gross+sample.Gross);quantity=checked(quantity+sample.Quantity);}
        return checked((int)(gross/quantity));
    }
    public static int? LowestAsk(IEnumerable<LocalAuctionListingView> listings,LocalAuctionPriceKey key,long now)
        =>listings.Select(v=>v.Listing).Where(l=>l.Status==LocalAuctionStatus.Active&&l.CreatedAt<=now&&l.ExpiresAt>now
            &&LocalAuctionPriceKey.From(l)==key&&(l.Subtype==0||l.Quantity==1)).Min(l=>(int?)checked((int)l.UnitPrice));
    public static LocalAuctionMarketState Append(LocalAuctionMarketState before,LocalAuctionSale sale)
    {
        Validate(before);ValidateSale(sale);
        var prior=before.Sales.SingleOrDefault(s=>s.ListingId==sale.ListingId&&s.ListingRevision==sale.ListingRevision);
        if(prior is not null)
        {
            if(JsonSerializer.Serialize(prior)!=JsonSerializer.Serialize(sale))throw new InvalidDataException("Auction sale identity changed payload");
            return before;
        }
        // Keeping twenty samples in every attribute group also retains the exact
        // twenty newest samples for any union of these groups.
        var samples=before.Sales.Add(sale).GroupBy(Key).SelectMany(g=>Newest(g).Take(SamplesPerPriceGroup))
            .OrderBy(s=>s.ListingId).ThenBy(s=>s.ListingRevision).ToImmutableArray();
        long day=Day(sale.OccurredAt);var key=Key(sale);
        var daily=before.Daily.Where(d=>d.Day>=day-6).ToList();
        int existing=daily.FindIndex(d=>d.Day==day&&(d.ItemId,d.Subtype,d.Reinforcement,d.Forge,d.AmplificationType)==key);
        if(existing>=0)daily[existing]=daily[existing] with {Quantity=checked(daily[existing].Quantity+sale.Quantity),Gross=checked(daily[existing].Gross+sale.Gross)};
        else daily.Add(new(sale.ItemId,sale.Subtype,(byte)(sale.Attributes.Reinforcement&31),sale.Attributes.Forge,sale.Attributes.VisibleAmplificationType,day,sale.Quantity,sale.Gross));
        var result=new LocalAuctionMarketState(samples,daily.OrderBy(d=>d.Day).ThenBy(d=>d.ItemId).ThenBy(d=>d.Subtype)
            .ThenBy(d=>d.Reinforcement).ThenBy(d=>d.Forge).ThenBy(d=>d.AmplificationType).ToImmutableArray());
        Validate(result);return result;
    }
    private static IOrderedEnumerable<LocalAuctionSale> Newest(IEnumerable<LocalAuctionSale> samples)
        =>samples.OrderByDescending(s=>s.OccurredAt).ThenByDescending(s=>s.ListingId).ThenByDescending(s=>s.ListingRevision);
    private static (uint,byte,byte,byte,byte) Key(LocalAuctionSale sale)
        =>(sale.ItemId,sale.Subtype,(byte)(sale.Attributes.Reinforcement&31),sale.Attributes.Forge,sale.Attributes.VisibleAmplificationType);
    private static void ValidateSale(LocalAuctionSale sale)
    {
        if(sale is null||sale.ListingId<=0||sale.ListingId>>48!=0||LocalAuctionRules.SellerCharacter(sale.ListingId)==0
            ||(uint)sale.ListingId==0||sale.ListingRevision<0||sale.BuyerCharacter==0||sale.BuyerCharacter==LocalAuctionRules.SellerCharacter(sale.ListingId)
            ||sale.ItemId is 0 or >int.MaxValue||sale.Subtype>1||sale.Quantity is 0 or >int.MaxValue||sale.UnitPrice<=0
            ||sale.UnitPrice>int.MaxValue/sale.Quantity||sale.Fee<0||sale.Fee>sale.Gross||sale.OccurredAt is <=0 or >uint.MaxValue
            ||sale.Attributes is null||sale.Attributes.Forge>31)
            throw new InvalidDataException("Auction committed sale is invalid");
    }
}
