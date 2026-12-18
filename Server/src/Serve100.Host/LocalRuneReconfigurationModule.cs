using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalRuneReconfigurationModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,LocalItemActionModule.Register(route.Value,LocalItemActionOwner.RuneReconfiguration,new Handler())):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalRuneSocketPackets.RerollOpcode),new Handler());
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalQuestTicketDto? use=null;
            LocalTalismanUseCommand command;
            if(packet.Opcode==LocalRuneSocketPackets.RerollOpcode)
            {
                var request=LocalRuneSocketPackets.ReadReroll(packet.Body);
                command=new LocalTalismanRerollCommand(packet.Sequence,request.SourceSlot,request.TargetSlot,request.TargetTemplate);
            }
            else
            {
                use=LocalItemActionModule.Request(context);
                command=new LocalRuneReconfigurationCommand(packet.Sequence,use.Slot,use.List,use.Reserved,use.Action,use.Argument0,use.Argument1);
            }
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalRuneReconfigurationOutcome
                ??throw new ProtocolException("Talisman reconfiguration owner omitted its result");
            if(outcome.Result==LocalRuneReconfigurationStatus.LeaseLost)
                throw new ProtocolException("Talisman reconfiguration account owner is retired");
            bool used=outcome.Result==LocalRuneReconfigurationStatus.Used;
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(use is not null)
                bodies.Add((1,507,used?LocalQuestTicketPackets.Accepted(use):LocalQuestTicketPackets.Rejected(use)));
            if(outcome.Result is LocalRuneReconfigurationStatus.Used or LocalRuneReconfigurationStatus.Replay)
            {
                if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                    throw new ProtocolException("Talisman reconfiguration omitted its committed character or inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                var target=character.Gameplay.SpecialAssets.Items.Single(row=>row.Location==46&&row.Slot==command.TargetSlot);
                bodies.Add((0,14,LocalAssetsModule.ConsumableSlotPacket(assets,command.SourceSlot)));
                bodies.Add((0,14,LocalRuneAssetsPackets.BagUpdate(LocalSpecialAssetsModule.ItemView(target))));
            }
            // ACK1818 opens the result window and reads both updated bags immediately.
            if(use is null)bodies.Add((1,packet.Opcode,outcome.Result is LocalRuneReconfigurationStatus.Used or LocalRuneReconfigurationStatus.Replay
                ?LocalRuneSocketPackets.RerollAccepted():LocalRuneSocketPackets.Rejected()));
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,
                packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalRuneReconfiguration"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {command.SourceSlot,command.TargetSlot,packet.Opcode,outcome.Reason,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalRuneReconfiguration"+outcome.Result,outcome.Reason);
        }
    }
}
