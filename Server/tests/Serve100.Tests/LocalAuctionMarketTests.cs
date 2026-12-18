using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalAuctionMarketTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Auction market averages real partial fills with volume weights and twenty recent samples",()=>Run(Average));
        yield return("Auction market retains independent attribute windows and seven actual daily aggregates",()=>Run(Retention));
        yield return("Auction market operation identities reject changed payloads and count committed samples once",()=>Run(Identity));
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}
    private static LocalAuctionSale Sale(uint sequence,uint quantity,long unit,long occurred,byte upgrade=0)
        =>new(((long)1<<32)|sequence,0,2,110,0,quantity,unit,unit*quantity/20,occurred,new(0,0,Reinforcement:upgrade));
    private static void Average()
    {
        var rows=new[]{Sale(1,1,100,100),Sale(2,9,1000,101)};
        Check.Equal(910,LocalAuctionMarketRules.Average(rows,110,0,200));
        Check.Equal(-1,LocalAuctionMarketRules.Average(rows,111,0,200));
        Check.Equal(-1,LocalAuctionMarketRules.Average(rows,110,1,200));
        Check.Equal(100,LocalAuctionMarketRules.Average(rows,110,0,100));
        var recent=Enumerable.Range(1,25).Select(i=>Sale((uint)i,1,i,i));
        Check.Equal(15,LocalAuctionMarketRules.Average(recent,110,0,100));
        Check.Equal(20,LocalAuctionMarketRules.Average([Sale(1,1,10,100,0),Sale(2,1,20,100,10)],110,0,200,reinforcement:10));
        var hidden=Sale(3,1,50,102) with {Attributes=new(0,0,AmplificationType:0x81,AmplificationValue:10){InitialAmplification=true}};
        Check.Equal((byte)0x80,hidden.Attributes.VisibleAmplificationType);
        Check.Equal(50,LocalAuctionMarketRules.Average([hidden],110,0,200,amplificationType:0x80));
        var resealed=Sale(4,1,60,103) with {Attributes=new(0,0,Reinforcement:0x2A)};
        Check.Equal(60,LocalAuctionMarketRules.Average([resealed],110,0,200,reinforcement:10));
        Check.Equal((byte)10,LocalAuctionMarketRules.Append(LocalAuctionMarketState.Empty,resealed).Daily.Single().Reinforcement);
    }
    private static void Retention()
    {
        const long now=1780000000;var market=LocalAuctionMarketState.Empty;
        for(uint i=1;i<=25;i++)market=LocalAuctionMarketRules.Append(market,Sale(i,1,i,now+i));
        Check.Equal(20,market.Sales.Length);Check.Equal(25L,market.Daily.Single().Quantity);
        Check.Equal(325L,market.Daily.Single().Gross);
        market=LocalAuctionMarketRules.Append(market,Sale(26,2,100,now+26,10));
        Check.Equal(21,market.Sales.Length);Check.Equal(2,market.Daily.Length);
        Check.Equal(15,LocalAuctionMarketRules.Average(market.Sales,110,0,now+100,reinforcement:0));
        Check.Equal(100,LocalAuctionMarketRules.Average(market.Sales,110,0,now+100,reinforcement:10));
        market=LocalAuctionMarketRules.Append(market,Sale(27,1,30,now+8*86400));
        Check.Equal(1,market.Daily.Length);Check.Equal(30L,market.Daily.Single().Gross);
    }
    private static void Identity()
    {
        var first=Sale(1,2,100,100);var state=LocalAuctionMarketRules.Append(LocalAuctionMarketState.Empty,first);
        Check.Equal(1,LocalAuctionMarketRules.Append(state,first).Sales.Length);
        Check.Equal(2L,state.Daily.Single().Quantity);
        Check.Throws<InvalidDataException>(()=>LocalAuctionMarketRules.Append(state,first with {Quantity=3}));
        Check.Throws<InvalidDataException>(()=>LocalAuctionMarketRules.Append(state,first with {Quantity=0}));
        Check.Throws<InvalidDataException>(()=>LocalAuctionMarketRules.Append(state,first with {ListingRevision=-1}));
        Check.Throws<InvalidDataException>(()=>LocalAuctionMarketRules.Append(state,first with {BuyerCharacter=1}));
        Check.True(LocalAuctionMarketState.Empty.Sales.IsEmpty);
    }
}
