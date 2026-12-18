using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;
public static class LocalAutomaticRepairModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:23}
                ?new(route.Key,new Handler(route.Value)):route;
    }
    private sealed class Handler(IFrameHandler inner):IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>packet.Body.Length==7?LocalSessionProjectionGate.RunAsync(context,token,()=>Repair(packet,context,token))
                :inner.HandleAsync(packet,context,token);

        private static async ValueTask<RouteResult> Repair(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalCharacterServicePackets.ReadAutomaticRepair(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalAutomaticRepairCommand(packet.Sequence),token);
            var outcome=result.Outcome as LocalAutomaticRepairOutcome??throw new ProtocolException("Automatic repair owner omitted its result");
            if(outcome.Result==LocalAutomaticRepairStatus.LeaseLost)throw new ProtocolException("Automatic repair owner retired");
            bool accepted=outcome.Result is LocalAutomaticRepairStatus.Repaired or LocalAutomaticRepairStatus.Unchanged or LocalAutomaticRepairStatus.Replay;
            await Send(1,23,accepted?LocalEquipmentRepairPackets.Repaired(checked((uint)outcome.Assets!.Gold),0,ushort.MaxValue):LocalCommercePackets.Rejected(0));
            if(accepted)
            {
                var assets=outcome.Assets!;LocalAssetsRules.Validate(assets,outcome.Account);
                await Send(0,13,LocalAssetsModule.BagPacket(assets));await Send(0,14,LocalAssetsModule.WornPacket(assets));
            }
            await context.RecordResultAsync("LocalAutomaticRepair"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,Revision=outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalAutomaticRepair"+outcome.Result,outcome.Reason);
            ValueTask Send(byte cls,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
        }
    }
}
public static class LocalCharacterServiceModule
{
    public static byte[] Packet(LocalServiceDeadlines deadlines,LocalServiceUsage usage,DateTimeOffset now,byte recoveryUsed=0)
    {
        LocalCharacterServiceRules.Validate(deadlines,usage);
        var rows=new List<LocalCharacterServiceView>(8);
        for(byte slot=0;slot<8;slot++)
        {
            long expiry=deadlines.Get(slot);bool active=expiry>now.ToUnixTimeSeconds();
            rows.Add(new(active?checked((uint)expiry):0,active?(slot==4?recoveryUsed:LocalCharacterServiceRules.Used(usage,slot,now)):(byte)0));
        }
        return LocalCharacterServicePackets.Snapshot(rows);
    }
    // One sent snapshot per session, released with its owner. No background writer.
    private sealed class Projection {public Guid Owner;public long Epoch;public ushort Character;public byte[]? Body;}
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,Func<DateTimeOffset>? clock=null)
    {
        var sent=new ConditionalWeakTable<GameSession,Projection>();
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                ?new(route.Key,LocalItemActionModule.Wrap(route.Value,handler=>new Handler(handler,sent,clock??(()=>DateTimeOffset.UtcNow)))):route;
    }
    private sealed class Handler(IFrameHandler inner,ConditionalWeakTable<GameSession,Projection> sent,Func<DateTimeOffset> clock):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            // A refused sibling report sent no full snapshot; do not mark
            // an unsent state as projected in this session's cache.
            if(packet.Opcode==897&&(result.Outcome=="LocalCharacterServiceUnsupported"
                ||result.Outcome is "LocalHpMpRecoveryRejected" or "LocalHpMpRecoveryPersistenceFailure"))return result;
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            if(account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.Session.Id)
                ||account.Phase!=LocalEntryPhase.TownReady&&run?.CurrentSharedRoom(account,context.Session.Snapshot)!=true)return result;
            var body=Packet(account.Premium.Services,character.Gameplay.CharacterServices,clock(),
                LocalHpMpRecoveryReceipt.Used(account,run,context.Session.Snapshot.Get<LocalHpMpRecoveryReceipt>()));
            var last=sent.GetOrCreateValue(context.Session);
            if(last.Owner==account.OwnerGuid&&last.Epoch==account.Epoch&&last.Character==character.Id&&last.Body is {} old&&old.AsSpan().SequenceEqual(body))return result;
            // The C897 usage handler already replies with this complete state.
            // Update the sent stamp here without emitting the same ACK twice.
            if(packet.Opcode!=897&&(last.Body is not null||account.Premium.Services!=LocalServiceDeadlines.Empty))
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,897,packet.Sequence,body),token);
            last.Owner=account.OwnerGuid;last.Epoch=account.Epoch;last.Character=character.Id;last.Body=body;
            return result;
        }
    }
}
