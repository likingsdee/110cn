using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class MySqlLocalEntryTests
{
    private static async Task ServerCharacterList()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        await using var lease = await Activate(fixture);
        ILocalEntryStore store = new MySqlStateStore(lease);

        var local = await Roster(store, Guid.NewGuid());
        local = Commit(await store.PrepareCreateAsync(local, "本地人", Template, 100, default));
        var cloud = Commit(await store.PrepareLoginAsync(Guid.NewGuid(), "cloud:2", default));
        cloud = Commit(await store.PrepareSaveAsync(cloud, cloud with { Phase = LocalEntryPhase.CharacterList }, false, default));
        cloud = Commit(await store.PrepareCreateAsync(cloud, "雪山", Template, 101, default));

        using var module = new LocalEntryModule(store, [], () => 28019);
        var key = RouteTableBuilder.GameKey(781);
        Check.True(module.Routes().All(route => route.Key != key));
        var handler = module.Routes(client110Bridge: true).Single(route => route.Key == key).Value;
        await using var session = new GameSession(4, new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates()));
        await session.SubmitAsync(new LocalLoginCommand(Account: cloud.Account));
        var published = session.Snapshot.Get<LocalAccountSnapshot>()!;

        var replies = new List<WirePacket>();
        var routeContext = new RouteContext(session, (raw, _) =>
        {
            replies.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        foreach (var (server, expected) in new[] { ((byte)1, "010104000000D1A9C9BD0001000000000000"), ((byte)8, "0800") })
        {
            var request = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 781, 7, false, [server], []);
            var result = await handler.HandleAsync(request, routeContext, default);
            Check.Equal("LocalEntryServerCharacterList", result.Outcome);
            var notification = replies.Single();
            Check.Equal(((byte)0, (ushort)705), (notification.Class, notification.Opcode));
            Check.Equal(expected, Convert.ToHexString(notification.Body));
            Check.True(ReferenceEquals(published, session.Snapshot.Get<LocalAccountSnapshot>()));
            replies.Clear();
        }
    }
}
