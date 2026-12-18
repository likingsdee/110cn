using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalRaidRecruitDelivery
{
    private sealed record BiddingReceipt(LocalPlayerIdentity Identity,Guid Raid,int StartedLot,long BidRevision,
        ImmutableHashSet<int> Settled,bool Closed=false);
    internal bool HasSentBiddingLot(LocalPlayerIdentity identity,LocalRaidBiddingAuction auction)
    {
        Recipient? recipient;lock(_gate)_recipients.TryGetValue(identity.Session,out recipient);
        if(recipient is null)return false;
        lock(recipient.Gate)return recipient.Bidding is {} sent&&sent.Identity==identity&&sent.Raid==auction.RaidId
            &&sent.StartedLot==auction.CurrentLot&&!sent.Closed;
    }
    internal void MarkBiddingBidSent(LocalPlayerIdentity identity,LocalRaidBiddingAuction auction)
    {
        Recipient? recipient;lock(_gate)_recipients.TryGetValue(identity.Session,out recipient);
        if(recipient is null)return;
        lock(recipient.Gate)if(recipient.Bidding is {} sent&&sent.Identity==identity&&sent.Raid==auction.RaidId&&sent.StartedLot==auction.CurrentLot)
            recipient.Bidding=sent with {BidRevision=auction.Revision};
    }
    private async ValueTask RefreshBiddingAsync(Recipient recipient,CancellationToken token)
    {
        if(!_players.TryGet(recipient.Context.Session,out var receiver)||!Ready(receiver))return;
        var identity=receiver.Identity;var auction=_recruiting.BiddingFor(identity);if(auction is null)return;
        bool Guard()=>_players.TryGet(identity.Session,out var current)&&current.Identity==identity&&Ready(current)
            &&_recruiting.Snapshot.Auctions.TryGetValue(auction.RaidId,out var actual)&&actual.SourceIdentity==auction.SourceIdentity;
        BiddingReceipt? sent;lock(recipient.Gate)sent=recipient.Bidding;
        if(sent is null||sent.Identity!=identity||sent.Raid!=auction.RaidId)
        {
            // Native item Raw8 is a result-display tier. The verified neutral0
            // branch omits special result banners; actual rarity is unchanged.
            byte[] itemsBody=recipient.Context.Client110Bridge
                ?Client110BakalRaidPackets.BiddingItems110(auction.Lots.Select(lot=>new Client110BiddingItemView(
                    lot.Prize.TemplateId,lot.Prize.Count,Raw8BaseFlag:0,HasItemCore188:1)).ToArray())
                :LocalRaidBiddingPackets.Items(auction.Lots.Select(lot=>new LocalRaidBiddingItemView(lot.Prize.TemplateId,lot.Prize.Count,0)).ToArray());
            await SendAsync(identity,2068,itemsBody,0,Guard,token);
            await SendAsync(identity,2069,LocalRaidBiddingPackets.JoinState(auction.Members.Select(member=>new LocalRaidBiddingJoinView(member.Uid,member.Eligible)).ToArray()),0,Guard,token);
            Save(new(identity,auction.RaidId,-1,-1,[]));
        }
        if(auction.Phase==LocalRaidBiddingPhase.Waiting||sent!.Closed)return;
        for(int index=sent.StartedLot+1;index<=auction.CurrentLot;index++)
        {
            if(index>0)await Settled(index-1);
            var lot=auction.Lots[index];
            // Matching start consumer ignores Raw4; use local reserved zero.
            await SendAsync(identity,2067,LocalRaidBiddingPackets.Start(new(lot.Prize.TemplateId,0,lot.Prize.StartPrice)),0,Guard,token);
            Save(sent with {StartedLot=index,BidRevision=-1});
        }
        if(auction.Current.Settled)await Settled(auction.CurrentLot);
        else if(auction.Current.HighestUid is {} bidder&&sent.BidRevision!=auction.Revision)
        {
            var member=auction.Members.Single(member=>member.Uid==bidder);
            await Ack(LocalRaidBiddingPresentation.Bid(bidder,member.Name,checked((byte)auction.CurrentLot),auction.Current.HighestPrice,0));
            Save(sent with {BidRevision=auction.Revision});
        }
        if(auction.Phase==LocalRaidBiddingPhase.Complete&&!sent.Closed)
        {
            // One final start advances beyond the complete native item array
            // and reaches the consumer's existing auction close branch.
            await SendAsync(identity,2067,LocalRaidBiddingPackets.Start(new(0,0,0)),0,Guard,token);Save(sent with {Closed=true});
        }
        void Save(BiddingReceipt receipt){sent=receipt;lock(recipient.Gate)recipient.Bidding=receipt;}
        async ValueTask Settled(int index)
        {
            var lot=auction.Lots[index];if(!lot.Settled||sent!.Settled.Contains(index))return;
            var member=lot.HighestUid is {} uid?auction.Members.Single(member=>member.Uid==uid):null;
            await Ack(LocalRaidBiddingPresentation.Bid(member?.Uid??0,member?.Name??"",checked((byte)index),lot.HighestPrice,member is null?(byte)2:(byte)1));
            Save(sent with {Settled=sent.Settled.Add(index),BidRevision=auction.Revision});
        }
        ValueTask Ack(byte[] body)=>_players.SendCompletedAsync(identity,PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1901,0,body),Guard,token);
    }
}
