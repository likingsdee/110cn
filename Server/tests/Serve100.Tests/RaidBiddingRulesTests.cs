using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidBiddingRulesTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid bidding lot lifecycle conserves escrow refund prize and exact no-tax dividends",Lifecycle);
        yield return("Raid bidding exact original intent replays without debit and cannot bind a later lot",Replay);
        yield return("Raid bidding rejects stale lot version deadline identity and invalid native price",Rejections);
    }
    internal static DateTimeOffset At=>DateTimeOffset.FromUnixTimeSeconds(10000);
    internal static LocalRaidBiddingAuction Auction(LocalRaidBiddingDividendPolicy policy=LocalRaidBiddingDividendPolicy.ExcludeBuyer)
    {
        var template=new LocalItemTemplate(11,LocalItemKind.Stackable,65,120,ushort.MaxValue,999,0,1,ushort.MaxValue,new('A',64))
            {PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None};
        var grants=new LocalRaidFrozenReward([LocalGiftBoxRules.Grant(template,1,At)],new(),[]);
        return new(Guid.Parse("10000000-0000-0000-0000-000000000001"),7,1,new('B',64),"completion",new(5,30,15,15,15,100,1.05m,10000),policy,
            [new("alice",1,"Alice",true),new("bob",2,"Bob",true),new("absent",3,"Absent",false)],
            [new(0,new(11,1,100,template,template.ResourceHash),grants),new(1,new(11,1,100,template,template.ResourceHash),grants)],
            0,0,LocalRaidBiddingPhase.Waiting,At.AddSeconds(30),At,[],null);
    }
    private static LocalRaidBiddingAuction Open()=>LocalRaidBiddingRules.Advance(Auction(),At.AddSeconds(30)).After;
    internal static LocalRaidBiddingIntent Intent(LocalRaidBiddingAuction auction,string account,ushort uid,byte kind,uint price,ushort sequence=1)
        =>new(auction.RaidId,auction.CurrentLot,auction.Revision,account,uid,kind,price,Guid.Parse("20000000-0000-0000-0000-000000000001"),1,1,sequence,sequence);
    private static Task Lifecycle()
    {
        var open=Open();Check.Equal(LocalRaidBiddingPhase.Active,open.Phase);Check.Equal(0,open.CurrentLot);
        var a=LocalRaidBiddingRules.Bid(open,Intent(open,"alice",1,0,100),1000000,At.AddSeconds(31));
        Check.Equal(100L,a.Debit);Check.Equal(0,a.Credits.Length);Check.Equal(100u,a.After.Current.HighestPrice);
        var b=LocalRaidBiddingRules.Bid(a.After,Intent(a.After,"bob",2,1,10100,2),1000000,At.AddSeconds(32));
        Check.Equal(10100L,b.Debit);Check.Equal(1,b.Credits.Length);Check.Equal(100L,b.Credits[0].Reward.Wallet.Gold);
        Check.Equal("alice",b.Credits[0].Account);Check.Equal((ushort)1,b.Credits[0].Uid);
        var self=LocalRaidBiddingRules.Bid(b.After,Intent(b.After,"bob",2,1,20100,3),1000000,At.AddSeconds(33));
        Check.Equal(10000L,self.Debit);Check.Equal(0,self.Credits.Length);
        var early=LocalRaidBiddingRules.Advance(self.After,At.AddSeconds(47));Check.True(ReferenceEquals(early.After,self.After));
        var settled=LocalRaidBiddingRules.Advance(self.After,At.AddSeconds(48));
        Check.Equal(LocalRaidBiddingPhase.Break,settled.After.Phase);Check.Equal(2,settled.Credits.Length);
        var prize=settled.Credits.Single(c=>c.Kind==LocalRaidBiddingCreditKind.Prize);
        Check.Equal("bob",prize.Account);Check.Equal(11u,prize.Reward.Grants.Single().Template.TemplateId);
        Check.Equal(20100L,settled.Credits.Single(c=>c.Kind==LocalRaidBiddingCreditKind.Dividend).Reward.Wallet.Gold);
        Check.Equal("alice",settled.Credits.Single(c=>c.Kind==LocalRaidBiddingCreditKind.Dividend).Account);
        Check.Equal(a.Debit+b.Debit+self.Debit,b.Credits.Sum(c=>c.Reward.Wallet.Gold)+settled.Credits.Sum(c=>c.Reward.Wallet.Gold));
        var next=LocalRaidBiddingRules.Advance(settled.After,At.AddSeconds(63));Check.Equal(1,next.After.CurrentLot);
        Check.Equal(LocalRaidBiddingPhase.Active,next.After.Phase);Check.Equal(0u,next.After.Current.HighestPrice);
        var noBid=LocalRaidBiddingRules.Advance(next.After,At.AddSeconds(78));Check.Equal(0,noBid.Credits.Length);
        Check.Equal(LocalRaidBiddingPhase.Break,noBid.After.Phase);Check.True(noBid.After.Lots[1].Settled);
        var complete=LocalRaidBiddingRules.Advance(noBid.After,At.AddSeconds(93)).After;
        Check.Equal(LocalRaidBiddingPhase.Complete,complete.Phase);
        Check.True(ReferenceEquals(complete,LocalRaidBiddingRules.Advance(complete,At.AddDays(1)).After));
        return Task.CompletedTask;
    }
    private static Task Replay()
    {
        var open=Open();var original=Intent(open,"alice",1,0,100,5);
        var first=LocalRaidBiddingRules.Bid(open,original,100,At.AddSeconds(31));
        var replay=LocalRaidBiddingRules.Bid(first.After,original,0,At.AddSeconds(32));
        Check.True(replay.Replay);Check.Equal(0L,replay.Debit);Check.Equal(first.Receipt,replay.Receipt);
        Check.True(ReferenceEquals(first.After,replay.After));Check.Equal(0,replay.Credits.Length);
        var settled=LocalRaidBiddingRules.Advance(first.After,At.AddSeconds(46)).After;
        var next=LocalRaidBiddingRules.Advance(settled,At.AddSeconds(61)).After;
        Check.Throws<LocalRaidBiddingRejectedException>(()=>LocalRaidBiddingRules.Bid(next,original,10000,At.AddSeconds(62)));
        Check.Throws<LocalRaidBiddingRejectedException>(()=>LocalRaidBiddingRules.Bid(next,Intent(next,"alice",1,0,100,6),10000,At.AddSeconds(62)));
        // Typed increased amounts remain a distinct new intention rather than a repriced replay.
        var fresh=LocalRaidBiddingRules.Bid(next,Intent(next,"alice",1,1,101,7),10000,At.AddSeconds(62));
        Check.Equal(101L,fresh.Debit);Check.True(!fresh.Replay);
        return Task.CompletedTask;
    }
    private static Task Rejections()
    {
        var open=Open();var intent=Intent(open,"alice",1,0,100);
        foreach(var bad in new[]{intent with {Revision=0},intent with {LotIndex=1},intent with {Account="mallory"},intent with {Uid=3,Account="absent"},intent with {KindRaw=2},intent with {Price=99},intent with {Price=101},intent with {Owner=Guid.Empty},intent with {DispatchOrdinal=0}})
            Check.Throws<LocalRaidBiddingRejectedException>(()=>LocalRaidBiddingRules.Bid(open,bad,1000000,At.AddSeconds(31)));
        Check.Throws<LocalRaidBiddingRejectedException>(()=>LocalRaidBiddingRules.Bid(open,intent,99,At.AddSeconds(31)));
        Check.Throws<LocalRaidBiddingRejectedException>(()=>LocalRaidBiddingRules.Bid(open,intent,1000000,At.AddSeconds(45)));
        Check.Throws<LocalRaidBiddingRejectedException>(()=>LocalRaidBiddingRules.Bid(open,intent with {KindRaw=1,Price=1200000001},uint.MaxValue,At.AddSeconds(31)));
        var reverse=Auction(LocalRaidBiddingDividendPolicy.IncludeBuyer);
        reverse=reverse with {Members=[reverse.Members[1],reverse.Members[0],reverse.Members[2]]};
        var include=LocalRaidBiddingRules.Advance(reverse,At.AddSeconds(30)).After;
        include=LocalRaidBiddingRules.Bid(include,Intent(include,"alice",1,1,101),1000,At.AddSeconds(31)).After;
        var result=LocalRaidBiddingRules.Advance(include,At.AddSeconds(46));
        var dividends=result.Credits.Where(c=>c.Kind==LocalRaidBiddingCreditKind.Dividend).OrderBy(c=>c.Uid).ToArray();
        Check.Equal(2,dividends.Length);Check.Equal(50L,dividends[0].Reward.Wallet.Gold);Check.Equal(51L,dividends[1].Reward.Wallet.Gold);
        Check.Equal((ushort)2,result.Credits.First(credit=>credit.Kind==LocalRaidBiddingCreditKind.Dividend).Uid);
        return Task.CompletedTask;
    }
}
