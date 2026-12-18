using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalBattlePassModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,Func<LocalBattlePassDefinition?> definition)
    {
        var sent=new ConditionalWeakTable<GameSession,Projection>();
        foreach(var route in inner)
        {
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1})
            {yield return route;continue;}
            IFrameHandler Wrap(IFrameHandler handler)=>new Handler(handler,definition,sent);
            var wrapped=LocalItemActionModule.Wrap(route.Value,Wrap);
            if(route.Key.Opcode==507)
                wrapped=LocalItemActionModule.Register(wrapped,LocalItemActionOwner.BattlePassExperienceItem,
                    LocalSessionProjectionGate.Serialize(Wrap(new ExperienceItemHandler())));
            yield return new(route.Key,wrapped);
        }
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1767),new Handler(null,definition,sent));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1768),LocalSessionProjectionGate.Serialize(new Handler(null,definition,sent)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1772),new Handler(null,definition,sent));
    }
    private sealed class ExperienceItemHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var experience=LocalItemActionModule.Request(context);
            ValueTask Send(byte cls,ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
            var effect=await context.Session.SubmitAsync(new LocalBattlePassExperienceItemCommand(packet.Sequence,experience.Slot,experience.List,
                experience.Reserved,experience.Action,experience.Argument0,experience.Argument1),token);
            var outcome=effect.Outcome as LocalBattlePassExperienceItemOutcome??throw new ProtocolException("Battle Pass experience item owner omitted outcome");
            if(outcome.Result==LocalBattlePassExperienceItemStatus.LeaseLost)throw new ProtocolException("Battle Pass account owner is retired");
            // An immediate replay gets a failure ACK to avoid a second native local debit,
            // followed by the authoritative inventory and account experience.
            await Send(1,507,outcome.Result==LocalBattlePassExperienceItemStatus.Used?LocalQuestTicketPackets.Accepted(experience):LocalQuestTicketPackets.Rejected(experience));
            if(outcome.Result is LocalBattlePassExperienceItemStatus.Used or LocalBattlePassExperienceItemStatus.Replay)
                await Send(0,14,LocalAssetsModule.ConsumableSlotPacket(outcome.Assets??throw new ProtocolException("Battle Pass experience item omitted committed assets"),experience.Slot));
            var result=new RouteResult("LocalBattlePassExperienceItem"+outcome.Result,outcome.Reason);
            await context.RecordResultAsync(result.Outcome,result.Detail??"Item debit and account experience committed together");
            return result;
        }
    }
    private sealed class Projection {public Stamp? Last;}
    private sealed record Stamp(Guid Owner,long Epoch,int Character,LocalBattlePassState State);
    private sealed class Handler(IFrameHandler? inner,Func<LocalBattlePassDefinition?> definition,ConditionalWeakTable<GameSession,Projection> sent):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            async Task Send(byte cls,ushort opcode,byte[] body)=>await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
            async Task<bool> RefreshMissions(bool countLogin=false)
            {
                var catalog=definition();var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                var now=DateTimeOffset.UtcNow;
                if(catalog is null||catalog.Missions.Count==0||!catalog.Schedule.Active(now)
                    ||account?.Selected is null||!LocalEntryRules.Owns(account,context.Session.Id)
                    ||account.Phase is not (LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady))return false;
                var missions=account.Premium.BattlePass.MissionState;
                if(!countLogin&&missions.DailyPeriod==LocalBattlePassMissionRules.DailyPeriod(now)
                    &&missions.WeeklyPeriod==LocalBattlePassMissionRules.WeeklyPeriod(now))return true;
                var effect=await context.Session.SubmitAsync(new LocalBattlePassMissionRefreshCommand(countLogin),token);
                var outcome=effect.Outcome as LocalBattlePassOutcome??throw new ProtocolException("Battle Pass refresh owner omitted outcome");
                if(outcome.Status=="LeaseLost")throw new ProtocolException("Battle Pass account owner is retired");
                if(outcome.Status is "MissionsRefreshed" or "MissionsCurrent")return true;
                await context.RecordResultAsync("LocalBattlePass"+outcome.Status,outcome.Reason??"Mission refresh failed");return false;
            }
            // Freeze the current period before the wrapped gameplay operation;
            // otherwise its first post-reset fatigue/craft/quest event is lost.
            if(packet.Opcode!=1772)await RefreshMissions();
            RouteResult result;
            if(packet.Opcode==1772)
            {
                // This server has one local account and no adventure-friend owner.
                // Report its actual empty social state; never fabricate friends or award their boosts.
                byte mode;
                try{mode=LocalBattlePassPackets.ReadSocial(packet.Body).Mode;}
                catch(ProtocolException ex)
                {
                    var socialAccount=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                    if(socialAccount is not null&&!LocalEntryRules.Owns(socialAccount,context.Session.Id))
                        throw new ProtocolException("Battle Pass account owner is retired");
                    await Send(1,1772,LocalBattlePassPackets.Rejected());
                    await context.RecordResultAsync("LocalBattlePassSocialRejected",ex.Message);
                    return new("LocalBattlePassSocialRejected",ex.Message);
                }
                var effect=await context.Session.SubmitAsync(new LocalBattlePassSocialReadCommand(QueryOnly:mode==2),token);
                var outcome=effect.Outcome as LocalBattlePassOutcome??throw new ProtocolException("Battle Pass social owner omitted outcome");
                if(outcome.Status=="LeaseLost")throw new ProtocolException("Battle Pass account owner is retired");
                if(outcome.Status=="SocialRead")await Send(0,1863,LocalBattlePassPackets.EmptySocial());
                bool accepted=outcome.Status=="SocialRead"&&mode==2;
                await Send(1,1772,accepted?LocalBattlePassPackets.Acknowledged():LocalBattlePassPackets.Rejected());
                if(outcome.Status=="SocialRead"&&!accepted)
                {
                    string message=mode==0?"当前没有可助力的冒险团好友":"收到的助力次数不足";
                    await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(message));
                    await context.RecordResultAsync("LocalBattlePassSocialRejected",message);
                    return new("LocalBattlePassSocialRejected",message);
                }
                return new("LocalBattlePass"+outcome.Status,outcome.Reason);
            }
            if(packet.Opcode==1767)
            {
                LocalBattlePassOutcome? outcome=null;string? reason=null;
                try
                {
                    var input=LocalBattlePassPackets.ReadMission(packet.Body);
                    if(!await RefreshMissions())reason="Battle Pass mission period is unavailable";
                    else
                    {
                        SessionCommand command=input.Action==0?new LocalBattlePassShopVisitCommand():
                            new LocalBattlePassMissionClaimCommand((LocalBattlePassMissionGroup)input.Argument,input.MissionId);
                        var effect=await context.Session.SubmitAsync(command,token);
                        outcome=effect.Outcome as LocalBattlePassOutcome??throw new ProtocolException("Battle Pass mission owner omitted outcome");
                    }
                }
                catch(ProtocolException ex){reason=ex.Message;}
                if(outcome?.Status=="LeaseLost")throw new ProtocolException("Battle Pass account owner is retired");
                bool accepted=outcome?.Status is "MissionClaimed" or "ShopVisited" or "ShopVisitCurrent";
                await Send(1,1767,accepted?LocalBattlePassPackets.MissionAcknowledged(packet.Body):LocalBattlePassPackets.Rejected());
                result=new("LocalBattlePass"+(outcome?.Status??"MissionRejected"),outcome?.Reason??reason);
                await context.RecordResultAsync(result.Outcome,result.Detail??"Mission experience and claim committed together");
            }
            else if(packet.Opcode==1768)
            {
                LocalBattlePassOutcome outcome;
                try
                {
                    var input=LocalBattlePassPackets.ReadClaim(packet.Body);
                    var effect=await context.Session.SubmitAsync(new LocalBattlePassClaimCommand(new(input.Action,input.Tier,input.Level)),token);
                    outcome=effect.Outcome as LocalBattlePassOutcome??throw new ProtocolException("Battle Pass owner omitted outcome");
                }
                catch(ProtocolException ex)
                {
                    await Send(1,1768,LocalBattlePassPackets.Rejected());
                    await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(LocalBattlePassFeedback.ClaimFailure("Rejected",ex.Message)));
                    await context.RecordResultAsync("LocalBattlePassRejected",ex.Message);return new("LocalBattlePassRejected",ex.Message);
                }
                if(outcome.Status=="LeaseLost")throw new ProtocolException("Battle Pass account owner is retired");
                if(outcome.Status=="Claimed")
                {
                    await Send(0,13,LocalAssetsModule.BagPacket(outcome.Assets!));
                    if(outcome.Assets!.Items.Any(i=>i.Location==7))
                        await Send(0,13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,outcome.Assets));
                }
                await Send(1,1768,outcome.Status=="Claimed"?LocalBattlePassPackets.Acknowledged():LocalBattlePassPackets.Rejected());
                if(outcome.Status!="Claimed")
                    await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(LocalBattlePassFeedback.ClaimFailure(outcome.Status,outcome.Reason)));
                await context.RecordResultAsync("LocalBattlePass"+outcome.Status,outcome.Reason??"Account reward and claim committed together");
                result=new("LocalBattlePass"+outcome.Status,outcome.Reason);
            }
            else result=await inner!.HandleAsync(packet,context,token);
            // A rejected or unrelated C4 never creates a login fact. Refresh is
            // an explicit serialized write and finishes before state projection.
            if(packet.Opcode==4&&result.Outcome=="LocalEntrySelected")await RefreshMissions(true);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var channel=context.Session.Snapshot.Get<LocalChannelState>();
            var catalog=definition();
            if(catalog is null||account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.Session.Id)
                ||(account.Phase is not (LocalEntryPhase.TownReady or LocalEntryPhase.TownLoading)
                    &&!LocalSpecialChannelRules.CanProjectAssets(account,channel)))return result;
            var stamp=new Stamp(account.OwnerGuid,account.Epoch,character.Id,account.Premium.BattlePass);
            var projection=sent.GetOrCreateValue(context.Session);
            // Native claim buttons disable immediately. A rejected or repeated
            // claim still needs the authoritative rows to restore their state.
            if(projection.Last!=stamp||packet.Opcode is 1767 or 1768||result.Outcome=="LocalBattlePassExperienceItemReplay")
            {
                var pass=LocalBattlePassRules.Bind(stamp.State,catalog);
                // ACK64 hides purchases only for the current client session.
                // Restore the PVF buy-code list after login, and on qualification
                // changes, without resetting other services' purchased codes.
                var previous=projection.Last;
                bool restore=previous is null||previous.Owner!=stamp.Owner||previous.Epoch!=stamp.Epoch;
                if(restore
                    ||previous!.State.Advanced!=pass.Advanced||previous.State.Deluxe!=pass.Deluxe)
                {
                    var codes=new List<uint>(2);
                    if(pass.Deluxe&&(restore||!previous!.State.Deluxe))codes.Add(catalog.BuyCode);
                    if(pass.Advanced&&(restore||!previous!.State.Advanced))codes.Add(checked(catalog.BuyCode+1));
                    if(codes.Count!=0)await Send(0,68,LocalBattlePassPackets.PurchasedCodes(codes));
                }
                await Send(0,1850,LocalBattlePassPackets.Info(pass.Advanced,pass.Level,pass.Experience));
                var missions=pass.MissionState;
                if(missions.Daily.Length==6&&missions.Weekly.Length==6&&missions.Season.Length==30)
                {
                    LocalBattlePassMissionWire[] Rows(IEnumerable<LocalBattlePassMissionProgress> rows)=>rows.Select(row=>
                    {
                        if(!catalog.Missions.TryGetValue(row.Id,out var mission))throw new ProtocolException("Battle Pass mission resource disappeared");
                        return new LocalBattlePassMissionWire(checked((ushort)row.Id),row.Progress,row.Progress>=mission.Target,row.Claimed);
                    }).ToArray();
                    await Send(0,1851,LocalBattlePassPackets.Missions(Rows(missions.Daily),Rows(missions.Weekly),Rows(missions.Season),
                        missions.WeeklyClaims>=catalog.WeeklyMissionRewardLimit));
                }
                await Send(0,1852,LocalBattlePassPackets.Rewards(pass.Claims));
                projection.Last=stamp;
            }
            return result;
        }
    }
}
