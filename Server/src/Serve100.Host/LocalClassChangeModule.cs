using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalClassChangeModule(ILocalQuestCatalog quests)
{
    public static KeyValuePair<RouteKey,IFrameHandler> WithReplacementState(KeyValuePair<RouteKey,IFrameHandler> route)
        =>route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
            ?new(route.Key,new StateHandler(route.Value)):route;
    private sealed class StateHandler(IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var result=await inner.HandleAsync(packet,context,token);
            var after=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(result.Outcome is "LocalEntryTownLoading" or "LocalEntryTownEntered" && before is {Phase:LocalEntryPhase.Selected,Selected:{} prior}
                && after is {Phase:LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady,Selected:{Gameplay.Initialized:true} character}
                && before.OwnerGuid==after.OwnerGuid && before.Epoch==after.Epoch && prior.Id==character.Id)
                // Native I32 meaning is incomplete. Local policy exposes ordinary
                // branches and blocks awakened profiles; the server checks costs/levels.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1141,packet.Sequence,
                    LocalClassChangePackets.ReplacementState(character.Gameplay.ClassReplacementCount,
                        character.Gameplay.Progression.GrowType>5?50:0)),token);
            return result;
        }
    }
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalClassChangePackets.Opcode),new Handler(quests));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalClassChangePackets.ReplacementOpcode),new Handler(quests));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalClassChangePackets.TicketOpcode),new Handler(quests));
    }
    private sealed class Handler(ILocalQuestCatalog quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool replacement=packet.Opcode==LocalClassChangePackets.ReplacementOpcode;
            bool ticket=packet.Opcode==LocalClassChangePackets.TicketOpcode;
            byte grow;SessionCommand command;
            if(ticket)
            {var request=LocalClassChangePackets.ReadTicket(packet.Body);grow=request.Grow;command=new LocalClassTicketCommand(request.Slot,grow,request.Mode);}
            else if(replacement)
            {var request=LocalClassChangePackets.ReadReplacement(packet.Body);grow=request.Grow;command=new LocalClassReplacementCommand(grow,request.Mode);}
            else{var request=LocalClassChangePackets.Read(packet.Body);grow=request.Grow;command=new LocalClassChangeCommand(grow);}
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Class-change executor returned an unexpected result");
            await context.RecordResultAsync("LocalClassChange"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,RequestedGrow=grow,Replacement=replacement,Ticket=ticket,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Class-change owner lease lost");
            bool success=outcome.Result is LocalGameplayStatus.ClassChanged or LocalGameplayStatus.Unchanged;
            if(success)
            {
                var character=outcome.Account.Selected!;
                // Native03384450 reads the current player's branch on success.
                // Publish committed identity/skills before acknowledging1880.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                    LocalActorProjection.Mode0(context,LocalEntryModule.View(character))),token);
                if(replacement||ticket)
                {
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                        LocalActorProjection.Mode1(context,LocalSpecialAssetsModule.Decorate(character,LocalEntryModule.View(character)),true)),token);
                    foreach(var row in LocalSpecialAssetsModule.RuneRefresh(character))
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,row.Opcode,packet.Sequence,row.Body),token);
                }
                await LocalSkillsModule.ProjectAsync(context,packet.Sequence,character,token);
                await new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync).ProjectAsync(context,packet.Sequence,character,outcome.Assets!,token);
                if(replacement||ticket)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,
                    LocalAssetsModule.BagPacket(outcome.Assets!)),token);
            }
            var reply=replacement?LocalClassChangePackets.ReplacementResult(success?0:outcome.Error,
                outcome.Account.Selected?.Gameplay.ClassReplacementCount??0)
                :success?LocalClassChangePackets.Accepted():LocalClassChangePackets.Rejected(outcome.Error);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,reply),token);
            return new("LocalClassChange"+outcome.Result,outcome.Reason);
        }
    }
}
