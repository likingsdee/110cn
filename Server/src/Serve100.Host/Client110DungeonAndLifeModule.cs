using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Native 110CN Dungeon & Life (魔界农场) persistent build/layout module (C1921, C1908, N2089, N2086, N2096).
/// </summary>
public sealed class Client110DungeonAndLifeModule(IClient110DungeonAndLifeStore store)
{
    public IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes()
    {
        yield return Route(Client110DungeonAndLifePackets.BuildOpcode, new BuildHandler(store));
        yield return Route(Client110DungeonAndLifePackets.RemoveTreeOpcode, new RemoveTreeHandler(store));
    }

    public static async ValueTask ProjectEntryAsync(
        RouteContext context,
        ushort sequence,
        IClient110DungeonAndLifeStore store,
        CancellationToken token)
    {
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account is null || string.IsNullOrEmpty(account.Account) || !LocalEntryRules.Owns(account, context.Session.Id))
            return;

        var state = await store.ReadAsync(account.Account, token);
        await SendBuildInfoAsync(context, sequence, state, token);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
            Client110DungeonAndLifePackets.GoldNoticeOpcode, sequence,
            Client110DungeonAndLifePackets.GoldNotice(state.FarmGold)), token);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
            Client110DungeonAndLifePackets.PlayPointNoticeOpcode, sequence,
            Client110DungeonAndLifePackets.PlayPointNotice(state.PlayPoint)), token);
    }

    private static ValueTask SendBuildInfoAsync(
        RouteContext context,
        ushort sequence,
        Client110DungeonAndLifeState state,
        CancellationToken token)
    {
        var buildings = state.Buildings.IsDefaultOrEmpty
            ? Array.Empty<Client110DnlBuildingWireRow>()
            : state.Buildings.Select(b => new Client110DnlBuildingWireRow(
                b.BuildingId, b.PosX, b.PosY, b.Level, b.Field10, b.Field14, b.IsStored)).ToArray();
        var decos = state.Decorations.IsDefaultOrEmpty
            ? Array.Empty<Client110DnlDecorationWireRow>()
            : state.Decorations.Select(d => new Client110DnlDecorationWireRow(
                d.DecoId, d.PosX, d.PosY, d.ExtraParam)).ToArray();
        var trees = state.RemovedTrees.IsDefaultOrEmpty
            ? Array.Empty<byte>()
            : state.RemovedTrees.ToArray();
        var plots = state.Plots.IsDefaultOrEmpty
            ? Array.Empty<Client110DnlPlotWireRow>()
            : state.Plots.Select(p => new Client110DnlPlotWireRow(p.PlotIndex, p.CropId, p.SubState)).ToArray();
        byte[] body = Client110DungeonAndLifePackets.BuildInfoNotice(
            state.FarmScore,
            state.AppearanceSlot0,
            state.AppearanceSlot1,
            state.AppearanceSlot2,
            buildings,
            decos,
            trees,
            state.FieldLevel,
            plots,
            state.FieldAttr34);
        return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
            Client110DungeonAndLifePackets.BuildInfoNoticeOpcode, sequence, body), token);
    }

    private static KeyValuePair<RouteKey, IFrameHandler> Route(ushort opcode, IFrameHandler handler)
        => new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), handler);

    private sealed class BuildHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110PreferencePackets.ReadDungeonAndLifeBuild(packet.Body);
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account is null || string.IsNullOrEmpty(account.Account) || !LocalEntryRules.Owns(account, context.Session.Id))
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                    Client110DungeonAndLifePackets.BuildOpcode, packet.Sequence,
                    Client110PreferencePackets.DungeonAndLifeBuildRejected(1)), token);
                await context.RecordResultAsync("Client110DungeonAndLifeBuildRejected", "unauthenticated");
                return new("Client110DungeonAndLifeBuildRejected", "unauthenticated");
            }

            if (req.Action is < 1 or > 4 || req.BuildCategory is < 1 or > 3)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                    Client110DungeonAndLifePackets.BuildOpcode, packet.Sequence,
                    Client110PreferencePackets.DungeonAndLifeBuildRejected(1)), token);
                string rejected = $"action={req.Action}; cat={req.BuildCategory}";
                await context.RecordResultAsync("Client110DungeonAndLifeBuildRejected", rejected);
                return new("Client110DungeonAndLifeBuildRejected", rejected);
            }

            byte isUpgradeFlag = 0;
            await store.MutateAsync(account.Account, state =>
            {
                var (next, flag) = Client110DungeonAndLifeRules.ApplyBuild(
                    state, req.Action, req.BuildCategory,
                    req.Slot0Id, req.Slot1Id, req.Slot2Id,
                    req.ObjectId, req.PosX, req.PosY, req.OldPosX, req.OldPosY);
                isUpgradeFlag = flag;
                return next;
            }, token);

            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                Client110DungeonAndLifePackets.BuildOpcode, packet.Sequence,
                Client110PreferencePackets.DungeonAndLifeBuildAccepted(req, isUpgradeFlag)), token);
            string detail = $"action={req.Action}; cat={req.BuildCategory}; obj={req.ObjectId}; pos=({req.PosX},{req.PosY}); upgrade={isUpgradeFlag}";
            await context.RecordResultAsync("Client110DungeonAndLifeBuildAccepted", detail);
            return new("Client110DungeonAndLifeBuildAccepted", detail);
        }
    }

    private sealed class RemoveTreeHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            byte treeId = Client110DungeonAndLifePackets.ReadRemoveTree(packet.Body);
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account is null || string.IsNullOrEmpty(account.Account) || !LocalEntryRules.Owns(account, context.Session.Id))
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                    Client110DungeonAndLifePackets.RemoveTreeOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.RemoveTreeRejected(1)), token);
                await context.RecordResultAsync("Client110DungeonAndLifeRemoveTreeRejected", "unauthenticated");
                return new("Client110DungeonAndLifeRemoveTreeRejected", "unauthenticated");
            }

            await store.MutateAsync(account.Account,
                state => Client110DungeonAndLifeRules.ApplyRemoveTree(state, treeId), token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                Client110DungeonAndLifePackets.RemoveTreeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.RemoveTreeAccepted(treeId)), token);
            string detail = $"tree={treeId}";
            await context.RecordResultAsync("Client110DungeonAndLifeRemoveTreeAccepted", detail);
            return new("Client110DungeonAndLifeRemoveTreeAccepted", detail);
        }
    }
}
