using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalRevivalModule
{
    public static SemaphoreSlim ProjectionGate(GameSession session)=>LocalSessionProjectionGate.For(session);
    // Serializes native projection with the idle death clock. Business state
    // remains owned by GameSession; this gate owns no character or asset data.
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,ILocalQuestCatalog? quests=null,ILocalOculusCatalog? oculus=null)
    {
        var registered=new HashSet<RouteKey>();
        // The raid create handler owns this same gate through roster delivery and ACK656.
        foreach(var route in inner)yield return route.Key.Transport==TransportKind.Game
            &&route.Key!=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,LocalRaidPackets.CreateOpcode)
            ?Register(route.Key,LocalItemActionModule.Wrap(route.Value,handler=>LocalSessionProjectionGate.Serialize(route.Key.Opcode==35?new RecoveryHandler(handler,quests):handler))):Register(route.Key,route.Value);
        foreach(ushort opcode in new ushort[]{40,41,42,132})
        {
            var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,opcode);
            if(registered.Add(key))yield return new(key,LocalSessionProjectionGate.Serialize(new Handler(oculus)));
        }
        // Preserve the full frame in diagnostics. The reference's length check
        // never made these reports an authoritative production reward source.
        foreach(ushort opcode in new ushort[]{38,39,43,46,47,117})
        {
            var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,opcode);
            if(registered.Add(key))yield return new(key,LocalSessionProjectionGate.Serialize(new CombatReportHandler()));
        }
        KeyValuePair<RouteKey,IFrameHandler> Register(RouteKey key,IFrameHandler handler)
        {registered.Add(key);return new(key,handler);}
    }
    private sealed class RecoveryHandler(IFrameHandler inner,ILocalQuestCatalog? quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(result.Outcome is not ("LocalEntryPositionSaved" or "LocalEntryOculusMovementObserved"
                or "LocalEntrySpecialLobbyMovement" or "LocalEntrySpecialLobbyArrival" or "LocalEntryRaidMovementObserved"))return result;
            bool requirePreyRecovery=result.Outcome=="LocalEntryRaidMovementObserved";
            var recovery=context.Session.Snapshot.Get<LocalTownRecovery>();
            var confirmation=await context.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand(),token);
            if(confirmation.Outcome is not LocalTownRecoveryOutcome {Restored:true,Assets:{} assets} outcome)return result;
            if(recovery is {SelectorOnly:true})
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,120,packet.Sequence,LocalEntryPackets.TownScene()),token);
                await context.RecordResultAsync("TownSelectorRestored","Real C2S35; existing town character, inventory and mastery retained; UI=NOT_OBSERVED");
                return result;
            }
            var character=outcome.Account.Selected!;
            var actor=LocalEntryModule.View(character);
            if(context.Session.Snapshot.Get<LocalRaidSharedTownRecovery>() is {} sharedRecovery
                &&sharedRecovery.Current(context.Session.Id,context.Session.Snapshot))
            {
                var sharedPoint=sharedRecovery.Point;
                actor=actor with {Town=checked((byte)sharedPoint.Town),Area=checked((byte)sharedPoint.Area),X=sharedPoint.X,Y=sharedPoint.Y,
                    Direction=sharedPoint.Direction,AreaState=0};
            }
            else if(requirePreyRecovery||context.Session.Snapshot.Get<LocalChannelState>() is {} raidChannel&&LocalRaidLobbyRules.TryGetType(raidChannel.Kind,out _))
            {
                if(!LocalRaidPreyReturnRecovery.TryRestoredPoint(context.Session.Id,context.Session.Snapshot,outcome,out var raidPoint))
                    throw new ProtocolException("Prey recovery lost its qualified current raid point");
                actor=actor with {Town=checked((byte)raidPoint.Town),Area=checked((byte)raidPoint.Area),X=raidPoint.X,Y=raidPoint.Y,
                    Direction=raidPoint.Direction,AreaState=0};
            }
            else if(context.Session.Snapshot.Get<LocalChannelState>() is {Position:{} point} channel
                &&(channel.Kind==LocalChannelKind.Oculus
                    ||channel is {Kind:LocalChannelKind.SpecialLobby}
                        &&(channel.SpecialChannelId is 69 or 72 or 73||LocalSpecialChannelRules.IsClient110(channel.SpecialChannelId))))
                actor=actor with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),X=point.X,Y=point.Y,
                    Direction=point.Direction,AreaState=0};
            // Real C2S35 is the native teardown barrier. Construct every body
            // before writing, and keep the complete restoration contiguous.
            // Solo entry never creates a native party. Explicit ordinary and
            // Oculus parties retain their real membership across town recovery.
            (ushort Opcode,byte[] Body)[] bodies=[(2,LocalActorProjection.Mode0(context,actor)),(2,LocalActorProjection.Mode1(context,actor)),
                ..LocalAssetsModule.GameplayPackets(assets,context.CashPurchaseLimits,outcome.Account.Selected,context.CharacterCashPurchaseLimits,context.CashPurchasePolicies,context.CharacterCashPurchasePolicies),(2,LocalActorProjection.Mode1(context,actor,true)),
                ..LocalSpecialAssetsModule.BuildProjection(outcome.Account.Selected!,assets,context.PetNames),
                ..LocalCommerceModule.MailboxProjection(outcome.Account,announceUnread:false),
                (19,LocalSkillsModule.SkillsBody(outcome.Account.Selected!)),
                // NOTI19 rebuilds the skill objects the combination chains hang on.
                ..LocalSkillsModule.ComboProjection(outcome.Account.Selected!,context.SkillCatalog),
                ..(quests is null?Array.Empty<(ushort,byte[])>():LocalQuestsModule.ProjectionPackets(outcome.Account.Selected!,assets,quests)),
                // Mode0 already installed the same mastery level. N37 also restores SP/TP.
                ..(character.Gameplay.Progression.ExperiencePresentation is {} revivalPolicy && character.Level>=revivalPolicy.MaximumLevel
                    ?new (ushort,byte[])[]{(37,LocalEntryModule.CharacterState(character))}:Array.Empty<(ushort,byte[])>()),
                (120,LocalEntryPackets.TownScene())];
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,p.Opcode,packet.Sequence,p.Body,compressed:p.Opcode==356)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("TownStateRestored","Real C2S35; actor/assets/skills/quests restored; UI=NOT_OBSERVED");
            return result;
        }
    }
    private sealed class Handler(ILocalOculusCatalog? oculus) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command;
            if(packet.Opcode==40)
            {
                var dto=LocalRevivalPackets.ReadDeath(packet.Body);
                if(context.NativeRequestIsNew==false)return new("LocalRevivalReplay");
                command=new LocalPlayerDeathCommand(dto.X,dto.Y,dto.Related);
            }
            else if(packet.Opcode==41)command=new LocalCoinRevivalCommand(LocalRevivalPackets.ReadRevive(packet.Body));
            else
            {
                LocalEntryPackets.ReadEmptyRequest(packet.Body);
                command=packet.Opcode==132?new LocalDungeonSelectionReturnCommand():new LocalDungeonReturnCommand();
            }
            var result=await context.Session.SubmitAsync(command,token);
            if(result.Outcome is LocalOculusOutcome returned)
            {
                if(packet.Opcode==41)
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,41,packet.Sequence,LocalRevivalPackets.Rejected()),token);
                await LocalOculusModule.SendAsync(returned,oculus??throw new ProtocolException("Oculus return lacks its prepared catalog"),context,packet.Sequence,null,token);
                return new("LocalOculus"+returned.Result,returned.Reason);
            }
            if(result.Outcome is LocalRaidPreyReturnOutcome raidReturn)
            {
                if(raidReturn.Result==LocalRaidPreyReturnStatus.Returned)
                    await LocalRaidLiveProjection.SendAsync(raidReturn.Execution,raidReturn.Plans,context.Session,context.SendAsync,packet.Sequence,token);
                await SendAsync(raidReturn.Return,context,packet.Sequence,packet.Opcode,token,requirePreyPoint:true);
                return new("LocalRaidPreyReturn"+raidReturn.Result,raidReturn.Reason);
            }
            var outcome=result.Outcome as LocalRevivalOutcome??throw new ProtocolException("Revival owner returned an unexpected result");
            await SendAsync(outcome,context,packet.Sequence,packet.Opcode,token);
            return new("LocalRevival"+outcome.Result,outcome.Reason);
        }
    }
    internal static bool SeesPlayerState(LocalPartyIdentity peer,LocalDungeonState subjectRun)
    {
        var snapshot=peer.Session.Snapshot;
        return peer.IsCurrent(false)&&snapshot.Get<LocalAccountSnapshot>() is {} account
            &&snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Ready} run
            &&run.Current(account)&&run.RunId==subjectRun.RunId&&run.SharedPartyGeneration==subjectRun.SharedPartyGeneration
            &&run.Scene is {} scene&&subjectRun.Scene is {} subjectScene
            &&scene.X==subjectScene.X&&scene.Y==subjectScene.Y&&scene.MapId==subjectScene.MapId;
    }

    internal static byte[]? PlayerState(LocalRevivalOutcome outcome)
    {
        if(outcome.SponsorTargetActor!=0||outcome.Account.Selected is not {} character)return null;
        ushort actor=character.Id;
        return outcome.Result switch
        {
            LocalRevivalStatus.Dead=>LocalRevivalPackets.State(actor,false),
            LocalRevivalStatus.Revived when outcome.BlessedRevival=>LocalRevivalPackets.BlessingRevived(actor),
            LocalRevivalStatus.Revived=>LocalRevivalPackets.State(actor,true),
            _=>null
        };
    }

    internal static string? FormatDeathAllowance(LocalRevivalOutcome outcome)
    {
        if(outcome.CoinRevivalProhibited)return "当前副本禁止使用复活币。";
        string? allowance=null;
        if(outcome.SharedCoinAllowance is {} team)
        {
            string scope=outcome.Run.WeiyangEntry is not null&&outcome.Run.SharedPartyGeneration==Guid.Empty?"副本":"全队";
            allowance=$"本次挑战{scope}复活币剩余 {team.Remaining}/{team.Maximum} 次。";
        }
        if(outcome.PersonalCoinAllowance is {} personal)
            allowance+=$"本次挑战个人复活币剩余 {personal.Remaining}/{personal.Maximum} 次。";
        return allowance;
    }

    public static async ValueTask SendAsync(LocalRevivalOutcome outcome,RouteContext context,ushort sequence,ushort opcode,CancellationToken token,bool requirePreyPoint=false)
    {
        await context.RecordResultAsync("LocalRevival"+outcome.Result,$"run={outcome.Run.RunId}; cycle={outcome.Run.DeathCycle}; reason={outcome.Reason}; UI=NOT_OBSERVED");
        if(outcome.Result==LocalRevivalStatus.Rejected)
        {if(opcode==41)await Reply(41,LocalRevivalPackets.Rejected());else throw new ProtocolException(outcome.Reason??"Dungeon action rejected");return;}
        if(outcome.Result==LocalRevivalStatus.Ignored)return;
        // N32 revival also clears native potion cooldowns. A duplicate C41
        // must not repeat that side effect after the player has used a potion.
        if(outcome.Result==LocalRevivalStatus.Replay&&opcode==41)
        {await Reply(41,LocalRevivalPackets.Rejected());return;}
        var character=outcome.Account.Selected!;
        if(outcome.Result==LocalRevivalStatus.Dead)
        {
            await Notice(32,PlayerState(outcome)!);
            if(FormatDeathAllowance(outcome) is {} allowance)
                await Notice(LocalChatPackets.PrivateOpcode,LocalChatPackets.Private(1,0,"[系统]",allowance));
        }
        else if(outcome.Result==LocalRevivalStatus.Revived)
        {
            if(opcode==41)await Reply(41,LocalRevivalPackets.Accepted(outcome.SponsorTargetActor!=0?outcome.SponsorTargetActor:character.Id));
            if(PlayerState(outcome) is {} revivedState)await Notice(32,revivedState);
            await Notice(14,LocalRevivalPackets.Coin(checked((uint)outcome.Assets!.Coin)));
            if(outcome.Oculus is {} party)await Notice(1771,LocalOculusModule.RunningState(party));
        }
        else if(outcome.Result==LocalRevivalStatus.Returned)
        {
            if(outcome.AbandonedHopeMission!=0)await Reply(32,LocalQuestsPackets.Abandoned(outcome.AbandonedHopeMission));
            if(opcode==41)await Reply(41,LocalRevivalPackets.Rejected());
            // Start native teardown; actor/bag/skills restoration belongs to
            // the client's subsequent real town-position confirmation.
            var actor=LocalEntryModule.View(character);
            if(requirePreyPoint||context.Session.Snapshot.Get<LocalChannelState>() is {} raidChannel&&LocalRaidLobbyRules.TryGetType(raidChannel.Kind,out _))
            {
                if(!LocalRaidPreyReturnRecovery.TryReturnedPoint(context.Session.Id,context.Session.Snapshot,out var raidPoint))
                    throw new ProtocolException("Prey return lost its qualified current raid point");
                actor=actor with {Town=checked((byte)raidPoint.Town),Area=checked((byte)raidPoint.Area),X=raidPoint.X,Y=raidPoint.Y,
                    Direction=raidPoint.Direction,AreaState=0};
            }
            else if(context.Session.Snapshot.Get<LocalChannelState>() is {Position:{} point} channel
                &&(channel.Kind==LocalChannelKind.Oculus
                    ||channel is {Kind:LocalChannelKind.SpecialLobby}
                        &&(channel.SpecialChannelId is 69 or 72 or 73||LocalSpecialChannelRules.IsClient110(channel.SpecialChannelId))))
                actor=actor with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),X=point.X,Y=point.Y,
                    Direction=point.Direction,AreaState=0};
            await Notice(23,LocalEntryPackets.Area(actor));await Notice(24,LocalEntryPackets.Town(actor));
        }
        ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,sequence,body),token);
        ValueTask Reply(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,op,sequence,body),token);
    }
    private sealed class CombatReportHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Body.Length>4096)throw new ProtocolException("Combat report exceeds capacity");
            if(packet.Opcode==39)
            {
                var death=LocalDungeonPackets.ReadDeathReport(packet.Body);
                await context.RecordResultAsync("CombatDeathReportParsed",$"actor={death.ActorKey}; reportedOwner={death.ReportedOwnerKey}; entries={death.Entries.Length}; source=ClientReport; no death eligibility issued");
            }
            await context.Session.SubmitAsync(new ObserveFrameCommand("UnverifiedCombat"+packet.Opcode),token);
            await context.RecordResultAsync("UnverifiedCombatReport","No authoritative hit/death source; no reward, quest progress or room-clear eligibility was issued");
            return new("PENDING","Authoritative combat source is required");
        }
    }
}
