using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalLevel100CapsuleModule(ILocalQuestCatalog quests)
{
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,LocalItemActionModule.Register(route.Value,LocalItemActionOwner.Level100Capsule,new Handler(quests))):route;
    }

    private sealed class Handler(ILocalQuestCatalog quests):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalItemActionModule.Request(context);
            var command=new LocalLevel100CapsuleCommand(dto.Slot,dto.List,dto.Reserved,dto.Action,dto.Argument0,dto.Argument1,packet.Sequence);
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalLevel100CapsuleOutcome??throw new ProtocolException("Level100 capsule returned an unexpected owner result");
            if(outcome.Result==LocalLevel100CapsuleStatus.LeaseLost)throw new ProtocolException("Level100 capsule account lease lost");
            bool success=outcome.Result is LocalLevel100CapsuleStatus.Used or LocalLevel100CapsuleStatus.Replay;
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body,bool Compressed)>
                {(1,507,outcome.Result==LocalLevel100CapsuleStatus.Used?LocalQuestTicketPackets.Accepted(dto):LocalQuestTicketPackets.Rejected(dto),false)};
            if(success)
            {
                if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                    throw new ProtocolException("Level100 capsule omitted its committed character or assets");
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
                foreach(var projection in LocalAssetsModule.GameplayPackets(assets,context.CashPurchaseLimits,outcome.Account.Selected,context.CharacterCashPurchaseLimits,context.CashPurchasePolicies,context.CharacterCashPurchasePolicies,context))
                    bodies.Add((0,projection.Opcode,projection.Body,false));
            }
            // ACK193 debits the old source locally. Freeze all committed views
            // before sending, then acknowledge before replacing that inventory.
            // Immediate replay releases pending with failure and resynchronizes;
            // it must not trigger the native source debit a second time.
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,
                packet.Sequence,p.Body,compressed:p.Compressed)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalLevel100Capsule"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {dto.Slot,dto.Action,Grow=dto.Argument0,outcome.Reason,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalLevel100Capsule"+outcome.Result,outcome.Reason);
        }
    }
}
