using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalRaidBiddingModule(LocalRaidRecruiting recruiting,LocalRaidRecruitDelivery delivery,
    LocalRaidBiddingCoordinator coordinator,TimeProvider? time=null)
{
    private sealed class Probe {public ushort Uid;public long Epoch,Next;public bool Blocked;}
    private readonly ConditionalWeakTable<GameSession,Probe> _probes=new();
    private readonly TimeProvider _time=time??TimeProvider.System;
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        bool bid=false;
        foreach(var route in inner)
        {
            if(route.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,1901))bid=true;
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer}
                ?new(route.Key,new Handler(this,route.Value)):route;
        }
        if(!bid)yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1901),new Handler(this,null));
    }
    private sealed class Handler(LocalRaidBiddingModule owner,IFrameHandler? inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool handleLegacyBid=packet.Class==1&&packet.Opcode==1901
                &&(!context.Client110Bridge||context.ChannelId!=Client110BakalRaidPackets.ChannelId);
            var result=handleLegacyBid?await owner.BidAsync(packet,context,token)
                :inner is null?new RouteResult("RaidBiddingOutsideRoute"):await inner.HandleAsync(packet,context,token);
            await owner.ClaimAsync(packet,context,token);return result;
        }
    }
    private async ValueTask<RouteResult> BidAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        var bid=LocalRaidBiddingPackets.ReadBid(packet.Body);var gate=LocalRevivalModule.ProjectionGate(context.Session);
        await gate.WaitAsync(token);
        try
        {
            if(!recruiting.TryGetIdentity(context.Session.Id,out var identity)||recruiting.BiddingFor(identity) is not {} shown
                ||!delivery.HasSentBiddingLot(identity,shown))
            {
                await Reply(LocalRaidBiddingPackets.BidRejected(18));return new("RaidBiddingDisplayPending");
            }
            var result=await context.Session.SubmitAsync(new LocalRaidBiddingBidCommand(bid.KindRaw,bid.Price,packet.Sequence),token);
            var outcome=result.Outcome as LocalRaidBiddingPlayerOutcome??throw new ProtocolException("Missing actual raid auction outcome");
            if(outcome.Reservation is {} reservation)await coordinator.FlushAsync(reservation,CancellationToken.None);
            if(outcome.Result==LocalRaidBiddingPlayerStatus.Accepted)
            {
                var transition=outcome.Transition??throw new ProtocolException("Committed auction bid omits its exact original intention");
                var receipt=transition.Receipt??throw new ProtocolException("Committed auction bid omits its original receipt");
                await Reply(LocalRaidBiddingPresentation.Bid(receipt.Intent.Uid,receipt.Name,checked((byte)receipt.Intent.LotIndex),receipt.Intent.Price,0));
                if(transition.After.Current.HighestUid==receipt.Intent.Uid&&transition.After.Current.HighestPrice==receipt.Intent.Price)
                    delivery.MarkBiddingBidSent(identity,transition.After);
                await ProjectAssetsAsync(outcome.Assets!,outcome.Account.Selected,context,packet.Sequence,token);
            }
            else
            {
                await Reply(LocalRaidBiddingPackets.BidRejected(18));
                if(!string.IsNullOrWhiteSpace(outcome.Reason))await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                    LocalServerNoticePackets.Opcode,packet.Sequence,LocalServerNoticePackets.Announcement(outcome.Reason)),token);
            }
            delivery.Publish();return new("RaidBidding"+outcome.Status);
        }
        finally{gate.Release();}
        ValueTask Reply(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1901,packet.Sequence,body),token);
    }
    private async ValueTask ClaimAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if(account?.Selected is not {} selected||account.Phase!=LocalEntryPhase.TownReady
            ||context.Session.Snapshot.Get<LocalChannelState>() is not {Ready:true}
            ||context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready})return;
        var probe=_probes.GetValue(context.Session,static _=>new());long now=_time.GetUtcNow().ToUnixTimeMilliseconds();
        if(probe.Uid==selected.Id&&probe.Epoch==account.Epoch&&now<probe.Next)return;
        var gate=LocalRevivalModule.ProjectionGate(context.Session);await gate.WaitAsync(token);
        try
        {
            if(probe.Uid!=selected.Id||probe.Epoch!=account.Epoch)probe.Blocked=false;
            probe.Uid=selected.Id;probe.Epoch=account.Epoch;probe.Next=checked(now+1000);
            var result=await context.Session.SubmitAsync(new LocalRaidBiddingClaimNextCommand(),token);
            var claim=result.Outcome as LocalRaidBiddingPlayerOutcome??throw new ProtocolException("Missing actual auction entitlement claim outcome");
            if(claim.Result==LocalRaidBiddingPlayerStatus.Claimed)
            {
                await ProjectAssetsAsync(claim.Assets!,claim.Account.Selected,context,packet.Sequence,token);
                probe.Blocked=false;delivery.Publish();
            }
            else if(claim.Result==LocalRaidBiddingPlayerStatus.CapacityBlocked&&!probe.Blocked)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,packet.Sequence,
                    LocalServerNoticePackets.Announcement("竞拍拍品或金币权益已保留，请整理背包或腾出金币容量后领取。")),token);probe.Blocked=true;
            }
        }
        finally{gate.Release();}
    }

    private static async ValueTask ProjectAssetsAsync(LocalAssetsSnapshot assets,LocalCharacter? selected,RouteContext context,ushort sequence,CancellationToken token)
    {
        if(context.Client110Bridge)
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,sequence,
                Client110DungeonModule.BuildBagN13(assets)),token);
            return;
        }
        foreach(var body in LocalAssetsModule.GameplayPackets(assets,context.CashPurchaseLimits,selected,
            context.CharacterCashPurchaseLimits,context.CashPurchasePolicies,context.CharacterCashPurchasePolicies))
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,body.Opcode,sequence,body.Body),token);
    }
}

internal static class LocalRaidBiddingPresentation
{
    // Matched client stores/forwards these ACK fields but consumes neither.
    // Zero is the explicit local presentation choice, never a prize attribute.
    internal static byte[] Bid(ushort uid,string name,byte lot,uint price,byte outcome)
        =>LocalRaidBiddingPackets.BidAccepted(new(uid,uid==0?[]:LocalEntryPackets.EncodeCharacterName(name),lot,0,0,price,outcome));
}
