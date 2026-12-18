using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalAuctionQueryTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Auction search isolates currency expiry category and authoritative remaining unit prices",()=>Run(Search));
        yield return("Auction lowest asking unit price uses live matching attributes and the exact gold denomination",()=>Run(LowestAsks));
        yield return("Auction100 native category parents include descendants and reject obsolete90 branches",()=>Run(Categories));
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}
    private static void Search()
    {
        var item=LocalPlayerTradeTests.Item(10);
        LocalAuctionListingView Listing(long id,long price,byte subtype=0,long expiry=200,LocalAuctionStatus status=LocalAuctionStatus.Active)
            =>new("cloud:1",1,"seller",new(id,subtype,subtype==0?item:null,110,10,price,subtype==1?1000000:0,100,expiry,status));
        var rows=new[]{Listing(3,20),Listing(1,10),Listing(2,10),Listing(4,1,1),Listing(5,1,expiry:150),Listing(6,1,status:LocalAuctionStatus.Sold)};
        LocalAuctionSearchItem? Metadata(uint id)=>id==110?new(2,10,13006):null;
        var result=LocalAuctionQueryRules.Search(rows,new(0,1,13006,2,10,10),Metadata,150);
        Check.Equal(3,result.Total);Check.Equal(2,result.Listings.Length);
        Check.Equal(2L,result.Listings[0].Listing.Id);Check.Equal(3L,result.Listings[1].Listing.Id);
        Check.Equal(0,LocalAuctionQueryRules.Search(rows,new(0,0,13005),Metadata,150).Total);
        Check.Equal(1,LocalAuctionQueryRules.Search(rows,new(1,0),Metadata,150).Total);
        Check.Equal(0,LocalAuctionQueryRules.Search(rows,new(0,0){ItemIds=[111]},Metadata,150).Total);
        Check.Throws<InvalidDataException>(()=>LocalAuctionQueryRules.Search(rows,new(0,-1),Metadata,150));
        Check.Throws<InvalidDataException>(()=>LocalAuctionQueryRules.Search(rows,new(0,0,MinimumLevel:20,MaximumLevel:10),Metadata,150));
    }
    private static void LowestAsks()
    {
        var item=LocalPlayerTradeTests.Item(10);
        var listing=new LocalAuctionListing(1,0,item,110,10,90,0,100,200);
        var key=LocalAuctionPriceKey.From(listing);
        var gold=listing with {Subtype=1,Item=null,ItemId=2681725,GoldAmount=1_000_000,UnitPrice=50,Quantity=1};
        var different=item with {Attributes=item.Attributes with {Forge=(byte)(item.Attributes.Forge+1)}};
        var rows=new[]{listing,listing with {UnitPrice=70},listing with {UnitPrice=5,Status=LocalAuctionStatus.Cancelled},
            listing with {UnitPrice=3,ExpiresAt=150},listing with {UnitPrice=2,CreatedAt=151},listing with {UnitPrice=4,Item=different},
            gold,gold with {ItemId=2681726,UnitPrice=3},gold with {Quantity=2,UnitPrice=4}}.Select(l=>new LocalAuctionListingView("cloud:1",1,"Seller",l));
        Check.Equal(70,LocalAuctionMarketRules.LowestAsk(rows,key,150)!.Value);
        Check.Equal(50,LocalAuctionMarketRules.LowestAsk(rows,LocalAuctionPriceKey.From(gold),150)!.Value);
        Check.True(LocalAuctionMarketRules.LowestAsk(rows,key,201) is null);
    }
    private static void Categories()
    {
        var item=LocalPlayerTradeTests.Item(1);
        var row=new LocalAuctionListingView("cloud:1",1,"seller",new(1,0,item,110,1,100,0,100,200));
        int Count(ushort selected,ushort actual)=>LocalAuctionQueryRules.Search([row],new(0,0,selected),_=>new(2,10,actual),150).Total;
        Check.Equal(1,Count(10000,10102));Check.Equal(1,Count(10101,10106));Check.Equal(1,Count(10000,10805));
        Check.Equal(0,Count(10101,10202));Check.Equal(0,Count(10000,11002));
        Check.Equal(1,Count(50031,10102));Check.Equal(1,Count(50031,12513));Check.Equal(1,Count(50031,50028));
        Check.Equal(1,Count(12500,12501));Check.Equal(1,Count(12500,12513));
        Check.Equal(0,Count(12000,12501));Check.Equal(0,Count(12004,12005));
        Check.Equal(1,Count(50000,50028));Check.Equal(0,Count(50002,50028));
        Check.Equal(1,Count(36000,36100));Check.Equal(0,Count(50031,34000));
        Check.Equal(0,Count(40119,10102));Check.Equal(1,Count(10101,10101));
        Check.Equal(1,Count(0,65000));Check.Equal(0,Count(50031,65000));
    }
}
