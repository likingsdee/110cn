using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalQuestsModule(ILocalQuestCatalog quests,
    Func<RouteContext,ushort,LocalAccountSnapshot,LocalAssetsSnapshot,CancellationToken,ValueTask> assetsProjection,ILocalExpertJobCatalog? expertJobs=null)
{
    private const ushort OpeningQuest=3145;
    private readonly ILocalQuestCatalog _quests=quests;
    private readonly ILocalExpertJobCatalog? _expertJobs=expertJobs;
    private readonly Func<RouteContext,ushort,LocalAccountSnapshot,LocalAssetsSnapshot,CancellationToken,ValueTask> _assetsProjection=assetsProjection;
    // At most one original C31 per connection. Only the packet reply is
    // deferred here; acceptance still runs in the GameSession owner.
    private readonly ConditionalWeakTable<GameSession,DeferredOpeningAccept> _openingAccepts=new();
    // One bounded encoding per live session, shared with battle projections.
    // The cache contains immutable bodies only and never records delivery success.
    private static readonly ConditionalWeakTable<GameSession,LocalQuestProjectionCache> Projections=new();
    private sealed record DeferredOpeningAccept(Guid Owner,long Epoch,ushort Character,long Selection,ushort Sequence)
    {
        public bool Current(LocalAccountSnapshot account,LocalChannelState channel)
            =>Owner==account.OwnerGuid&&Epoch==account.Epoch&&Character==account.Selected?.Id
                &&channel.Kind==LocalChannelKind.Town&&Selection==channel.SelectionGeneration;
    }
    private bool DeferOpeningAccept(RouteContext context,ushort sequence)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>() is not {Selected:{Gameplay.Initialized:true} character} account
            ||!LocalEntryRules.Owns(account,context.Session.Id)
            ||snapshot.Get<LocalChannelState>() is not {Kind:LocalChannelKind.Town} channel)return false;
        bool beforeTown=account.Phase is LocalEntryPhase.Selected or LocalEntryPhase.TownLoading;
        if(_openingAccepts.TryGetValue(context.Session,out var pending)&&pending.Current(account,channel))
            return beforeTown||LocalTutorialRules.Pending(character);
        if(!beforeTown||character.Level!=1
            ||snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||character.Gameplay.Quests.Active.ContainsKey(OpeningQuest)
            ||character.Gameplay.Quests.Cleared.GetValueOrDefault(OpeningQuest)!=0
            ||_quests.Get(OpeningQuest) is not {Grade:"epic",Parent:0,UnsupportedReason:null})return false;
        _openingAccepts.Remove(context.Session);
        _openingAccepts.Add(context.Session,new(account.OwnerGuid,account.Epoch,character.Id,channel.SelectionGeneration,sequence));
        return true;
    }
    internal async ValueTask AcceptDeferredOpeningQuestAsync(RouteContext context,CancellationToken token)
    {
        if(!_openingAccepts.TryGetValue(context.Session,out var pending))return;
        var snapshot=context.Session.Snapshot;
        var account=snapshot.Get<LocalAccountSnapshot>();
        if(account is null||!LocalEntryRules.Owns(account,context.Session.Id)
            ||snapshot.Get<LocalChannelState>() is not {} channel||!pending.Current(account,channel))
        {
            _openingAccepts.Remove(context.Session);
            return;
        }
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{Gameplay.Initialized:true} character}
            ||LocalTutorialRules.Pending(character)
            ||snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return;
        _openingAccepts.Remove(context.Session);
        await context.RecordResultAsync("LocalQuestsDeferredReady",$"quest={OpeningQuest}; requestSequence={pending.Sequence}");
        await Handler.ExecuteAsync(this,31,pending.Sequence,new LocalQuestAcceptCommand(OpeningQuest),context,token);
    }
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> entryRoutes)
    {
        foreach(var route in entryRoutes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:31}
                ?new(route.Key,new Handler(this)):route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
                ?new(route.Key,new Projection(this,route.Value)):route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:35 or 623 or 36 or 1418}
                ?new(route.Key,new ArrivalProjection(this,route.Value)):route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:1715}
                ?new(route.Key,new DailyRefreshProjection(this,route.Value)):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1261),new ManualHandler(this));
        foreach(ushort opcode in new ushort[]{32,33,34})yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(this));
        foreach(ushort opcode in new ushort[]{1422,1449})yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new PastHandler(this));
    }
    private sealed class ManualHandler(LocalQuestsModule module):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalEntryPackets.ReadEmptyRequest(packet.Body);
            var effect=await context.Session.SubmitAsync(new LocalDuelTrainingManualCommand(),token);
            var outcome=effect.Outcome as LocalGameplayOutcome??throw new ProtocolException("Unexpected training manual owner result");
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Training manual owner expired");
            if(outcome.Result==LocalGameplayStatus.Progressed&&outcome.Assets is {} assets)
            {
                await module._assetsProjection(context,packet.Sequence,outcome.Account,assets,token);
                await module.ProjectAsync(context,packet.Sequence,outcome.Account.Selected!,assets,token);
            }
            // No ACK1261 consumer is verified for this native empty request.
            await context.RecordResultAsync("LocalDuelManual"+outcome.Result,outcome.Reason??"Committed manual and stage projection; UI=NOT_OBSERVED");
            return new("LocalDuelManual"+outcome.Result,outcome.Reason);
        }
    }
    private sealed class PastHandler(LocalQuestsModule module) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool preview=packet.Opcode==1422;uint target=0;
            if(preview)target=LocalPastQuestsPackets.ReadPreview(packet.Body);
            else LocalPastQuestsPackets.ReadComplete(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalPastQuestsCommand(preview,target),token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Unexpected past quest owner result");
            await context.RecordResultAsync("LocalPastQuests"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {Preview=preview,Target=target,outcome.Reason,Revision=outcome.Account.Selected?.Revision,
                    Cleared=outcome.Account.Selected?.Gameplay.Quests.Cleared.Count,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Past quest account lease lost");
            bool success=outcome.Result is LocalGameplayStatus.Unchanged or LocalGameplayStatus.Completed;
            if(preview)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1422,packet.Sequence,LocalPastQuestsPackets.PreviewResult(success)),token);
            else if(success&&outcome.Account.Selected is {} character&&outcome.Assets is {} assets)
            {
                // 1449 has no registered command-result consumer. Publish the
                // committed flags before rebuilding the active/manual views.
                foreach(var projected in ProjectionPackets(character,assets,module._quests).OrderBy(p=>p.Opcode==356?0:1))
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projected.Opcode,packet.Sequence,
                        projected.Body,compressed:projected.Opcode==356),token);
            }
            return new("LocalPastQuests"+outcome.Result,outcome.Reason);
        }
    }
    private sealed class ArrivalProjection(LocalQuestsModule module,IFrameHandler entry) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var result=await entry.HandleAsync(packet,context,token);
            var after=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(result.Outcome is not ("LocalEntryPositionSaved" or "LocalEntryMotionSaved" or "LocalEntryTownAreaChanged" or "LocalEntryRoomReturned")
                ||before?.Selected is not {} prior||after?.Selected is not {} current
                ||before.OwnerGuid!=after.OwnerGuid||before.Epoch!=after.Epoch||prior.Id!=current.Id)return result;
            foreach(var quest in LocalQuestTownRange.Eligible(current,module._quests))
            {
                var active=current.Gameplay.Quests.Active[quest.Id];
                if(!LocalQuestTownRange.HasArrival(active,quest)
                    ||prior.Gameplay.Quests.Active.TryGetValue(quest.Id,out var old)&&LocalQuestTownRange.HasArrival(old,quest))continue;
                // Native CMD33 applies a single active remaining value and opens
                // the range completion path. Publish once, after the motion COMMIT.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,33,packet.Sequence,
                    LocalQuestsPackets.Triggered(quest.Id,0)),token);
                await context.RecordResultAsync("LocalQuestTownRangeArrived",System.Text.Json.JsonSerializer.Serialize(new
                    {QuestId=quest.Id,current.Town,current.Area,current.X,current.Y,current.Revision,SourceOpcode=packet.Opcode,ClientUI="NOT_OBSERVED"}));
            }
            // 城镇移动/回房时再补一次：隐藏子任务的完成按钮常常要等一次位置变更才恢复。
            if(after.Phase==LocalEntryPhase.TownReady&&context.Session.Snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle})
            {
                await module.RefreshDailyAsync(context,packet.Sequence,token,checkRaid:result.Outcome=="LocalEntryRoomReturned");
                await AutoCompleteSatisfiedDeliveryChildren(module,context,packet.Sequence,token);
            }
            return result;
        }
    }
    // Delivery/clear-map children of a joint [quest clear] parent can finish their
    // server-owned objective without the client ever sending the hidden child's
    // completion. Complete the child and its parent together on town readiness
    // (3466/3475/3521/3525/3640 observed stuck at 0/1 or a dead 完成 button).
    private static async ValueTask AutoCompleteSatisfiedDeliveryChildren(LocalQuestsModule module,RouteContext context,
        ushort sequence,CancellationToken token)
    {
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var assets=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        if(account?.Selected is not {} character||assets is null)return;
        // At most one child is attempted per update. Keep the catalog's ascending ID priority.
        foreach(ushort activeId in character.Gameplay.Quests.Active.Keys.Order())
        {
            if(module._quests.Get(activeId) is not {Parent:not 0} quest)continue;
            bool delivery=quest.Kind is LocalQuestKind.Seeking or LocalQuestKind.ClearMap;
            bool npcHandIn=quest.Kind==LocalQuestKind.SeekAndMeetNpc;
            if(!delivery&&!npcHandIn)continue;
            if(module._quests.Get(quest.Parent) is not {Kind:LocalQuestKind.QuestClear,Subtype:2} parent)continue;
            // 副本内 NPC 交材料的末子(如3640→3688)：回城时目标已完成(NpcMet+材料持有)，
            // 客户端常常不会自己发完成请求，这里按同一完成事务补交并连父任务完成。
            if(npcHandIn&&!LocalQuestsRules.IsDungeonNpcHandInParent(parent,module._quests))continue;
            uint remaining;
            try{remaining=LocalQuestsRules.Remaining(character,assets,quest,module._quests);}
            catch(InvalidDataException){continue;}
            if(remaining!=0)continue;
            foreach(ushort id in new[]{quest.Id,parent.Id})
            {
                try
                {
                    var result=await context.Session.SubmitAsync(new LocalQuestCompleteCommand(id),token);
                    var outcome=result.Outcome as LocalGameplayOutcome;
                    if(outcome is null)break;
                    await context.RecordResultAsync("LocalQuestsTownAutoComplete"+outcome.Result,
                        $"quest={id}; reason={outcome.Reason}; UI=NOT_OBSERVED");
                    if(outcome.Result!=LocalGameplayStatus.Completed||outcome.Account.Selected is not {} nextCharacter
                        ||outcome.Assets is not {} nextAssets)break;
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,34,sequence,
                        LocalQuestsPackets.Completed(id,outcome.ExperienceAward)),token);
                    await module.ProjectAsync(context,sequence,nextCharacter,nextAssets,token);
                    await module._assetsProjection(context,sequence,outcome.Account,nextAssets,token);
                }
                catch(InvalidDataException error)
                {
                    await context.RecordResultAsync("LocalQuestsTownAutoCompleteRejected",
                        $"quest={id}; reason={error.Message}; UI=NOT_OBSERVED");
                    break;
                }
            }
            break;
        }
    }
    private sealed class Projection(LocalQuestsModule module,IFrameHandler entry) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await entry.HandleAsync(packet,context,token);
            // Each supported channel rebuilds the native task book. Publish the
            // existing completed flags so client-side entry checks see the same facts.
            if((LocalEntryModule.IsInitialTownProjection(result)||result.Outcome is "LocalEntryDuelLoading" or "LocalEntrySpecialLobbyLoading")
                && context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:{} character}
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
                await module.ProjectAsync(context,packet.Sequence,character,assets,token);
            // Quest interactions require a READY town：在 Loading 阶段提交完成命令会被
            // "Quest interactions require a ready town" 拒掉（3466 实测），所以自动完成
            // 放到 TownReady 这一刻。
            if(result.Outcome is "LocalEntryTownReady" or "LocalEntryTownEntered")
            {
                await module.RefreshDailyAsync(context,packet.Sequence,token,checkRaid:true);
                await module.AcceptDeferredOpeningQuestAsync(context,token);
                await AutoCompleteSatisfiedDeliveryChildren(module,context,packet.Sequence,token);
            }
            else if(result.Outcome=="LocalTutorialCompleted")
                await module.AcceptDeferredOpeningQuestAsync(context,token);
            return result;
        }
    }
    private sealed class DailyRefreshProjection(LocalQuestsModule module,IFrameHandler entry) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await entry.HandleAsync(packet,context,token);
            if(result.Outcome=="LocalPing")await module.RefreshDailyAsync(context,packet.Sequence,token);
            return result;
        }
    }
    private async ValueTask RefreshDailyAsync(RouteContext context,ushort sequence,CancellationToken token,bool checkRaid=false)
    {
        var snapshot=context.Session.Snapshot;
        var account=snapshot.Get<LocalAccountSnapshot>();
        if(account?.Selected is not {Gameplay.Initialized:true} selected
            ||!LocalAssetsRules.CanMove(account,snapshot.Get<LocalDungeonState>(),snapshot.Get<LocalTownRecovery>()))return;
        var prior=selected.Gameplay.Quests;
        checkRaid=prior.Active.ContainsKey(8746)&&(checkRaid||LocalSirocoQuestRules.HasNewSettlement(account,
            snapshot.Get<LocalRaidSharedPlayerProjection>(),snapshot.Get<LocalChannelState>()));
        if(!checkRaid&&(prior.DailyDay==0||prior.DailyDay>=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)))return;
        var result=await context.Session.SubmitAsync(new LocalDailyQuestRefreshCommand(checkRaid),token);
        if(result.Outcome is not LocalGameplayOutcome outcome)throw new ProtocolException("Unexpected daily quest owner result");
        if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Daily quest account lease lost");
        if(outcome.Result is LocalGameplayStatus.Rejected or LocalGameplayStatus.PersistenceFailure)
            await context.RecordResultAsync("LocalDailyQuests"+outcome.Result,outcome.Reason??"Daily quest refresh failed");
        if(outcome is {Result:LocalGameplayStatus.Initialized,Account.Selected:{} character,Assets:{} assets}
            &&(character.Gameplay.Quests.Cleared.Count!=prior.Cleared.Count||checkRaid))
            await ProjectAsync(context,sequence,character,assets,token);
    }
    private sealed class Handler(LocalQuestsModule module) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command;
            if(packet.Opcode==31)command=new LocalQuestAcceptCommand(LocalQuestsPackets.ReadId(packet.Body,31));
            else if(packet.Opcode==32)command=new LocalQuestAbandonCommand(LocalQuestsPackets.ReadId(packet.Body,32));
            else if(packet.Opcode==33){var dto=LocalQuestsPackets.ReadTrigger(packet.Body);command=new LocalQuestTriggerCommand(dto.Id,dto.Trigger,dto.Increment){HasExplicitTrigger=dto.HasExplicitTrigger};}
            else{var dto=LocalQuestsPackets.ReadComplete(packet.Body);command=new LocalQuestCompleteCommand(dto.Id,dto.Selection,dto.Multiplier,dto.Tail);}
            if(command is LocalQuestAcceptCommand {Id:OpeningQuest}&&module.DeferOpeningAccept(context,packet.Sequence))
                return new("LocalQuestsDeferred","Opening quest waits for a ready town");
            return await ExecuteAsync(module,packet.Opcode,packet.Sequence,command,context,token);
        }
        internal static async ValueTask<RouteResult> ExecuteAsync(LocalQuestsModule module,ushort opcode,ushort sequence,
            SessionCommand command,RouteContext context,CancellationToken token)
        {
            var result=await context.Session.SubmitAsync(command,token);var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Unexpected quest owner result");
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            bool inDungeon=run is {Phase:LocalDungeonPhase.Ready}&&run.Current(outcome.Account);
            var progress=outcome.Account.Selected?.Gameplay.Progression;
            await context.RecordResultAsync("LocalQuests"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {outcome.QuestId,outcome.Reason,outcome.Error,outcome.Remaining,outcome.ExperienceAward,QuestReply=outcome.QuestReply.ToString(),
                Revision=outcome.Account.Selected?.Revision,Level=outcome.Account.Selected?.Level,
                TotalExperience=progress?.Experience,Sp=progress?.Sp,Tp=progress?.Tp,
                RunId=run?.RunId,DungeonPhase=run?.Phase.ToString(),ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Quest account lease lost");
            if(outcome.QuestReply==LocalQuestReply.Suppressed)
                return new(opcode==33?"LocalQuestsTriggerReplaySuppressed":"LocalQuestsAcceptReplaySuppressed",outcome.Reason);
            var awakening=opcode==34&&outcome.Result==LocalGameplayStatus.Completed
                ?module._quests.Get(outcome.QuestId)?.AwakeningAward:null;
            byte expertJob=opcode==34&&outcome.Result==LocalGameplayStatus.Completed?module._quests.Get(outcome.QuestId)?.ExpertJobAward??0:(byte)0;
            byte[] body=outcome.Result is LocalGameplayStatus.Rejected or LocalGameplayStatus.PersistenceFailure?LocalQuestsPackets.Rejected(outcome.Error)
                :opcode switch {31=>LocalQuestsPackets.Accepted(outcome.QuestId,outcome.Remaining,
                    LocalQuestAcceptanceItems.Project(module._quests.Get(outcome.QuestId)??throw new ProtocolException("Accepted quest is absent"),
                        outcome.Assets??throw new ProtocolException("Accepted quest assets are absent"))
                        .Select(i=>new LocalQuestAcceptItemWire(i.Slot,i.Template,i.Count)).ToArray()),32=>LocalQuestsPackets.Abandoned(outcome.QuestId),
                    33=>LocalQuestsPackets.Triggered(outcome.QuestId,outcome.Remaining),
                    34 when expertJob!=0=>LocalExpertJobPackets.QuestCompleted(outcome.QuestId,outcome.ExperienceAward,expertJob,
                        LocalSkillsModule.PageRows(outcome.Account.Selected!.Gameplay,0),LocalSkillsModule.PageRows(outcome.Account.Selected.Gameplay,1)),
                    34 when awakening is not null=>LocalQuestsPackets.AwakeningCompleted(outcome.QuestId,outcome.ExperienceAward,awakening.Stage,
                        outcome.Account.Selected!.Gameplay.Skills.Select(row=>new LocalSkillWireRow(row.Slot,row.Id,row.Level)).ToArray()),
                    34 when module._quests.Get(outcome.QuestId) is {Id:2674,Kind:LocalQuestKind.DuelTraining,TpAward:2}=>LocalQuestsPackets.TrainingCompleted(outcome.QuestId,outcome.ExperienceAward),
                    34=>LocalQuestsPackets.Completed(outcome.QuestId,outcome.ExperienceAward),_=>throw new ProtocolException("Unregistered quest opcode")};
            bool growthSent=false;
            ValueTask SendGrowth(LocalCharacter character)=>context.SendAsync(PacketCodec.EncodeGame(
                PacketDirection.ServerToClient,0,37,sequence,LocalEntryModule.CharacterState(character)),token);
            async ValueTask SendActor(LocalCharacter character)
            {
                var actor=LocalEntryModule.View(character);
                if(!growthSent&&outcome.Result==LocalGameplayStatus.Completed&&LocalEntryModule.CrossedMasteryLevel(actor,outcome.ExperienceAward))
                {
                    await SendGrowth(character);
                    growthSent=true;
                }
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,sequence,
                    LocalActorProjection.Mode0(context,actor)),token);
            }
            if(awakening is not null||expertJob!=0)
            {
                // ACK34 kind2 reads the current player grow, then applies two skill
                // presets. Publish committed grow and SP/TP before this consumer runs.
                await SendActor(outcome.Account.Selected!);
                await LocalSkillsModule.ProjectAsync(context,sequence,outcome.Account.Selected!,token);
            }
            if(expertJob!=0)await LocalExpertJobModule.ProjectAsync(context,sequence,outcome.Account.Selected!,token,module._expertJobs);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,sequence,body),token);
            if(outcome.QuestReply==LocalQuestReply.FullProjection && outcome.Assets is {} assets&&outcome.Result is not (LocalGameplayStatus.Rejected or LocalGameplayStatus.PersistenceFailure))
            {
                await module.ProjectAsync(context,sequence,outcome.Account.Selected!,assets,token);
                if(outcome.Result==LocalGameplayStatus.Accepted&&module._quests.Get(outcome.QuestId) is {AcceptItems.IsEmpty:false})
                    await module._assetsProjection(context,sequence,outcome.Account,assets,token);
                if(outcome.Result==LocalGameplayStatus.Completed)
                {
                    if(inDungeon)
                    {
                        var character=outcome.Account.Selected!;var growth=character.Gameplay.Progression;
                        // Native NOTI37 applies cumulative EXP, level and SP/TP
                        // without rebuilding an actor or skill table in the room.
                        if(!growthSent)await SendGrowth(character);
                        await LocalSkillsModule.PublishCombinationsAsync(context,sequence,character,context.SkillCatalog,token);
                    }
                    else if(awakening is null)
                    {
                        await LocalSkillsModule.ProjectAsync(context,sequence,outcome.Account.Selected!,token);
                        await SendActor(outcome.Account.Selected!);
                    }
                    // The assets module owns complete bag/worn/wallet projections.
                    await module._assetsProjection(context,sequence,outcome.Account,assets,token);
                    if(!inDungeon&&!growthSent&&outcome.Account.Selected is {} capped
                        &&capped.Gameplay.Progression.ExperiencePresentation is {} questPolicy&&capped.Level>=questPolicy.MaximumLevel)
                        await SendGrowth(capped);
                }
            }
            if(outcome.Result is LocalGameplayStatus.Progressed or LocalGameplayStatus.Completed&&inDungeon
                &&module._quests.Get(outcome.QuestId) is {Kind:LocalQuestKind.Cinematic})
                await LocalDungeonCombatModule.TryCinematicMovieSettlementAsync(context,sequence,module._quests,token,questCallback:true);
            return new("LocalQuests"+outcome.Result,outcome.Reason);
        }
    }
    public async ValueTask ProjectAsync(RouteContext context,ushort sequence,LocalCharacter character,LocalAssetsSnapshot assets,CancellationToken token)
    {
        bool inDungeon=context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready};
        foreach(var packet in ProjectionPackets(context.Session,character,assets,_quests,inDungeon))
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,packet.Opcode,sequence,packet.Body,compressed:packet.Opcode==356),token);
    }
    public static (ushort Opcode,byte[] Body)[] ProjectionPackets(LocalCharacter character,LocalAssetsSnapshot assets,ILocalQuestCatalog quests,bool inDungeon=false)
        =>new LocalQuestProjectionCache().Build(character,assets,quests,inDungeon);
    public static (ushort Opcode,byte[] Body)[] ProjectionPackets(GameSession session,LocalCharacter character,
        LocalAssetsSnapshot assets,ILocalQuestCatalog quests,bool inDungeon=false)
        =>Projections.GetValue(session,static _=>new()).Build(character,assets,quests,inDungeon);
}
