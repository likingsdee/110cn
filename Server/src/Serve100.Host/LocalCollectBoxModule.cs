using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalCollectBoxModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        ILocalCollectBoxes boxes,Func<DateTimeOffset>? clock=null)
    {
        clock??=()=>DateTimeOffset.UtcNow;
        var sessions=new ConditionalWeakTable<GameSession,Projection>();
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                ?new(route.Key,LocalItemActionModule.Wrap(route.Value,handler=>new Restore(handler,boxes,sessions,clock))):route;
        foreach(ushort opcode in new ushort[]{1015,1016,1017,1018})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Mutate(boxes,sessions,clock));
    }

    private static byte[] State(LocalCollectBoxDefinition box,byte selected,IReadOnlyList<LocalCollectBoxBead> beads)
        =>LocalCollectBoxPackets.State(box.Index,box.Enabled&&selected==box.Index,0,box.Enabled,
            beads.Select(b=>b.Item.Template.TemplateId).ToArray());

    private sealed class Projection { public (Guid,long,ushort,bool)? Owner;public long NextCheck=long.MaxValue; }
    private sealed class Restore(IFrameHandler inner,ILocalCollectBoxes boxes,ConditionalWeakTable<GameSession,Projection> sessions,
        Func<DateTimeOffset> clock):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.Session.Id))
            {sessions.Remove(context.Session);return result;}
            var channel=context.Session.Snapshot.Get<LocalChannelState>();
            if(account.Phase is not (LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady)
                &&!LocalSpecialChannelRules.CanProjectAssets(account,channel))
            {sessions.Remove(context.Session);return result;}
            if(context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Current(account)!=true||!character.Gameplay.Initialized)return result;
            bool duel=LocalSkillBuilds.IsDuel(channel);
            var stamp=sessions.GetOrCreateValue(context.Session);var owner=(account.OwnerGuid,account.Epoch,character.Id,duel);
            var now=clock();
            if(stamp.Owner==owner&&stamp.NextCheck>now.ToUnixTimeSeconds())return result;
            byte active=character.Gameplay.CollectBox?.Selected??0;
            if(duel||!boxes.Boxes.Any(b=>b.Enabled&&b.Index==active))active=0;
            long nextCheck=long.MaxValue;
            foreach(var box in boxes.Boxes.OrderBy(b=>b.Index==active))
            {
                var visible=LocalCollectBoxRules.Visible(account,box,now);
                foreach(var bead in visible)
                {
                    if(!box.Enabled)continue;
                    nextCheck=Math.Min(nextCheck,LocalFixedExpirationPolicy.EffectiveExpiry(bead.Item)??long.MaxValue);
                    nextCheck=Math.Min(nextCheck,LocalFixedExpirationPolicy.EffectiveResourceExpiration(bead.Item.Template)??long.MaxValue);
                }
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1018,packet.Sequence,State(box,active,visible)),token);
            }
            if(active==0)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1018,packet.Sequence,
                LocalCollectBoxPackets.State(0,true,0,false,[])),token);
            stamp.Owner=owner;stamp.NextCheck=nextCheck;return result;
        }
    }

    private sealed class Mutate(ILocalCollectBoxes boxes,ConditionalWeakTable<GameSession,Projection> sessions,Func<DateTimeOffset> clock):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalCollectBoxPackets.Read(packet.Opcode,packet.Body);
            var action=packet.Opcode switch {1015=>LocalCollectBoxAction.Select,1016=>LocalCollectBoxAction.Add,
                1017=>LocalCollectBoxAction.Remove,_=>LocalCollectBoxAction.Extend};
            var result=await context.Session.SubmitAsync(new LocalCollectBoxCommand(action,request.Box,request.Slot,request.Item),token);
            var outcome=result.Outcome as LocalCollectBoxOutcome??throw new ProtocolException("Missing collection result");
            if(outcome.Retired)throw new ProtocolException("Collection account owner is retired");
            if(outcome.Success)
            {
                if(outcome.InventorySlot is ushort slot)
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,packet.Sequence,
                        LocalAssetsModule.ConsumableSlotPacket(outcome.Assets!,slot)),token);
                var box=boxes.Boxes.Single(b=>b.Index==request.Box);
                var visible=LocalCollectBoxRules.Visible(outcome.Account,box,clock());
                if(box.Enabled&&action==LocalCollectBoxAction.Add&&sessions.TryGetValue(context.Session,out var projection))
                    foreach(var bead in visible)
                        projection.NextCheck=Math.Min(projection.NextCheck,Math.Min(LocalFixedExpirationPolicy.EffectiveExpiry(bead.Item)??long.MaxValue,LocalFixedExpirationPolicy.EffectiveResourceExpiration(bead.Item.Template)??long.MaxValue));
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1018,packet.Sequence,
                    State(box,outcome.Account.Selected!.Gameplay.CollectBox!.Selected,visible)),token);
            }
            ushort error=outcome.Reason switch {"Collection slot is occupied"=>0x17,"No space for the collected bead"=>4,
                "Unknown collection box" or "This historical collection is closed" or "This collection cannot be extended"=>0x5f,_=>0x12};
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
                outcome.Success?LocalCollectBoxPackets.Accepted(packet.Opcode,request):LocalCommercePackets.Rejected(error)),token);
            return new("LocalCollectBox"+outcome.Status,outcome.Reason);
        }
    }
}
