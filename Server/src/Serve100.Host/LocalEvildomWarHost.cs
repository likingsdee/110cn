using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// The shared coordinator owns every gameplay fact. This adapter only parses
// native requests and queues each real member's committed projection.
public sealed partial class LocalEvildomWarHost(LocalPartyWorld world,LocalEvildomWarCoordinator coordinator,
    ILocalAssetsStore assetsStore,TimeProvider? timeProvider=null)
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;

    public bool Handles(WirePacket packet,int channelId)=>channelId==54&&packet is {Transport:TransportKind.Game,Class:1}
        &&packet.Opcode is 1644 or 1645 or 1735 or 15 or 16 or 37 or 39 or 40 or 41 or 45 or 117 or 191 or 72 or 42 or 132 or 3 or 7 or 13;

    public async ValueTask<RouteResult?> HandleAsync(WirePacket packet,RouteContext source,CancellationToken token)
    {
        if(!Handles(packet,source.ChannelId))return null;
        var captured=coordinator.ForSession(source.Session.Id);
        var identity=LocalPartyIdentity.CaptureEvildom(source.Session,source.ChannelId,false);
        var sceneScope=captured is null?null:new LocalEvildomWarSceneScope(captured.ChallengeId,captured.Run.RunId,captured.RoomGeneration);
        bool active=captured is not null;
        if(packet.Opcode is 3 or 7 or 13)
        {
            if(packet.Opcode==3)_=LocalEntryPackets.ReadExitRequest(packet.Body);
            else if(packet.Opcode==7)LocalEntryPackets.ReadEmptyRequest(packet.Body);
            else if(LocalPartyPackets.ReadLeave(packet.Body)!=0)return null;
            if(active)await CloseAsync(source,token);return null;
        }
        if(!active&&packet.Opcode is not (1644 or 1645 or 1735 or 15 or 16 or 39))return null;
        var gate=ProjectionGate(source);
        await gate.WaitAsync(token);
        try
        {
            SessionCommand? command=packet.Opcode switch
            {
                1644=>Start(packet.Body),1645=>MovieCompleted(packet.Body),1735=>Fail(packet.Body),15=>Select(packet.Body),16=>Enter(packet.Body,source.Client110Bridge),
                37=>Loaded(packet.Body),39=>Death(packet.Body),45=>Move(packet),191=>Control(packet.Body),72=>Retreat(packet.Body,captured?.Run.RunId??Guid.Empty),
                40=>PlayerDeath(packet.Body),41=>new LocalCoinRevivalCommand(LocalRevivalPackets.ReadRevive(packet.Body)),117=>Confirm(packet.Body),42 or 132=>Return(packet.Body),_=>null
            };
            LocalEvildomWarResult result;
            var current=coordinator.ForSession(source.Session.Id);
            bool stale=identity is null||!identity.IsCurrent(false)||captured?.ChallengeId!=current?.ChallengeId
                ||captured?.Run.RunId!=current?.Run.RunId||captured?.RoomGeneration!=current?.RoomGeneration;
            if(stale)result=new(false,"Rejected","The native request no longer belongs to the captured challenge and room",null,[]);
            else if(packet.Opcode==1735&&current is null)result=await coordinator.CloseAsync(source.Session.Id,token);
            else if(identity is null||command is null)result=new(false,"Rejected","No qualified current type54 request",null,[]);
            else result=await coordinator.ExecuteAsync(identity,command,token,sceneScope);
            await ProjectAsync(result,source,packet,CancellationToken.None);
            await source.RecordResultAsync("LocalEvildomWar"+result.Status,result.Reason);
            return new("LocalEvildomWar"+result.Status,result.Reason);
        }
        finally{gate.Release();}
    }

    // Existing connection clocks call this before the individual dungeon clock.
    // Only the real leader drives the canonical owner; followers never submit a
    // second clock or run the solo death/settlement clock for this shared run.
    public async ValueTask<bool> TickAsync(RouteContext source,CancellationToken token)
    {
        var runtime=coordinator.ForSession(source.Session.Id);
        if(runtime is null)return false;
        if(runtime.Roster.Leader!=source.Session.Id)return true;
        if(runtime.Progress is {Completed:true})return true;
        bool due=runtime.Phase==LocalEvildomWarPhase.Countdown
            ?_time.GetElapsedTime(runtime.CountdownStarted,_time.GetTimestamp())>=LocalEvildomWarCoordinator.CountdownDuration
            :runtime.Progress is {} progress&&LocalEvildomWarProgressRules.RemainingSeconds(progress,_time.GetTimestamp())==0
                ||runtime.Roster.Members.All(member=>member.Identity.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Ready,Death:{}} personal
                    &&LocalRevivalRules.Due(personal,checked((long)(_time.GetTimestamp()*(decimal)System.Diagnostics.Stopwatch.Frequency/_time.TimestampFrequency)),System.Diagnostics.Stopwatch.Frequency))
                ||runtime.Run.Phase==LocalDungeonPhase.Loading
                    &&_time.GetElapsedTime(runtime.LoadingStarted,_time.GetTimestamp())>=LocalEvildomWarCoordinator.LoadingTimeout;
        if(!due)return true;
        var gate=ProjectionGate(source);await gate.WaitAsync(token);
        try
        {
            if(coordinator.ForSession(source.Session.Id)?.ChallengeId!=runtime.ChallengeId)return true;
            var identity=runtime.Roster.Members.Single(m=>m.Identity.Session.Id==runtime.Roster.Leader).Identity;
            var result=await coordinator.ExecuteAsync(identity,new LocalEvildomWarClockCommand(runtime.ChallengeId),token);
            await ProjectAsync(result,source,null,CancellationToken.None);
            if(!result.Accepted&&coordinator.Contains(source.Session.Id))
                throw new InvalidOperationException("Evildom clock rejected its frozen canonical owner: "+result.Reason);
        }
        finally{gate.Release();}
        return true;
    }

    public async Task CloseAsync(RouteContext source,CancellationToken token)
    {
        var gate=ProjectionGate(source);await gate.WaitAsync(token);
        try{await ProjectAsync(await coordinator.CloseAsync(source.Session.Id,token),source,null,CancellationToken.None);}
        finally{gate.Release();}
    }

    public async ValueTask SyncCountersAsync(WirePacket packet,RouteContext source,CancellationToken token)
    {
        if(source.ChannelId!=54||packet.Class!=1||packet.Opcode is not (4 or 120 or LocalEntryPackets.TownChangeOpcode))return;
        var account=source.Session.Snapshot.Get<LocalAccountSnapshot>();
        var channel=source.Session.Snapshot.Get<LocalChannelState>();
        if(account is not {Phase:LocalEntryPhase.Selected,Selected:{}}||channel is not {Kind:LocalChannelKind.SpecialLobby,SpecialChannelId:54})return;
        var assets=await assetsStore.ReadAssetsAsync(account,token);
        var counts=LocalEvildomWarAdmissionRules.Read(assets,_time.GetUtcNow(),coordinator.UnlimitedChallenges);
        Queue(source,[Frame(0,537,packet.Sequence,LocalEvildomWarPackets.Counters(5428,counts.DailyRemaining,counts.WeeklyRemaining))],
            ()=>source.Session.Snapshot.Get<LocalAccountSnapshot>()==account&&source.Session.Snapshot.Get<LocalChannelState>()==channel);
    }

    private async Task ProjectAsync(LocalEvildomWarResult result,RouteContext source,WirePacket? request,CancellationToken token)
    {
        bool acknowledged=false;
        foreach(var member in result.Members)
        {
            var recipient=Find(source,member.Identity);if(recipient is null)continue;
            bool sender=recipient.Session==source.Session;
            ushort sequence=sender?request?.Sequence??0:(ushort)0;
            var frames=new List<byte[]>();
            var capture=recipient with {SendAsync=(bytes,_)=>{frames.Add(bytes);return ValueTask.CompletedTask;},RecordResultAsync=(_,_)=>ValueTask.CompletedTask};
            if(sender&&request is {} generic&&RequiresAck(generic.Opcode,result.Accepted)
                &&(member.Outcome is LocalEvildomWarOutcome||generic.Opcode is 1644 or 1735 or 72))
            {frames.Add(Ack(generic,result.Accepted,member.Identity.Character));acknowledged=true;}
            if(member.Outcome is LocalDungeonOutcome dungeon)
            {
                var packet=request??throw new InvalidDataException("Evildom scene projection has no native request");
                packet=packet with {Sequence=sequence};
                if(dungeon.Result==LocalDungeonStatus.EntryStarted)
                    await LocalDungeonFlow.SendSharedEntryAsync(dungeon,capture,sequence,sender,token);
                else await LocalDungeonFlow.SendAsync(packet,dungeon,capture,token);
                if(!sender)frames.RemoveAll(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient).Class==1);
                if(sender&&frames.Any(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient) is {Class:1}))acknowledged=true;
                if(dungeon.Result==LocalDungeonStatus.SelectorOpened&&result.Roster is {} roster)
                {
                    int at=frames.FindIndex(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient).Opcode==27);
                    if(at<0)throw new InvalidDataException("Evildom selector lost native loader preparation");
                    var leader=roster.Members.Single(m=>m.Identity.Session.Id==roster.Leader);
                    frames.InsertRange(at,roster.Members.Select(m=>Frame(0,3,sequence,LocalDungeonPackets.State(m.Identity.Character)))
                        .Append(Frame(0,26,sequence,LocalPartyP2pPackets.Host(leader.Slot))));
                }
                if(dungeon.Result==LocalDungeonStatus.EntryStarted&&result.Runtime is {} entered)
                    frames.Add(Frame(0,1659,sequence,Progress(entered)));
            }
            else if(member.Outcome is LocalDungeonCombatOutcome combat)
                await LocalDungeonCombatModule.ProjectDeathAsync(combat,coordinator.CombatQuests,capture,sequence,token,drainPending:false);
            else if(member.Outcome is LocalEvildomWarRewardOutcome reward)
                ProjectReward(reward,result,sequence,frames);
            else if(member.Outcome is LocalEvildomWarConfirmationOutcome confirmation)
                frames.Add(Frame(0,115,sequence,LocalDungeonSettlementPackets.ObjectConfirmed(confirmation.Actor)));
            else if(member.Outcome is LocalEvildomWarLifeOutcome life)
            {
                if(life.Personal.Account.OwnerGuid==recipient.Session.Id)
                {
                    await LocalRevivalModule.SendAsync(life.Personal,capture,sequence,sender?request?.Opcode??0:(ushort)0,token);
                    if(sender&&frames.Any(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient).Class==1))acknowledged=true;
                }
                else if(life.Personal.Result is LocalRevivalStatus.Dead or LocalRevivalStatus.Revived)
                    frames.Add(Frame(0,32,sequence,LocalRevivalPackets.State(life.Personal.Account.Selected!.Id,life.Personal.Result==LocalRevivalStatus.Revived)));
            }
            else if(member.Outcome is LocalEvildomWarSceneClearOutcome cleared)
            {
                await LocalDungeonCombatModule.ProjectDeathAsync(cleared.Combat,coordinator.CombatQuests,capture,sequence,token,drainPending:false);
                frames.Add(Frame(0,1659,sequence,Progress(result.Runtime??throw new InvalidDataException("Evildom scene clear lost canonical progress"))));
                if(cleared.ReturnToLobby)Lobby(cleared.Combat.Account,recipient,sequence,frames);
            }
            else if(member.Outcome is LocalEvildomWarOutcome war)
            {
                if(war.Assets is {} assets)
                {
                    var counts=LocalEvildomWarAdmissionRules.Read(assets,_time.GetUtcNow(),coordinator.UnlimitedChallenges);
                    frames.Add(Frame(0,537,sequence,LocalEvildomWarPackets.Counters(5428,counts.DailyRemaining,counts.WeeklyRemaining)));
                    frames.Add(Frame(0,36,sequence,LocalEntryPackets.Fatigue(LocalEntryModule.View(war.Account.Selected!))));
                }
                if(war.Status=="Retreated")Lobby(war.Account,recipient,sequence,frames);
                if(result.Runtime is {} running)frames.Add(Frame(0,1659,sequence,Progress(running)));
                else
                {
                    if(war.Status!="Completed")frames.Add(Frame(0,1659,sequence,LocalEvildomWarPackets.Progress(5,2,0,[])));
                    Lobby(war.Account,recipient,sequence,frames);
                }
            }
            var expected=result.Runtime;
            // The existing projection gate queues this challenge's accepted
            // transitions in FIFO order. A later room or retreat cannot revoke
            // an earlier required ACK, spawn, kill or committed asset notice.
            Queue(recipient,frames,()=>member.Identity.IsCurrent(false)&&(expected is null
                ?coordinator.For(member.Identity) is null
                :coordinator.For(member.Identity) is not {} current||current.ChallengeId==expected.ChallengeId));
        }
        if(request is {} pending&&!acknowledged)
        {
            var frames=new List<byte[]>();
            if(RequiresAck(pending.Opcode,result.Accepted))frames.Add(Ack(pending,result.Accepted,source.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id??0));
            if(pending.Opcode==117&&!result.Accepted)frames.Add(Frame(0,115,pending.Sequence,LocalDungeonSettlementPackets.ConfirmationRejected()));
            if(!result.Accepted)frames.Add(Frame(0,488,pending.Sequence,LocalServerNoticePackets.Announcement(
                "当前无法执行魔界大战操作，请确认队伍、等候室、入场资格和场景状态。")));
            Queue(source,frames,()=>source.Session.Snapshot.Active);
        }
    }

    private byte[] Progress(LocalEvildomWarRuntime runtime)
    {
        if(runtime.Phase==LocalEvildomWarPhase.Countdown)
            return LocalEvildomWarPackets.Progress(1,0,checked((int)Math.Max(0,Math.Ceiling((LocalEvildomWarCoordinator.CountdownDuration
                -_time.GetElapsedTime(runtime.CountdownStarted,_time.GetTimestamp())).TotalSeconds))),[]);
        var progress=runtime.Progress??throw new InvalidDataException("Running Evildom challenge lacks canonical progress");
        var rows=progress.Dungeons.Where(d=>d.Attribute!=LocalEvildomWarDungeonAttribute.Final).Select(d=>new LocalEvildomWarDungeonView(
            checked((int)d.DungeonId),0,checked((byte)d.Attribute),d.Cleared?(byte)2:progress.SelectedDungeon==d.DungeonId?(byte)1:(byte)0)).ToArray();
        return progress.Completed?LocalEvildomWarPackets.Progress(3,1,0,rows)
            :LocalEvildomWarPackets.Progress(2,0,LocalEvildomWarProgressRules.RemainingSeconds(progress,_time.GetTimestamp()),rows);
    }

    private SemaphoreSlim ProjectionGate(RouteContext source)
    {
        var roster=coordinator.ForSession(source.Session.Id)?.Roster;
        roster??=LocalPartyIdentity.CaptureEvildom(source.Session,source.ChannelId,false) is {} identity?world.For(identity):null;
        return LocalSessionProjectionGate.For(roster?.Members.FirstOrDefault(m=>m.Identity.Session.Id==roster.Leader)?.Identity.Session??source.Session);
    }
    private static void Lobby(LocalAccountSnapshot account,RouteContext recipient,ushort sequence,List<byte[]> frames)
    {
        var point=recipient.Session.Snapshot.Get<LocalChannelState>()?.Position;
        if(point is not {Town:67,Area:2})throw new InvalidDataException("Evildom return lacks its actual waiting-area position");
        var actor=LocalEntryModule.View(account.Selected!) with {Town=67,Area=2,X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0};
        frames.Add(Frame(0,23,sequence,LocalEntryPackets.Area(actor)));frames.Add(Frame(0,24,sequence,LocalEntryPackets.Town(actor)));
    }
    private static byte[] Ack(WirePacket packet,bool accepted,ushort character)=>Frame(1,packet.Opcode,packet.Sequence,packet.Opcode switch
    {
        16=>accepted?LocalDungeonPackets.EntryAccepted(character):LocalDungeonPackets.EntryRejected(),
        72=>accepted?LocalDungeonSettlementPackets.Exit(1,2):LocalDungeonSettlementPackets.ExitRejected(LocalDungeonSettlementPackets.ReadExit(packet.Body).Option),
        1644 or 1735=>accepted?LocalOculusPackets.CommandAccepted():LocalOculusPackets.CommandRejected(4),
        45=>accepted?LocalEntryPackets.Ack():[0,4,0],
        39=>LocalDungeonPackets.DeathRejected(LocalDungeonPackets.ReadDeathReport(packet.Body).ActorKey),
        41=>LocalRevivalPackets.Rejected(),
        _=>accepted?LocalEntryPackets.Ack():LocalEntryPackets.Failure(4)
    });
    private static bool RequiresAck(ushort opcode,bool accepted)=>opcode is not (40 or 42 or 117 or 132 or 191 or 1645)&&!(opcode==39&&accepted);
    private static void Queue(RouteContext recipient,IReadOnlyList<byte[]> frames,Func<bool> guard)
    {
        if(frames.Count==0)return;
        if(recipient.TrySendBatch is null)throw new InvalidOperationException("Evildom projection requires the existing bounded TCP transport pump");
        recipient.TrySendBatchChunked(frames,guard);
    }
    private static RouteContext? Find(RouteContext source,LocalPartyIdentity identity)=>source.Session==identity.Session?source
        :(source.OnlinePeers?.Invoke()??[]).FirstOrDefault(peer=>peer.Session==identity.Session&&peer.ChannelId==identity.Channel);
    private static byte[] Frame(byte packetClass,ushort opcode,ushort sequence,byte[] body)
        =>PacketCodec.EncodeGame(PacketDirection.ServerToClient,packetClass,opcode,sequence,body);
    private static SessionCommand Start(byte[] body){LocalEvildomWarPackets.ReadStart(body);return new LocalEvildomWarStartCommand();}
    private static SessionCommand MovieCompleted(byte[] body){LocalEvildomWarPackets.ReadMovieCompleted(body);return new LocalEvildomWarRewardClaimCommand();}
    private static SessionCommand Fail(byte[] body){LocalOculusPackets.ReadFail(body);return new LocalEvildomWarFailCommand();}
    private static SessionCommand Select(byte[] body)
    {if(body.Length!=4)throw new ProtocolException("Evildom selector requires exactly four native bytes");return new LocalDungeonSelectCommand(LocalDungeonPackets.ReadSelector(body));}
    private static SessionCommand Enter(byte[] body,bool client110Bridge)
    {
        var dto=RequestParser.Enter(body);
        return new LocalDungeonEnterCommand(dto.Dungeon,client110Bridge?Client110DungeonModule.SupportedOptions110(dto):LocalDungeonPackets.SupportedOptions(dto),dto.QuestHint)
            {Difficulty=dto.Difficulty,ChallengeStage=dto.Field5};
    }
    private static SessionCommand Loaded(byte[] body){LocalDungeonPackets.ReadLoaded(body);return new LocalDungeonLoadedCommand();}
    private static SessionCommand Death(byte[] body)
    {var dto=LocalDungeonPackets.ReadDeathReport(body);return new LocalDungeonDeathCommand(dto.ActorKey,dto.ReportedOwnerKey,dto.CompleteBody);}
    private static SessionCommand PlayerDeath(byte[] body)
    {var dto=LocalRevivalPackets.ReadDeath(body);return new LocalPlayerDeathCommand(dto.X,dto.Y,dto.Related);}
    private static SessionCommand Confirm(byte[] body)
    {var dto=LocalDungeonSettlementPackets.ReadBossConfirmation(body);return new LocalDungeonBossConfirmationCommand(dto.Actor,dto.ReportedOwnerKey,dto.CompleteBody);}
    private static SessionCommand Move(WirePacket packet)
    {var dto=LocalDungeonPackets.ReadMove(packet.Body);return new LocalDungeonMoveCommand(dto.X,dto.Y){Layer=dto.Layer,Sequence=packet.Sequence};}
    private static SessionCommand Control(byte[] body)
    {var dto=LocalDungeonPackets.ReadSceneControl(body);return new LocalDungeonSceneControlCommand(dto.State,dto.Kind);}
    private static SessionCommand? Retreat(byte[] body,Guid sceneRunId)
    {var dto=LocalDungeonSettlementPackets.ReadExit(body);return dto.Action==1&&dto.Option==2&&dto.CompleteBody.AsSpan().SequenceEqual(new byte[]{1,2,1})?new LocalEvildomWarRetreatCommand(sceneRunId):null;}
    private static SessionCommand Return(byte[] body){LocalEntryPackets.ReadEmptyRequest(body);return new LocalDungeonSelectionReturnCommand();}
}
