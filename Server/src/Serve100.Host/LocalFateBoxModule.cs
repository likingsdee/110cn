using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalFateBoxModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        ILocalFateCatalog? catalog=null,ILocalFateRewardBoxCatalog? rewards=null)
    {
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,160);bool found=false;
        foreach(var route in inner)
        {
            if(route.Key!=key){yield return route;continue;}
            found=true;yield return new(key,new Handler(route.Value,catalog,rewards));
        }
        if(!found)yield return new(key,new Handler(null,catalog,rewards));
    }
    private sealed class Handler(IFrameHandler? inner,ILocalFateCatalog? catalog,ILocalFateRewardBoxCatalog? rewards) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(inner is not null && !ActivityRequest(packet,context))return await inner.HandleAsync(packet,context,token);
            var request=LocalFateBoxPackets.Read(packet.Body);
            var gate=LocalSessionProjectionGate.For(context.Session);
            await gate.WaitAsync(token);
            try
            {
                var effect=await context.Session.SubmitAsync(new LocalFateBoxCommand(packet.Sequence,request.Slot,request.Count,request.CompleteBody),token);
                if(effect.Outcome is not LocalFateBoxOutcome outcome)throw new ProtocolException("Activity box outcome is unavailable");
                if(outcome.Result==LocalFateBoxStatus.LeaseLost)throw new ProtocolException("Activity box owner is retired");
                (byte Class,ushort Opcode,byte[] Body)[] replies;
                if(outcome.Result is LocalFateBoxStatus.Opened or LocalFateBoxStatus.Replayed)
                {
                    var assets=outcome.Assets??throw new ProtocolException("Activity box omitted committed assets");
                    LocalAssetsRules.Validate(assets,outcome.Account);
                    var ack=(Class:(byte)1,Opcode:(ushort)160,Body:LocalFateBoxPackets.OpenedStackable(outcome.SourceTemplate,outcome.SourceSlot,
                        outcome.Consumed,outcome.RewardTemplate,outcome.RewardCount,outcome.RewardAttachType));
                    var bag=(Class:(byte)0,Opcode:(ushort)13,Body:LocalAssetsModule.BagPacket(assets));
                    // An ordinary child changes only the character bag. Do not
                    // send an unrelated empty45 snapshot while opening it.
                    replies=outcome.RewardCommonInventory?[ack,bag,(0,13,LocalAssetsModule.CommonInventoryPacket(assets))]:[ack,bag];
                }
                else replies=[(1,160,LocalFateBoxPackets.Rejected())];
                // Freeze every packet before sending: COMMIT was already published.
                var frames=replies.Select(reply=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,reply.Class,reply.Opcode,packet.Sequence,reply.Body)).ToArray();
                foreach(var frame in frames)await context.SendAsync(frame,token);
                return new("LocalFateBox"+outcome.Status,outcome.Reason);
            }
            finally{gate.Release();}
        }
        private bool ActivityRequest(WirePacket packet,RouteContext context)
        {
            var snapshot=context.Session.Snapshot;
            var account=snapshot.Get<LocalAccountSnapshot>();var assets=snapshot.Get<LocalAssetsSnapshot>();
            // A consumed source can disappear or its slot can be reused. Preserve
            // the activity executor's exact replay/refusal contract in that case.
            if(account?.Selected is {} selected && assets?.Current(account)==true
                && snapshot.Get<LocalFateBoxReplay>() is {} replay && replay.Owner==account.OwnerGuid
                && replay.Epoch==account.Epoch && replay.CharacterId==selected.Id && replay.Sequence==packet.Sequence
                && replay.Revision==assets.Revision && replay.AccountRevision==assets.AccountRevision)return true;
            if(packet.Body.Length<2 || assets is null)return false;
            ushort slot=System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet.Body);
            var source=LocalItemRules.All(assets).SingleOrDefault(row=>row.Location==0 && row.Slot==slot);
            return source is not null && (catalog?.Definition?.StageBoxes.ContainsKey(source.Template.TemplateId)==true
                || rewards?.Definition?.Boxes.ContainsKey(source.Template.TemplateId)==true);
        }
    }
}
