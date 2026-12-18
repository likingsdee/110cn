using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalQuestTicketModule(ILocalQuestCatalog quests)
{
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507 or 1422}
                ?new(route.Key,route.Key.Opcode==507
                    ?LocalItemActionModule.Register(route.Value,LocalItemActionOwner.QuestTicket,new Handler(quests,route.Value))
                    :new Handler(quests,route.Value)):route;
    }

    private sealed class Handler(ILocalQuestCatalog quests,IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool preview=packet.Opcode==LocalQuestTicketPackets.PreviewOpcode;
            LocalQuestTicketDto? dto=null;SessionCommand command;
            if(preview)
            {
                uint target=LocalQuestTicketPackets.ReadPreview(packet.Body);
                if(target==0)return await inner.HandleAsync(packet,context,token);
                command=new LocalQuestTicketPreviewCommand(target);
            }
            else
            {
                dto=LocalItemActionModule.Request(context);
                command=new LocalQuestTicketCommand(dto.Slot,dto.List,dto.Reserved,dto.Action,dto.Argument0,dto.Argument1,packet.Sequence);
            }
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalQuestTicketOutcome??throw new ProtocolException("Quest ticket returned an unexpected owner result");
            if(outcome.Result==LocalQuestTicketStatus.LeaseLost)throw new ProtocolException("Quest ticket account lease lost");
            bool success=preview?outcome.Result==LocalQuestTicketStatus.Preview
                :outcome.Result is LocalQuestTicketStatus.Used or LocalQuestTicketStatus.Replay;
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body,bool Compressed)>();
            if(preview)bodies.Add((1,1422,LocalQuestTicketPackets.PreviewResult(success),false));
            else
            {
                // Only a newly consumed ticket may run the native slot debit.
                bodies.Add((1,507,outcome.Result==LocalQuestTicketStatus.Used?LocalQuestTicketPackets.Accepted(dto!):LocalQuestTicketPackets.Rejected(dto!),false));
                if(success)
                {
                    if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                        throw new ProtocolException("Quest ticket omitted its committed character or assets");
                    LocalAssetsRules.Validate(assets,outcome.Account);
                    var actor=LocalEntryModule.View(character);
                    bodies.Add((0,2,LocalActorProjection.Mode0(context,actor),false));
                    bodies.Add((0,2,LocalActorProjection.Mode1(context,actor,true),false));
                    bodies.Add((0,19,LocalSkillsModule.SkillsBody(character),false));
                    // NOTI19 rebuilds the skill objects the combination chains hang on.
                    foreach(var combo in LocalSkillsModule.ComboProjection(character,context.SkillCatalog))
                        bodies.Add((0,combo.Opcode,combo.Body,false));
                    // Publish the committed clear set before rebuilding current
                    // active/available views. Nothing here grants rewards again.
                    foreach(var projection in LocalQuestsModule.ProjectionPackets(character,assets,quests).OrderBy(p=>p.Opcode==356?0:1))
                        bodies.Add((0,projection.Opcode,projection.Body,projection.Opcode==356));
                    foreach(var projection in LocalAssetsModule.GameplayPackets(assets,context.CashPurchaseLimits,outcome.Account.Selected,context.CharacterCashPurchaseLimits,context.CashPurchasePolicies,context.CharacterCashPurchasePolicies,context))
                        bodies.Add((0,projection.Opcode,projection.Body,false));
                }
            }
            // Construct every frame before the first send. ACK507 must reach the
            // old source slot before its native local debit and complete13 refresh.
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,
                packet.Sequence,p.Body,compressed:p.Compressed)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalQuestTicket"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {Preview=preview,Slot=dto?.Slot,Action=dto?.Action,outcome.Reason,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalQuestTicket"+outcome.Result,outcome.Reason);
        }
    }
}
