using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Bounded delivery probe, including ordinary-channel reconnects.
/// Entitlements and claim status remain in the permanent store.</summary>
public sealed class LocalRaidRewardsModule
{
    private readonly LocalRaidRecruitDelivery delivery;
    public LocalRaidRewardsModule(LocalRaidRecruitDelivery delivery)=>this.delivery=delivery;
    private sealed class Probe {public ushort Uid;public long Epoch,Next;public bool BlockedNotified;}
    private readonly ConditionalWeakTable<GameSession,Probe> _probes=new();
    private static bool CanShowClaimNotice(SessionSnapshot snapshot,LocalAccountSnapshot recipient)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();
        return account is {Phase:LocalEntryPhase.TownReady,Selected:{} character}
            &&account.OwnerGuid==recipient.OwnerGuid&&account.Epoch==recipient.Epoch&&character.Id==recipient.Selected?.Id
            &&snapshot.Get<LocalDungeonState>()?.Current(account)!=true
            &&snapshot.Get<LocalTownRecovery>()?.Current(account)!=true
            &&snapshot.Get<LocalFateState>()?.Current(account)!=true
            &&!(snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account));
    }
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer}
            ?new(route.Key,new Handler(this,route.Value)):route;
    }
    private sealed class Handler(LocalRaidRewardsModule owner,IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is not {} character||account.Phase!=LocalEntryPhase.TownReady
                ||context.Session.Snapshot.Get<LocalChannelState>() is not {Ready:true})return result;
            var probe=owner._probes.GetValue(context.Session,static _=>new());long now=Environment.TickCount64;
            if(owner.delivery.HasPendingSettlement(context.Session)){probe.Next=now;return result;}
            if(probe.Uid==character.Id&&probe.Epoch==account.Epoch&&now<probe.Next)return result;
            var gate=LocalRevivalModule.ProjectionGate(context.Session);await gate.WaitAsync(token);
            try
            {
                if(probe.Uid!=character.Id||probe.Epoch!=account.Epoch)probe.BlockedNotified=false;
                probe.Uid=character.Id;probe.Epoch=account.Epoch;
                if(owner.delivery.HasPendingSettlement(context.Session)){probe.Next=now;return result;}
                LocalRaidRewardClaimOutcome? lastClaimed=null;
                bool claimedStageReward=false,returnedTicket=false;
                var terminal=LocalRaidRewardClaimStatus.Claimed;
                for(int step=0;step<8;step++)
                {
                    var effect=await context.Session.SubmitAsync(new LocalRaidRewardClaimNextCommand(),token);
                    var claim=effect.Outcome as LocalRaidRewardClaimOutcome??throw new ProtocolException("Missing actual raid reward claim outcome");
                    if(claim.Result==LocalRaidRewardClaimStatus.Claimed)
                    {
                        lastClaimed=claim;
                        if(claim.Phase==byte.MaxValue)returnedTicket=true;
                        else claimedStageReward=true;
                        probe.BlockedNotified=false;
                        await context.RecordResultAsync("RaidRewardClaimed",System.Text.Json.JsonSerializer.Serialize(new
                            {claim.RaidId,claim.Phase,Character=claim.Account.Selected!.Id,Revision=claim.Assets!.Revision,UI="NOT_OBSERVED"}));
                        continue;
                    }
                    terminal=claim.Result;
                    break;
                }
                if(lastClaimed is not null)
                {
                    if(context.Client110Bridge)
                    {
                        await Client110AssetsSkillsModule.ProjectBagAsync(context,packet.Sequence,lastClaimed.Assets!,token);
                    }
                    else
                    {
                        var bodies=LocalAssetsModule.GameplayPackets(lastClaimed.Assets!,context.CashPurchaseLimits,lastClaimed.Account.Selected,
                            context.CharacterCashPurchaseLimits,context.CashPurchasePolicies,context.CharacterCashPurchasePolicies);
                        var frames=bodies.Select(body=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,body.Opcode,packet.Sequence,body.Body)).ToArray();
                        foreach(var frame in frames)await context.SendAsync(frame,token);
                    }
                    if(CanShowClaimNotice(context.Session.Snapshot,lastClaimed.Account))
                    {
                        string notice=(claimedStageReward,returnedTicket) switch
                        {
                            (true,true)=>"已发放攻坚战通关奖励，并返还重试入场券。",
                            (false,true)=>"已返还攻坚战重试入场券。",
                            _=>"已发放攻坚战通关奖励。"
                        };
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                            packet.Sequence,LocalServerNoticePackets.Announcement(notice)),token);
                    }
                    owner.delivery.Publish();
                }
                if(terminal==LocalRaidRewardClaimStatus.CapacityBlocked&&!probe.BlockedNotified)
                {
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                        packet.Sequence,LocalServerNoticePackets.Announcement("团本奖励已保留，请整理背包并减轻负重后领取。")),token);
                    probe.BlockedNotified=true;
                }
                bool throttle=(terminal==LocalRaidRewardClaimStatus.None&&!owner.delivery.HasPendingSettlement(context.Session))
                    ||terminal==LocalRaidRewardClaimStatus.CapacityBlocked;
                probe.Next=throttle?checked(now+1000):now;
            }
            finally{gate.Release();}
            return result;
        }
    }
}
