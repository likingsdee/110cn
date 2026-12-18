using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110GrowthModule
{
    private sealed class BakalWeaponEffectHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            const ushort opcode = Client110GrowthPackets.BakalWeaponEffectOpcode;
            Client110BakalWeaponEffectRequest request;
            try { request = Client110GrowthPackets.ReadBakalWeaponEffect(packet.Body); }
            catch (ProtocolException ex)
            {
                await SendAckAsync(Client110GrowthPackets.Rejected3B(3));
                return new("Client110BakalWeaponEffectRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalClient110BakalWeaponEffectCommand(
                packet.Sequence, request.TargetList, request.TargetSlot, request.TicketSlot), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Bakal weapon effect owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Bakal weapon effect account owner is retired");
            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded || outcome.Assets is not { } assets)
            {
                await SendAckAsync(Client110GrowthPackets.Rejected3B(3));
                return new("Client110BakalWeaponEffectRejected", outcome.Reason);
            }

            var target = LocalItemRules.All(assets).Single(row => row.Location == request.TargetList && row.Slot == request.TargetSlot);
            var body = Client110AssetsPackets.OrdinaryBagDelta(target.Location, [LocalAssetsModule.ItemView(target)]);
            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, [(0, 14, body), (1, opcode, [1])], token);
            return new("Client110BakalWeaponEffectSucceeded");

            ValueTask SendAckAsync(byte[] body)
                => Client110FestivalItemsModule.SendAckAsync(context, opcode, packet.Sequence, body, token);
        }
    }
}
