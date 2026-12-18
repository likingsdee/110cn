using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static partial class Client110AdvancedAndNoblesseTests
{
    private static async Task NoblesseBoardBattleAdmissionAck()
    {
        var executor = new NoblesseBoardAdmissionExecutor();
        await using var session = new GameSession(64, executor);
        var character = MakeTestCharacter(110, 141, 2);
        var account = new LocalAccountSnapshot(
            LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.Selected, [character], character);
        var channel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true,
            Position: new LocalTownPoint(141, 2, 25, 218, 0)) { SpecialChannelId = 80 };
        await session.SubmitAsync(new SeedStateCommand(account, channel));

        var outbound = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { ChannelId = 80, Client110Bridge = true };
        var routes = Client110NoblesseCodeModule.Routes([], () =>
            new DateTimeOffset(2026, 11, 24, 15, 0, 0, TimeSpan.Zero));
        var h = new Harness(session, context, routes.ToDictionary(row => row.Key, row => row.Value), outbound);

        await h.SendAsync(1994, new PacketWriter(17).Raw(Garbage13(0x71)).I32(1).Bytes());
        await h.SendAsync(1996, []);
        await h.SendAsync(1998, new PacketWriter(17).Raw(Garbage13(0x72)).I32(1).Bytes());
        var enterBattle = new PacketWriter(17).Raw(Garbage13(0x73)).I32(0).Bytes();

        outbound.Clear();
        var rejected = await h.SendAsync(2000, enterBattle);
        Check.True(outbound.Count == 1 && outbound[0] is { Class: 1, Opcode: 2000 }
            && outbound[0].Body.SequenceEqual(Client110NoblesseCodePackets.AckFailure(7)),
            "Denied board battle admission must send only an ACK2000 failure");
        Check.Equal("Client110NoblesseBattleRejected", rejected.Outcome);

        executor.AllowEntry = true;
        outbound.Clear();
        var accepted = await h.SendAsync(2000, enterBattle);
        Check.Equal("Client110NoblesseBattleStarted", accepted.Outcome);
        Check.True(outbound[0] is { Class: 1, Opcode: 2000 } && outbound[0].Body[0] == 1,
            "Retry following a denial must enter the same uncleared node");
        Check.True(outbound[1] is { Class: 0, Opcode: 27 }
            && outbound.FindIndex(frame => frame is { Class: 0, Opcode: 28 }) > 1
            && outbound.FindIndex(frame => frame is { Class: 0, Opcode: 29 })
                > outbound.FindIndex(frame => frame is { Class: 0, Opcode: 28 }),
            "Accepted board battle must send ACK2000, N27, N28 and N29 in order");
    }

    private sealed class NoblesseBoardAdmissionExecutor : ICommandExecutor
    {
        private readonly RecordingSeedExecutor _entry = new([]);

        public bool AllowEntry { get; set; }

        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (!AllowEntry && command is LocalDungeonEnterCommand)
            {
                return ValueTask.FromResult(new CommandEffect("LocalDungeon", new LocalDungeonOutcome(
                    LocalDungeonStatus.Rejected, context.Snapshot.Get<LocalAccountSnapshot>()!,
                    context.Snapshot.Get<LocalDungeonState>()!)));
            }

            return _entry.ExecuteAsync(command, context, token);
        }
    }
}
