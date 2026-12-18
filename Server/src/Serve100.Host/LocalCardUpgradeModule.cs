using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalCardUpgradeModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalCardUpgradePackets.Opcode),new Handler());
    }

    private sealed class Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalCardUpgradeRequest request;
            try { request = LocalCardUpgradePackets.Read(packet.Body); }
            catch (ProtocolException ex) { return await Reject(ex.Message); }
            if (context.NativeRequestIsNew == false)
                return await Reject("Old native card upgrade request");

            var effect = await context.Session.SubmitAsync(new LocalCardUpgradeCommand(packet.Sequence,
                request.TargetSlot,request.MaterialSlots),token);
            var outcome = effect.Outcome as LocalCardUpgradeOutcome ?? throw new ProtocolException("Card upgrade owner omitted its result");
            if (outcome.LeaseLost) throw new ProtocolException("Card upgrade account owner was retired");
            if (outcome.Plan is not {} plan || outcome.Assets is not {} next || outcome.Before is not {} before)
                return await Reject(outcome.Reason ?? "Card upgrade refused");

            await Send(1,packet.Opcode,LocalCardUpgradePackets.Accepted(plan.Upgraded,plan.TemplateId,plan.Level));
            var slots = request.MaterialSlots.Append(request.TargetSlot).Append(plan.ResultSlot).Distinct().Order().ToArray();
            var oldRows = before.Items.Where(row => row.Location == 0 && slots.Contains(row.Slot)).ToDictionary(row => row.Slot);
            var newRows = next.Items.Where(row => row.Location == 0 && slots.Contains(row.Slot)).ToDictionary(row => row.Slot);
            var changes = slots.Where(slot => newRows.TryGetValue(slot,out var row)
                && (!oldRows.TryGetValue(slot,out var prior) || !LocalItemRules.Same(prior,row))).ToArray();

            // The existing stack path updates quantity without importing a new card's attributes.
            if (plan.Upgraded && oldRows.TryGetValue(plan.ResultSlot,out var oldResult)
                && (oldResult.InstanceId != newRows[plan.ResultSlot].InstanceId
                    || oldResult.Attributes.EnchantUpgradeCount != plan.Level))
                await Send(0,14,LocalAssetsPackets.OrdinaryBagDelta(null,[],[plan.ResultSlot]));

            await Send(0,14,LocalAssetsPackets.OrdinaryBagDelta(null,
                changes.Select(slot => LocalAssetsModule.ItemView(newRows[slot])).ToArray(),
                oldRows.Keys.Except(newRows.Keys).Order().ToArray()));
            await context.RecordResultAsync("LocalCardUpgrade"+outcome.Status,System.Text.Json.JsonSerializer.Serialize(new
            {
                request.TargetSlot, request.MaterialSlots, plan.ResultSlot, plan.TemplateId, plan.Level,
                next.Revision, ClientUI = "NOT_OBSERVED"
            }));
            return new("LocalCardUpgrade"+outcome.Status);

            ValueTask Send(byte @class,ushort opcode,byte[] body) => context.SendAsync(PacketCodec.EncodeGame(
                PacketDirection.ServerToClient,@class,opcode,packet.Sequence,body),token);
            async ValueTask<RouteResult> Reject(string reason)
            {
                await Send(1,packet.Opcode,LocalCardUpgradePackets.Rejected());
                await context.RecordResultAsync("LocalCardUpgradeRejected",reason);
                return new("LocalCardUpgradeRejected",reason);
            }
        }
    }
}
