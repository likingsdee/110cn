using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SpecialChannelTests
{
    public static IEnumerable<(string, Func<Task>)> FullCases()
    {
        yield return ("Actual raid and special lobbies keep the last valid position after edge movement", RejectedLobbyMovement);
    }

    private static async Task RejectedLobbyMovement()
    {
        using var config = EffectiveConfiguration.Load(Program.Root);
        using var pvf = new PvfResourceProvider(config.PvfPath, config.ClientProfilePath);
        var resources = new LocalRaidResourceCatalog(pvf);
        resources.Prepare();
        var raids = new LocalRaidLobbyCatalog(pvf, resources);
        Check.Equal(6, raids.Prepare());
        var oculus = new LocalOculusCatalog(pvf);
        oculus.Prepare();
        var towns = new LocalTownRoutes(pvf);
        towns.Prepare();

        foreach (ushort id in new ushort[] { 72, 73, 54, 66 })
        {
            var definition = LocalSpecialChannelRules.Find(id)!;
            await CheckLobby(LocalChannelKind.SpecialLobby, id, definition.RequiredQuest, definition.Town);
        }
        foreach (var kind in Enum.GetValues<LocalChannelKind>().Where(kind => LocalRaidLobbyRules.TryGetType(kind, out _)))
        {
            var lobby = LocalRaidLobbyRules.ForChannel(raids, kind)!;
            await CheckLobby(kind, lobby.ChannelType, lobby.RequiredQuest, lobby.RecruitingPoint.Town);
        }
        await CheckLobby(LocalChannelKind.Oculus, 63, LocalOculusLobbyRules.RequiredQuestId, 81);

        async Task CheckLobby(LocalChannelKind kind, ushort id, ushort quest, ushort expectedTown)
        {
            var actor = TownRouteCatalogTests.Character(100, quest);
            actor = actor with { Gameplay = actor.Gameplay with { Initialized = true,
                Tutorial = new(777, new('A', 64), new(38, 1, 450, 234, 5), true) } };
            var store = new Boundary(actor);
            var executor = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, oculus: oculus, raids: raids);
            await using var owner = new GameSession(8, executor);
            await owner.SubmitAsync(new LocalLoginCommand(kind, SpecialChannelId: kind == LocalChannelKind.SpecialLobby ? id : (ushort)0));
            await owner.SubmitAsync(new LocalListCommand());
            await owner.SubmitAsync(new LocalSelectCommand(0));
            await owner.SubmitAsync(new LocalTownSyncCommand());
            await owner.SubmitAsync(new LocalTownSyncCommand());
            var channel = owner.Snapshot.Get<LocalChannelState>()!;
            Check.True(channel.Ready && channel.Position?.Town == expectedTown, $"Channel {id} must be in its actual lobby");
            var origin = channel.Position!;
            var account = store.Current;
            int saves = store.Saves;
            using var module = new LocalEntryModule(store, [], () => 10000 + id);
            var routes = module.Routes().ToDictionary(route => route.Key, route => route.Value);
            var context = new RouteContext(owner, (_, _) => throw new InvalidOperationException("Lobby movement emitted a reply"),
                (_, _) => ValueTask.CompletedTask) { ChannelId = id };

            await Ignored(LocalEntryPackets.MotionOpcode, TownTransitionTests.MotionBody(unchecked((ushort)-4), origin.Y));
            await Ignored(35, LocalEntryTests.Position(origin.X, ushort.MaxValue));
            ushort nextX = checked((ushort)(origin.X + 1));
            await Dispatch(LocalEntryPackets.MotionOpcode, TownTransitionTests.MotionBody(nextX, origin.Y));
            Check.Equal(origin with { X = nextX }, owner.Snapshot.Get<LocalChannelState>()!.Position!);
            Check.Equal(account, store.Current);
            Check.Equal(saves, store.Saves);

            // A replaced character owner must still fail, including on an out-of-range sample.
            store.LeaseLost = true;
            await Check.ThrowsAsync<ProtocolException>(() => Dispatch(35, LocalEntryTests.Position(ushort.MaxValue, origin.Y)));

            async Task Ignored(ushort opcode, byte[] body)
            {
                var result = await Dispatch(opcode, body);
                Check.True(result.Outcome == "LocalEntryLobbyMovementIgnored", $"Channel {id}, C{opcode}: {result.Outcome}");
                Check.Equal(channel, owner.Snapshot.Get<LocalChannelState>()!);
                Check.Equal(account, owner.Snapshot.Get<LocalAccountSnapshot>()!);
                Check.Equal(saves, store.Saves);
            }

            async Task<RouteResult> Dispatch(ushort opcode, byte[] body)
            {
                var direction = PacketDirection.ClientToServer;
                var packet = PacketCodec.Decode(PacketCodec.EncodeGame(direction, 1, opcode, 1, body), TransportKind.Game, direction);
                return await routes[new(TransportKind.Game, direction, 1, opcode)].HandleAsync(packet, context, default);
            }
        }
    }
}
