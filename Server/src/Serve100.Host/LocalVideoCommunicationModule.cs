using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 斯曼工业基地「视频通信装置」：点击米娅·里克特通话时，客户端会发 class1
/// opcode 194（老流程）或空体 467（确认/菜单），服务端没有原生实现时完全无回复
/// （表现为“点通话/确认没反应”）。原生表现应由服务端创建蓝色区域的投影 NPC，
/// 点击投影再完成见面任务；目前协议细节未破解，这里先按“远程见面任务”直接
/// 走普通见面回调+任务完成事务，保证主线可以继续（投影表现后续再补）。
/// 远端 NPC 的见面任务形如 [meet npc] 2000/2001（梅尔文/皇女艾丽婕），由 [go guide]
/// 指向 14/1 的米娅通信器。但“MeetNpc + 单个 2xxx + 无材料”这个形状本身过宽，其它
/// 远程见面任务也可能撞上，因此只放行经过核对的任务连接（前置）、目标 NPC 与资源形状
/// 三元白名单：3734→梅尔文(2000)/前置 3733，3741→皇女艾丽婕(2001)/前置 3740。
/// </summary>
public sealed class LocalVideoCommunicationModule(ILocalQuestCatalog quests)
{
    public const ushort Opcode=194;
    // 同一视频通信装置的菜单/确认交互在新客户端会先发空体 class1 467；
    // 362 + 5 * tailCount 字节正文的 class1 194 是客户端周期性能遥测上报，走 LocalClientReport 只读观察。
    public const ushort MenuOpcode=467;
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        bool wrapped=false;
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,Opcode);
        foreach(var route in routes)
        {
            if(route.Key==key){wrapped=true;yield return new(key,new Handler(quests,route.Value));}
            else yield return route;
        }
        if(!wrapped)yield return new(key,new Handler(quests,LocalClientReportModule.CreateHandler()));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,MenuOpcode),new Handler(quests,null));
    }
    /// <summary>
    /// 视频通信器只处理“斯曼工业基地 14/1 米娅·里克特视频通信装置”的原生远程见面主线，
    /// 且任务连接（前置 3733/3740）、目标 NPC（2000 梅尔文 / 2001 皇女艾丽婕）与资源形状
    /// （epic 主线、单行目标、无材料/奖励/子任务/觉醒奖励/目的地）三项必须同时精确匹配。
    /// 其它 MeetNpc 任务一律不认，避免通信器变成通用任务完成入口（PR #154 评审意见）。
    /// </summary>
    public static bool IsVideoCallQuest(LocalQuestDefinition? quest)
    {
        if(quest is not {UnsupportedReason:null,Kind:LocalQuestKind.MeetNpc,Subtype:-1,Grade:"epic",Parent:0}
            ||!quest.Materials.IsEmpty||!quest.Rewards.IsEmpty||!quest.Children.IsEmpty
            ||quest.AwakeningAward is not null||!quest.DestinationDungeons.IsEmpty
            ||quest.Data.Length!=1||quest.Required.Length!=1||quest.Required[0].Length!=1)return false;
        var (npc,previous)=quest.Id switch{3734=>(2000,3733),3741=>(2001,3740),_=>(-1,-1)};
        return npc>=0&&quest.Data[0]==npc&&quest.Required[0][0]==previous;
    }
    // 远程视频通话的见面任务：只认任务连接/目标 NPC/资源形状白名单内的进行中任务。
    private static LocalQuestDefinition? FindCall(LocalCharacter character,ILocalQuestCatalog catalog)
    {
        foreach(var (id,active) in character.Gameplay.Quests.Active)
        {
            var q=catalog.Get(id);
            if(!IsVideoCallQuest(q))continue;
            if(active.Remaining.IsDefault||active.Remaining[0]==0&&!active.NpcMet)continue;
            return q;
        }
        return null;
    }
    private sealed class Handler(ILocalQuestCatalog quests,IFrameHandler? reportHandler) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==Opcode&&packet.Body.Length>=64)
                return await (reportHandler??LocalClientReportModule.CreateHandler()).HandleAsync(packet,context,token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var character=account?.Selected;
            if(character is null||account!.Phase!=LocalEntryPhase.TownReady)
                return new("LocalVideoCommunicationRejected","Video call requires a ready town character");
            var call=FindCall(character,quests);
            if(call is null)
                return new("LocalVideoCommunicationRejected","Video call requires an active remote-meet objective");
            ushort questId=call.Id;
            var trigger=await context.Session.SubmitAsync(new LocalQuestTriggerCommand(questId,0,0),token);
            var triggerOutcome=trigger.Outcome as LocalGameplayOutcome
                ??throw new ProtocolException("Video call trigger returned an unexpected owner result");
            if(triggerOutcome.Result==LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Video call owner lease lost");
            triggerOutcome.Account.Selected!.Gameplay.Quests.Active.TryGetValue(questId,out var active);
            if(active is null||active.Remaining.IsDefault||active.Remaining[0]!=0
                ||triggerOutcome.Result is LocalGameplayStatus.Rejected or LocalGameplayStatus.PersistenceFailure)
            {
                await context.RecordResultAsync("LocalVideoCommunicationRejected",
                    $"opcode={packet.Opcode}; quest={questId}; phase=trigger; result={triggerOutcome.Result}; reason={triggerOutcome.Reason}; UI=NOT_OBSERVED");
                return new("LocalVideoCommunicationRejected",triggerOutcome.Reason);
            }
            var complete=await context.Session.SubmitAsync(new LocalQuestCompleteCommand(questId),token);
            var outcome=complete.Outcome as LocalGameplayOutcome
                ??throw new ProtocolException("Video call completion returned an unexpected owner result");
            await context.RecordResultAsync("LocalVideoCommunication"+outcome.Result,
                $"opcode={packet.Opcode}; quest={questId}; character={outcome.Account.Selected?.Id}; revision={outcome.Account.Selected?.Revision}; reason={outcome.Reason}; UI=NOT_OBSERVED");
            if(outcome.Result is LocalGameplayStatus.LeaseLost)throw new ProtocolException("Video call owner lease lost");
            bool done=outcome.Result is LocalGameplayStatus.Completed or LocalGameplayStatus.Unchanged
                &&outcome.Account.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault(questId)!=0;
            if(!done)return new("LocalVideoCommunicationRejected",outcome.Reason);
            var characterAfter=outcome.Account.Selected!;
            await new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync)
                .ProjectAsync(context,packet.Sequence,characterAfter,outcome.Assets!,token);
            return new("LocalVideoCommunicationCompleted",null);
        }
    }
}
