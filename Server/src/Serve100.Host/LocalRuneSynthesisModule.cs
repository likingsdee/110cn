using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;

public static class LocalRuneSynthesisModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1650),new Handler());}
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var r=LocalRuneSynthesisPackets.Read(packet.Body);
            var effect=await context.Session.SubmitAsync(new LocalRuneSynthesisCommand(packet.Sequence,r.Group,r.Mode,r.Count,r.Rarity,r.Slots,r.TicketTemplate,r.TicketSlot)
                {NativeRequestPosition=context.NativeRequestPosition,NativeRequestIsNew=context.NativeRequestIsNew},token);
            var result=effect.Outcome as LocalRuneSynthesisOutcome??throw new ProtocolException("Rune synthesis owner omitted its result");
            if(result.Result==LocalAvatarCompoundStatus.LeaseLost)throw new ProtocolException("Rune synthesis owner retired");
            var packets=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(result.Result is LocalAvatarCompoundStatus.Used or LocalAvatarCompoundStatus.Replay)
            {
                var c=result.Account.Selected??throw new ProtocolException("Rune synthesis omitted its committed character");
                var assets=result.Assets??throw new ProtocolException("Rune synthesis omitted its committed wallet");
                var replay=result.Replay??throw new ProtocolException("Rune synthesis omitted its committed reward");
                if(!c.Gameplay.SpecialAssets.Items.Any(i=>i.Location==46&&i.Slot==replay.Slot&&i.Template.TemplateId==replay.Template&&i.InstanceId!=Guid.Empty))
                    throw new ProtocolException("Rune synthesis reward differs from its committed identity");
                packets.Add((0,14,r.TicketTemplate==0?LocalAssetsPackets.OrdinaryBagUpdate(checked((uint)assets.Gold),[])
                    :LocalAssetsModule.ConsumableSlotPacket(assets,r.TicketSlot)));
                packets.Add((0,13,LocalSpecialAssetsModule.RuneBagPacket(c)));
                packets.Add((1,1650,LocalRuneSynthesisPackets.Accepted(replay.Slot,replay.Template,replay.Upgraded)));
            }
            else packets.Add((1,1650,LocalRuneSynthesisPackets.Rejected()));
            var frames=packets.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalRuneSynthesis"+result.Result,result.Reason??"Committed; ClientUI NOT_OBSERVED");
            return new("LocalRuneSynthesis"+result.Result,result.Reason);
        }
    }
}
