using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110MainlineArrivalResourceTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DNF110_PVF_PATH"))
            || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")))
            yield break;
        yield return ("110CN actual PVF mainline town objectives enforce arrival before claim and connect to Sky Castle entry",
            ActualMainline);
    }

    private static Task ActualMainline()
    {
        using var provider = new PvfResourceProvider(
            Environment.GetEnvironmentVariable("DNF110_PVF_PATH")!,
            Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")!,
            budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog = new LocalQuestCatalog(provider);
        catalog.Prepare();
        var towns = new Serve100.Infrastructure.Resources.LocalTownRoutes(provider) { RelaxedClient110QuestGates = true };
        ValidateOrdinaryTownPhases(catalog, towns);
        var index = provider.ReadIndex("quest", 1024 * 1024);
        var raw = index.Entries.ToDictionary(entry => (ushort)entry.Key, entry => provider.ReadText(entry.Value, 1024 * 1024));

        // Bind independently to the native resource declarations before exercising the server's game rules.
        var arrivalIds = raw.Where(entry => Tag(entry.Value, "grade") is "`[epic]`" or "`[episode]`"
            && Tag(entry.Value, "type") == "`[reach the range]`").Select(entry => entry.Key).Order().ToArray();
        Check.Equal(83, arrivalIds.Length);
        var failures = new List<string>();
        foreach (ushort id in arrivalIds)
        {
            try
            {
                var quest = catalog.Get(id)!;
                Check.True(quest is { Kind: LocalQuestKind.ReachRange, Client110Verified: true, UnsupportedReason: null });
                Check.Equal(Numbers(raw[id], "sub type").Single(), quest.Subtype);
                Check.True(Numbers(raw[id], "int data").SequenceEqual(quest.Data));
                ExerciseArrival(quest, catalog, towns);
            }
            catch (Exception error) when (error is InvalidDataException or InvalidOperationException)
            {
                failures.Add($"Q{id}: {error.Message}");
            }
        }
        Check.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

        ushort[] chain = [3155, 3156, 3160, 3168, 21094, 3169, 3170, 3171];
        for (int i = 1; i < chain.Length; i++)
        {
            ushort previous = chain[i - 1];
            ushort next = chain[i];
            if (previous != 3155)
                Check.True(Numbers(raw[previous], "relation quest").Contains(next), $"Native Q{previous} successor");
            Check.True(catalog.Get(next)!.Required.Any(group => group.SequenceEqual(new[] { previous })), $"Q{next} prerequisite");
        }
        Check.True(!raw.ContainsKey(3161) && !raw.ContainsKey(3162) && !raw.ContainsKey(3167));

        var learner = Character(town: 38, area: 3, x: 561, y: 234);
        var resources = Assets(learner);
        var townStep = catalog.Get(3156)!;
        Check.True(LocalQuestsRules.AcceptanceIssue(learner, townStep, catalog) is not null);
        learner = WithQuestState(learner, LocalQuestState.Empty with
        {
            Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(3155, 1)
        });
        learner = AcceptAndClaimArrival(learner, resources, townStep, catalog, towns);
        var permit = catalog.Get(3160)!;
        learner = At(learner, new LocalTownPoint(40, 3, 1094, 219, 5));
        Check.True(towns.AllowsMovement(learner, LocalTownRules.Point(learner)));
        var skyRequest = new LocalTownPoint(40, 7, 30, 210, 5);
        learner = LocalQuestsRules.Accept(At(learner, new LocalTownPoint(40, 3, 1034, 200, 5)), resources, permit, catalog, towns);
        learner = At(learner, new LocalTownPoint(40, 3, 1094, 219, 5));
        Check.True(towns.ResolveTransition(learner, LocalTownRules.Point(learner), skyRequest) is null,
            "Sky Castle stays closed while the permit is active");
        LocalQuestsRules.RequireCompletedDungeonObjective(learner, resources, permit, catalog);
        learner = LocalQuestsRules.MarkCompleted(learner, permit);
        var skyArrival = towns.ResolveTransition(learner, LocalTownRules.Point(learner), skyRequest);
        Check.True(skyArrival is { Town: 40, Area: 7 }, "Claimed Q3160 opens Sky Castle");
        learner = At(learner, skyArrival!);
        Check.Equal(185, towns.DungeonGate(learner.Town, learner.Area) ?? -1);

        var dungeons = new LocalDungeonCatalog(provider, catalog);
        var walk = catalog.Get(3168)!;
        learner = LocalQuestsRules.Accept(learner, resources, walk, catalog);
        var walkDungeon = SelectedStoryMaze(dungeons, catalog, learner, walk, 11, 3, 57894);
        var clearEvent = new LocalQuestDungeonEvent("mainline-3168-test", 11, LocalQuestDungeonEventKind.RoomCleared,
            MapId: 57894);
        learner = LocalQuestsRules.AdvanceDungeon(learner, resources, clearEvent, catalog);
        Check.Equal(0u, LocalQuestsRules.Remaining(learner, resources, walk, catalog));
        learner = LocalQuestsRules.MarkCompleted(learner, walk);
        Check.True(walkDungeon.QuestConnections.Contains(walk.Id));

        learner = At(learner, new LocalTownPoint(40, 3, 560, 220, 5));
        var transfer = catalog.Get(21094)!;
        learner = AcceptAndClaimArrival(learner, resources, transfer, catalog, towns);

        learner = At(learner with { Level = 25 }, skyArrival!);
        foreach (var (id, dungeon, maze, room) in new (ushort, uint, byte, int)[]
            { (3169, 12, 4, 57911), (3170, 13, 2, 57918), (3171, 13, 3, 57926) })
        {
            var quest = catalog.Get(id)!;
            learner = LocalQuestsRules.Accept(learner, resources, quest, catalog);
            Check.True(!learner.Gameplay.Quests.Cleared.ContainsKey(3167));
            var noPermit = WithQuestState(learner, learner.Gameplay.Quests with
            {
                Cleared = learner.Gameplay.Quests.Cleared.Remove(3160).SetItem(3167, 1)
            });
            Check.True(!dungeons.AvailableForCharacter(185, noPermit).Contains(dungeon));
            Check.True(dungeons.MinimumEntryLevel(185, dungeon, noPermit) is null);
            Check.True(dungeons.GetForCharacter(185, dungeon, noPermit, id, [id], 0) is null);
            SelectedStoryMaze(dungeons, catalog, learner, quest, dungeon, maze, room);
            learner = LocalQuestsRules.AdvanceDungeon(learner, resources,
                new LocalQuestDungeonEvent($"mainline-{id}-test", (int)dungeon, LocalQuestDungeonEventKind.RoomCleared,
                    MapId: (uint)room), catalog);
            Check.Equal(0u, LocalQuestsRules.Remaining(learner, resources, quest, catalog));
            learner = LocalQuestsRules.MarkCompleted(learner, quest);
        }
        return Task.CompletedTask;
    }

    private static void ValidateOrdinaryTownPhases(LocalQuestCatalog quests,
        Serve100.Infrastructure.Resources.LocalTownRoutes towns)
    {
        // Observe the production area selector with the persisted state and with the flags sent to the client.
        // Channel opening and ordinary town events are separate from this completed-quest phase selection.
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        towns.Prepare();
        var catalog = towns.GetType().GetField("_catalog", instance)!.GetValue(towns)!;
        var snapshot = catalog.GetType().GetMethod("Current", instance)!.Invoke(catalog, null)!;
        var selector = catalog.GetType().GetMethod("EffectiveMaps", BindingFlags.Static | BindingFlags.NonPublic)!;
        var areas = (IEnumerable)snapshot.GetType().GetProperty("Areas", instance)!.GetValue(snapshot)!;
        ushort[] affected = [6, 11, 18, 35, 38, 39, 40, 43, 68];
        var projectedAreas = new List<(ushort Town, ushort Id, object Definition)>();
        foreach (var entry in areas)
        {
            var type = entry.GetType();
            var key = type.GetProperty("Key")!.GetValue(entry)!;
            var keyType = key.GetType();
            var town = (ushort)keyType.GetProperty("Town", instance)!.GetValue(key)!;
            if (!affected.Contains(town)) continue;
            var id = (ushort)keyType.GetProperty("Area", instance)!.GetValue(key)!;
            projectedAreas.Add((town, id, type.GetProperty("Value")!.GetValue(entry)!));
        }
        Check.True(affected.SequenceEqual(projectedAreas.Select(area => area.Town).Distinct().Order()));

        string[] Maps(object area, LocalCharacter actor) =>
            ((IEnumerable<string>)selector.Invoke(null, [snapshot, area, actor, false])!).ToArray();
        LocalCharacter Project(LocalCharacter actor) => WithQuestState(actor, actor.Gameplay.Quests with
        {
            Cleared = Client110QuestsCommerceModule.BuildClearedQuestIds(actor, true, quests)
                .Where(id => id <= ushort.MaxValue).ToImmutableDictionary(id => (ushort)id, _ => (byte)1)
        });

        var early = WithQuestState(Character(), LocalQuestState.Empty with
        {
            Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(3156, 1)
        });
        foreach (byte level in new byte[] { 15, 110 })
        {
            var actor = early with { Level = level };
            var projected = Project(actor);
            Check.True(!projected.Gameplay.Quests.Cleared.ContainsKey(6352)
                && !projected.Gameplay.Quests.Cleared.ContainsKey(12312));
            if (level == 15)
                Check.True(projected.Gameplay.Quests.Cleared.Keys.All(id =>
                    !Serve100.Protocol.Client110QuestPackets.SpecialChannelUnlockQuestIds.Contains((uint)id)));
            foreach (var (town, id, area) in projectedAreas)
                Check.True(Maps(area, actor).SequenceEqual(Maps(area, projected)),
                    $"Level {level}: synthetic flags changed the phase in town {town}/{id}");
        }

        var westCoast = projectedAreas.Single(area => area.Town == 40 && area.Id == 3).Definition;
        var veteran = early with { Level = 110 };
        var storm = WithQuestState(veteran, veteran.Gameplay.Quests with
        {
            Cleared = veteran.Gameplay.Quests.Cleared.Add(6352, 1)
        });
        var later = WithQuestState(storm, storm.Gameplay.Quests with
        {
            Cleared = storm.Gameplay.Quests.Cleared.Add(12312, 1)
        });
        Check.Equal("map/Cataclysm/Town/west_coast/WestCoast_D.map", Maps(westCoast, Project(veteran)).Single());
        Check.Equal("map/Cataclysm/Town/west_coast/WestCoast_D_storm.map", Maps(westCoast, Project(storm)).Single());
        Check.Equal("map/Cataclysm/Town/WestCoastAllianceCamp/WestCoast_D_Symptom_after.map",
            Maps(westCoast, Project(later)).Single());
        foreach (var (town, id, area) in projectedAreas)
            Check.True(Maps(area, later).SequenceEqual(Maps(area, Project(later))),
                $"Genuine phase progress was not preserved in town {town}/{id}");
    }

    private static void ExerciseArrival(LocalQuestDefinition quest, LocalQuestCatalog catalog, ILocalTownRoutes towns)
    {
        LocalTownPoint destination;
        if (quest.Subtype == 0)
        {
            var npc = quest.NpcRangeTarget!;
            Check.True(npc is { Town: > 0 });
            destination = new LocalTownPoint(npc.Town, npc.Area, npc.X, npc.Y, 5);
        }
        else
        {
            Check.Equal(1, quest.Subtype);
            var data = quest.Data;
            destination = new LocalTownPoint((ushort)data[0], (ushort)data[1],
                (ushort)Math.Max(0, data[2]), (ushort)Math.Max(0, data[3]), 5);
        }

        var outside = destination with { X = (ushort)short.MaxValue };
        var actor = At(Character(), outside) with { Level = quest.MinimumLevel };
        var cleared = (quest.Required.FirstOrDefault().IsDefault ? ImmutableArray<ushort>.Empty : quest.Required[0])
            .Distinct().ToImmutableDictionary(id => id, _ => (byte)1);
        foreach (var answer in quest.Answers)
            cleared = cleared.SetItem(answer.Quest, checked((byte)(answer.Answer + 1)));
        actor = WithQuestState(actor, LocalQuestState.Empty with { Cleared = cleared });
        var candidates = from target in quest.Targets.DefaultIfEmpty(new LocalQuestTarget(-1, -1, -1))
                         from job in Enumerable.Range(0, 18)
                         from grow in Enumerable.Range(0, 6)
                         let candidate = actor with
                         {
                             Job = (byte)job,
                             Gameplay = actor.Gameplay with { Progression = actor.Gameplay.Progression with
                                 { GrowType = (byte)((Math.Max(0, target.Awakening) << 4) | grow) } }
                         }
                         where LocalQuestsRules.AcceptanceIssue(candidate, quest, catalog) is null
                         select candidate;
        actor = candidates.FirstOrDefault() ?? throw new InvalidDataException("No resource-eligible synthetic character");
        var assets = Assets(actor);
        var accepted = LocalQuestsRules.Accept(actor, assets, quest, catalog, towns);
        Check.Equal(1u, LocalQuestsRules.Remaining(accepted, assets, quest, catalog));
        Check.Throws<InvalidDataException>(() => LocalQuestsRules.RequireCompletedDungeonObjective(accepted, assets, quest, catalog));

        var definitions = LocalQuestTownRange.Eligible(accepted, catalog);
        Check.Equal(quest.Id, definitions.Single().Id);
        var unchanged = LocalQuestTownRange.Advance(accepted, accepted, definitions, towns);
        Check.True(!LocalQuestTownRange.HasArrival(unchanged.Gameplay.Quests.Active[quest.Id], quest));
        Check.True(towns.AllowsMovement(accepted, destination), "Projected town permits synthetic movement");
        var saved = LocalQuestTownRange.Advance(accepted, At(accepted, destination), definitions, towns);
        var evidence = saved.Gameplay.Quests.Active[quest.Id];
        Check.True(LocalQuestTownRange.HasArrival(evidence, quest), "In-range destination has no saved arrival");
        Check.True(evidence.Receipts.Contains(FormattableString.Invariant(
            $"town-range:{quest.Id}:{quest.Hash}:{destination.Town}:{destination.Area}:{destination.X}:{destination.Y}")));
        Check.True(!LocalQuestTownRange.HasArrival(evidence with { Receipts = ImmutableHashSet<string>.Empty }, quest));
        var departed = At(saved, outside);
        LocalQuestsRules.RequireCompletedDungeonObjective(departed, assets, quest, catalog);
        Check.Equal(0u, LocalQuestsRules.Remaining(departed, assets, quest, catalog));
        Check.True(ReferenceEquals(departed, LocalQuestTownRange.Advance(departed, departed, definitions, towns)));
    }

    private static LocalCharacter AcceptAndClaimArrival(LocalCharacter actor, LocalAssetsSnapshot assets,
        LocalQuestDefinition quest, LocalQuestCatalog catalog, ILocalTownRoutes towns)
    {
        var accepted = LocalQuestsRules.Accept(actor, assets, quest, catalog, towns);
        Check.True(LocalQuestTownRange.HasArrival(accepted.Gameplay.Quests.Active[quest.Id], quest));
        LocalQuestsRules.RequireCompletedDungeonObjective(accepted, assets, quest, catalog);
        return LocalQuestsRules.MarkCompleted(accepted, quest);
    }

    private static LocalDungeonDefinition SelectedStoryMaze(LocalDungeonCatalog dungeons, LocalQuestCatalog catalog,
        LocalCharacter actor, LocalQuestDefinition quest, uint dungeon, byte maze, int room)
    {
        Check.True(dungeons.AvailableForCharacter(185, actor).Contains(dungeon), $"Q{quest.Id} D{dungeon} missing from gate185");
        var selected = dungeons.GetForCharacter(185, dungeon, actor, quest.Id, [quest.Id], 0);
        Check.True(selected is not null && selected.MazeIndex == maze && selected.QuestConnections.Contains(quest.Id),
            $"Q{quest.Id} did not select D{dungeon}/M{maze}");
        Check.True(selected!.Rooms.Any(x => x.MapId == room));
        var minimum = dungeons.MinimumEntryLevel(185, dungeon, actor);
        Check.True(minimum is > 0 && minimum <= selected.MinimumLevel, $"Q{quest.Id} does not expose a valid entry level");
        var belowMinimum = actor with { Level = (byte)(minimum.GetValueOrDefault() - 1) };
        Check.True(!dungeons.AvailableForCharacter(185, belowMinimum).Contains(dungeon));
        Check.True(dungeons.GetForCharacter(185, dungeon, belowMinimum, quest.Id, [quest.Id], 0) is null);
        LocalQuestsRules.RequireDungeonObjective(quest, LocalDungeonState.Empty with { Definition = selected }, catalog);
        return selected;
    }

    private static LocalCharacter Character(ushort town = 38, ushort area = 0, ushort x = 400, ushort y = 220) => new(
        1, 0, "Mainline resource audit", 0, 15, 1, 0, new LocalCharacterStats(ImmutableDictionary<string, long>.Empty),
        town, area, x, y, 5, 0, "SYNTHETIC")
    {
        Gameplay = LocalGameplayProfile.Empty with { Initialized = true }
    };

    private static LocalCharacter At(LocalCharacter actor, LocalTownPoint point)
        => actor with { Town = point.Town, Area = point.Area, X = point.X, Y = point.Y, Direction = point.Direction };

    private static LocalCharacter WithQuestState(LocalCharacter actor, LocalQuestState state)
        => actor with { Gameplay = actor.Gameplay with { Quests = state } };

    private static LocalAssetsSnapshot Assets(LocalCharacter actor) => new(Guid.NewGuid(), 1, actor.Id, actor.Revision, []);

    private static string Tag(string source, string name)
        => Regex.Matches(source, @"(?m)^\[" + Regex.Escape(name) + @"\][ \t]*\r?\n([^\r\n]*)")
            .Select(match => match.Groups[1].Value.Trim()).LastOrDefault() ?? "";

    private static int[] Numbers(string source, string name)
        => Regex.Matches(Tag(source, name), @"-?\d+")
            .Select(match => int.Parse(match.Value, CultureInfo.InvariantCulture)).ToArray();
}
