using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class LocalRaidModule
{
    private sealed class CostHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            byte kind=LocalRaidPackets.ReadEntryCost(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalRaidCostCommand(kind),token);
            var outcome=result.Outcome as LocalRaidOutcome??throw new ProtocolException("Unexpected raid cost owner result");
            bool accepted=outcome.Result==LocalRaidStatus.Costs;
            byte[]? body=null;
            if(accepted)
            {
                _=View(outcome.Raid!,outcome.Account,context);
                if(outcome.Costs.IsDefaultOrEmpty||!outcome.Costs.Select(row=>row.Member).SequenceEqual(outcome.Raid!.Members))
                    throw new ProtocolException("Raid cost projection must contain every actual current member");
                body=LocalRaidPackets.Costs(outcome.Costs.Select(row=>
                {
                    if(!row.Enough&&row.InventoryCount>(ulong)short.MaxValue)
                        throw new ProtocolException("Raid shortage count exceeds its native signed field");
                    // A1 does not consume B in the matched stock comparison.
                    // Keep its display positive and saturate only that branch.
                    ushort count=checked((ushort)Math.Min((ulong)short.MaxValue,row.InventoryCount));
                    return new LocalRaidCostRow(row.Member,row.Enough?(byte)1:(byte)0,count);
                }).ToArray());
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalRaidPackets.EntryCostOpcode,
                packet.Sequence,accepted?LocalRaidPackets.Accepted():LocalRaidPackets.Rejected(0)),token);
            if(body is not null)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalRaidPackets.CostInfoOpcode,packet.Sequence,body),token);
            await context.RecordResultAsync(accepted?"LocalRaidCosts":"LocalRaidCostsRejected",
                System.Text.Json.JsonSerializer.Serialize(new{RequestKindRaw=kind,outcome.Reason,Members=outcome.Costs.Length}));
            return new(accepted?"LocalRaidCosts":"LocalRaidCostsRejected",outcome.Reason);
        }
    }
}
