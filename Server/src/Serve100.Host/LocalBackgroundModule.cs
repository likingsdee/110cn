using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalBackgroundModule
{
    public static IFrameHandler CreateSelectionHandler()=>new Selection();
    public static IFrameHandler WrapCharacterList(IFrameHandler inner)=>new Wrapper(inner,LocalEntryPackets.ListOpcode);
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507 or 8}
                ?new(route.Key,route.Key.Opcode==507
                    ?LocalItemActionModule.Register(route.Value,LocalItemActionOwner.Background,
                        LocalSessionProjectionGate.Serialize(new Wrapper(route.Value,507)))
                    :new Wrapper(route.Value,route.Key.Opcode)):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalBackgroundPackets.SelectOpcode),new Selection());
    }
    public static byte[] Snapshot(LocalBackgroundState state)
    {
        LocalBackgroundRules.ValidateState(state);
        return LocalBackgroundPackets.Snapshot(state.SelectedGroup,state.SelectedId,state.Owned.Select(row=>new LocalBackgroundWireEntry(row.Group,row.Id,row.ExpiresAt)).ToArray());
    }
    private static ValueTask SendSnapshot(RouteContext context,ushort sequence,LocalBackgroundState state,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalBackgroundPackets.SnapshotOpcode,sequence,Snapshot(state)),token);
    private sealed class Wrapper(IFrameHandler inner,ushort opcode):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(opcode==8)
            {
                var result=await inner.HandleAsync(packet,context,token);
                if(context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.CharacterList,Selected:null} account&&LocalEntryRules.Owns(account,context.Session.Id))
                    await SendSnapshot(context,packet.Sequence,account.Backgrounds,token);
                return result;
            }
            var dto=LocalItemActionModule.Request(context);
            var response=await context.Session.SubmitAsync(new LocalBackgroundUnlockCommand(packet.Sequence,dto.Slot,dto.List,dto.Reserved,dto.Action,dto.Argument0,dto.Argument1),token);
            var outcome=response.Outcome as LocalBackgroundOutcome??throw new ProtocolException("Background token omitted its owner outcome");
            if(outcome.Result==LocalBackgroundStatus.LeaseLost)throw new ProtocolException("Background token account owner was retired");
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,507,packet.Sequence,
                outcome.Result==LocalBackgroundStatus.Unlocked?LocalQuestTicketPackets.Accepted(dto):LocalQuestTicketPackets.Rejected(dto)),token);
            await SendSnapshot(context,packet.Sequence,outcome.Account.Backgrounds,token);
            if(outcome.Result is LocalBackgroundStatus.Unlocked or LocalBackgroundStatus.Replay)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,packet.Sequence,
                    LocalAssetsModule.ConsumableSlotPacket(outcome.Assets??throw new ProtocolException("Background source omitted its committed inventory"),dto.Slot)),token);
            await context.RecordResultAsync("LocalBackground"+outcome.Result,outcome.Reason??"Account directory committed; ClientUI NOT_OBSERVED");
            return new("LocalBackground"+outcome.Result,outcome.Reason);
        }
    }
    private sealed class Selection:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalBackgroundPackets.ReadSelection(packet.Body);
            var response=await context.Session.SubmitAsync(new LocalBackgroundSelectCommand(packet.Sequence,dto.Group,dto.Id),token);
            var outcome=response.Outcome as LocalBackgroundOutcome??throw new ProtocolException("Background selection omitted its owner outcome");
            if(outcome.Result==LocalBackgroundStatus.LeaseLost)throw new ProtocolException("Background account owner was retired");
            // Native1724 updates optimistically and has no proven ACK reader.
            // The authoritative directory restores either the committed or old selection.
            await SendSnapshot(context,packet.Sequence,outcome.Account.Backgrounds,token);
            await context.RecordResultAsync("LocalBackground"+outcome.Result,outcome.Reason??"Account background selection committed; ClientUI NOT_OBSERVED");
            return new("LocalBackground"+outcome.Result,outcome.Reason);
        }
    }
}
