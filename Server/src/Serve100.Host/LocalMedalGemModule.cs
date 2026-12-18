using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalMedalGemModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalMedalPackets.EquipGemOpcode),
            new Handler());
    }

    private sealed class Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalMedalGemEquipRequest dto;
            try { dto=LocalMedalPackets.ReadEquipGem(packet.Body); }
            catch(ProtocolException ex)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalMedalPackets.EquipGemOpcode,
                    packet.Sequence,LocalMedalPackets.EquipGemRejected()),token);
                await context.RecordResultAsync("LocalMedalGemRejected",ex.Message);
                return new("LocalMedalGemRejected",ex.Message);
            }
            var result=await context.Session.SubmitAsync(
                new LocalMedalGemEquipCommand(packet.Sequence,dto.MedalTemplateId,dto.GemSlot,dto.GemTemplateId,dto.SocketIndex),token);
            var outcome=result.Outcome as LocalMedalGemEquipOutcome??throw new ProtocolException("Medal gem owner omitted its result");
            if(outcome.Result==LocalMedalGemStatus.LeaseLost)throw new ProtocolException("Medal gem account owner is retired");
            if(outcome.Result==LocalMedalGemStatus.Equipped)
            {
                var assets=outcome.Assets??throw new ProtocolException("Medal gem equip omitted its committed inventory");
                var character=outcome.Account.Selected??throw new ProtocolException("Medal gem equip omitted its committed character");
                LocalAssetsRules.Validate(assets,outcome.Account);
                // Refresh list38 (consumed gem) and list3 (updated medal Raw119[0x65..0x6c]) before ACK823 triggers RecalcStats and UI refresh.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,
                    LocalAssetsModule.MedalPacket(assets)),token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,packet.Sequence,
                    LocalAssetsModule.WornPacket(assets,true)),token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalMedalPackets.EquipGemOpcode,
                    packet.Sequence,LocalMedalPackets.EquipGemSucceeded()),token);
                var run=context.Session.Snapshot.Get<LocalDungeonState>();
                if(run is null||!run.Current(outcome.Account)||run.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready))
                {
                    var view=LocalEntryModule.View(character);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                        LocalActorProjection.Mode1(context,view,true)),token);
                    foreach(var row in LocalSpecialAssetsModule.RuneRefresh(character))
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,row.Opcode,packet.Sequence,row.Body),token);
                }
            }
            else if(outcome.Result==LocalMedalGemStatus.Replay)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalMedalPackets.EquipGemOpcode,
                    packet.Sequence,LocalMedalPackets.EquipGemSucceeded()),token);
            }
            else
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalMedalPackets.EquipGemOpcode,
                    packet.Sequence,LocalMedalPackets.EquipGemRejected(outcome.ErrorCode)),token);
            }
            await context.RecordResultAsync("LocalMedalGem"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {dto.MedalTemplateId,dto.GemSlot,dto.GemTemplateId,dto.SocketIndex,outcome.ErrorCode,outcome.Reason,Revision=outcome.Assets?.Revision}));
            return new("LocalMedalGem"+outcome.Result,outcome.Reason);
        }
    }
}
