using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110QuestSideRouteTests
{
    private static string PvfPath => Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? @"C:\Games\110CN\110CN\Script.pvf";
    private static string ProfilePath => Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")
        ?? @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        if (!File.Exists(PvfPath) || !File.Exists(ProfilePath))
            yield break;

        yield return ("110CN actual quest 12372 selects the Lucille story maze at Chantri",
            () => VerifyRoutes([(12372, 191, 100000555, 0, 100002002, false)]));
        yield return ("110CN actual quests 12430 to 12432 follow the three Ozma side-story mazes at Black Purgatory",
            () => VerifyRoutes([
                (12430, 162, 400001383, 0, 400004001, false),
                (12431, 162, 400001384, 0, 400004004, true),
                (12432, 162, 400001385, 0, 400004007, true)
            ]));
        yield return ("110CN actual Lucille and Ozma side stories distinguish cinematic actors from their clear objectives",
            VerifyStoryEndings);
    }

    private static Task VerifyRoutes((ushort Quest, int Gate, uint Dungeon, byte Maze, uint TargetMap, bool Layer)[] routes)
    {
        using var provider = new PvfResourceProvider(PvfPath, ProfilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var quests = new LocalQuestCatalog(provider);
        quests.Prepare();
        var dungeonCatalog = new LocalDungeonCatalog(provider, quests);
        foreach (var route in routes)
        {
            var quest = quests.Get(route.Quest)!;
            Check.True(quest is {Kind: LocalQuestKind.ClearMap, UnsupportedReason: null, HasUnsupportedEligibility: false});
            Check.Equal((int)route.TargetMap, quest.Data.Single());
            var flags = quest.Required.First().ToImmutableDictionary(id => id, _ => (byte)1);
            var character = new LocalCharacter(1, 0, "Side route", 0, quest.MinimumLevel, 1, 0,
                new(ImmutableDictionary<string, long>.Empty), 22, 4, 657, 242, 5, 0, new('A', 64))
            {
                Gameplay = LocalGameplayProfile.Empty with
                {
                    Initialized = true,
                    Progression = LocalProgressionState.Empty with {GrowType = 1},
                    Quests = LocalQuestState.Empty with {Cleared = flags}
                }
            };

            var noQuest = dungeonCatalog.GetForCharacter(route.Gate, route.Dungeon, character, 0, [], 0);
            Check.True(noQuest is null || !noQuest.QuestConnections.Contains(quest.Id), $"Q{quest.Id} leaked into a run without that quest");
            var forgedHint = dungeonCatalog.GetForCharacter(route.Gate, route.Dungeon, character, 0, [quest.Id], 0);
            Check.True(forgedHint is null || !forgedHint.QuestConnections.Contains(quest.Id), $"Q{quest.Id} trusts a stale eligibility list");
            var assets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, character.Id, character.Revision, []);
            character = LocalQuestsRules.Accept(character, assets, quest, quests);
            Check.True(dungeonCatalog.AvailableForCharacter(route.Gate, character).Contains(route.Dungeon),
                $"Q{quest.Id} does not expose D{route.Dungeon} at gate {route.Gate}");
            Check.True(dungeonCatalog.IsQuestDestination(route.Gate, route.Dungeon, quest),
                $"Q{quest.Id} is absent from the C16 server-qualified task destinations");
            foreach (uint hint in new uint[] {0, quest.Id})
            {
                var actual = dungeonCatalog.GetForCharacter(route.Gate, route.Dungeon, character, hint, [quest.Id], 0);
                Check.True(actual is not null && actual.MazeIndex == route.Maze && actual.QuestConnections.SetEquals([quest.Id]),
                    $"Q{quest.Id}/hint {hint} did not choose D{route.Dungeon}/M{route.Maze}");
                var boss = actual!.Rooms.Single(room => room.X == actual.BossX && room.Y == actual.BossY);
                Check.Equal(route.TargetMap, (route.Layer ? boss.CinematicLayer?.MapId : boss.MapId).GetValueOrDefault());
                LocalQuestsRules.RequireDungeonObjective(quest, LocalDungeonState.Empty with {Definition = actual}, quests);
            }
        }
        return Task.CompletedTask;
    }

    private static async Task VerifyStoryEndings()
    {
        using var provider = new PvfResourceProvider(PvfPath, ProfilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var quests = new LocalQuestCatalog(provider);
        quests.Prepare();
        var dungeonCatalog = new LocalDungeonCatalog(provider, quests);
        var progression = new LocalProgressionCatalog(provider);
        progression.Prepare([0]);
        foreach (var (questId, gate, dungeon, baseMap, layerMap) in new (ushort, int, uint, uint, uint?)[]
        {
            (12372, 191, 100000555, 100002002, null),
            (12431, 162, 400001384, 400004003, 400004004),
            (12432, 162, 400001385, 400004006, 400004007)
        })
        {
            var quest = quests.Get(questId)!;
            await using var fixture = await QuestCinematicTests.Fixture.Create($"110-side-story-{questId}", catalog: quests);
            var character = fixture.Account.Selected! with {Level = quest.MinimumLevel};
            await fixture.Save(character with
            {
                Gameplay = character.Gameplay with
                {
                    Quests = LocalQuestState.Empty with
                    {
                        Cleared = quest.Required.First().ToImmutableDictionary(id => id, _ => (byte)1)
                    }
                }
            });
            await fixture.Save(LocalQuestsRules.Accept(fixture.Account.Selected!, fixture.Assets, quest, quests));
            var definition = dungeonCatalog.GetForCharacter(gate, dungeon, fixture.Account.Selected!, questId, [questId], 0);
            Check.True(definition is not null, $"Q{questId} has no playable cinematic route");
            var room = definition!.Rooms.Single(row => row.MapId == baseMap);
            Check.True(room.CinematicLayer?.MapId == layerMap);
            var cell = (room.X, room.Y);
            var run = new LocalDungeonState(fixture.Account.OwnerGuid, fixture.Account.Epoch, fixture.Account.Selected!.Id,
                LocalDungeonPhase.Loading, gate, [dungeon], definition)
            {
                RunId = Guid.NewGuid(), Room = room, ActorFirst = 402, RewardLevel = quest.MinimumLevel, Visited = [cell]
            };
            var navigation = new LocalDungeonExecutor(fixture.EntryStore, new LocalTownRoutes(provider), dungeonCatalog,
                new FoundationExecutor(), fixture.AssetsStore, quests, true);
            var combat = new LocalDungeonCombatExecutor(fixture.AssetsStore, quests, progression,
                new ZeroExperience(), new FoundationExecutor(), enabled: true);
            CommandContext Context() => new(fixture.Account.OwnerGuid, new(true, 0, null,
                ImmutableDictionary<Type, IModuleState>.Empty.Add(typeof(LocalAccountSnapshot), fixture.Account)
                    .Add(typeof(LocalAssetsSnapshot), fixture.Assets).Add(typeof(LocalDungeonState), run)));
            IModuleOutcome Apply(CommandEffect effect)
            {
                using var prepared = effect.Prepared;
                Check.True(prepared?.Commit() is null);
                var outcome = (prepared?.Success ?? effect).Outcome!;
                foreach (var state in outcome.StateChanges)
                {
                    if (state is LocalDungeonState currentRun) run = currentRun;
                    if (state is LocalAccountSnapshot account) fixture.Account = account;
                    if (state is LocalAssetsSnapshot assets) fixture.Assets = assets;
                }
                return outcome;
            }
            uint Remaining() => LocalQuestsRules.Remaining(fixture.Account.Selected!, fixture.Assets, quest, quests, inDungeon: true);
            async Task<LocalDungeonCombatOutcome> Death(uint code, byte reason)
            {
                var currentRoom = run.Scene!;
                int index = currentRoom.Monsters.IndexOf(currentRoom.Monsters.Single(monster => monster.Code == code));
                ushort actor = checked((ushort)(LocalDungeonNavigation.ActorBase(run with {Room = currentRoom}) + index));
                ushort owner = reason == 7 ? ushort.MaxValue : fixture.Account.Selected!.Id;
                byte[] body = new byte[74];
                BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), owner);
                body[68] = reason;
                var report = new LocalDungeonDeathCommand(actor, owner, body.ToImmutableArray());
                var death = (LocalDungeonCombatOutcome)Apply(await combat.ExecuteAsync(report, Context(), default));
                Check.True(death.Result == LocalDungeonCombatStatus.Accepted, $"Q{questId} actor {code}: {death.Reason}");
                return death;
            }

            Check.True(Apply(await navigation.ExecuteAsync(new LocalDungeonLoadedCommand(), Context(), default))
                is LocalDungeonOutcome {Result: LocalDungeonStatus.Loaded});
            Check.Equal(1u, Remaining());
            Check.True(!run.DungeonCleared);
            if (layerMap is null)
            {
                var appearance = await Death(109012305, 7);
                Check.True(!appearance.DungeonClearCommitted && appearance.ExperienceAward == 0 && appearance.Drops.IsEmpty);
                Check.Equal(1u, Remaining());
                Check.True((await Death(109012179, 0)).DungeonClearCommitted);
            }
            else
            {
                var transition = new LocalDungeonMoveCommand(room.X, room.Y) {Layer = true, Sequence = 1};
                Check.True(Apply(await navigation.ExecuteAsync(transition, Context(), default))
                    is LocalDungeonOutcome {Result: LocalDungeonStatus.RoomStarted});
                Check.True(run.InCinematicLayer && run.Phase == LocalDungeonPhase.Loading);
                Check.True(Apply(await navigation.ExecuteAsync(new LocalDungeonLoadedCommand(), Context(), default))
                    is LocalDungeonOutcome {Result: LocalDungeonStatus.Loaded});
                Check.Equal(1u, Remaining());
                Check.True(run.Scene?.MapId == layerMap && !run.DungeonCleared);
                var finale = await Death(75099, 7);
                Check.True(finale.DungeonClearCommitted && finale.ExperienceAward == 0 && finale.Drops.IsEmpty);
            }
            Check.Equal(0u, Remaining());
            var claim = new LocalQuestsExecutor(fixture.AssetsStore, quests, progression, _ => null,
                new FoundationExecutor(), delegatedCombat: true);
            var completed = Apply(await claim.ExecuteAsync(new LocalQuestCompleteCommand(quest.Id), Context(), default));
            Check.True(completed is LocalGameplayOutcome {Result: LocalGameplayStatus.Completed},
                $"Q{questId} turn-in: {(completed as LocalGameplayOutcome)?.Reason}");
        }
    }

    private sealed class ZeroExperience : ILocalDungeonExperienceCatalog
    {
        public string Hash {get;} = new('A', 64);
        public uint Reward(uint monsterLevel, uint characterLevel, uint type, decimal multiplier) => 0;
    }
}
