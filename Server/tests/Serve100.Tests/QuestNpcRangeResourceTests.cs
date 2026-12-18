using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

// Independent synthetic declarations. No production/player files are changed.
internal static partial class QuestNpcRangeResourceTests
{
    internal const string QuestText = """
        [grade]
        `[epic]`
        [type]
        `[reach the range]`
        [sub type]
        0
        [int data]
        13 350 250
        [/int data]
        [level]
        17 10000
        [reward type]
        `[item]`
        [reward int data]
        0 0
        [/reward int data]
        [pre required quest]
        3161
        [/pre required quest]
        """;
    private const string Placement = "[NPC]\n13 `[right]` 599 124 0 29 `[left]` 265 125 0\n[/NPC]\n";
    private const string Road = "[town movable area]\n10 20 100 50 40 7\n[/town movable area]\n";
    private const string Area = "[area]\n3 `synthetic/npc_range.map`\n[permission]\n[need level]\n17\n[need quest]\n3159\n[/need quest]\n[/permission]\n[/area]\n";
    private static LocalQuestNpcRangeTarget Target => new(13, 40, 3, 599, 124, new string('A', 64));
    private static LocalCharacter Character(byte level = 17, params ushort[] cleared) =>
        TownRouteCatalogTests.Character(level, cleared) with { Town = 40, Area = 3, X = 599, Y = 124 };

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Quest NPC range3162 exact objective retains prerequisite reward and ordinary eligibility validation", ExactObjective);
        yield return ("Quest NPC range3162 derives NPC13 from town40 area3 base map and binds immutable resource identities", FrozenTarget);
        yield return ("Quest NPC range3162 hidden list and confirmed NPC upgrade resource fail closed on unknown visibility", VisibilityResources);
        yield return ("Town NPC range placements require legal area and actual quest phase while unpublished event variants preserve base NPCs", SceneQualifications);
    }

    public static IEnumerable<(string, Func<Task>)> FullCases()
    {
        yield return ("Actual readonly PVF duel dialogue quests and Aisha Sizki lobby placements", DuelDialogueResources);
        yield return ("Actual readonly matched PVF quest3162 NPC13 resource binding and mainline prerequisites", ActualResources);
    }

    private static Task ActualResources()
    {
        using var provider = new PvfResourceProvider(Path.Combine(Program.Root, "Data", "Pvf", "Script.pvf"),
            Path.Combine(Program.Root, "Data", "Pvf", "Client100Profile.json"));
        var routes = new LocalTownRoutes(provider); routes.Prepare();
        ValidateActualResources(provider, routes);
        return Task.CompletedTask;
    }

    private static Task ExactObjective()
    {
        var q = LocalQuestCatalog.Parse(3162, QuestText);
        Check.Equal(LocalQuestKind.ReachRange, q.Kind); Check.Equal(0, q.Subtype);
        Check.True(q.Data.SequenceEqual(new[] { 13, 350, 250 }));
        Check.Equal((byte)17, q.MinimumLevel); Check.Equal((byte)255, q.MaximumLevel);
        Check.True(q.Required.Single().SequenceEqual(new ushort[] { 3161 })); Check.True(q.Rewards.IsEmpty);
        Check.True(q.NpcRangeTarget is null, "Text parsing alone cannot establish a scene object");
        Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(3163, QuestText));
        foreach (string invalid in new[]
        {
            QuestText.Replace("epic", "normal", StringComparison.Ordinal),
            QuestText.Replace("13 350 250", "13 350 249", StringComparison.Ordinal),
            QuestText.Replace("13 350 250", "444 350 250", StringComparison.Ordinal),
            QuestText.Replace("13 350 250", "13 350 250 0", StringComparison.Ordinal),
            QuestText.Replace("[sub type]\n0", "[sub type]\n1", StringComparison.Ordinal),
            QuestText.Replace("3161", "3160", StringComparison.Ordinal),
            QuestText.Replace("3161", "3161 3160", StringComparison.Ordinal),
            QuestText + "\n[expertjob level]\n1 2\n"
        }) Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(3162, invalid));
        // Existing subtype1 rectangles retain their independent resource contract.
        var rectangle = LocalQuestCatalog.Parse(3160, QuestText.Replace("[sub type]\n0", "[sub type]\n1", StringComparison.Ordinal)
            .Replace("13 350 250", "40 3 1034 180 100 100", StringComparison.Ordinal));
        Check.Equal(1, rectangle.Subtype); Check.True(rectangle.NpcRangeTarget is null);
        return Task.CompletedTask;
    }

    private static Task FrozenTarget()
    {
        string? requested = null;
        LocalQuestNpcRangeTarget Freeze(string town = Area, string map = Placement, string townHash = "town-original", string mapHash = "map-original") =>
            TownNpcPlacements.FreezeQuest3162Target(town, townHash, path => { requested = path; return (map, mapHash); });
        var target = Freeze();
        Check.Equal("map/synthetic/npc_range.map", requested);
        Check.Equal(13U, target.NpcId); Check.Equal((ushort)40, target.Town); Check.Equal((ushort)3, target.Area);
        Check.Equal((ushort)599, target.X); Check.Equal((ushort)124, target.Y); Check.Equal(64, target.ResourceHash.Length);
        Check.Equal(target, Freeze());
        Check.True(target.ResourceHash != Freeze(townHash: "town-changed").ResourceHash);
        Check.True(target.ResourceHash != Freeze(mapHash: "map-changed").ResourceHash);
        Check.Equal((ushort)600, Freeze(map: Placement.Replace("599", "600", StringComparison.Ordinal), mapHash: "moved").X);
        foreach (string invalid in new[] { Area.Replace("3 `", "7 `", StringComparison.Ordinal), Area + Area,
            Area.Replace("[/area]", "", StringComparison.Ordinal), Area.Replace("synthetic/npc_range.map", "../outside.map", StringComparison.Ordinal) })
            Check.Throws<InvalidDataException>(() => Freeze(town: invalid));
        foreach (string invalid in InvalidMaps()) Check.Throws<InvalidDataException>(() => Freeze(map: invalid));
        Check.Throws<FileNotFoundException>(() => TownNpcPlacements.FreezeQuest3162Target(Area, "town",
            _ => throw new FileNotFoundException("Synthetic missing base map")));
        return Task.CompletedTask;
    }

    private static IEnumerable<string> InvalidMaps()
    {
        yield return "";
        yield return Placement.Replace("13 `[right]` 599 124 0", "", StringComparison.Ordinal);
        yield return Placement.Replace("599", "32768", StringComparison.Ordinal);
        yield return Placement.Replace("599 124 0", "599 124", StringComparison.Ordinal);
        yield return Placement.Replace("[right]", "[unknown]", StringComparison.Ordinal);
        yield return Placement.Replace("[/NPC]", "[quest condition]\n3161\n[/quest condition]\n[/NPC]", StringComparison.Ordinal);
        yield return "[quest condition]\n3161\n" + Placement + "[/quest condition]\n";
        yield return Placement.Replace("[/NPC]", "", StringComparison.Ordinal);
        yield return Placement + Placement;
    }

    private static Task VisibilityResources()
    {
        const string hidden = "[hidden npc]\n2 5 308 308 100000027\n[/hidden npc]\n[npc visibility quest sequence]\n6356 5962 1 12372 12361 1\n[/npc visibility quest sequence]\n";
        const string npc = "[field animation]\n`synthetic/npc.ani`\n";
        TownNpcPlacements.ValidateQuest3162Visibility(hidden, npc, TownNpcPlacements.Quest3162NpcHash);
        foreach (string invalid in new[] { hidden.Replace("2 5", "2 5 13", StringComparison.Ordinal),
            hidden.Replace("2 5", "-1 5", StringComparison.Ordinal), hidden.Replace("6356 5962 1", "6356 5962", StringComparison.Ordinal),
            hidden.Replace("6356 5962 1", "6356 13 1", StringComparison.Ordinal),
            hidden.Replace("[/hidden npc]", "", StringComparison.Ordinal), hidden + "[unknown visibility]\n13\n",
            hidden.Replace("2 5", "`conditional` 5", StringComparison.Ordinal) })
            Check.Throws<InvalidDataException>(() => ValidateVisibility(invalid, npc));
        Check.Throws<InvalidDataException>(() => TownNpcPlacements.ValidateQuest3162Visibility(hidden, npc, new string('B', 64)));
        Check.Throws<InvalidDataException>(() => ValidateVisibility(hidden, npc + "[upgrade]\n14\n[/upgrade]\n"));
        Check.Throws<InvalidDataException>(() => ValidateVisibility(hidden, ""));
        return Task.CompletedTask;
    }

    private static void ValidateVisibility(string hidden, string npc) =>
        TownNpcPlacements.ValidateQuest3162Visibility(hidden, npc, TownNpcPlacements.Quest3162NpcHash);

    private sealed class Fixture
    {
        internal readonly Dictionary<ushort, string> Towns = new()
        {
            [38] = "[area]\n0 `synthetic/outdoor.map`\n[/area]\n[area]\n1 `synthetic/seria_room.map`\n`[gate]` 450 234\n[/area]\n",
            [40] = Area + "[area]\n7 `synthetic/gate.map`\n[/area]\n"
        };
        internal readonly Dictionary<string, string> Maps = new(StringComparer.OrdinalIgnoreCase)
        {
            ["map/synthetic/outdoor.map"] = "",
            ["map/synthetic/seria_room.map"] = "[town movable area]\n858 103 30 300 38 0 433 311 0 0 -1 -1\n[/town movable area]\n",
            ["map/synthetic/npc_range.map"] = Road + Placement,
            ["map/synthetic/gate.map"] = ""
        };
        internal LocalTownRoutes Parse() => LocalTownRoutes.ParseCatalog(Towns, Maps);
        internal void Phases(string first, string second)
        {
            Towns[40] = "[phase shift]\n[condition]\n`[completed quest]` 6352\n[phase Index]\n0\n[/phase shift]\n"
                + "[phase shift]\n[condition]\n`[depend townarea event]` 1\n[phase Index]\n1\n[/phase shift]\n"
                + Towns[40].Replace("3 `synthetic/npc_range.map`", "3 `synthetic/npc_range.map`\n[phase]\n`synthetic/storm.map` `synthetic/event.map`\n[/phase]", StringComparison.Ordinal);
            Maps["map/synthetic/storm.map"] = Road + first;
            Maps["map/synthetic/event.map"] = Road + second;
        }
    }

    private static Task SceneQualifications()
    {
        var f = new Fixture(); var routes = f.Parse(); var character = Character(17, 3159, 3161);
        Check.True(routes.HasNpc(character, Target));
        foreach (var denied in new[] { Character(16, 3159, 3161), Character(17, 3161), character with { Town = 39 },
            character with { Area = 7 }, character with { X = 32768 } }) Check.True(!routes.HasNpc(denied, Target));
        Check.True(!routes.HasNpc(character, Target with { NpcId = 444 }));
        Check.True(!routes.HasNpc(character, Target with { X = 600 }));
        foreach (string invalid in InvalidMaps().Where(map => map != Placement + Placement))
        {
            f = new Fixture(); f.Maps["map/synthetic/npc_range.map"] = Road + invalid; routes = f.Parse();
            Check.True(!routes.HasNpc(character, Target));
            Check.True(routes.AllowsTransition(character, new(40, 3, 599, 124, 5), new(40, 7, 544, 119, 5)),
                "Unsupported or malformed NPC declarations do not close an ordinary declared road");
        }
        f = new Fixture(); f.Phases(Placement, Placement); routes = f.Parse();
        Check.True(routes.HasNpc(character, Target)); Check.True(routes.HasNpc(Character(17, 3159, 6352), Target));
        f.Maps.Clear(); Check.True(routes.HasNpc(character, Target), "NPC queries own the prepared immutable scene snapshot");
        foreach (string changed in new[] { "", Placement.Replace("599", "600", StringComparison.Ordinal),
            Placement.Replace("13 `[right]`", "444 `[right]`", StringComparison.Ordinal) })
        {
            f = new Fixture(); f.Phases(Placement, changed);
            f.Towns[40] += "[phase shift]\n[condition]\n`[completed quest]` 12151\n[phase Index]\n1\n[/phase shift]\n";
            routes = f.Parse();
            Check.True(routes.HasNpc(character, Target), "An event variant declared only in PVF does not replace the base NPC before NOTI589");
            Check.True(routes.HasNpc(Character(17, 3159, 6352), Target), "A known completed-quest phase still selects its own NPC scene");
            Check.True(!routes.HasNpc(Character(17, 3159, 12151), Target), "A later completed-quest phase without the same NPC still rejects the target");
        }
        f = new Fixture(); f.Phases(Placement.Replace("599", "600", StringComparison.Ordinal), Placement); routes = f.Parse();
        Check.True(!routes.HasNpc(Character(17, 3159, 6352), Target), "Selected phase coordinates are independently verified");
        f = new Fixture(); f.Phases(Placement, Placement); f.Maps.Remove("map/synthetic/event.map"); routes = f.Parse();
        Check.True(!routes.HasNpc(character, Target)); Check.True(routes.HasNpc(Character(17, 3159, 6352), Target));
        f = new Fixture(); f.Towns[40] = "[phase shift]\n[condition]\n`[unknown]` 1\n[phase Index]\n0\n[/phase shift]\n" + f.Towns[40];
        Check.True(!f.Parse().HasNpc(character, Target));
        Check.True(!LocalTownResourceTests.WestRoutes().HasNpc(character, Target), "Historical focused fixtures retain the default unsupported NPC contract");
        return Task.CompletedTask;
    }

    // The coordinator can reuse its already-open actual provider and town snapshot.
    internal static void ValidateActualResources(PvfResourceProvider resources, LocalTownRoutes routes)
    {
        var catalog = new LocalQuestCatalog(resources); Check.Equal(3, catalog.Prepare([3161, 3162, 3163]));
        var quest = catalog.Get(3162)!; Check.True(quest.UnsupportedReason is null, quest.UnsupportedReason ?? "Actual quest3162 must prepare");
        var target = quest.NpcRangeTarget ?? throw new InvalidDataException("Actual quest3162 has no prepared NPC range target");
        Check.Equal(13U, target.NpcId); Check.Equal((ushort)40, target.Town); Check.Equal((ushort)3, target.Area);
        Check.Equal((ushort)599, target.X); Check.Equal((ushort)124, target.Y);
        var index = resources.ReadIndex("quest", 1024 * 1024);
        Check.True(quest.Hash != LocalQuestCatalog.Parse(3162, resources.ReadText(index.Entries[3162], 1024 * 1024)).Hash);
        Check.True(routes.HasNpc(Character(17, 3159, 3161, 6352), target), "Actual storm phase retains unconditional NPC13 at599/124");
        Check.True(!routes.HasNpc(Character(16, 3159, 3161, 6352), target));
        Check.True(!routes.HasNpc(Character(17, 3161, 6352), target));
        var eligible = Character(23, 3159, 3161);
        eligible = eligible with { Gameplay = eligible.Gameplay with { Initialized = true } };
        Check.True(routes.HasNpc(eligible, target), "Actual early-story level23 character uses the base NPC13 without unpublished event phases");
        Check.True(!routes.HasNpc(Character(23, 3159, 3161, 12151), target), "Actual later AllianceCamp quest phase has no NPC13 target");
        Check.True(LocalQuestTownRange.SupportedNpcObjective(quest));
        Check.True(LocalQuestsRules.AcceptanceIssue(eligible, quest, catalog) is null,
            "Actual level23 character with completed3161 can accept the prepared3162 objective");
        var next = catalog.Get(3163)!;
        Check.True(next.UnsupportedReason is null && next.Required.Single().SequenceEqual(new ushort[] { 3162 }));
        Check.True(LocalQuestsRules.AcceptanceIssue(eligible, next, catalog) is not null,
            "Actual3163 keeps the completed3162 prerequisite");
    }
}
