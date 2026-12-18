using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalRuneGiftModule
{
    public static async ValueTask<RouteResult> ProjectAsync(WirePacket packet,RouteContext context,LocalLotteryRequest request,
        LocalCommerceOutcome outcome,CancellationToken token)
    {
        if(outcome.Result==LocalCommerceStatus.LeaseLost)throw new ProtocolException("Rune box account owner is retired");
        byte[] reply;
        if(outcome.Result==LocalCommerceStatus.PackageOpened)
        {
            if(outcome.GiftSpecialGrants.Length!=1||outcome.GiftSpecialGrants[0] is not {Template.Kind:LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone,Location:46} reward
                ||outcome.Account.Selected is not {} selected
                ||!selected.Gameplay.SpecialAssets.Items.Any(row=>row.InstanceId==reward.InstanceId&&row.Location==46
                    &&row.Slot==reward.Slot&&row.Template==reward.Template&&row.Core153.AsSpan().SequenceEqual(reward.Core153.AsSpan())))
                throw new ProtocolException("Rune box commit requires one complete committed talisman reward");
            reply=LocalRuneAssetsPackets.Opened(request.SourceSlot,LocalSpecialAssetsModule.ItemView(reward));
        }
        else reply=LocalLotteryPackets.Rejected();
        // Replay uses a failure ACK to avoid a second client-side source debit.
        // Freeze every projection before any frame reaches the transport.
        var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>{(1,27,reply)};
        if(outcome.Assets is {} assets&&outcome.Account.Selected is {} character&&LocalAssetsRules.CanProject(outcome.Account))
        {
            LocalAssetsRules.Validate(assets,outcome.Account);LocalSpecialAssetsRules.Validate(character.Gameplay.SpecialAssets);
            bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
            bodies.Add((0,13,LocalSpecialAssetsModule.RuneBagPacket(character)));
            bodies.Add((0,14,LocalSpecialAssetsModule.RuneWornPacket(character)));
        }
        else if(outcome.Result is LocalCommerceStatus.PackageOpened or LocalCommerceStatus.Replayed)
            throw new ProtocolException("Rune box omitted its committed character or inventory");
        var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
        foreach(var frame in frames)await context.SendAsync(frame,token);
        await context.RecordResultAsync("LocalRuneGift"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {request.SourceSlot,request.DoubleReward,outcome.Reason,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
        return new("LocalRuneGift"+outcome.Result,outcome.Reason);
    }
}
