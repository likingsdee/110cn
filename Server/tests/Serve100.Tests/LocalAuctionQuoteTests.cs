using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalAuctionQuoteTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Auction quotes consume one shown stock revision and replay without charging after unrelated changes",()=>Run(Replay));
        yield return("Auction quotes reject stale stock price owner and currency until an explicit fresh search",()=>Run(Rejects));
        yield return("Auction searches fence earlier purchase frames while native ushort sequence wrap remains valid",()=>Run(SearchFence));
        yield return("Auction committed mutation receipts survive reads and reject changed and evicted native requests",()=>Run(MutationReceipts));
        yield return("Auction request positions allow long gameplay gaps and a new identical raw sequence after a full turn",()=>Run(ExtendedPositions));
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}
    private static LocalAccountSnapshot Account()
    {
        var character=new LocalCharacter(2,0,"Buyer",0,10,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,400,300,0,0,new string('A',64));
        return new("cloud:2",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
    }
    private static LocalAuctionListing Listing()=>new((1L<<32)|1,0,null,110,10,100,0,100,1000);
    private static void Replay()
    {
        var account=Account();var listing=Listing();var first=LocalAuctionQuoteRules.Issue(account,[listing]);
        var buy=LocalAuctionQuoteRules.Resolve(first,account,listing,2,200,110,0,200);
        Check.True(!buy.Replayed);Check.Equal(2U,buy.Quantity);
        var changed=listing with {Quantity=8,Revision=1};
        var after=account with {Selected=account.Selected! with {Revision=99}};
        var repeated=LocalAuctionQuoteRules.Resolve(buy.Quotes,after,changed,2,200,110,0,300);
        Check.True(repeated.Replayed);Check.Equal(2U,repeated.Quantity);
        var fresh=LocalAuctionQuoteRules.Issue(account,[changed]);
        Check.True(fresh.QuoteId!=first.QuoteId);
        var second=LocalAuctionQuoteRules.Resolve(fresh,account,changed,2,200,110,0,300);
        Check.True(!second.Replayed);
        var samePage=LocalAuctionQuoteRules.Resolve(buy.Quotes,account,changed,2,200,110,0,300,requestSequence:1);
        Check.True(!samePage.Replayed);
        var afterSecond=changed with {Quantity=6,Revision=2};
        Check.True(LocalAuctionQuoteRules.Resolve(samePage.Quotes,account,afterSecond,2,200,110,0,400,requestSequence:0).Replayed);
        Check.True(LocalAuctionQuoteRules.Resolve(samePage.Quotes,account,afterSecond,2,200,110,0,400,requestSequence:1).Replayed);
    }
    private static void Rejects()
    {
        var account=Account();var listing=Listing();var quotes=LocalAuctionQuoteRules.Issue(account,[listing]);
        Check.Throws<InvalidDataException>(()=>LocalAuctionQuoteRules.Resolve(quotes,account,listing with {Quantity=9,Revision=1},1,100,110,0,200));
        Check.Throws<InvalidDataException>(()=>LocalAuctionQuoteRules.Resolve(quotes,account,listing,1,101,110,0,200));
        Check.Throws<InvalidDataException>(()=>LocalAuctionQuoteRules.Resolve(quotes,account,listing,1,100,111,0,200));
        Check.Throws<InvalidDataException>(()=>LocalAuctionQuoteRules.Resolve(quotes,account with {Epoch=2},listing,1,100,110,0,200));
        Check.Throws<InvalidDataException>(()=>LocalAuctionQuoteRules.Resolve(quotes,account,listing,1,100,110,1,200));
        Check.Throws<InvalidDataException>(()=>LocalAuctionQuoteRules.Resolve(quotes,account,listing,1,100,110,0,1000));
        var whole=LocalAuctionQuoteRules.Resolve(quotes,account,listing,0,1000,110,0,200);
        Check.Equal(10U,whole.Quantity);
        Check.True(LocalAuctionQuoteRules.Resolve(whole.Quotes,account,listing with {Status=LocalAuctionStatus.Sold},0,1000,110,0,200).Replayed);
    }
    private static void SearchFence()
    {
        var account=Account();var listing=Listing();var page=LocalAuctionQuoteRules.Issue(account,[listing],100);
        var first=LocalAuctionQuoteRules.Resolve(page,account,listing,1,100,110,0,200,101);
        var remaining=listing with{Quantity=9,Revision=1};
        var refreshed=LocalAuctionQuoteRules.Issue(account,[remaining],102);
        Check.Throws<InvalidDataException>(()=>LocalAuctionQuoteRules.Resolve(refreshed,account,remaining,1,100,110,0,200,101));
        Check.Throws<InvalidDataException>(()=>LocalAuctionQuoteRules.Resolve(refreshed,account,remaining,1,100,110,0,200,102));
        Check.True(!LocalAuctionQuoteRules.Resolve(refreshed,account,remaining,1,100,110,0,200,103).Replayed);
        var wrap=LocalAuctionQuoteRules.Issue(account,[remaining],ushort.MaxValue);
        Check.True(!LocalAuctionQuoteRules.Resolve(wrap,account,remaining,1,100,110,0,200,0).Replayed);
        Check.Throws<InvalidDataException>(()=>LocalAuctionQuoteRules.Resolve(wrap,account,remaining,1,100,110,0,200,32767));
        Check.True(LocalAuctionQuoteRules.Resolve(first.Quotes,account,remaining,1,100,110,0,200,101).Replayed);
    }
    private static void MutationReceipts()
    {
        var account=Account();var request=new LocalAuctionAction(183,0,"00AA");
        var history=LocalAuctionReplayRules.Observe(null,account,ushort.MaxValue);
        Check.True(!LocalAuctionReplayRules.Applied(history,account,request));
        history=LocalAuctionReplayRules.Record(history,account,request);
        history=LocalAuctionReplayRules.Observe(history,account,1);
        var unrelated=account with{Selected=account.Selected! with{Revision=99}};
        Check.True(LocalAuctionReplayRules.Applied(history,unrelated,request));
        Check.Throws<InvalidDataException>(()=>LocalAuctionReplayRules.Applied(history,account,request with{BodyHex="00BB"}));
        Check.Throws<InvalidDataException>(()=>LocalAuctionReplayRules.Applied(history,account,request with{Opcode=184}));
        for(ushort sequence=2;sequence<=65;sequence++)history=LocalAuctionReplayRules.Record(history,account,new(183,sequence,"00"));
        Check.Equal(64,history.Receipts.Length);
        Check.Throws<InvalidDataException>(()=>LocalAuctionReplayRules.Applied(history,account,request));
        Check.True(!LocalAuctionReplayRules.Applied(history,account with{Epoch=2},request));
        history=LocalAuctionReplayRules.Observe(history,account,40000);
        Check.Equal((ushort)65,history.LatestSequence);
    }
    private static void ExtendedPositions()
    {
        var account=Account();var original=new LocalAuctionAction(183,100,"00"){NativeRequestPosition=100};
        var history=LocalAuctionReplayRules.Record(null,account,original);
        history=LocalAuctionReplayRules.Observe(history,account,40100,40100);
        Check.True(!LocalAuctionReplayRules.Applied(history,account,new(183,40101,"00"){NativeRequestPosition=40101}));
        Check.True(LocalAuctionReplayRules.Applied(history,account,original));
        var nextTurn=original with{NativeRequestPosition=65636};
        Check.True(!LocalAuctionReplayRules.Applied(history,account,nextTurn));
        history=LocalAuctionReplayRules.Record(history,account,nextTurn);
        Check.True(LocalAuctionReplayRules.Applied(history,account,original));
        Check.True(LocalAuctionReplayRules.Applied(history,account,nextTurn));
        Check.True(LocalAuctionReplayRules.Applied(history,account,original,false));
        Check.Throws<InvalidDataException>(()=>LocalAuctionReplayRules.Applied(null,account,original,false));
        Check.Throws<InvalidDataException>(()=>LocalAuctionReplayRules.Applied(history,account,new(183,40101,"00"){NativeRequestPosition=40101},false));
        var listing=Listing();var page=LocalAuctionQuoteRules.Issue(account,[listing],100,100);
        var first=LocalAuctionQuoteRules.Resolve(page,account,listing,1,100,110,0,200,101,101);
        var changed=listing with{Quantity=9,Revision=1};
        var next=LocalAuctionQuoteRules.Resolve(first.Quotes,account,changed,1,100,110,0,200,101,65637);
        Check.True(!next.Replayed);Check.Equal(2,next.Quotes.Entries[listing.Id].Receipts.Length);
        Check.True(LocalAuctionQuoteRules.Resolve(next.Quotes,account,changed with{Quantity=8,Revision=2},1,100,110,0,200,101,101).Replayed);
        Check.Throws<InvalidDataException>(()=>LocalAuctionQuoteRules.Resolve(page,account,listing,1,100,110,0,200,101,101,false));
    }
}
