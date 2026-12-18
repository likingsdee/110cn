using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAuctionQuery(byte Subtype,int Offset,ushort Category=0,byte Rarity=8,byte MinimumLevel=0,
    byte MaximumLevel=0,byte MinimumUpgrade=0,byte MaximumUpgrade=31,byte MinimumForge=0,byte MaximumForge=31)
{
    public ImmutableArray<uint> ItemIds {get;init;}=[];
    public ImmutableArray<ushort> OptionKeys {get;init;}=[];
    public bool Client110 {get;init;}
    public int MinimumPrice {get;init;}
    public int MaximumPrice {get;init;}=int.MaxValue;
}
public sealed record LocalAuctionSearchItem(byte Rarity,byte Level,ushort Category);
public interface ILocalAuctionCatalog : ILocalAuctionPolicy
{
    void Prepare(IEnumerable<uint> templates);
    LocalAuctionSearchItem? ItemInfo(uint templateId);
    IEnumerable<KeyValuePair<uint,LocalAuctionSearchItem>> SearchItems();
    ImmutableHashSet<byte>? OptionIds(ushort key)=>null;
}
public sealed record LocalAuctionSearchResult(int Total,ImmutableArray<LocalAuctionListingView> Listings);
public sealed record LocalAuctionSearchPlan(LocalAuctionQuery Query,ImmutableArray<uint> TemplateIds,
    ImmutableArray<ImmutableArray<byte>> OptionIds,bool AllTemplates);
public sealed record LocalAuctionSearchPage(int Total,ImmutableArray<LocalAuctionListingView> Listings,ImmutableArray<LocalAuctionSale> Sales);
public static class LocalAuctionQueryRules
{
    public const int PageSize=60;
    public static LocalAuctionSearchPlan Prepare(LocalAuctionQuery query,ILocalAuctionCatalog catalog)
    {
        var selectors=Selectors(query,catalog.OptionIds);
        var keys=query.ItemIds.ToHashSet();
        if(query.Subtype==1)return new(query,keys.Order().ToImmutableArray(),[],keys.Count==0);
        var candidates=keys.Count>0?keys.Where(id=>catalog.ItemInfo(id) is {} info&&MatchesMetadata(query,info))
            :catalog.SearchItems().Where(pair=>MatchesMetadata(query,pair.Value)).Select(pair=>pair.Key);
        var templates=candidates.Distinct().Order().ToImmutableArray();
        return new(query,templates,selectors.Select(s=>s.Order().ToImmutableArray()).ToImmutableArray(),false);
    }
    private static bool MatchesMetadata(LocalAuctionQuery query,LocalAuctionSearchItem info)
        =>(query.Client110?LocalAuctionCategories.Matches110(query.Category,info.Category):LocalAuctionCategories.Matches(query.Category,info.Category))
            &&(query.Rarity==8||query.Rarity==info.Rarity)
            &&info.Level>=query.MinimumLevel&&(query.MaximumLevel==0||info.Level<=query.MaximumLevel);
    private static ImmutableHashSet<byte>[] Selectors(LocalAuctionQuery query,Func<ushort,ImmutableHashSet<byte>?>? optionIds)
    {
        if(query.Subtype>1||query.Offset<0||query.MinimumUpgrade>query.MaximumUpgrade||query.MinimumForge>query.MaximumForge
            ||query.MaximumLevel!=0&&query.MinimumLevel>query.MaximumLevel||query.ItemIds.IsDefault||query.ItemIds.Any(id=>id==0)
            ||query.OptionKeys.IsDefault||query.OptionKeys.Length>3||query.Subtype==1&&!query.OptionKeys.IsEmpty)
            throw new InvalidDataException("Auction search range is invalid");
        return query.OptionKeys.Where(k=>k is not (0 or 30000)).Select(key=>optionIds?.Invoke(key)
            ??throw new InvalidDataException("Auction search option category is absent from the current resource")).ToArray();
    }
    public static LocalAuctionSearchResult Search(IEnumerable<LocalAuctionListingView> listings,LocalAuctionQuery query,
        Func<uint,LocalAuctionSearchItem?> metadata,long now,Func<ushort,ImmutableHashSet<byte>?>? optionIds=null)
    {
        var selectors=Selectors(query,optionIds);
        var keys=query.ItemIds.ToHashSet();
        bool Match(LocalAuctionListingView view)
        {
            var listing=view.Listing;
            if(listing.Status!=LocalAuctionStatus.Active||listing.Subtype!=query.Subtype||listing.ExpiresAt<=now
                ||keys.Count>0&&!keys.Contains(listing.ItemId))return false;
            if(query.Subtype==1)return true;
            if(listing.UnitPrice<query.MinimumPrice||listing.UnitPrice>query.MaximumPrice)return false;
            if(listing.Item is not {} item)return false;
            if(selectors.Length>0)
            {
                var actual=LocalAuctionItemRules.MagicOptionIds(item);
                if(selectors.Any(selector=>!selector.Overlaps(actual)))return false;
            }
            int upgrade=item.Attributes.Reinforcement&31;
            if(upgrade<query.MinimumUpgrade||upgrade>query.MaximumUpgrade
                ||item.Attributes.Forge<query.MinimumForge||item.Attributes.Forge>query.MaximumForge)return false;
            var info=metadata(listing.ItemId);
            if(info is null)return false;
            return MatchesMetadata(query,info);
        }
        var selected=listings.Where(Match).OrderBy(v=>v.Listing.UnitPrice).ThenBy(v=>v.Listing.Id).ToArray();
        return new(selected.Length,selected.Skip(query.Offset).Take(PageSize).ToImmutableArray());
    }
}
