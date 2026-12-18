using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class SkyQuestDungeonResourceTests
{
    // Asset-free grammar fixtures retain independently established IDs and room counts.
    private const string World = "[dungeon]\n291100433 [in progress] 12155 10 3167 12 3167 13 3167 14 3167 15 3167 17 3167 11 [in progress] 3163 11 [in progress] 3164\n[/dungeon]\n"
        + "[extra map]\n`level acc`\n[dungeon]\n9503 -1 9504 -1\n[/dungeon]\n[/extra map]\n";
    private sealed class Quests : ILocalQuestCatalog
    {
        internal readonly Dictionary<ushort, LocalQuestDefinition> Definitions = new()
        {
            [3162] = LocalQuestCatalog.Parse(3162, LocalGameplayRulesTests.MeetNpc),
            [3163] = Objective(3163, 57887, 3162),
            [3164] = Objective(3164, 57894, 3163)
        };
        public LocalQuestDefinition? Get(ushort id) => Definitions.GetValueOrDefault(id);
        public ImmutableArray<LocalQuestDefinition> All => Definitions.Values.ToImmutableArray();
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
    }
    private static LocalQuestDefinition Objective(ushort id, uint map, ushort prerequisite) => LocalQuestCatalog.Parse(id,
        LocalGameplayRulesTests.MeetNpc.Replace("normal", "epic", StringComparison.Ordinal)
            .Replace("meet npc", "clear map", StringComparison.Ordinal)
            .Replace("100\n[/int data]", map + "\n[/int data]", StringComparison.Ordinal)
            .Replace("1 90", "17 255", StringComparison.Ordinal)
        + "[dungeon info]\n11 -1\n[/dungeon info]\n[pre required quest]\n" + prerequisite + "\n[/pre required quest]\n");
    private static LocalCharacter Ready(ILocalQuestCatalog quests, ushort id = 3163, byte level = 23)
    {
        ushort[] cleared = id == 3163 ? [3159, 3161, 3162] : [3159, 3161, 3162, 3163];
        var character = TownRouteCatalogTests.Character(level, cleared) with { Town = 40, Area = 7, X = 544, Y = 119 };
        return character with { Gameplay = character.Gameplay with { Initialized = true, Quests = character.Gameplay.Quests with
        { Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(id, new(quests.Get(id)!.Hash, [1], ImmutableHashSet<string>.Empty)) } } };
    }
    private static string Maze(ushort quest, (int X, int Y)[] points, uint first)
    {
        string specs = string.Join(' ', points.Select((point, index) => $"`{(index == points.Length - 1 ? "boss" : "map")}` {point.X} {point.Y} {first + index}"));
        return "[maze info]\n[quest connection]\n0 " + quest + " -1\n[size]\n5 2\n[greed]\n`PPPPPPPPPPPPPPPPPPPP`\n[map specification]\n"
            + specs + "\n[/map specification]\n[start map]\n" + points[0].X + " " + points[0].Y + "\n[/start map]\n[boss map]\n"
            + points[^1].X + " " + points[^1].Y + "\n[/boss map]\n";
    }
    private static string Dungeon => "[minimum required level]\n17\n[basis level]\n20\n[maze info]\nunused ordinary maze\n"
        + "[maze info]\n[quest connection]\n0 4307 2\nunused unsupported legacy maze\n"
        + Maze(3163, [(4, 1), (3, 1), (2, 1), (1, 1), (0, 1), (0, 0), (1, 0), (2, 0), (3, 0)], 57879)
        + Maze(3164, [(3, 1), (4, 1), (4, 0), (3, 0), (2, 0), (1, 0), (0, 0)], 57888);
    private const string Room = "[monster]\n51 1 0 100 200 0 1 1 `[fixed]` `[normal]`\n[/monster]\n";
    private const string Companion = "[ai character]\n65006 990 245 0 `[character]` `[normal]` 0 0\n[/ai character]\n";
    private static string RoomText(uint map) => Room + (map is 57879 or 57894 ? Companion : "");
    private static LocalDungeonCatalog Catalog(Quests quests, string world = World, string? dungeon = null,
        IEnumerable<LocalDungeonDefinition>? gran = null, Func<uint, string>? maps = null) => LocalDungeonCatalog.ParseSkyResources(
            world, dungeon ?? Dungeon, maps ?? RoomText, code => code == 51, quests, gran);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Sky world185 complete selector grammar preserves ordinary completed and in-progress rows without extra-map grants", SelectorGrammar);
        yield return ("Sky gate185 freezes only complete3163 and3164 quest mazes and retains ordinary Gran selection", FrozenMazes);
        yield return ("Sky gate185 active hashes prerequisites levels remaining shape and hints never grant an unqualified maze", Qualifications);
        yield return ("Sky task companions freeze only explicit normal AIC65006 row0 and never become blocking monsters", Companions);
        yield return ("Puppet gate185 requires completed pass and selects only qualified3168 or3169 complete mazes", PuppetQualifications);
        yield return ("Puppet frozen resource metadata refuses missing rooms changed prerequisites and malformed companion", PuppetResourceFailures);
        yield return ("Golem gate185 freezes complete3170 and3171 mazes with ordered AIC rows and pass qualification", GolemResources);
        yield return ("Golem invalid selector task graph and reordered or conditional AIC rows are rejected", GolemResourceFailures);
    }
    public static IEnumerable<(string, Func<Task>)> FullCases()
    {
        yield return ("Actual readonly Sky Puppet and Golem gate185 qualified mazes retain complete rooms and level22 drops", ActualResources);
    }
    private static Task SelectorGrammar()
    {
        var rows = LocalDungeonCatalog.ParseSkySelector(World);
        Check.Equal(9, rows.Length);
        Check.True(rows.Any(row => row.Dungeon == 11 && row.InProgress && row.Quest == 3163));
        Check.True(rows.Any(row => row.Dungeon == 11 && row.InProgress && row.Quest == 3164));
        Check.True(rows.Any(row => row.Dungeon == 12 && !row.InProgress && row.Quest == 3167));
        Check.True(!rows.Any(row => row.Dungeon is 9503 or 9504));
        var ordinary = LocalDungeonCatalog.ParseSkySelector("[dungeon]\n3 -1 11 [in progress] 3163\n[/dungeon]\n");
        Check.True(ordinary[0] is { Dungeon: 3, Quest: -1, InProgress: false });
        foreach (string invalid in new[]
        {
            "[dungeon]\n11 [in progress]\n[/dungeon]\n", "[dungeon]\n11 [unknown] 3163\n[/dungeon]\n",
            "[dungeon]\n11 [in progress] -1\n[/dungeon]\n", "[dungeon]\n11 0\n[/dungeon]\n",
            "[dungeon]\n11 30000\n[/dungeon]\n", "[dungeon]\n-1 3163\n[/dungeon]\n",
            "[dungeon]\n11 [in progress] 3163\n", "[dungeon]\n11 [in progress] 3163\n[/dungeon]\n[dungeon]\n11 -1\n[/dungeon]\n",
            "[dungeon]\n11 [in progress] 3163 trailing\n[/dungeon]\n"
        }) Check.Throws<InvalidDataException>(() => LocalDungeonCatalog.ParseSkySelector(invalid));
        var quests = new Quests();
        foreach (string invalid in new[] { World.Replace("11 [in progress] 3164", "11 3164", StringComparison.Ordinal),
            World.Replace("11 [in progress] 3164", "12 [in progress] 3164", StringComparison.Ordinal),
            World.Replace("11 [in progress] 3163", "11 [in progress] 3163 11 [in progress] 3163", StringComparison.Ordinal) })
            Check.Throws<InvalidDataException>(() => Catalog(quests, world: invalid));
        return Task.CompletedTask;
    }
    private static Task FrozenMazes()
    {
        var quests = new Quests(); var ordinaryRoom = new LocalDungeonRoom(0, 0, 90001, []);
        var gran = new LocalDungeonDefinition(3, 1, 0, 0, 0, ordinaryRoom) { Rooms = [ordinaryRoom], ResourceHash = new string('C', 64) };
        var reads = new List<uint>(); var catalog = Catalog(quests, gran: [gran], maps: map => { reads.Add(map); return RoomText(map); });
        Check.True(reads.Order().SequenceEqual(Enumerable.Range(57879, 16).Select(map => (uint)map)), "Only the sixteen task rooms are read");
        Check.True(catalog.Available(2, 23).SequenceEqual(new uint[] { 3 })); Check.Equal(gran, catalog.Get(2, 3, 23));
        Check.Equal(gran, catalog.GetForCharacter(2, 3, Ready(quests), 0, []));
        Check.True(catalog.Available(185, 255).IsEmpty); Check.True(catalog.Get(185, 11, 255) is null);
        var first = catalog.GetForCharacter(185, 11, Ready(quests), 3163, [3163])!;
        var second = catalog.GetForCharacter(185, 11, Ready(quests, 3164), 3164, [3164])!;
        Check.Equal((byte)2, first.MazeIndex); Check.Equal(57879U, first.Start.MapId); Check.Equal(9, first.Rooms.Length);
        Check.Equal((byte)3, second.MazeIndex); Check.Equal(57888U, second.Start.MapId); Check.Equal(7, second.Rooms.Length);
        Check.True(first.QuestConnections.SetEquals(new ushort[] { 3163 }) && second.QuestConnections.SetEquals(new ushort[] { 3164 }));
        Check.True(first.Rooms.All(room => room.Monsters.Single().Level == 20));
        Check.Equal(3, catalog.PreparedDefinitions().Length);
        foreach (string invalid in new[] { Dungeon.Replace("0 3163 -1", "0 3163 2", StringComparison.Ordinal),
            Dungeon.Replace("0 3164 -1", "0 4307 -1", StringComparison.Ordinal), Dungeon.Replace("57887", "57897", StringComparison.Ordinal),
            Dungeon.Replace("[minimum required level]\n17", "[minimum required level]\n18", StringComparison.Ordinal) })
            Check.Throws<InvalidDataException>(() => Catalog(quests, dungeon: invalid));
        Check.Throws<InvalidDataException>(() => Catalog(quests, maps: _ => throw new InvalidDataException("Synthetic missing task map")));
        foreach (var invalid in new[] { quests.Get(3163)! with { Data = [999] }, quests.Get(3163)! with { DestinationDungeons = [12] },
            quests.Get(3163)! with { Required = [[3161]] }, quests.Get(3163)! with { UnsupportedReason = "Synthetic unsupported" } })
        {
            var bad = new Quests(); bad.Definitions[3163] = invalid; Check.Throws<InvalidDataException>(() => Catalog(bad));
        }
        return Task.CompletedTask;
    }
    private static Task Companions()
    {
        var quests = new Quests(); var catalog = Catalog(quests);
        foreach (var id in new ushort[] { 3163, 3164 })
        {
            var definition = catalog.GetForCharacter(185, 11, Ready(quests, id), id, [id])!;
            uint map = id == 3163 ? 57879U : 57894U;
            var companion = definition.Rooms.Single(room => room.MapId == map).Companions.Single();
            Check.Equal(65006U, companion.Code); Check.Equal((byte)5, companion.Type); Check.Equal((byte)0, companion.ScriptIndex);
            Check.Equal((byte)20, companion.Level); // LocalDungeonBasisLevel/v1, not a claimed native APC formula.
            Check.True(definition.Rooms.Where(room => room.MapId != map).All(room => room.Companions.IsEmpty));
            Check.True(definition.Rooms.SelectMany(room => room.Monsters).All(monster => monster.Code == 51 && monster.Code != 65006));
        }
        foreach (string invalid in new[]
        {
            "", Companion.Replace("65006", "65007", StringComparison.Ordinal),
            Companion.Replace("[character]", "[monster]", StringComparison.Ordinal),
            Companion.Replace("[normal]", "[champion]", StringComparison.Ordinal),
            Companion.Replace("0 0\n[/ai character]", "1 0\n[/ai character]", StringComparison.Ordinal),
            Companion.Replace("[/ai character]", "[quest condition]\n3163\n[/quest condition]\n[/ai character]", StringComparison.Ordinal),
            Companion.Replace("[/ai character]", "65006 990 245 0 `[character]` `[normal]` 0 0\n[/ai character]", StringComparison.Ordinal),
            Companion.Replace("[/ai character]", "", StringComparison.Ordinal), Companion + Companion,
            Companion.Replace("990", "2147483648", StringComparison.Ordinal)
        }) Check.Throws<InvalidDataException>(() => Catalog(quests, maps: map => map == 57879 ? Room + invalid : RoomText(map)));
        Check.Throws<InvalidDataException>(() => Catalog(quests, dungeon: Dungeon.Replace("[basis level]\n20", "[basis level]\n0", StringComparison.Ordinal)));
        var differentBasis = Catalog(quests, dungeon: Dungeon.Replace("[basis level]\n20", "[basis level]\n21", StringComparison.Ordinal));
        Check.Equal((byte)21, differentBasis.GetForCharacter(185, 11, Ready(quests), 3163, [3163])!.Start.Companions.Single().Level);
        return Task.CompletedTask;
    }
    private static Task Qualifications()
    {
        var quests = new Quests(); var catalog = Catalog(quests); var valid = Ready(quests);
        Check.True(catalog.AvailableForCharacter(185, valid).SequenceEqual(new uint[] { 11 }));
        Check.True(catalog.GetForCharacter(185, 11, valid, 0, [3163]) is { MazeIndex: 2 });
        var active = valid.Gameplay.Quests.Active[3163];
        LocalCharacter WithActive(LocalActiveQuest state) => valid with { Gameplay = valid.Gameplay with { Quests = valid.Gameplay.Quests with
        { Active = valid.Gameplay.Quests.Active.SetItem(3163, state) } } };
        var denied = new List<LocalCharacter>
        {
            valid with { Level = 16 }, valid with { Gameplay = valid.Gameplay with { Initialized = false } },
            valid with { Gameplay = valid.Gameplay with { Quests = valid.Gameplay.Quests with { Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty } } },
            valid with { Gameplay = valid.Gameplay with { Quests = valid.Gameplay.Quests with { Cleared = valid.Gameplay.Quests.Cleared.SetItem(3163, 1) } } },
            valid with { Gameplay = valid.Gameplay with { Quests = valid.Gameplay.Quests with { Cleared = valid.Gameplay.Quests.Cleared.SetItem(3162, 0) } } },
            WithActive(active with { ObjectiveHash = new string('B', 64) }), WithActive(active with { Remaining = default }),
            WithActive(active with { Remaining = [] }), WithActive(active with { Remaining = [1, 1] }),
            WithActive(active with { Remaining = [2] }), WithActive(active with { Receipts = null! })
        };
        foreach (var character in denied)
        {
            Check.True(catalog.AvailableForCharacter(185, character).IsEmpty);
            Check.True(catalog.GetForCharacter(185, 11, character, 3163, [3163]) is null);
        }
        Check.True(catalog.AvailableForCharacter(185, WithActive(active with { Remaining = [0] })).SequenceEqual(new uint[] { 11 }),
            "A ready but unclaimed accepted quest still has the in-progress owner");
        Check.True(catalog.GetForCharacter(185, 11, valid, 0, []) is null);
        Check.True(catalog.GetForCharacter(185, 11, valid, 0, [3167]) is null);
        Check.True(catalog.GetForCharacter(185, 11, valid, 3164, [3163, 3164]) is null, "An invalid hinted branch does not fall back to another task");
        Check.Throws<InvalidDataException>(() => catalog.GetForCharacter(185, 11, valid, 3164, [3163]));
        Check.Throws<InvalidDataException>(() => catalog.GetForCharacter(185, 11, valid, uint.MaxValue, [3163]));
        Check.Throws<InvalidDataException>(() => catalog.GetForCharacter(185, 11, valid, 0, default));
        Check.True(catalog.GetForCharacter(185, 12, valid, 3163, [3163]) is null);
        foreach (int gate in new[] { 1, 3, 184, 186 }) Check.True(catalog.AvailableForCharacter(gate, valid).IsEmpty);
        var original = quests.Get(3163)!; quests.Definitions[3163] = original with { Hash = new string('B', 64) };
        Check.True(catalog.AvailableForCharacter(185, Ready(quests)).IsEmpty, "A changed current quest cannot reuse the frozen maze metadata");
        quests.Definitions[3163] = original with { Data = [57894] };
        Check.True(catalog.GetForCharacter(185, 11, valid, 3163, [3163]) is null, "Matching hashes do not excuse changed frozen objective fields");
        return Task.CompletedTask;
    }
    private static Task ActualResources()
    {
        using var provider = new PvfResourceProvider(Path.Combine(Program.Root, "Data", "Pvf", "Script.pvf"),
            Path.Combine(Program.Root, "Data", "Pvf", "Client100Profile.json"));
        var quests = new LocalQuestCatalog(provider); Check.Equal(9, quests.Prepare([3161, 3162, 3163, 3164, 3167, 3168, 3169, 3170, 3171]));
        var routes = new LocalTownRoutes(provider); routes.Prepare(); Check.Equal((int?)185, routes.DungeonGate(40, 7));
        var catalog = new LocalDungeonCatalog(provider, quests);
        Check.True(catalog.Available(185, 23).IsEmpty && catalog.Get(185, 11, 23) is null);
        Check.True(catalog.Available(2, 23).Contains(3)); Check.Equal(58548U, catalog.Get(2, 3, 23)!.Start.MapId);
        foreach (var (id, maze, start, boss, count) in new (ushort, byte, uint, uint, int)[]
            { (3163, 2, 57879, 57887, 9), (3164, 3, 57888, 57894, 7) })
        {
            var character = Ready(quests, id);
            Check.True(routes.AllowsPosition(character, LocalTownRules.Point(character)));
            Check.True(catalog.AvailableForCharacter(185, character).SequenceEqual(new uint[] { 11 }));
            var definition = catalog.GetForCharacter(185, 11, character, id, [id])!;
            Check.Equal(maze, definition.MazeIndex); Check.Equal(start, definition.Start.MapId); Check.Equal(count, definition.Rooms.Length);
            Check.Equal(boss, definition.Rooms.Single(room => room.X == definition.BossX && room.Y == definition.BossY).MapId);
            Check.True(definition.Rooms.SelectMany(room => room.Monsters).Select(monster => monster.Level).Distinct().SequenceEqual(new byte[] { 20 }));
            Check.True(definition.QuestConnections.SetEquals(new[] { id }));
            uint companionMap = id == 3163 ? 57879U : 57894U;
            var companion = definition.Rooms.Single(room => room.MapId == companionMap).Companions.Single();
            Check.Equal(65006U, companion.Code); Check.Equal((byte)5, companion.Type); Check.Equal((byte)0, companion.ScriptIndex);
            Check.Equal((byte)20, companion.Level); // LocalDungeonBasisLevel/v1.
            Check.True(definition.Rooms.Where(room => room.MapId != companionMap).All(room => room.Companions.IsEmpty));
            Check.True(definition.Rooms.SelectMany(room => room.Monsters).All(monster => monster.Code != 65006));
        }
        Check.Equal(2, catalog.PreparedDefinitions().Count(definition => definition.Id == 11));
        PuppetActualResources(catalog, quests);
        GolemActualResources(catalog, quests);
        DungeonAdvancementTests.ActualResources(provider);
        TournamentResourceTests.ActualResources(provider);
        AwakeningMaterialResourceTests.ActualResources(provider);
        AwakeningScriptResourceTests.ActualResources(provider);
        DungeonCommerceTests.ActualGolemShop(provider, catalog);
        DungeonDropResourceTests.ActualResources(provider, new LocalPvfItemTemplates(provider), catalog);
        return Task.CompletedTask;
    }
}
