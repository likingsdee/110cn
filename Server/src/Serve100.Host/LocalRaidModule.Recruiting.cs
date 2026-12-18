using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class LocalRaidModule
{
    private sealed class RecruitHandler(LocalRaidRecruitDelivery delivery):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command;ushort applicantUid=0;
            bool automatic=packet.Opcode==LocalRaidPartyPackets.AutoConfirmOpcode&&packet.Body.Length>2&&packet.Body[2]==0;
            if(packet.Opcode==LocalRaidRecruitPackets.ApplyOpcode)
            {
                bool isPeerEnvelope=packet.Body.Length==13||(context.Client110Bridge&&packet.Body.Length==15);
                if(isPeerEnvelope&&packet.Body[2]==LocalPartyPeerPackets.NearbyMenuKind)
                {
                    var invite=context.Client110Bridge&&packet.Body.Length==15
                        ?Client110PartyPackets.ReadInvite110(packet.Body)
                        :LocalPartyPeerPackets.ReadInvite(packet.Body);
                    return await delivery.NearbyMenuAsync(packet,context,invite,token);
                }
                // C10 shares the 13B (or 110CN 15B) peer envelope with other kinds.
                // Only kind10 belongs to recruiting; an unimplemented kind must
                // not receive its ACK or enter the shared raid owner.
                if(isPeerEnvelope&&packet.Body[2]!=LocalRaidRecruitPackets.RecruitKindRaw)
                    return new("LocalRaidRecruitIgnored",$"Shared C10 kind={packet.Body[2]}; no raid command or reply");
                var request=context.Client110Bridge
                    ?LocalRaidRecruitPackets.ReadApply110(packet.Body)
                    :LocalRaidRecruitPackets.ReadApply(packet.Body);
                command=new LocalRaidApplyCommand(request.TargetLeaderUid,request.SummaryRaw,request.AuxiliaryRaw);
            }
            else if(automatic)
            {
                var request=LocalRaidPartyPackets.ReadAutoConfirm(packet.Body);applicantUid=request.TargetUid;
                command=new LocalRaidPartyAutoConfirmCommand(request.TargetUid);
            }
            else if(context.Client110Bridge)
            {
                var request=LocalRaidRecruitPackets.ReadReply110(packet.Body);applicantUid=request.TargetUid;
                if(!request.Accepted)
                {
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
                        LocalRaidRecruitPackets.ReplyRejected(0)),token);
                    return new("LocalRaidRecruitDeclined","110CN recruit C11 decline acknowledged");
                }
                command=new LocalRaidApproveCommand(request.TargetUid);
            }
            else
            {
                var request=LocalRaidRecruitPackets.ReadReply(packet.Body);applicantUid=request.ApplicantUid;
                command=new LocalRaidApproveCommand(request.ApplicantUid);
            }
            // The authenticated connection's existing GameSession verifies its
            // durable lease, then the shared owner decides pending/membership.
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalRaidOutcome??throw new ProtocolException("Raid recruiting omitted its owner result");
            bool applying=packet.Opcode==LocalRaidRecruitPackets.ApplyOpcode;
            bool accepted=applying?outcome.Result is LocalRaidStatus.Applied or LocalRaidStatus.ApplyReplay
                :automatic?outcome.Result==LocalRaidStatus.PartyReplay
                :outcome.Result is LocalRaidStatus.Approved or LocalRaidStatus.ApprovalReplay;
            if(accepted)
            {
                var shared=outcome.Recruiting??throw new ProtocolException("Recruiting success lacks a shared publication");
                if(applying)accepted=await delivery.RequestedAsync(shared,packet.Sequence,token);
            }
            byte[] body=applying?(accepted?LocalRaidRecruitPackets.ApplyAccepted():LocalRaidRecruitPackets.ApplyRejected(0))
                :automatic?(accepted?LocalRaidPartyPackets.AutoConfirmed(applicantUid):LocalRaidPartyPackets.AutoRejected(0))
                :accepted?LocalRaidRecruitPackets.ReplyAccepted(applicantUid):LocalRaidRecruitPackets.ReplyRejected(0);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,body),token);
            if(outcome.Channel?.Position is {} point)
            {
                var actor=LocalEntryModule.View(outcome.Account.Selected!) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                    X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0};
                foreach(var notice in new (ushort Opcode,byte[] Body)[]{
                    (23,context.Client110Bridge?Client110EntryPackets.Area(actor):LocalEntryPackets.Area(actor)),
                    (24,context.Client110Bridge?Client110EntryPackets.Town(actor):LocalEntryPackets.Town(actor))})
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,notice.Opcode,packet.Sequence,notice.Body),token);
            }
            // Only delivery work is scheduled here. Game has already published
            // one shared fact; send failure never rolls it back or re-adds a member.
            if(!applying&&accepted)delivery.Publish();
            string status=accepted?outcome.Result.ToString():outcome.Result==LocalRaidStatus.Rejected?"Rejected":"DeliveryUnavailable";
            await context.RecordResultAsync("LocalRaidRecruit"+status,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,Version=outcome.Recruiting?.Version,outcome.Recruiting?.Changed,ClientUI="NOT_OBSERVED"}));
            return new("LocalRaidRecruit"+status,outcome.Reason);
        }
    }

    private sealed class TargetInfoHandler(LocalRaidRecruitDelivery delivery):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalRaidRecruitPackets.ReadTargetInfo(packet.Body);
            byte[] reply;
            string status;
            if(LocalTownVisibility.IndexedRaidChannel(context.ChannelId)
                &&context.Players is {} players
                &&players.TryGet(context.Session,out var viewer)
                &&viewer.Identity.ChannelId==context.ChannelId
                &&players.FindUid(request.TargetUid,context.ChannelId) is {} target)
            {
                var raid=delivery.Recruiting.FindRaid(target.Identity);
                reply=raid is null
                    ?LocalRaidRecruitPackets.TargetInfoAccepted(0,0,0)
                    :LocalRaidRecruitPackets.TargetInfoAccepted(LocalRaidSharedProjection.Id(raid,context.Client110Bridge),raid.Leader.Uid,
                        checked((byte)raid.Members.Length));
                status=raid is null?"LocalRaidTargetInfoNone":"LocalRaidTargetInfoFound";
            }
            else
            {
                reply=LocalRaidRecruitPackets.TargetInfoRejected(0);
                status="LocalRaidTargetInfoRejected";
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                LocalRaidRecruitPackets.TargetInfoOpcode,packet.Sequence,reply),token);
            return new(status);
        }
    }
}
