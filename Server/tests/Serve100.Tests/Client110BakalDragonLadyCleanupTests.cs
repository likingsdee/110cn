using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110BakalDragonLadyCleanupTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Bakal dragon-lady clear commits only hidden room actors without extra death receipts", CleanupAsync);
    }

    private static async Task CleanupAsync()
    {
        foreach (var (dungeon, map, x, y, bossCode) in new (uint, uint, byte, byte, uint)[]
        {
            (100003153, 100007461, 1, 0, 109014474),
            (100003155, 100007473, 1, 0, 109014468),
            (100003159, 100007489, 0, 1, 109014469),
        })
        {
            await using var fixture = await QuestCinematicTests.Fixture.Create("bakal-hidden-cleanup");
            var room = new LocalDungeonRoom(x, y, map,
            [
                new(109014491, 110, 0, BlocksRoom: false),
                new(bossCode, 110, 3, BlocksRoom: true),
                new(109014805, 110, 0, BlocksRoom: false),
                new(109014525, 110, 0, BlocksRoom: false),
            ]);
            var passage = new LocalDungeonRoom(0, 0, map - 1,
                [new(109014491, 110, 0, BlocksRoom: false), new(109014491, 110, 0, BlocksRoom: true)]);
            var definition = new LocalDungeonDefinition(dungeon, 1, 0, x, y, room)
                { Rooms = [room, passage], ResourceHash = new('A', 64), UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false };
            var character = fixture.Account.Selected!;
            var run = new LocalDungeonState(fixture.Account.OwnerGuid, fixture.Account.Epoch,
                character.Id, LocalDungeonPhase.Ready, 0, [], definition)
            {
                RunId = Guid.NewGuid(), RewardLevel = character.Level,
                Client110SpecialLobbyEntry = true,
                InitializedRooms = ImmutableHashSet.Create((x, y)),
            };
            ushort first = LocalDungeonNavigation.SceneActorBase(run);
            ushort boss = checked((ushort)(first + 1));
            var raw = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(raw, boss);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4), character.Id);
            var command = new LocalDungeonDeathCommand(boss, character.Id, raw.ToImmutableArray());
            var combat = new LocalDungeonCombatExecutor(fixture.Store, new LocalGameplayRulesTests.QuestCatalog(),
                new LocalGameplayRulesTests.ProgressionCatalog(), new Experience(), new FoundationExecutor(), true);

            CommandContext Context() => new(fixture.Account.OwnerGuid, new(true, 0, null,
                ImmutableDictionary<Type, IModuleState>.Empty
                    .Add(typeof(LocalAccountSnapshot), fixture.Account)
                    .Add(typeof(LocalAssetsSnapshot), fixture.Assets).Add(typeof(LocalDungeonState), run)));

            string before = fixture.Facts();
            var discarded = await combat.ExecuteAsync(command, Context(), default);
            Check.True(discarded.Prepared is not null, ((LocalDungeonCombatOutcome?)discarded.Outcome)?.Reason ?? "Expected a prepared boss kill to discard.");
            discarded.Prepared!.Dispose();
            Check.Equal(before, fixture.Facts());
            Check.True(run.DeadActors.IsEmpty);

            var accepted = await combat.ExecuteAsync(command, Context(), default);
            Check.True(accepted.Prepared is not null, ((LocalDungeonCombatOutcome?)accepted.Outcome)?.Reason ?? "Expected a prepared boss kill to commit.");
            using (accepted.Prepared!)
            {
                var result = (LocalDungeonCombatOutcome)accepted.Prepared!.Success.Outcome!;
                Check.True(accepted.Prepared.Commit() is null);
                Check.True(result.DungeonClearCommitted);
                Check.True(result.Run.DeadActors.SetEquals(new ushort[] { first, boss, checked((ushort)(first + 3)) }));
                var frames = Client110BakalRaidModule.Client110BakalRaidCoordinator
                    .BuildDragonLadyCleanupNotices(run, result.Run, boss, 7);
                Check.Equal(2, frames.Length);
                foreach (var (frame, expectedActor) in frames.Zip(new[] { first, checked((ushort)(first + 3)) }))
                {
                    var notice = PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient);
                    Check.Equal((ushort)38, notice.Opcode);
                    Check.True(notice.Body.SequenceEqual(Client110DungeonPackets.DropsN38(expectedActor)));
                }
                Check.Equal(0, Client110BakalRaidModule.Client110BakalRaidCoordinator
                    .BuildDragonLadyCleanupNotices(run with { RunId = Guid.NewGuid() }, result.Run, boss, 7).Length);
                Check.Equal(0, Client110BakalRaidModule.Client110BakalRaidCoordinator
                    .BuildDragonLadyCleanupNotices(result.Run, result.Run, boss, 7).Length);
                Check.Equal(0, Client110BakalRaidModule.Client110BakalRaidCoordinator
                    .BuildDragonLadyCleanupNotices(run, result.Run, first, 7).Length);
                fixture.Account = result.Account;
                fixture.Assets = result.Assets!;
                run = result.Run;
            }

            Check.True(fixture.Assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(run, room, boss)));
            Check.True(!fixture.Assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(run, room, first)));
            Check.True(!fixture.Assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(run, room, checked((ushort)(first + 3)))));
            var replay = await combat.ExecuteAsync(command, Context(), default);
            Check.True(replay.Prepared is null);
            Check.Equal(LocalDungeonCombatStatus.Replay, ((LocalDungeonCombatOutcome)replay.Outcome!).Result);

            // 只有已提交首领通关、当前房已加载、龙人没有阻挡资格时才允许无奖励移除。
            run = run with { Room = passage, InitializedRooms = run.InitializedRooms.Add((0, 0)) };
            var soldier = LocalDungeonNavigation.SceneActorBase(run);
            ValueTask<CommandEffect> Report(ushort actor)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(raw, actor);
                return combat.ExecuteAsync(new LocalDungeonDeathCommand(actor, character.Id, raw.ToImmutableArray()), Context(), default);
            }
            var committed = fixture.Facts();
            var dead = run.DeadActors;
            run = run with { DeadActors = dead.Remove(boss) };
            Check.Equal(LocalDungeonCombatStatus.Rejected, ((LocalDungeonCombatOutcome)(await Report(soldier)).Outcome!).Result);
            run = run with { DeadActors = dead };
            Check.Equal(LocalDungeonCombatStatus.Rejected, ((LocalDungeonCombatOutcome)(await Report((ushort)(soldier + 1))).Outcome!).Result);
            var cleanup = (LocalDungeonCombatOutcome)(await Report(soldier)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted, cleanup.Result);
            Check.True(cleanup.Apply && !cleanup.DungeonClearCommitted && cleanup.Run.DeadActors.SetEquals(dead.Add(soldier)));
            Check.True(!cleanup.QuestChanged && cleanup.ExperienceAward == 0 && cleanup.Drops.IsEmpty);
            Check.True(!cleanup.Run.ClearedRooms.Contains((0, 0)));
            run = cleanup.Run;
            Check.Equal(LocalDungeonCombatStatus.Replay, ((LocalDungeonCombatOutcome)(await Report(soldier)).Outcome!).Result);
            Check.Equal(committed, fixture.Facts());
        }
    }

    private sealed class Experience : ILocalDungeonExperienceCatalog
    {
        public string Hash => new('E', 64);
        public uint Reward(uint monsterLevel, uint playerLevel, uint type, decimal multiplier) => 25;
    }
}
