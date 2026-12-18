using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Preserve native new-item markers when a committed acquisition refreshes inventory.</summary>
public static class LocalInventoryAcquisitionModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer}
                ?new(route.Key,LocalItemActionModule.Wrap(route.Value,handler=>new Handler(handler))):route;
    }
    private sealed class Handler(IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            if(before is null||packet.Opcode==20)return await inner.HandleAsync(packet,context,token);
            // This baseline belongs only to this serial request. No second
            // inventory owner or cross-request delivery cache is introduced.
            var projected=before;
            return await inner.HandleAsync(packet,context with {SendAsync=Send},token);
            async ValueTask Send(byte[] frame,CancellationToken cancellation)
            {
                // Only an uncompressed ordinary N13 can be replaced. Other
                // notifications never need to inspect the inventory for changes.
                int header=WireRules.HeaderSize(TransportKind.Game,PacketDirection.ServerToClient);
                if(frame.Length<=header||frame[0]!=0||BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1))!=13
                    ||frame[header-1]==1||frame[header]!=0)
                {await context.SendAsync(frame,cancellation);return;}
                var after=context.DungeonPickups?.ProjectionAssets??context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                if(after is null){await context.SendAsync(frame,cancellation);return;}
                bool acquired=HasAcquisition(before,after);
                // Opening a box can consume its source and award only currency or special items.
                // C18 discard/material use also changes the bag without granting any new item.
                bool consumed=packet.Opcode is 18 or 27 or 44 or 160 or 510 && AdvancesBag(before,after);
                if(!acquired&&!consumed)
                {await context.SendAsync(frame,cancellation);return;}
                var wire=PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);
                if(wire is {Class:0,Opcode:13,Compressed:false} && wire.Body.Length>0 && wire.Body[0]==0)
                {
                    // Only replace the complete current projection, never a
                    // staged/partial body or a different character's inventory.
                    if(!wire.Body.AsSpan().SequenceEqual(LocalAssetsModule.BagPacket(after)))
                        throw new ProtocolException("Acquisition inventory differs from its committed snapshot");
                    await SendDeltaAsync(context,wire.Sequence,projected,after,cancellation,refreshWallets:acquired);
                    projected=after; // Advance only after every required send succeeds.
                    return;
                }
                await context.SendAsync(frame,cancellation);
            }
        }
    }
    internal static bool CanProjectDelta(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
        =>before.Owner==after.Owner&&before.Epoch==after.Epoch&&before.CharacterId==after.CharacterId
            &&before.BagExpansion==after.BagExpansion&&before.Revision<=after.Revision&&before.AccountRevision<=after.AccountRevision;

    private static bool AdvancesBag(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
        =>CanProjectDelta(before,after)&&after.Revision>before.Revision;

    internal static async ValueTask SendDeltaAsync(RouteContext context,ushort sequence,LocalAssetsSnapshot before,
        LocalAssetsSnapshot after,CancellationToken token,bool refreshWallets=false)
    {
        foreach(var body in Delta(before,after,refreshWallets))
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,sequence,body),token);
    }

    public static bool HasAcquisition(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        if(!AdvancesBag(before,after))return false;
        var old=LocalItemRules.All(before);
        var totals=old.GroupBy(row=>row.Template.TemplateId).ToDictionary(g=>g.Key,g=>g.Sum(row=>(long)row.Count));
        var current=LocalItemRules.All(after);
        // Splits, swaps and cargo transfers retain the total and are not awards.
        return current.GroupBy(row=>row.Template.TemplateId)
            .Any(group=>group.Any(row=>row.Location==0)&&group.Sum(row=>(long)row.Count)>totals.GetValueOrDefault(group.Key));
    }
    public static IReadOnlyList<byte[]> Delta(LocalAssetsSnapshot before,LocalAssetsSnapshot after,bool refreshWallets=true,ushort? reassertSlot=null)
    {
        var old=LocalItemRules.All(before).Where(row=>row.Location==0).ToDictionary(row=>row.Slot);
        var current=LocalItemRules.All(after).Where(row=>row.Location==0).ToDictionary(row=>row.Slot);
        var changed=current.Values.Where(row=>row.Slot==reassertSlot||!old.TryGetValue(row.Slot,out var prior)||!LocalItemRules.Same(prior,row)).ToArray();
        var replaced=changed.Where(row=>old.TryGetValue(row.Slot,out var prior)
            && (prior.InstanceId!=row.InstanceId || prior.Template.TemplateId!=row.Template.TemplateId)).Select(row=>row.Slot).ToArray();
        var bodies=new List<byte[]>();
        // A consumed box may free the very slot used by its reward. Native N14
        // must remove the old object before inserting the new complete instance.
        if(replaced.Length!=0)bodies.Add(LocalAssetsPackets.OrdinaryBagDelta(null,[],replaced));
        var removed=old.Keys.Except(current.Keys).ToHashSet();
        if(reassertSlot is {} slot&&!current.ContainsKey(slot))removed.Add(slot);
        uint? gold=refreshWallets||before.Gold!=after.Gold?checked((uint)after.Gold):null;
        uint? coin=refreshWallets||before.Coin!=after.Coin?checked((uint)after.Coin):null;
        if(gold.HasValue||coin.HasValue||changed.Length!=0||removed.Count!=0)
            bodies.Add(LocalAssetsPackets.OrdinaryBagDelta(gold,changed.Select(LocalAssetsModule.ItemView).ToArray(),removed.ToArray(),coin));
        return bodies;
    }
}
