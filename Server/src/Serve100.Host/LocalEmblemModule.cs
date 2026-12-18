using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalEmblemModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,201),new AvatarHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,907),new EquipmentHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,908),new SocketHandler());
    }
    private abstract class Handler:IFrameHandler
    {
        public abstract ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token);
        protected static LocalAssetsSnapshot RequireAssets(RouteContext context)=>context.Session.Snapshot.Get<LocalAssetsSnapshot>()
            ??throw new InvalidDataException("Emblem request has no loaded inventory");
        protected static ImmutableArray<LocalEmblemSlot> Slots(ImmutableArray<LocalEmblemRowView> rows)=>
            rows.Select(row=>new LocalEmblemSlot(row.Slot,row.Reference,row.Socket)).ToImmutableArray();
        protected static async ValueTask<RouteResult> RejectAsync(RouteContext context,WirePacket packet,ushort opcode,string reason,CancellationToken token)
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,LocalEmblemPackets.Rejected()),token);
            await context.RecordResultAsync("LocalEmblemRejected",reason);return new("LocalEmblemRejected",reason);
        }
        protected static async ValueTask SendAllAsync(RouteContext context,WirePacket packet,
            IEnumerable<(byte Class,ushort Opcode,byte[] Body)> bodies,CancellationToken token)
        {
            foreach(var frame in bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)))
                await context.SendAsync(frame,token);
        }
    }
    private sealed class AvatarHandler:Handler
    {
        public override async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalEmblemPackets.ReadAvatar(packet.Body);
            try
            {
                var character=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected
                    ??throw new InvalidDataException("Emblem has no selected character");
                if(!character.Gameplay.SpecialAssets.Items.Any(x=>x.Location==request.Space&&x.Slot==request.Target))
                    throw new InvalidDataException("Emblem target no longer matches the selected avatar list");
            }
            catch(InvalidDataException ex){return await RejectAsync(context,packet,201,ex.Message,token);}
            var result=await context.Session.SubmitAsync(new LocalEmblemCommand(packet.Sequence,request.Space,request.Target,request.Reference,
                Slots(request.Rows)),token);
            var outcome=result.Outcome as LocalEmblemOutcome??throw new ProtocolException("Emblem owner omitted its result");
            if(outcome.Result==LocalEmblemStatus.LeaseLost)throw new ProtocolException("Emblem account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(outcome.Result is LocalEmblemStatus.Used or LocalEmblemStatus.Replay)
            {
                var character=outcome.Account.Selected??throw new ProtocolException("Emblem omitted its committed character");
                var assets=outcome.Assets??throw new ProtocolException("Emblem omitted its committed inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                var rows=character.Gameplay.SpecialAssets.Items;
                // The avatar dialog retains its object, so publish the exact source list before ACK 201.
                // Worn avatars live on the list3 channel (NOTI14), matching the town projection.
                if(request.Space==3)
                    bodies.Add((0,14,LocalSpecialAssetsPackets.AvatarWorn(rows.Where(x=>x.Location==3&&x.Avatar is not null).Select(LocalSpecialAssetsModule.ItemView).ToArray())));
                bodies.Add((0,13,LocalSpecialAssetsPackets.AvatarBag(rows.Where(x=>x.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),character.Gameplay.SpecialAssets.AvatarExpansion)));
                bodies.Add((1,201,outcome.Result==LocalEmblemStatus.Used
                    ?LocalEmblemPackets.Accepted(outcome.Remaining.Select(x=>new LocalEmblemRemainingView(x.Slot,x.Count)).ToImmutableArray())
                    :LocalEmblemPackets.Rejected()));
                // ACK decrements emblems locally, so correct the main bag afterwards.
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
                // Worn avatars carry their sockets inside the actor rows; the client derives
                // fame from that actor projection, so republish it after the socket commit.
                if(request.Space==3)
                {
                    bodies.Add((0,2,LocalActorProjection.Mode1(context,LocalEntryModule.View(character),true)));
                    foreach(var row in LocalSpecialAssetsModule.RuneRefresh(character))bodies.Add((0,row.Opcode,row.Body));
                }
            }
            else bodies.Add((1,201,LocalEmblemPackets.Rejected()));
            await SendAllAsync(context,packet,bodies,token);
            await context.RecordResultAsync("LocalEmblem"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.Target,request.Reference,request.Space,outcome.Reason,outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalEmblem"+outcome.Result,outcome.Reason);
        }
    }
    private sealed class EquipmentHandler:Handler
    {
        public override async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalEmblemPackets.ReadEquipment(packet.Body);
            try
            {
                _=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected
                    ??throw new InvalidDataException("Equipment emblem has no selected character");
                if(!LocalItemRules.All(RequireAssets(context)).Any(x=>x.Location==0&&x.Slot==request.Target))
                    throw new InvalidDataException("Equipment emblem target no longer matches the main bag");
            }
            catch(InvalidDataException ex){return await RejectAsync(context,packet,907,ex.Message,token);}
            var result=await context.Session.SubmitAsync(new LocalEquipmentEmblemCommand(packet.Sequence,request.Target,request.Reference,Slots(request.Rows)),token);
            var outcome=result.Outcome as LocalEquipmentEmblemOutcome??throw new ProtocolException("Equipment emblem owner omitted its result");
            if(outcome.Result==LocalEmblemStatus.LeaseLost)throw new ProtocolException("Equipment emblem account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(outcome.Result is LocalEmblemStatus.Used or LocalEmblemStatus.Replay)
            {
                var assets=outcome.Assets??throw new ProtocolException("Equipment emblem omitted its committed inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
                bodies.Add((1,907,outcome.Result==LocalEmblemStatus.Used
                    ?LocalEmblemPackets.Accepted(outcome.Remaining.Select(x=>new LocalEmblemRemainingView(x.Slot,x.Count)).ToImmutableArray())
                    :LocalEmblemPackets.Rejected()));
                // ACK decrements the source emblems locally, so correct the main bag afterwards.
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
            }
            else bodies.Add((1,907,LocalEmblemPackets.Rejected()));
            await SendAllAsync(context,packet,bodies,token);
            await context.RecordResultAsync("LocalEquipmentEmblem"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.Target,request.Reference,outcome.Reason,outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalEquipmentEmblem"+outcome.Result,outcome.Reason);
        }
    }
    private sealed class SocketHandler:Handler
    {
        public override async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalEmblemPackets.ReadSocket(packet.Body);
            try
            {
                _=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected
                    ??throw new InvalidDataException("Equipment socket has no selected character");
                if(!LocalItemRules.All(RequireAssets(context)).Any(x=>x.Location==0&&x.Slot==request.Target))
                    throw new InvalidDataException("Equipment socket target no longer matches the main bag");
            }
            catch(InvalidDataException ex){return await RejectAsync(context,packet,908,ex.Message,token);}
            var result=await context.Session.SubmitAsync(new LocalEquipmentSocketCommand(packet.Sequence,request.Target,request.Reference,request.Material),token);
            var outcome=result.Outcome as LocalEquipmentSocketOutcome??throw new ProtocolException("Equipment socket owner omitted its result");
            if(outcome.Result==LocalEmblemStatus.LeaseLost)throw new ProtocolException("Equipment socket account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(outcome.Result is LocalEmblemStatus.Used or LocalEmblemStatus.Replay)
            {
                var assets=outcome.Assets??throw new ProtocolException("Equipment socket omitted its committed inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
                // Native908 shares the 201/907 list ACK: the byte after success is the row count,
                // so echo only the consumed material slot and its absolute remaining stack.
                uint remaining=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==request.Material)?.Count??0;
                bodies.Add((1,908,outcome.Result==LocalEmblemStatus.Used
                    ?LocalEmblemPackets.Accepted(ImmutableArray.Create(new LocalEmblemRemainingView(request.Material,remaining)))
                    :LocalEmblemPackets.Rejected()));
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
            }
            else bodies.Add((1,908,LocalEmblemPackets.Rejected()));
            await SendAllAsync(context,packet,bodies,token);
            await context.RecordResultAsync("LocalEquipmentSocket"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.Target,request.Reference,request.Material,outcome.Reason,outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalEquipmentSocket"+outcome.Result,outcome.Reason);
        }
    }
}
