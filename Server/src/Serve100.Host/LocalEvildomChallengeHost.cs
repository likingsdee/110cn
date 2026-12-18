using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// Channel66 uses ordinary scene/result packets. Type54 notifications never
// participate in this adapter. Game owns every transition and asset mutation.
public sealed class LocalEvildomChallengeHost(LocalPartyWorld world,LocalEvildomChallengeCoordinator coordinator,
    TimeProvider? timeProvider=null)
{
    private readonly TimeProvider _clock=timeProvider??TimeProvider.System;
    public bool Handles(WirePacket packet,int channel)=>channel==66&&packet is {Transport:TransportKind.Game,Class:1}
        &&packet.Opcode is 15 or 16 or 37 or 39 or 40 or 41 or 42 or 45 or 191 or 117 or 46 or 69 or 70 or 71 or 72 or 1426 or 132 or 3 or 7 or 13;
    public async ValueTask<RouteResult?> HandleAsync(WirePacket packet,RouteContext source,CancellationToken token)
    {
        if(!Handles(packet,source.ChannelId))return null;
        var captured=coordinator.ForSession(source.Session.Id);
        if(packet.Opcode is 3 or 7 or 13)
        {
            if(packet.Opcode==3)_=LocalEntryPackets.ReadExitRequest(packet.Body);
            else if(packet.Opcode==7)LocalEntryPackets.ReadEmptyRequest(packet.Body);
            else if(LocalPartyPackets.ReadLeave(packet.Body)!=0)return null;
            if(captured is not null)await CloseAsync(source,token);return null;
        }
        if(captured is null&&packet.Opcode is not (15 or 16))return null;
        var identity=LocalPartyIdentity.CaptureEvildomChallenge(source.Session,66,false);
        var capturedRun=source.Session.Snapshot.Get<LocalDungeonState>();
        var scope=capturedRun?.Scene is {} room?new LocalEvildomChallengeSceneScope(capturedRun.RunId,room.X,room.Y,capturedRun.Phase):null;
        SessionCommand? command=Parse(packet,captured?.Roster.Members.Single(m=>m.Identity.Session==source.Session).Slot??0,source.Client110Bridge);
        var gate=Gate(source);await gate.WaitAsync(token);
        try
        {
            var current=coordinator.ForSession(source.Session.Id);
            bool stale=identity is null||!identity.IsCurrent(false)||!ReferenceEquals(captured,current)
                ||!ReferenceEquals(capturedRun,source.Session.Snapshot.Get<LocalDungeonState>());
            // A preceding same-run command from another real member may have
            // changed canonical deaths without changing this member's scene.
            if(stale&&identity is not null&&identity.IsCurrent(false)&&captured is not null&&current?.RunId==captured.RunId
                &&capturedRun?.Scene is {} old&&source.Session.Snapshot.Get<LocalDungeonState>() is {} latest
                &&latest.Scene is {} next&&old.X==next.X&&old.Y==next.Y&&capturedRun.Phase==latest.Phase)stale=false;
            LocalEvildomChallengeResult result=stale||command is null?new(false,"Rejected","The native CN request lost its captured selection or actual scene",null,[]):
                await coordinator.ExecuteAsync(identity!,command,token,scope);
            await ProjectAsync(result,source,packet,CancellationToken.None);
            return new("LocalEvildomChallenge"+result.Status,result.Reason);
        }
        finally{gate.Release();}
    }
    public async Task CloseAsync(RouteContext source,CancellationToken token)
    {
        var gate=Gate(source);await gate.WaitAsync(token);
        try{await ProjectAsync(await coordinator.CloseAsync(source.Session.Id,token),source,null,CancellationToken.None);}
        finally{gate.Release();}
    }
    public async ValueTask<bool> TickAsync(RouteContext source,CancellationToken token)
    {
        var runtime=coordinator.ForSession(source.Session.Id);if(runtime is null)return false;
        // A remaining real connection must be able to retry a rolled-back
        // close after its original leader disconnects or changes selection.
        if(!coordinator.RosterCurrent(runtime)||!runtime.Roster.Members.Single(m=>m.Identity.Session.Id==runtime.Roster.Leader).Identity.IsCurrent(false))
        {await CloseAsync(source,token);return true;}
        if(runtime.Roster.Leader!=source.Session.Id)return true;
        bool expired=runtime.LoadingStarted.Any(p=>_clock.GetElapsedTime(p.Value,_clock.GetTimestamp())>=TimeSpan.FromSeconds(45));
        if(expired||runtime.Roster.Members.Any(m=>!m.Identity.IsCurrent(false))||world.For(runtime.Roster.Members[0].Identity)?.Generation!=runtime.Roster.Generation)
        {await CloseAsync(source,token);return true;}
        var active=runtime.Roster.Members.Where(m=>runtime.Runs[m.Identity.Session.Id].Phase!=LocalDungeonPhase.Idle).ToArray();
        if(active.Length>0&&active.All(m=>coordinator.PersonalExpiryDue(runtime.Runs[m.Identity.Session.Id])))
        {
            var gate=Gate(source);await gate.WaitAsync(token);
            try
            {
                var first=active[0].Identity;var run=runtime.Runs[first.Session.Id];
                await ProjectAsync(await coordinator.ExecuteAsync(first,new LocalDeathExpiryCommand(run.RunId,run.DeathCycle),token),source,null,CancellationToken.None);
            }
            finally{gate.Release();}
        }
        return true;
    }
    private SemaphoreSlim Gate(RouteContext source)
    {
        var roster=coordinator.ForSession(source.Session.Id)?.Roster;
        roster??=LocalPartyIdentity.CaptureEvildomChallenge(source.Session,66,false) is {} identity?world.For(identity):null;
        return LocalSessionProjectionGate.For(roster?.Members.Single(m=>m.Identity.Session.Id==roster.Leader).Identity.Session??source.Session);
    }
    private async Task ProjectAsync(LocalEvildomChallengeResult result,RouteContext source,WirePacket? request,CancellationToken token)
    {
        bool ack=false;
        foreach(var member in result.Members)
        {
            var recipient=member.Identity.Session==source.Session?source:(source.OnlinePeers?.Invoke()??[]).FirstOrDefault(p=>p.Session==member.Identity.Session&&p.ChannelId==66);
            if(recipient is null)continue;
            bool sender=recipient.Session==source.Session;ushort sequence=sender?request?.Sequence??0:(ushort)0;
            var frames=new List<byte[]>();
            var capture=recipient with {SendAsync=(bytes,_)=>{frames.Add(bytes);return ValueTask.CompletedTask;},RecordResultAsync=(_,_)=>ValueTask.CompletedTask};
            if(member.Outcome is LocalDungeonOutcome scene)
            {
                var packet=(request??throw new ProtocolException("CN scene lost native request")) with {Sequence=sequence};
                if(scene.Result==LocalDungeonStatus.EntryStarted)await LocalDungeonFlow.SendSharedEntryAsync(scene,capture,sequence,sender,token);
                else await LocalDungeonFlow.SendAsync(packet,scene,capture,token);
                if(scene.Result==LocalDungeonStatus.Loaded&&scene.Run.DungeonCleared)
                    frames.Add(Frame(0,31,sequence,LocalDungeonSettlementPackets.Entry()));
                if(scene.Result==LocalDungeonStatus.SelectorOpened&&result.Roster is {} roster)
                {
                    int at=frames.FindIndex(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient).Opcode==27);
                    frames.InsertRange(at,roster.Members.Select(m=>Frame(0,3,sequence,LocalDungeonPackets.State(m.Identity.Character)))
                        .Append(Frame(0,26,sequence,LocalPartyP2pPackets.Host(roster.Members.Single(m=>m.Identity.Session.Id==roster.Leader).Slot))));
                }
            }
            else if(member.Outcome is LocalDungeonCombatOutcome combat)
            {
                // Canonical deaths reach every member, but only this actual
                // room's loaded client receives the scene actor notification.
                var inputRoom=source.Session.Snapshot.Get<LocalDungeonState>()?.Scene;
                bool sees=combat.Run.Phase==LocalDungeonPhase.Ready&&combat.Run.Scene is {} actual&&inputRoom is not null
                    &&actual.X==inputRoom.X&&actual.Y==inputRoom.Y&&actual.MapId==inputRoom.MapId;
                if(sees)await LocalDungeonCombatModule.ProjectDeathAsync(combat,coordinator.Quests,capture,sequence,token,drainPending:false);
                if(combat.DungeonClearCommitted)
                {
                    if(!sees&&combat.Assets is {} assets)frames.Add(Frame(0,13,sequence,LocalAssetsModule.BagPacket(assets)));
                    if(combat.Run.Phase==LocalDungeonPhase.Ready)frames.Add(Frame(0,31,sequence,LocalDungeonSettlementPackets.Entry()));
                }
            }
            else if(member.Outcome is LocalEvildomChallengeOutcome outcome)
            {
                var character=outcome.Account.Selected!;
                byte slot=result.Roster!.Members.Single(m=>m.Identity==member.Identity).Slot;
                switch(outcome.Status)
                {
                    case "ClearConfirmed":case "ObjectConfirmed":
                        var actor=LocalDungeonSettlementPackets.ReadBossConfirmation(request!.Body).Actor;
                        frames.Add(Frame(0,115,sequence,outcome.Status=="ClearConfirmed"?LocalDungeonSettlementPackets.BossConfirmed(actor):LocalDungeonSettlementPackets.ObjectConfirmed(actor)));break;
                    case "PlayResult":case "ResultReplay":
                        frames.Add(Frame(0,34,sequence,LocalDungeonSettlementPackets.PlayResult(character.Id,outcome.Run.ClearElapsedMilliseconds,outcome.RankPoint)));
                        frames.Add(Frame(0,37,sequence,LocalEntryModule.CharacterState(character)));
                        frames.Add(Frame(0,35,sequence,LocalDungeonSettlementPackets.ClearReward(0,0,0,0,member:slot)));
                        frames.Add(Frame(0,36,sequence,LocalEntryPackets.Fatigue(LocalEntryModule.View(character))));break;
                    case "Scroll":frames.Add(Frame(1,69,sequence,LocalDungeonSettlementPackets.Scroll()));break;
                    case "Layout":frames.Add(Frame(1,70,sequence,LocalDungeonSettlementPackets.CardLayout(character.Gameplay.Progression.Fatigue,slot)));
                        frames.Add(Frame(0,261,sequence,LocalDungeonSettlementPackets.Rechallenge(true)));break;
                    case "FreeCard":frames.Add(Frame(1,71,sequence,LocalDungeonSettlementPackets.FreeCard(member:slot)));break;
                    case "ChoicePreview":frames.Add(Frame(1,72,sequence,LocalDungeonSettlementPackets.Exit(2,outcome.ExitOption)));break;
                    case "CardSkip":break;
                    case "Exited":
                        if(sender&&request?.Opcode==72)frames.Add(Frame(1,72,sequence,LocalDungeonSettlementPackets.Exit(1,outcome.ExitOption)));
                        if(outcome.Assets is {} recovered)
                        {
                            frames.Add(Frame(0,37,sequence,LocalEntryModule.CharacterState(character)));
                            frames.Add(Frame(0,13,sequence,LocalAssetsModule.BagPacket(recovered)));
                        }
                        Lobby(outcome.Account,recipient,sequence,frames);break;
                }
            }
            else if(member.Outcome is LocalEvildomChallengeLifeOutcome life)
            {
                if(life.Subject&&life.Personal.Result==LocalRevivalStatus.Returned)
                {
                    var account=life.Personal.Account;
                    frames.Add(Frame(0,37,sequence,LocalEntryModule.CharacterState(account.Selected!)));
                    if(life.Personal.Assets is {} assets)frames.Add(Frame(0,13,sequence,LocalAssetsModule.BagPacket(assets)));
                    Lobby(account,recipient,sequence,frames);
                }
                else if(life.Subject)await LocalRevivalModule.SendAsync(life.Personal,capture,sequence,request?.Opcode??0,token);
                else if(life.Personal.Result is LocalRevivalStatus.Dead or LocalRevivalStatus.Revived
                    &&recipient.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Ready,Scene:{} room}
                    &&life.ActualRoom is {} actual&&room.X==actual.X&&room.Y==actual.Y&&room.MapId==actual.MapId)
                    frames.Add(Frame(0,32,sequence,LocalRevivalPackets.State(life.Personal.Account.Selected!.Id,life.Personal.Result==LocalRevivalStatus.Revived)));
            }
            if(!sender)frames.RemoveAll(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient).Class==1);
            if(sender&&frames.Any(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient).Class==1))ack=true;
            Queue(recipient,frames,()=>member.Identity.IsCurrent(false));
        }
        if(request is {} pending&&!result.Accepted)
        {
            var frames=new List<byte[]>();
            var current=coordinator.ForSession(source.Session.Id);
            byte slot=current?.Roster.Members.Single(m=>m.Identity.Session==source.Session).Slot??0;
            bool free=current?.Windows.GetValueOrDefault(source.Session.Id)?.FreeRevealed==true;
            if(!ack)frames.AddRange(pending.Opcode switch
            {
                16=>[Frame(1,16,pending.Sequence,LocalDungeonPackets.EntryRejected())],
                39=>[Frame(1,39,pending.Sequence,LocalDungeonPackets.DeathRejected(LocalDungeonPackets.ReadDeathReport(pending.Body).ActorKey))],
                41=>[Frame(1,41,pending.Sequence,LocalRevivalPackets.Rejected())],
                71=>[Frame(1,71,pending.Sequence,LocalDungeonSettlementPackets.PaidCardRejected(free,slot))],
                72=>[Frame(1,72,pending.Sequence,LocalDungeonSettlementPackets.ExitRejected(LocalDungeonSettlementPackets.ReadExit(pending.Body).Option))],
                117=>[Frame(0,115,pending.Sequence,LocalDungeonSettlementPackets.ConfirmationRejected())],
                191 or 40 or 42 or 46 or 1426 or 132=>[],
                45=>[Frame(1,45,pending.Sequence,new byte[]{0,4,0})],
                _=>[Frame(1,pending.Opcode,pending.Sequence,LocalEntryPackets.Failure(4))]
            });
            frames.Add(Frame(0,488,pending.Sequence,LocalServerNoticePackets.Announcement("当前无法执行国服魔界大战挑战操作，请确认四人队伍、入场区域和当前场景。")));
            Queue(source,frames,()=>source.Session.Snapshot.Active);
        }
    }
    private static void Lobby(LocalAccountSnapshot account,RouteContext recipient,ushort sequence,List<byte[]> frames)
    {
        var point=recipient.Session.Snapshot.Get<LocalChannelState>()?.Position;
        if(point is not {Town:124,Area:2})return;
        var actor=LocalEntryModule.View(account.Selected!) with {Town=124,Area=2,X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0};
        frames.Add(Frame(0,23,sequence,LocalEntryPackets.Area(actor)));frames.Add(Frame(0,24,sequence,LocalEntryPackets.Town(actor)));
    }
    private static void Queue(RouteContext recipient,IReadOnlyList<byte[]> frames,Func<bool> guard)
    {
        if(frames.Count==0)return;
        if(recipient.TrySendBatch is null)throw new InvalidOperationException("CN projection requires the existing bounded transport pump");
        recipient.TrySendBatchChunked(frames,guard);
    }
    private static byte[] Frame(byte cls,ushort opcode,ushort sequence,byte[] body)=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,sequence,body);
    private static SessionCommand? Parse(WirePacket packet,byte member,bool client110Bridge)
    {
        switch(packet.Opcode)
        {
            case 15:if(packet.Body.Length!=4)throw new ProtocolException("CN native selector requires its complete U32 dungeon");return new LocalDungeonSelectCommand(LocalDungeonPackets.ReadSelector(packet.Body));
            case 16:var enter=RequestParser.Enter(packet.Body);return new LocalDungeonEnterCommand(enter.Dungeon,client110Bridge?Client110DungeonModule.SupportedOptions110(enter):LocalDungeonPackets.SupportedOptions(enter),enter.QuestHint){Difficulty=enter.Difficulty,ChallengeStage=enter.Field5};
            case 37:LocalDungeonPackets.ReadLoaded(packet.Body);return new LocalDungeonLoadedCommand();
            case 39:var death=LocalDungeonPackets.ReadDeathReport(packet.Body);return new LocalDungeonDeathCommand(death.ActorKey,death.ReportedOwnerKey,death.CompleteBody);
            case 40:var player=LocalRevivalPackets.ReadDeath(packet.Body);return new LocalPlayerDeathCommand(player.X,player.Y,player.Related);
            case 41:return new LocalCoinRevivalCommand(LocalRevivalPackets.ReadRevive(packet.Body));
            case 42:LocalEntryPackets.ReadEmptyRequest(packet.Body);return new LocalDungeonReturnCommand();
            case 45:var move=LocalDungeonPackets.ReadMove(packet.Body);return new LocalDungeonMoveCommand(move.X,move.Y){Layer=move.Layer,Sequence=packet.Sequence};
            case 191:var control=LocalDungeonPackets.ReadSceneControl(packet.Body);return new LocalDungeonSceneControlCommand(control.State,control.Kind);
            case 117:var confirm=LocalDungeonSettlementPackets.ReadBossConfirmation(packet.Body);return new LocalDungeonBossConfirmationCommand(confirm.Actor,confirm.ReportedOwnerKey,confirm.CompleteBody);
            case 46:var result=LocalDungeonSettlementPackets.ReadPlayResult(packet.Body);return new LocalDungeonPlayResultCommand(result.RankPoint,result.CompleteBody);
            case 69:LocalDungeonSettlementPackets.ReadEmpty(packet.Body);return new LocalDungeonCardScrollCommand();
            case 70:LocalDungeonSettlementPackets.ReadEmpty(packet.Body);return new LocalDungeonCardLayoutCommand();
            case 1426:LocalDungeonSettlementPackets.ReadEmpty(packet.Body);return new LocalDungeonCardSkipCommand();
            case 71:var card=LocalDungeonSettlementPackets.ReadMemberCard(packet.Body,member);return card.Paid?new LocalDungeonPaidCardCommand(card.Member,card.CompleteBody):new LocalDungeonFreeCardCommand(card.Member,card.Automatic,card.CompleteBody);
            case 72:var exit=LocalDungeonSettlementPackets.ReadExit(packet.Body);return new LocalDungeonSettlementExitCommand(exit.Action,exit.Option,exit.CompleteBody);
            case 132:LocalEntryPackets.ReadEmptyRequest(packet.Body);return new LocalDungeonSelectionReturnCommand();
            default:return null;
        }
    }
}
