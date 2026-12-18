using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalQuestQuestionModule(ILocalQuestCatalog quests)
{
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:33}
                ?new(route.Key,new Handler(quests,route.Value)):route;
    }
    private sealed class Handler(ILocalQuestCatalog quests,IFrameHandler ordinary):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ushort id=LocalQuestQuestionPackets.ReadCandidateId(packet.Body);
            if(quests.Get(id)?.Kind!=LocalQuestKind.Question)return await ordinary.HandleAsync(packet,context,token);
            var dto=LocalQuestQuestionPackets.ReadAnswer(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalQuestAnswerCommand(dto.Id,dto.Answer),token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Unexpected question owner result");
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Question account lease lost");
            await context.RecordResultAsync("LocalQuestAnswer"+outcome.Result,JsonSerializer.Serialize(new
                {outcome.QuestId,Answer=dto.Answer,outcome.Reason,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.QuestReply==LocalQuestReply.Suppressed)return new("LocalQuestAnswerReplaySuppressed");
            byte[] body=outcome.Result is LocalGameplayStatus.Rejected or LocalGameplayStatus.PersistenceFailure
                ?LocalQuestsPackets.Rejected(outcome.Error):LocalQuestsPackets.Triggered(outcome.QuestId,outcome.Remaining);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,33,packet.Sequence,body),token);
            return new("LocalQuestAnswer"+outcome.Result,outcome.Reason);
        }
    }
}
