using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>LocalRevivalModule wraps these routes in its shared projection gate.</summary>
public static class LocalDungeonCombatModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,ILocalQuestCatalog quests)
    {
        bool found=false;
        foreach(var route in inner)
        {
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:39})
            {found=true;yield return new(route.Key,new Handler(quests));}
            else if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:37})
                yield return new(route.Key,new LoadProjection(route.Value,quests));
            else yield return route;
        }
        if(!found)yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,39),new Handler(quests));
    }
    private sealed class LoadProjection(IFrameHandler inner,ILocalQuestCatalog quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            var run=context.Session.Snapshot.Get<LocalDungeonState>();var room=run?.Room??run?.Definition?.Start;
            if(result.Outcome is "LocalDungeonLoaded" or "LocalDungeonLoadReplay"&&run?.Phase==LocalDungeonPhase.Ready
                &&room is not null&&room.Monsters.All(m=>!m.BlocksRoom)&&run.ClearedRooms.Contains((room.X,room.Y))
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:{} character}
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
                foreach(var projection in LocalQuestsModule.ProjectionPackets(context.Session,character,assets,quests,inDungeon:true))
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,packet.Sequence,
                        projection.Body,compressed:projection.Opcode==356),token);
            // 空 Boss 房是"加载即通关"，没有死亡事件，也不会收到 C117 —— 必须在这里补一次。
            if(result.Outcome is "LocalDungeonLoaded" or "LocalDungeonLoadReplay")
            {
                await TryWeiyangSettlementAfterLoadAsync(context,token);
                await TryScriptedSettlementAsync(context,packet.Sequence,quests,token);
                await TryForgottenForestSettlementAsync(context,packet.Sequence,token);
                await TryCinematicMovieSettlementAsync(context,packet.Sequence,quests,token,questCallback:false);
            }
            return result;
        }
    }
    internal static async ValueTask TryWeiyangSettlementAfterLoadAsync(RouteContext context,CancellationToken token,
        Func<SessionCommand,ValueTask<LocalDungeonSettlementOutcome?>>? sharedSubmit=null)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalDungeonState>() is not {Phase:LocalDungeonPhase.Ready,DungeonCleared:true,WeiyangEntry:not null} run
            ||snapshot.Get<LocalAccountSnapshot>() is not {} account
            ||snapshot.Get<LocalDungeonPendingConfirmationState>() is not {} pending||!pending.Current(account,run))return;
        if(!pending.Confirmations.IsDefaultOrEmpty)
        {
            ushort sequence=pending.Confirmations[0].Sequence;
            var confirmation=await Submit(new LocalDungeonTryConfirmPendingCommand());
            if(confirmation is null)return;
            await context.RecordResultAsync("LocalWeiyangLoadedConfirmation"+confirmation.Result,confirmation.Reason);
            await LocalDungeonSettlementModule.ProjectConfirmationAsync(confirmation,context,sequence,token);
        }
        snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalDungeonPendingConfirmationState>() is not {WeiyangResult:{} report} result||!result.Current(account,run))return;
        var outcome=await Submit(new LocalDungeonDrainWeiyangResultCommand(run.RunId));
        if(outcome is null)return;
        await context.RecordResultAsync("LocalWeiyangLoadedResult"+outcome.Result,outcome.Reason);
        if(outcome.Result==LocalDungeonSettlementStatus.ConfirmationSkipped)return;
        if(outcome.Result!=LocalDungeonSettlementStatus.WeiyangCompleted)throw new ProtocolException(outcome.Reason??"Deferred Weiyang result failed");
        await LocalDungeonSettlementModule.ProjectWeiyangResultAsync(outcome,context,report.Sequence,token);

        async ValueTask<LocalDungeonSettlementOutcome?> Submit(SessionCommand command)
        {
            if(sharedSubmit is not null)return await sharedSubmit(command);
            var effect=await context.Session.SubmitAsync(command,token);
            return effect.Outcome as LocalDungeonSettlementOutcome??throw new ProtocolException("Deferred Weiyang settlement outcome is absent");
        }
    }
    // 遗忘之森(7157)：整间脚本场（4 只 Type0 全死 + 清场条件被动对象），客户端不发
    // 普通 Boss 的 C117。已经在剧情层里通关时自己合成确认；若客户端先发了确认，
    // 直接消费那条 pending，不再重复合成。
    // 能源熔炉(193) maze3 这类“Boss 死亡→切剧情舞台层→电影→任务完成”的流程：
    // 客户端在切层加载期间发来的 C117 会因 run.Phase=Loading 被拒且不再重发，导致
    // 电影播完、任务完成后仍不结算（实测 run 0e7a7b7f，victim=453 被拒）。电影回调
    // 提交后（任务目标已归零、已回到可结算状态）由服务端用 Boss 的已提交死亡收据
    // 补一条 39 字节确认，进入同一结算 entry 事务。
    internal static async ValueTask<bool> TryCinematicMovieSettlementAsync(RouteContext context,ushort sequence,
        ILocalQuestCatalog quests,CancellationToken token,bool questCallback)
    {
        var snapshot=context.Session.Snapshot;
        var run=snapshot.Get<LocalDungeonState>();
        var room=run?.Room??run?.Definition?.Start;
        var account=snapshot.Get<LocalAccountSnapshot>();
        if(run is not {Phase:LocalDungeonPhase.Ready,DungeonCleared:true}||run.Definition is not {} definition
            ||room is null||room.CinematicLayer is null||room.X!=definition.BossX||room.Y!=definition.BossY
            ||account?.Selected is not {} character||snapshot.Get<LocalAssetsSnapshot>() is null
            ||snapshot.Get<LocalDungeonPendingConfirmationState>()?.Current(account,run)==true
            ||LocalQuestsRules.HasPendingRoomObjective(character,quests,run,room))return false;
        // 舞台层加载完成时若还有本副本的电影任务在跑，必须等 op33 电影回调；
        // 没有电影任务的重刷局（任务已清）才允许加载后直接补结算。
        if(!questCallback&&HasActiveDungeonCinematicQuest(character,quests,definition))return false;
        ushort? victim=null;int first=LocalDungeonNavigation.ActorBase(run);
        for(int i=0;i<room.Monsters.Length;i++)
        {
            if(room.Monsters[i] is not {Type:3,Dummy:false,BlocksRoom:true})continue;
            ushort actor=checked((ushort)(first+i));
            if(!run.DeadActors.Contains(actor))continue;
            if(victim is not null)return false;
            victim=actor;
        }
        if(victim is not {} target)return false;
        var body=new byte[39];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body,character.Id);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),target);
        try
        {
            var entry=await context.Session.SubmitAsync(new LocalDungeonBossConfirmationCommand(target,character.Id,
                System.Collections.Immutable.ImmutableArray.Create(body)),token);
            var settlement=entry.Outcome as LocalDungeonSettlementOutcome
                ??throw new ProtocolException("Unexpected cinematic settlement owner result");
            await context.RecordResultAsync("LocalDungeonCinematicSettlement"+settlement.Result,
                $"run={settlement.Run.RunId}; victim={target}; reason={settlement.Reason}; UI=NOT_OBSERVED");
            if(settlement.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay)
                await LocalDungeonSettlementModule.ProjectConfirmationAsync(settlement,context,sequence,token);
            return settlement.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay;
        }
        catch(InvalidDataException error)
        {
            await context.RecordResultAsync("LocalDungeonCinematicSettlementRejected",
                $"run={run.RunId}; victim={target}; reason={error.Message}; UI=NOT_OBSERVED");
            return false;
        }
    }
    private static bool HasActiveDungeonCinematicQuest(LocalCharacter character,ILocalQuestCatalog quests,LocalDungeonDefinition definition)
    {
        foreach(ushort id in character.Gameplay.Quests.Active.Keys)
            if(quests.Get(id) is {Kind:LocalQuestKind.Cinematic} quest&&quest.DungeonCinematicTarget is not null
                &&quest.DestinationDungeons.Contains(checked((int)definition.Id)))return true;
        return false;
    }
    private static async ValueTask TryForgottenForestSettlementAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        var snapshot=context.Session.Snapshot;var run=snapshot.Get<LocalDungeonState>();
        var account=snapshot.Get<LocalAccountSnapshot>();var assets=snapshot.Get<LocalAssetsSnapshot>();
        if(run is not {Phase:LocalDungeonPhase.Ready,InCinematicLayer:true,DungeonCleared:true}
            ||account?.Selected is not {} character||assets is null)return;
        bool pending=snapshot.Get<LocalDungeonPendingConfirmationState>()?.Current(account,run)==true;
        ushort victim=0;
        try
        {
            if(LocalDungeonCombatRules.ForgottenForestClearVictim(account,assets,run) is not {} clearVictim)return;
            victim=clearVictim;
            var body=new byte[39];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body,character.Id);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),victim);
            SessionCommand command=pending
                ?new LocalDungeonTryConfirmPendingCommand()
                :new LocalDungeonBossConfirmationCommand(victim,character.Id,System.Collections.Immutable.ImmutableArray.Create(body));
            var entry=await context.Session.SubmitAsync(command,token);
            var settlement=entry.Outcome as LocalDungeonSettlementOutcome
                ??throw new ProtocolException("Unexpected Forgotten Forest settlement owner result");
            await context.RecordResultAsync("LocalDungeonForgottenForestSettlement"+settlement.Result,
                $"run={settlement.Run.RunId}; victim={victim}; reason={settlement.Reason}; UI=NOT_OBSERVED");
            if(settlement.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay)
                await LocalDungeonSettlementModule.ProjectConfirmationAsync(settlement,context,sequence,token);
        }
        catch(InvalidDataException error)
        {
            await context.RecordResultAsync("LocalDungeonForgottenForestSettlementRejected",
                $"run={run.RunId}; victim={victim}; reason={error.Message}; UI=NOT_OBSERVED");
        }
    }
    // 剧情脚本 Boss 房（无阻塞 spawn、进入即通关）客户端不会发 C117：服务端用 actor 0
    // 合成原生 39 字节确认，进同一结算 entry 事务。房间里还有未解决的任务目标时先等
    // 原生移除报告把任务推进（Abnoba 水晶矿脉 146 的 80454 本身就是任务目标）。
    private static async ValueTask<bool> TryScriptedSettlementAsync(RouteContext context,ushort sequence,
        ILocalQuestCatalog quests,CancellationToken token)
    {
        var snapshot=context.Session.Snapshot;
        var run=snapshot.Get<LocalDungeonState>();
        var room=run?.Room??run?.Definition?.Start;
        var account=snapshot.Get<LocalAccountSnapshot>();
        if(run is null||room is null||account?.Selected is not {} character
            ||snapshot.Get<LocalDungeonPendingConfirmationState>()?.Current(account,run)==true
            ||LocalQuestsRules.HasPendingRoomObjective(character,quests,run,room)
            ||LocalDungeonSettlementRules.ScriptedSettlementActor(run) is not {} target)return false;
        var body=new byte[39];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body,character.Id);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),target);
        try
        {
            var entry=await context.Session.SubmitAsync(new LocalDungeonBossConfirmationCommand(target,character.Id,
                System.Collections.Immutable.ImmutableArray.Create(body)),token);
            var scripted=entry.Outcome as LocalDungeonSettlementOutcome
                ??throw new ProtocolException("Unexpected scripted empty-room settlement owner result");
            await context.RecordResultAsync("LocalDungeonScriptedSettlement"+scripted.Result,
                $"run={scripted.Run.RunId}; victim={target}; reason={scripted.Reason}; UI=NOT_OBSERVED");
            if(scripted.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay)
                await LocalDungeonSettlementModule.ProjectConfirmationAsync(scripted,context,sequence,token);
            return true;
        }
        catch(InvalidDataException error)
        {
            await context.RecordResultAsync("LocalDungeonScriptedSettlementRejected",
                $"run={run.RunId}; victim={target}; reason={error.Message}; UI=NOT_OBSERVED");
            return false;
        }
    }
    private sealed class Handler(ILocalQuestCatalog quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var report=LocalDungeonPackets.ReadDeathReport(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalDungeonDeathCommand(report.ActorKey,report.ReportedOwnerKey,report.CompleteBody),token);
            var outcome=result.Outcome as LocalDungeonCombatOutcome??throw new ProtocolException("Unexpected delegated combat owner result");
            await context.RecordResultAsync("LocalDungeonCombat"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {Source=LocalDungeonCombatRules.Source,Version=outcome.ProvenanceVersion,outcome.Run.RunId,outcome.Actor,outcome.PassiveObjectCode,
                    report.ReportedOwnerKey,outcome.ExperienceAward,outcome.QuestChanged,outcome.Run.DungeonCleared,outcome.Reason,
                    DropRuleHash=outcome.DropRuleHash,Drops=outcome.Drops.Select(d=>new
                    {d.ObjectKey,d.SceneSlot,Template=d.Reward.Template?.TemplateId??d.Reward.Artifact?.TemplateId,Count=d.Reward.ItemCount,d.Reward.Gold,d.Reward.QualitySeed,d.Reward.Durability}),
                    ProjectedDropCount=outcome.Result==LocalDungeonCombatStatus.Accepted?outcome.Drops.Length:0,
                    Revision=outcome.Account.Selected?.Revision,outcome.DeathConflict,UI="NOT_OBSERVED"}));
            if(outcome.Result==LocalDungeonCombatStatus.Rejected)
            {
                // 通关后 ACT 电影仍可能为已补发 N38 的占位怪/小怪上报零行移除；此时
                // 死亡事实已冻结，普通 DeathRejected 会让客户端把它们重新立起来。
                // 只在这间冻结 Boss 房里把迟到报告折叠成同一条空掉落 N38。
                ushort lateActor=report.ActorKey<=ushort.MaxValue?(ushort)report.ActorKey:ushort.MaxValue;
                var cleared=outcome.Run;
                var lateRoom=cleared.Room??cleared.Definition?.Start;
                var lateCharacter=outcome.Account.Selected;
                bool cityLordLate=cleared is {DungeonCleared:true}&&cleared.Definition is {Id:15,MazeIndex:5}
                    &&lateRoom is not null&&lateCharacter is not null
                    &&LocalDungeonCombatRules.CityLordBossesDefeated(cleared,lateRoom)
                    &&!cleared.DeadActors.Contains(lateActor)
                    &&lateActor>=LocalDungeonNavigation.ActorBase(cleared with {Room=lateRoom})
                    &&lateActor<LocalDungeonNavigation.ActorBase(cleared with {Room=lateRoom})+lateRoom.Monsters.Length;
                if(cityLordLate)
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,38,packet.Sequence,
                        LocalDungeonDropPackets.DeathNotice(lateActor,[],lateCharacter!.Id)),token);
                else
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,39,packet.Sequence,
                        LocalDungeonPackets.DeathRejected(report.ActorKey)),token);
            }
            else await ProjectDeathAsync(outcome,quests,context,packet.Sequence,token);
            return new("LocalDungeonCombat"+outcome.Result,outcome.Reason);
        }
    }
    public static async ValueTask ProjectDeathAsync(LocalDungeonCombatOutcome outcome,ILocalQuestCatalog quests,RouteContext context,ushort sequence,CancellationToken token,bool drainPending=true)
    {
                if(outcome.Result is not (LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay))return;
                // Quest3205/3210/3258 scripts already emitted C39 followed by C33.
                // Their U32 templates are not U16 instance keys;
                // never truncate it into NOTI38 and delete an unrelated actor.
                // 宽被动对象（U32 模板码，没有 U16 实例 actor）不产生 N38 死亡通知：
                // 3425 的 109001851、3446 的 80454、3682 的 109000551、5947 的 109034854
                // 与旧 3205/3210/3258 同样只走任务投影，硬发 N38 会把无关 actor 删掉并断线。
                // Actor 0 是"无原生 actor 的脚本移除"（如剧情同伴移除）：N38 会要求
                // 活的 native actor key，硬发会协议异常并断线（同宽被动处理）。
                bool widePassive=outcome.Actor==0||LocalDungeonCombatRules.IsWidePassiveWire(outcome);
                var bodies=new List<(ushort Opcode,byte[] Body)>();
                if(!widePassive)bodies.Add((38,LocalDungeonDropPackets.DeathNotice(outcome.Actor,
                    outcome.Result==LocalDungeonCombatStatus.Accepted?outcome.Drops.Select(LocalDungeonDropsModule.Wire).ToArray():[],
                    outcome.Account.Selected!.Id)));
                else if(outcome.Result==LocalDungeonCombatStatus.Replay)
                    bodies.AddRange(LocalQuestsModule.ProjectionPackets(context.Session,outcome.Account.Selected!,outcome.Assets!,quests,inDungeon:true));
                if(LocalOculusModule.NamedDeathRooms(outcome,context.Session.Snapshot.Get<LocalOculusState>()) is {} namedRooms)
                    bodies.Add((1770,namedRooms));
                if(outcome.Result==LocalDungeonCombatStatus.Accepted)
                {
                    var character=outcome.Account.Selected!;var progress=character.Gameplay.Progression;
                    if(outcome.Run.Definition?.Watcher is not null)
                        bodies.Add((2087,LocalWatcherPackets.SyncGauge([new(character.Id,LocalWatcherGaugeRules.Read(character.Gameplay))])));
                    if(outcome.ExperienceAward>0||outcome.LeveledUp)
                    {
                        bodies.Add((37,LocalEntryModule.CharacterState(character)));
                        // Native NOTI37 applies the new level, SP/TP and fixed-skill
                        // refresh. That refresh rebuilds every skill object, and a
                        // rebuilt object carries the raw PVF [combo set] again, so
                        // the dark knight's combination bar comes back holding steps
                        // the character never learned (observed: root 118 returns as
                        // 46/8/77/107/68/82 while only the first four are owned).
                        // NOTI19 belongs to town/bootstrap, so trim the bar here with
                        // the same projection the town path uses.
                        bodies.AddRange(LocalSkillsModule.ComboProjection(character,context.SkillCatalog));
                    }
                    if(outcome.QuestChanged)bodies.AddRange(LocalQuestsModule.ProjectionPackets(context.Session,character,outcome.Assets!,quests,inDungeon:true));
                    if(outcome.Run.DungeonCleared&&outcome.Run.Definition?.Tournament is {} tournament)
                        bodies.Add((374,LocalTournamentPackets.ClearReward(tournament.RewardItem)));
                    if(outcome.Oculus is {Phase:LocalOculusPhase.Running,Coins:not null} party)
                        bodies.Add((1771,LocalOculusModule.RunningState(party)));
                    // Wisdom disables the result board, but native NOTI31 still
                    // advances the cleared scene. Only the new clear COMMIT
                    // projects this transition; a death replay cannot reopen it.
                    if(outcome.DungeonClearCommitted&&LocalRubyCurse.Supported(outcome.Run.Definition!.Id))
                        bodies.AddRange(LocalRubyProjection.Packets(outcome.Assets!,outcome.Run));
                    if(outcome.DungeonClearCommitted&&(outcome.Run.Definition?.Id is LocalWisdomRules.Dungeon or LocalWatcherRules.Dungeon or LocalWatcherRules.EndGuide||LocalRubyCurse.Supported(outcome.Run.Definition?.Id??0)))
                        bodies.Add((31,LocalDungeonSettlementPackets.Entry()));
                    // 光之城主：三只 63525 全灭即通关。ACT 结尾电影没有销毁的普通小怪
                    // 客户端不会自己上报死亡，服务端在通关 COMMIT 的同一批通知里补发
                    // 空掉落 N38，让本客户端与服务端同时把它们视为已清除。只作用于
                    // CityLordBossesDefeated 精确绑定的那间冻结 Boss 房。
                    if(outcome.DungeonClearCommitted&&outcome.Run.Definition is {} cityLordDefinition
                        &&(outcome.Run.Room??cityLordDefinition.Start) is {} cityLordRoom
                        &&LocalDungeonCombatRules.CityLordBossesDefeated(outcome.Run,cityLordRoom))
                    {
                        ushort cityLordFirst=LocalDungeonNavigation.ActorBase(outcome.Run with {Room=cityLordRoom});
                        for(int i=0;i<cityLordRoom.Monsters.Length;i++)
                        {
                            ushort cityLordActor=checked((ushort)(cityLordFirst+i));
                            if(outcome.Run.DeadActors.Contains(cityLordActor))continue;
                            bodies.Add((38,LocalDungeonDropPackets.DeathNotice(cityLordActor,[],character.Id)));
                        }
                    }
                }
                if(outcome.QuestItemsChanged)
                {
                    bodies.Add((13,LocalAssetsModule.BagPacket(outcome.Assets!)));
                    if(outcome.Result==LocalDungeonCombatStatus.Replay)
                        bodies.AddRange(LocalQuestsModule.ProjectionPackets(context.Session,outcome.Account.Selected!,outcome.Assets!,quests,inDungeon:true));
                }
                if(outcome.Result==LocalDungeonCombatStatus.Accepted&&outcome.PetGrowth is {} petGrowth)
                    bodies.Add((102,LocalPetGrowthPackets.Experience(petGrowth.Level,petGrowth.Mode,petGrowth.Experience)));
                // Build every body before writing; replay never recalculates EXP.
                var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,p.Opcode,sequence,p.Body,compressed:p.Opcode==356)).ToArray();
                foreach(var frame in frames)await context.SendAsync(frame,token);
                if(outcome.Result==LocalDungeonCombatStatus.Accepted&&LocalOperationHopeMission.NewlyCompleted(outcome.Run,outcome.Actor) is >0 and var mission)
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,33,sequence,
                        LocalQuestsPackets.Triggered(mission,0)),token);
                // Shared scenes publish their clear and lifecycle on the topology
                // owner. Their packet adapter cannot re-enter the solo executor.
                if(outcome.Run.SharedPartyGeneration!=Guid.Empty)return;
                if(outcome.Result==LocalDungeonCombatStatus.Accepted&&outcome.AbaddonMailId!=0)
                    await LocalAbaddonModule.ProjectMailAsync(outcome.Account,outcome.AbaddonMailId,context,sequence,token);
                if(drainPending&&context.Session.Snapshot.Get<LocalDungeonState>() is {} queued&&queued.RunId==outcome.Run.RunId)
                    foreach(ushort actor in queued.PendingBossCleanup.Keys.Order().ToArray())
                    {
                        var drained=await context.Session.SubmitAsync(new LocalDungeonDrainCleanupCommand(queued.RunId,actor),token);
                        var cleanup=drained.Outcome as LocalDungeonCombatOutcome??throw new ProtocolException("Unexpected deferred cleanup result");
                        await context.RecordResultAsync("LocalDungeonDeferredCleanup"+cleanup.Result,
                            $"run={cleanup.Run.RunId}; actor={actor}; reason={cleanup.Reason}; UI=NOT_OBSERVED");
                        if(cleanup.Result is not (LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay))break;
                        await ProjectDeathAsync(cleanup,quests,context,sequence,token,drainPending:false);
                    }
                // Wisdom's native dying movie can request its layer before C39.
                // Re-enter the same serial owner after the committed death and
                // its projection; preserve the original C45 response sequence.
                if(drainPending&&context.Session.Snapshot.Get<LocalDungeonState>() is {PendingWisdomLayer:{} pending} layerRun
                    &&layerRun.RunId==outcome.Run.RunId)
                {
                    var drained=await context.Session.SubmitAsync(new LocalDungeonDrainWisdomLayerCommand(layerRun.RunId,pending.Sequence),token);
                    var layer=drained.Outcome as LocalDungeonOutcome??throw new ProtocolException("Unexpected deferred Wisdom layer result");
                    await context.RecordResultAsync("LocalDungeonDeferredWisdomLayer"+layer.Result,
                        $"run={layer.Run.RunId}; sequence={pending.Sequence}; reason={layer.Reason}; UI=NOT_OBSERVED");
                    if(layer.Result==LocalDungeonStatus.RoomStarted)
                        await LocalDungeonFlow.SendRoomAsync(layer,context,pending.Sequence,token);
                }
                // Native117 can arrive before39. Re-enter the same serial owner
                // after the death COMMIT; never wait inside117 for a future kill.
                // The settlement executor consumes only a current bounded pending
                // confirmation and revalidates permanent clear/death receipts.
                if(outcome.Run.DungeonCleared&&LocalDungeonSettlementRules.CinematicClearSupported(outcome.Run))
                {
                    var clear=await context.Session.SubmitAsync(new LocalDungeonCinematicClearCommand(),token);
                    var settlement=clear.Outcome as LocalDungeonSettlementOutcome
                        ??throw new ProtocolException("Unexpected cinematic clear result");
                    await context.RecordResultAsync("LocalDungeonCinematicClear"+settlement.Result,settlement.Reason);
                    await LocalDungeonSettlementModule.ProjectConfirmationAsync(settlement,context,sequence,token);
                }
                // 战斗把房间清成"全非阻塞"时走同一条合成路径；纯空房没有死亡事件，
                // 由 op37 的 Loaded 路由补一次。两条路径都会跳过已有 pending 的情况。
                if(outcome.Run.DungeonCleared)
                    await TryScriptedSettlementAsync(context,sequence,quests,token);
                // 结尾电影把 Boss 房的阻塞怪全换成 dummy 销毁时（3243 暗精灵墓地这类），
                // 客户端不会发真实 Boss 的 C117，服务端按那条电影销毁收据自己合成确认。
                // 只认这一个精确形状：电影销毁来源 + 阻塞怪全是 dummy + Boss 坐标 + 无待确认。
                if(outcome.Result==LocalDungeonCombatStatus.Accepted&&outcome.Run.DungeonCleared
                    &&!outcome.Run.InCinematicLayer&&outcome.ProvenanceVersion==LocalDungeonCinematicDestroy.Version
                    &&(outcome.Run.Room??outcome.Run.Definition?.Start) is {} movieRoom
                    &&movieRoom.Monsters.Length>0&&movieRoom.Monsters.Any(m=>m.BlocksRoom)
                    &&movieRoom.Monsters.Where(m=>m.BlocksRoom).All(m=>m.Dummy)
                    &&outcome.Run.Definition is {} movieDefinition
                    &&movieRoom.X==movieDefinition.BossX&&movieRoom.Y==movieDefinition.BossY
                    &&outcome.Account.Selected is {} movieCharacter
                    &&context.Session.Snapshot.Get<LocalDungeonPendingConfirmationState>()?.Current(outcome.Account,outcome.Run)!=true)
                {
                    var movieBody=new byte[39];
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(movieBody,movieCharacter.Id);
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(movieBody.AsSpan(2),outcome.Actor);
                    try
                    {
                        var entry=await context.Session.SubmitAsync(new LocalDungeonBossConfirmationCommand(outcome.Actor,
                            movieCharacter.Id,System.Collections.Immutable.ImmutableArray.Create(movieBody)),token);
                        var scripted=entry.Outcome as LocalDungeonSettlementOutcome
                            ??throw new ProtocolException("Unexpected scripted settlement owner result");
                        await context.RecordResultAsync("LocalDungeonScriptedSettlement"+scripted.Result,
                            $"run={scripted.Run.RunId}; victim={scripted.ConfirmationActor}; reason={scripted.Reason}; UI=NOT_OBSERVED");
                        if(scripted.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay)
                            await LocalDungeonSettlementModule.ProjectConfirmationAsync(scripted,context,sequence,token);
                    }
                    catch(InvalidDataException error)
                    {
                        await context.RecordResultAsync("LocalDungeonScriptedSettlementRejected",
                            $"run={outcome.Run.RunId}; victim={outcome.Actor}; reason={error.Message}; UI=NOT_OBSERVED");
                    }
                }
                // 真实 Boss + dummy 控制器混合房（绿都格罗兹尼 3335 的 75067 + 75100）：
                // 击杀真 Boss 后客户端既不发 dummy 上报、也不发 C117。补发 dummy 的空掉落
                // N38 让它在本客户端也视为已清除，再用真 Boss 那条 DungeonCleared 收据
                // 合成原生确认进结算。诺伊佩拉 239 有专有契约，排除。
                if(outcome.Result==LocalDungeonCombatStatus.Accepted&&outcome.Run.DungeonCleared
                    &&outcome.ProvenanceVersion==LocalDungeonCombatRules.Version
                    &&outcome.Run.Definition is {} mixedDefinition
                    &&(outcome.Run.Room??mixedDefinition.Start) is {} mixedRoom
                    &&mixedDefinition.Id is not (100000194 or 100000325 or 239)
                    &&mixedRoom.X==mixedDefinition.BossX&&mixedRoom.Y==mixedDefinition.BossY
                    &&mixedRoom.Monsters.Any(m=>m.Type==3&&!m.Dummy)
                    &&mixedRoom.Monsters.Any(m=>m.Type==3&&m.Dummy))
                {
                    var mixedSnapshot=context.Session.Snapshot;
                    ushort mixedFirst=LocalDungeonNavigation.ActorBase(outcome.Run with {Room=mixedRoom});
                    int mixedClearIndex=outcome.Actor-mixedFirst;
                    if(mixedClearIndex>=0&&mixedClearIndex<mixedRoom.Monsters.Length
                        &&mixedRoom.Monsters[mixedClearIndex] is {Type:3,Dummy:false}
                        &&outcome.Account.Selected is {} mixedCharacter
                        &&mixedSnapshot.Get<LocalDungeonState>() is {} mixedRun
                        &&outcome.Assets is {} mixedAssets
                        &&mixedSnapshot.Get<LocalDungeonPendingConfirmationState>()?.Current(outcome.Account,mixedRun)!=true)
                    {
                        bool mixedClear;
                        try{mixedClear=LocalDungeonCombatRules.ReadCommittedDeath(outcome.Account,mixedAssets,mixedRun,mixedRoom,outcome.Actor).DungeonCleared;}
                        catch(InvalidDataException){mixedClear=false;}
                        if(mixedClear)
                        {
                            for(int i=0;i<mixedRoom.Monsters.Length;i++)
                            {
                                if(mixedRoom.Monsters[i] is not {Type:3,Dummy:true})continue;
                                ushort dummyActor=checked((ushort)(mixedFirst+i));
                                if(mixedRun.DeadActors.Contains(dummyActor))continue;
                                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,38,
                                    sequence,LocalDungeonDropPackets.DeathNotice(dummyActor,[],mixedCharacter.Id)),token);
                            }
                            var mixedBody=new byte[39];
                            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(mixedBody,mixedCharacter.Id);
                            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(mixedBody.AsSpan(2),outcome.Actor);
                            try
                            {
                                var entry=await context.Session.SubmitAsync(new LocalDungeonBossConfirmationCommand(outcome.Actor,
                                    mixedCharacter.Id,System.Collections.Immutable.ImmutableArray.Create(mixedBody)),token);
                                var mixed=entry.Outcome as LocalDungeonSettlementOutcome
                                    ??throw new ProtocolException("Unexpected mixed dummy boss settlement result");
                                await context.RecordResultAsync("LocalDungeonMixedDummySettlement"+mixed.Result,
                                    $"run={mixed.Run.RunId}; victim={outcome.Actor}; reason={mixed.Reason}; UI=NOT_OBSERVED");
                                if(mixed.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay)
                                    await LocalDungeonSettlementModule.ProjectConfirmationAsync(mixed,context,sequence,token);
                            }
                            catch(InvalidDataException error)
                            {
                                await context.RecordResultAsync("LocalDungeonMixedDummySettlementRejected",
                                    $"run={outcome.Run.RunId}; victim={outcome.Actor}; reason={error.Message}; UI=NOT_OBSERVED");
                            }
                        }
                    }
                }
                var committed=context.Session.Snapshot;
                if(outcome.Run.DungeonCleared && committed.Get<LocalAccountSnapshot>() is {} committedAccount
                    && committed.Get<LocalDungeonState>() is {} committedRun
                    && committed.Get<LocalDungeonPendingConfirmationState>()?.Current(committedAccount,committedRun)==true)
                {
                    var confirmation=await context.Session.SubmitAsync(new LocalDungeonTryConfirmPendingCommand(),token);
                    var settlement=confirmation.Outcome as LocalDungeonSettlementOutcome
                        ??throw new ProtocolException("Unexpected pending confirmation owner result");
                    await context.RecordResultAsync("LocalDungeonPendingConfirmation"+settlement.Result,
                        $"run={settlement.Run.RunId}; victim={settlement.ConfirmationActor}; reason={settlement.Reason}; UI=NOT_OBSERVED");
                    var current=context.Session.Snapshot;
                    if(settlement.Result==LocalDungeonSettlementStatus.PersistenceFailure && current.Active
                        && current.Get<LocalAccountSnapshot>() is {} account
                        && current.Get<LocalDungeonState>() is {} run
                        && current.Get<LocalDungeonPendingConfirmationState>()?.Current(account,run)==true)
                        // Only a known failed entry write can reach this result.
                        // Keep the already committed death and pending input so
                        // an exact39 replay can retry the entry. Unknown COMMIT
                        // faults SubmitAsync and retires the owner before here.
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,115,sequence,
                            LocalDungeonSettlementPackets.ConfirmationRejected()),token);
                    else if(settlement.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay
                        or LocalDungeonSettlementStatus.LeaseLost or LocalDungeonSettlementStatus.PersistenceFailure
                        or LocalDungeonSettlementStatus.Rejected)
                        await LocalDungeonSettlementModule.ProjectConfirmationAsync(settlement,context,sequence,token);
                }
    }
}
