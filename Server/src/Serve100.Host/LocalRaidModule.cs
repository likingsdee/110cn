using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Native recruiting only. No successful start or admission is
/// projected until the stage owner can commit that business.</summary>
public static partial class LocalRaidModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
        =>Routes(inner,null);
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        LocalRaidRecruitDelivery? recruitingDelivery)
    {
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,2),new LocalRaidP2pModule.RegisterHandler(recruitingDelivery));
        foreach(var route in inner)
            yield return route.Key.Equals(new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,12))
                ?new(route.Key,new PartyHandler(route.Value,recruitingDelivery))
                :route.Key.Equals(new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,13))&&recruitingDelivery is not null
                    ?new(route.Key,new PartyLeaveHandler(route.Value,recruitingDelivery)):route;
        foreach(ushort opcode in new ushort[]{LocalRaidPackets.CreateOpcode,LocalRaidPackets.LeaveOpcode,LocalRaidPackets.StartOpcode,
            LocalRaidPackets.WaitingOpcode,LocalRaidPackets.ModifyRequestOpcode})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(recruitingDelivery));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalRaidPackets.ManagerOpcode),new ManagerHandler(recruitingDelivery));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalRaidPackets.EntryCostOpcode),new CostHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalRaidPackets.SearchOpcode),new SearchHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalRaidPackets.SelectRewardCardOpcode),new SelectRewardCardHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalRaidPackets.RejoinOpcode),new RejoinHandler(recruitingDelivery));
        if(recruitingDelivery is not null)
        {
            foreach(ushort opcode in new ushort[]{LocalRaidRecruitPackets.ApplyOpcode,LocalRaidRecruitPackets.ReplyOpcode})
                yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new RecruitHandler(recruitingDelivery));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalRaidRecruitPackets.TargetInfoOpcode),
                new TargetInfoHandler(recruitingDelivery));
        }
    }
    private sealed class SelectRewardCardHandler:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>HandleSelectRewardCardAsync(packet,context,token);
    }
    private sealed class RejoinHandler(LocalRaidRecruitDelivery? recruitingDelivery):IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>HandleRejoinAsync(packet,context,recruitingDelivery?.Recruiting,recruitingDelivery,token);
    }
    internal static async ValueTask<RouteResult> HandleSelectRewardCardAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        var selected=LocalRaidPackets.ReadSelectRewardCard(packet.Body);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalRaidPackets.SelectRewardCardOpcode,
            packet.Sequence,LocalRaidPackets.Accepted()),token);
        await context.RecordResultAsync("LocalRaidRewardCardSelected",System.Text.Json.JsonSerializer.Serialize(new
            {selected.CardKindRaw,selected.SlotRaw}));
        return new("LocalRaidRewardCardSelected");
    }
    internal static async ValueTask<RouteResult> HandleRejoinAsync(WirePacket packet,RouteContext context,
        LocalRaidRecruiting? recruiting,LocalRaidRecruitDelivery? delivery,CancellationToken token)
    {
        uint wireRaidId=LocalRaidPackets.ReadRejoin(packet.Body);
        var gate=LocalRevivalModule.ProjectionGate(context.Session);
        await gate.WaitAsync(token);
        try
        {
            recruiting??=LocalRaidRecruitDelivery.ResolveRecruiting(context,delivery);
            if(recruiting is not null&&recruiting.TryGetIdentity(context.Session.Id,out var identity))
            {
                var outcome=await recruiting.RejoinRuntimeAsync(identity,wireRaidId,token);
                if(outcome.Result is LocalRaidSharedRuntimeStatus.Rejoined or LocalRaidSharedRuntimeStatus.RejoinReplay)
                {
                    await LocalRaidSharedModule.SynchronizeAsync(context.Session,token);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalRaidPackets.RejoinOpcode,
                        packet.Sequence,LocalRaidPackets.Accepted()),token);
                    delivery?.Publish();
                    await context.RecordResultAsync("SharedRaid"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                        {outcome.Reason,outcome.Runtime?.RaidId,WireRaidId=wireRaidId}));
                    return new("SharedRaid"+outcome.Result,outcome.Reason);
                }
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalRaidPackets.RejoinOpcode,
                    packet.Sequence,LocalRaidPackets.Rejected(3)),token);
                await context.RecordResultAsync("SharedRaidRejoinRejected",System.Text.Json.JsonSerializer.Serialize(new
                    {outcome.Reason,WireRaidId=wireRaidId}));
                return new("SharedRaidRejoinRejected",outcome.Reason);
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalRaidPackets.RejoinOpcode,
                packet.Sequence,LocalRaidPackets.Rejected(3)),token);
            return new("SharedRaidRejoinRejected","No current authenticated raid identity");
        }
        finally{gate.Release();}
    }
    private sealed class Handler(LocalRaidRecruitDelivery? recruitingDelivery):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode!=LocalRaidPackets.CreateOpcode)return await HandleCoreAsync(packet,context,token);
            var gate=LocalRevivalModule.ProjectionGate(context.Session);
            await gate.WaitAsync(token);
            try{return await HandleCoreAsync(packet,context,token);}
            finally{gate.Release();}
        }
        private async ValueTask<RouteResult> HandleCoreAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command;
            if(packet.Opcode==LocalRaidPackets.CreateOpcode)
            {
                var value=context.Client110Bridge?LocalRaidPackets.ReadCreate110(packet.Body):LocalRaidPackets.ReadCreate(packet.Body);
                command=new LocalRaidCreateCommand(value.RaidType,value.TitleBytes.ToImmutableArray(),
                    value.SingleRaw,value.HardRaw,value.SingleSubtypeRaw,value.RecruitRolesRaw);
            }
            else if(packet.Opcode==LocalRaidPackets.ModifyRequestOpcode)
            {
                var value=context.Client110Bridge?LocalRaidPackets.ReadModify110(packet.Body):LocalRaidPackets.ReadModify(packet.Body);
                command=new LocalRaidModifyCommand(value.RaidType,value.TitleBytes.ToImmutableArray(),value.OptionRaw);
            }
            else if(packet.Opcode==LocalRaidPackets.WaitingOpcode)
            {
                var value=LocalRaidPackets.ReadWaiting(packet.Body);
                command=new LocalRaidWaitingCommand(value.ActionRaw,value.RaidType);
            }
            else if(packet.Opcode==LocalRaidPackets.LeaveOpcode)command=new LocalRaidLeaveCommand(LocalRaidPackets.ReadLeave(packet.Body));
            else{LocalRaidPackets.ReadStart(packet.Body);command=new LocalRaidStartCommand();}
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalRaidOutcome??throw new ProtocolException("Unexpected raid owner result");
            bool accepted=outcome.Result!=LocalRaidStatus.Rejected;
            byte[] reply=packet.Opcode switch
            {
                LocalRaidPackets.CreateOpcode when accepted=>LocalRaidPackets.CreateAccepted(Id(outcome.Raid!,context)),
                LocalRaidPackets.LeaveOpcode when accepted=>LocalRaidPackets.LeaveAccepted(0),
                LocalRaidPackets.ModifyRequestOpcode or LocalRaidPackets.WaitingOpcode when accepted=>LocalRaidPackets.Accepted(),
                LocalRaidPackets.StartOpcode=>LocalRaidPackets.StartRejected(0),
                _=>LocalRaidPackets.Rejected(0)
            };
            LocalRaidMetadataView? localCreated=null;
            if(outcome.Result is LocalRaidStatus.Created or LocalRaidStatus.CreateReplay)
            {
                if(outcome.Recruiting?.Raid is {} shared)
                {
                    if(recruitingDelivery is null)throw new ProtocolException("Missing creator roster delivery");
                    await recruitingDelivery.EnsureCreatorRosterAsync(context.Session,shared,token);
                }
                else
                {
                    localCreated=View(outcome.Raid!,outcome.Account,context);
                    await Notice(LocalRaidPackets.ModifyOpcode,LocalRaidPackets.Created(localCreated,[localCreated.Leader],context.Client110Bridge));
                }
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,reply),token);
            if(outcome.RemovedPartyIndex is {} removedParty)
                await Notice(9,context.Client110Bridge
                    ?Client110PartyPackets.Remove110(removedParty,(byte)Client110ChannelDirectoryPackets.DefaultServerGroup,LocalActorProjection.Channel(context))
                    :LocalPartyPackets.Remove(removedParty,0,LocalActorProjection.Channel(context)));
            if(outcome.Recruiting is not null)
            {
                if(recruitingDelivery is null)throw new ProtocolException("Shared raid outcome has no real recipient delivery");
                recruitingDelivery.Publish();
                if(outcome.Channel is not null)await Lobby();
            }
            else if(localCreated is not null)
                await Notice(LocalRaidPackets.ListOpcode,LocalRaidPackets.List([new(localCreated,1)],context.Client110Bridge));
            else if(outcome.Result==LocalRaidStatus.Modified)
            {
                var modified=View(outcome.Raid!,outcome.Account,context);
                await Notice(LocalRaidPackets.ModifyOpcode,LocalRaidPackets.MetadataChanged(modified,context.Client110Bridge));
                await Notice(LocalRaidPackets.ListOpcode,LocalRaidPackets.List([new(modified,1)],context.Client110Bridge));
            }
            else if(outcome.Result==LocalRaidStatus.Left)
            {
                await Notice(LocalRaidPackets.ModifyOpcode,LocalRaidPackets.Removed(Id(outcome.Raid!,context)));
                await Notice(LocalRaidPackets.ListOpcode,LocalRaidPackets.List([],context.Client110Bridge));
                await Lobby();
            }
            if(!accepted)
            {
                string message=(packet.Opcode,outcome.Reason) switch
                {
                    (LocalRaidPackets.StartOpcode,"Raid stage admission is not yet available")=>"当前攻坚队仅支持招募，暂时无法开始攻坚。",
                    (LocalRaidPackets.StartOpcode,_)=>"暂时无法开始攻坚，请确认已在对应频道加入攻坚队，并已进入等待区。",
                    (LocalRaidPackets.WaitingOpcode,_)=>"当前暂未开放攻坚待机登记，请直接创建或申请加入攻坚队。",
                    _=>"当前无法执行攻坚队操作，请检查频道、角色资格、模式和队伍状态。"
                };
                await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(message));
            }
            await context.RecordResultAsync("LocalRaid"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {outcome.Reason,outcome.Raid?.RaidId,outcome.Raid?.RaidType,Mode=outcome.Raid?.Mode.ToString(),context.ChannelId,Members=outcome.Raid?.Members.Length,ClientUI="NOT_OBSERVED"}));
            return new("LocalRaid"+outcome.Result,outcome.Reason);
            ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
            async ValueTask Lobby()
            {
                var point=outcome.Channel!.Position!;
                var actor=LocalEntryModule.View(outcome.Account.Selected!) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                    X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0};
                await Notice(LocalEntryPackets.AreaOpcode,context.Client110Bridge?Client110EntryPackets.Area(actor):LocalEntryPackets.Area(actor));
                await Notice(LocalEntryPackets.TownOpcode,context.Client110Bridge?Client110EntryPackets.Town(actor):LocalEntryPackets.Town(actor));
            }
        }
    }
    public static uint Id(LocalRaidState raid,RouteContext context)=>LocalRaidPackets.ComposeId(raid.Index,LocalActorProjection.Channel(context),
        context.Client110Bridge?(byte)Client110ChannelDirectoryPackets.DefaultServerGroup:(byte)0);
    internal static byte[]? TryBuildDisconnectInfo(LocalRaidDisconnectedSlotView? slot,byte? currentRaidType,int currentChannelId,bool client110Bridge=false)
    {
        if(slot is null||currentRaidType is not byte raidType||slot.RaidType!=raidType||slot.ChannelId!=currentChannelId)return null;
        uint wireRaidId=LocalRaidPackets.ComposeId(slot.RaidIndex,checked((byte)slot.ChannelId),
            client110Bridge?(byte)Client110ChannelDirectoryPackets.DefaultServerGroup:(byte)0);
        return LocalRaidPackets.DisconnectInfo(wireRaidId,slot.RaidType,slot.RemainSeconds);
    }
    public static ValueTask SendListAsync(LocalRaidOutcome outcome,RouteContext context,ushort sequence,CancellationToken token)
        =>SendListAsync(outcome,context,sequence,null,token);
    public static async ValueTask SendListAsync(LocalRaidOutcome outcome,RouteContext context,ushort sequence,
        LocalRaidRecruitDelivery? recruitingDelivery,CancellationToken token)
    {
        if(outcome.Result!=LocalRaidStatus.List)throw new ProtocolException("Raid list has no accepted owner read");
        var rows=outcome.Recruiting is {} shared?LocalRaidSharedProjection.Rows(shared.Directory,context.Client110Bridge)
            :outcome.Raid is {} raid?new LocalRaidListRow[]{new(View(raid,outcome.Account,context),checked((byte)raid.Members.Length))}:[];
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalRaidPackets.ListOpcode,sequence,
            LocalRaidPackets.List(rows,context.Client110Bridge)),token);
        var recruiting=LocalRaidRecruitDelivery.ResolveRecruiting(context,recruitingDelivery);
        byte? currentRaidType=context.Session.Snapshot.Get<LocalChannelState>() is {} channelState&&LocalRaidLobbyRules.TryGetType(channelState.Kind,out byte resolvedType)?resolvedType:null;
        if(recruiting is not null&&currentRaidType is not null&&!string.IsNullOrEmpty(outcome.Account.Account)
            &&TryBuildDisconnectInfo(recruiting.FindDisconnectedSlot(outcome.Account.Account,DateTimeOffset.UtcNow),currentRaidType,context.ChannelId,context.Client110Bridge) is {} disconnectBody)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalRaidPackets.DisconnectInfoOpcode,sequence,disconnectBody),token);
    }
    public static LocalRaidMetadataView View(LocalRaidState raid,LocalAccountSnapshot account,RouteContext context)
    {
        if(!ReferenceEquals(raid,context.Session.Snapshot.Get<LocalRaidState>())
            ||!raid.Current(account,context.Session.Snapshot.Get<LocalChannelState>())||account.Selected is not {} character
            ||raid.Leader!=character.Id||raid.Members.Length!=1||raid.Members[0]!=character.Id
            ||!LocalRaidModeRules.Supported(raid.RaidType,raid.Mode))
            throw new ProtocolException("Raid projection lacks its unchanged real roster");
        // Known absent guild/history/extra display fields use this server's
        // explicit opaque-zero policy. Unset native sentinels remain FF/FFFF.
        byte serverGroup=context.Client110Bridge?(byte)Client110ChannelDirectoryPackets.DefaultServerGroup:(byte)0;
        var member=new LocalRaidMemberView(character.Id,serverGroup,LocalEntryPackets.EncodeCharacterName(character.Name),
            new(checked((sbyte)character.Job),character.Gameplay.Progression.GrowType,raid.RaidType==3?(byte)0:raid.GroupNumber,0,0,255,character.Level,0,0,0,0,0),
            [],new(raid.PreySlotCode,ushort.MaxValue,0),[],new(0,0,0,0,0,0,0,0,0,0,0,0,0));
        byte singleRaw=raid.Mode==LocalRaidMode.Guide?(byte)1:(byte)0;
        byte hardRaw=raid.Mode==LocalRaidMode.Hard?(byte)1:(byte)0;
        return new(Id(raid,context),raid.TitleBytes.ToArray(),raid.RaidType,0,255,0,
            new(singleRaw,hardRaw,0,0,0,0,0,0,raid.RecruitRoles,0,0,0),member);
    }
}
