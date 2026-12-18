using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalLevelTicketModule(ILocalQuestCatalog quests)
{
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,410),new Handler(quests));
    }
    private sealed class Handler(ILocalQuestCatalog quests):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var use=LocalLevelTicketPackets.Read(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalLevelTicketCommand(packet.Sequence,use.Slot,use.List),token);
            var outcome=result.Outcome as LocalLevelTicketOutcome??throw new ProtocolException("Level ticket owner omitted its result");
            if(outcome.Result==LocalExperienceItemStatus.LeaseLost)throw new ProtocolException("Level ticket owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body,bool Compressed)>
                {(1,410,outcome.Result==LocalExperienceItemStatus.Used
                    ?LocalLevelTicketPackets.Accepted(use,outcome.Experience,outcome.Sp,outcome.Tp):LocalLevelTicketPackets.Rejected(),false)};
            if(outcome.Result is LocalExperienceItemStatus.Used or LocalExperienceItemStatus.Replay)
            {
                if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                    throw new ProtocolException("Level ticket omitted committed character or inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                var actor=LocalEntryModule.View(character);
                bodies.Add((0,2,LocalActorProjection.Mode0(context,actor),false));
                bodies.Add((0,2,LocalActorProjection.Mode1(context,actor,true),false));
                bodies.Add((0,19,LocalSkillsModule.SkillsBody(character),false));
                // NOTI19 rebuilds the skill objects the combination chains hang on.
                foreach(var combo in LocalSkillsModule.ComboProjection(character,context.SkillCatalog))
                    bodies.Add((0,combo.Opcode,combo.Body,false));
                foreach(var projection in LocalQuestsModule.ProjectionPackets(character,assets,quests).OrderBy(p=>p.Opcode==356?0:1))
                    bodies.Add((0,projection.Opcode,projection.Body,projection.Opcode==356));
                foreach(var projection in LocalAssetsModule.GameplayPackets(assets,context.CashPurchaseLimits,character,context.CharacterCashPurchaseLimits,context.CashPurchasePolicies,context.CharacterCashPurchasePolicies,context))
                    bodies.Add((0,projection.Opcode,projection.Body,false));
            }
            // Native ACK410 adds the delta and consumes the old source. Send it
            // before authoritative actor/skill/inventory replacement. Replays must
            // not execute that callback twice, so use failure then resynchronize.
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,
                packet.Sequence,p.Body,compressed:p.Compressed)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalLevelTicket"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {use.Slot,use.List,outcome.Experience,outcome.Reason,Level=outcome.Account.Selected?.Level,ClientUI="NOT_OBSERVED"}));
            return new("LocalLevelTicket"+outcome.Result,outcome.Reason);
        }
    }
}
