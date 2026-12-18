using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Compatibility parser for the original focused synthetic fixture API.</summary>
internal sealed class FocusedTownRoutes : ILocalTownRoutes
{
    private const int MaximumBytes = 1024 * 1024;
    private const ushort LocalTown = 38;
    private const ushort HendonTown = 39;
    private const ushort WestTown = 40;
    private const ushort TeachingTown = 117;
    private readonly PvfResourceProvider? _resources;
    private readonly object _gate = new();
    private Snapshot? _snapshot;
    private readonly record struct AreaKey(ushort Town, ushort Area);
    private sealed record Area(string MapPath, byte MinimumLevel, bool Room, LocalTownPoint? Gate,
        int? DungeonGate, ushort? RequiredQuest);
    private sealed record MapRoute(int Town, int Area, ushort? RequiredQuest);
    private sealed record Snapshot(ImmutableDictionary<AreaKey, Area> Areas,
        ImmutableDictionary<(AreaKey From, AreaKey To), ushort?> Edges,
        LocalTownPoint Exit, ImmutableArray<SeriaWarpCatalog.Warp> Warps, ImmutableArray<ResourceProbe> Probes);

    public FocusedTownRoutes(PvfResourceProvider resources) => _resources = resources ?? throw new ArgumentNullException(nameof(resources));
    private FocusedTownRoutes(Snapshot snapshot) => _snapshot = snapshot;

    public int Prepare() => Current().Areas.Count;
    public ImmutableArray<ResourceProbe> ResourceProbes => Current().Probes;
    public LocalTownPoint RoomEntryPoint => Current().Areas[new(LocalTown, 1)].Gate!;
    public LocalTownPoint? RoomEntry(ushort town, byte level)
    {
        var snapshot = Current();
        var room = snapshot.Areas[new(LocalTown, 1)].Gate!;
        return snapshot.Areas.TryGetValue(new(town, 0), out var outdoor) && level >= outdoor.MinimumLevel
            && snapshot.Edges.TryGetValue((new(town, 0), new(LocalTown, 1)), out var quest) && quest is null
            && Position(snapshot, room.Town, room.Area, level, room.X, room.Y, null) ? room : null;
    }
    public LocalTownPoint? RoomEntry(ushort town, ushort area, byte level)
    {
        if (town != TeachingTown) return town is HendonTown or WestTown && area != 0 ? null : RoomEntry(town, level);
        var snapshot = Current();
        var room = snapshot.Areas[new(LocalTown, 1)].Gate!;
        return area == 1 && Position(snapshot, town, area, level, 0, 0, null)
            && snapshot.Edges.TryGetValue((new(town, area), new(LocalTown, 1)), out var quest) && quest is null
            && Position(snapshot, room.Town, room.Area, level, room.X, room.Y, null) ? room : null;
    }
    public LocalTownPoint? RoomEntry(LocalCharacter character)
    {
        if (character.Town != TeachingTown || character.Area != 1)
            return RoomEntry(character.Town, character.Area, character.Level);
        var snapshot = Current();
        var room = snapshot.Areas[new(LocalTown, 1)].Gate!;
        return Position(snapshot, character.Town, character.Area, character.Level, character.X, character.Y, character)
            && Position(snapshot, room.Town, room.Area, character.Level, room.X, room.Y, character)
            && snapshot.Edges.TryGetValue((new(TeachingTown, 1), new(LocalTown, 1)), out var quest)
            && QuestCleared(quest, character) ? room : null;
    }
    public bool RecordsRoomReturnFrom(ushort town, ushort area) => town != TeachingTown || area != 1;
    public int? DungeonGate(ushort town, ushort area) =>
        Current().Areas.TryGetValue(new(town, area), out var value) ? value.DungeonGate : null;

    public bool IsRoom(ushort town, ushort area) =>
        Current().Areas.TryGetValue(new(town, area), out var value) && value.Room;

    // Level-only callers cannot establish a required quest's completed state.
    public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) =>
        Position(Current(), town, area, level, x, y, null);
    public bool AllowsPosition(LocalCharacter character, LocalTownPoint point) =>
        Position(Current(), point.Town, point.Area, character.Level, point.X, point.Y, character);

    public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) =>
        Transition(Current(), from, to, level, null);
    public bool AllowsTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint to) =>
        Transition(Current(), from, to, character.Level, character);
    public bool AllowsSeriaWarp(LocalCharacter character, LocalTownPoint from, LocalTownPoint to, byte kind)
    {
        var snapshot = Current();
        return Position(snapshot, from.Town, from.Area, character.Level, from.X, from.Y, character)
            && Position(snapshot, to.Town, to.Area, character.Level, to.X, to.Y, character)
            && SeriaWarpCatalog.Allows(snapshot.Warps, character, from, to, kind);
    }

    private static bool Position(Snapshot snapshot, ushort town, ushort area, byte level,
        ushort x, ushort y, LocalCharacter? character) => x <= short.MaxValue && y <= short.MaxValue
        && snapshot.Areas.TryGetValue(new(town, area), out var value) && level >= value.MinimumLevel
        && QuestCleared(value.RequiredQuest, character);
    private static bool Transition(Snapshot snapshot, LocalTownPoint from, LocalTownPoint to,
        byte level, LocalCharacter? character) => from.Direction <= 7 && to.Direction <= 7
        && Position(snapshot, from.Town, from.Area, level, from.X, from.Y, character)
        && Position(snapshot, to.Town, to.Area, level, to.X, to.Y, character)
        && snapshot.Edges.TryGetValue((new(from.Town, from.Area), new(to.Town, to.Area)), out var quest)
        && QuestCleared(quest, character);
    private static bool QuestCleared(ushort? requiredQuest, LocalCharacter? character) =>
        requiredQuest is not { } quest || character is not null
        && character.Gameplay.Quests.Cleared.GetValueOrDefault(quest) != 0;

    public LocalTownPoint? RoomExit(ushort town, ushort area, byte level)
    {
        var snapshot = Current();
        return town == LocalTown && area == 1 && Position(snapshot, town, area, level, 0, 0, null)
            && AllowsPosition(snapshot.Exit.Town, snapshot.Exit.Area, level, snapshot.Exit.X, snapshot.Exit.Y)
            ? snapshot.Exit : null;
    }

    private Snapshot Current()
    {
        lock (_gate)
        {
            if (_snapshot is not null) return _snapshot;
            var resources = _resources!;
            var index = resources.ReadIndex("town", MaximumBytes);
            if (!index.Entries.TryGetValue(LocalTown, out var path))
                throw new InvalidDataException("PVF has no local town38 definition");
            path = ResourcePath(path, "town", ".twn");
            string definition = resources.ReadText(path, MaximumBytes);
            var areas = ReadAreas(definition, LocalTown);
            string outdoor = resources.ReadText(areas[new(LocalTown, 0)].MapPath, MaximumBytes);
            string room = resources.ReadText(areas[new(LocalTown, 1)].MapPath, MaximumBytes);
            string? entrance = areas.TryGetValue(new(LocalTown, 2), out var gateArea)
                ? resources.ReadText(gateArea.MapPath, MaximumBytes) : null;
            var probes = ImmutableArray.Create(resources.Probe(index.SourcePath), resources.Probe(path),
                resources.Probe(areas[new(LocalTown, 0)].MapPath), resources.Probe(areas[new(LocalTown, 1)].MapPath));
            if (gateArea is not null) probes = probes.Add(resources.Probe(gateArea.MapPath));
            string? bridge = null, hendon = null;
            var hendonMaps = new Dictionary<ushort, string>();
            var westMaps = new Dictionary<ushort, string>();
            if (areas.TryGetValue(new(LocalTown, 3), out var bridgeArea))
            {
                if (!index.Entries.TryGetValue(HendonTown, out var hendonPath))
                    throw new InvalidDataException("PVF local bridge has no town39 definition");
                hendonPath = ResourcePath(hendonPath, "town", ".twn");
                areas = areas.AddRange(ReadAreas(resources.ReadText(hendonPath, MaximumBytes), HendonTown));
                bridge = resources.ReadText(bridgeArea.MapPath, MaximumBytes);
                hendon = resources.ReadText(areas[new(HendonTown, 0)].MapPath, MaximumBytes);
                probes = probes.Add(resources.Probe(bridgeArea.MapPath)).Add(resources.Probe(hendonPath))
                    .Add(resources.Probe(areas[new(HendonTown, 0)].MapPath));
                foreach (var (key, value) in areas.Where(row => row.Key.Town == HendonTown && row.Key.Area != 0))
                {
                    hendonMaps.Add(key.Area, resources.ReadText(value.MapPath, MaximumBytes));
                    probes = probes.Add(resources.Probe(value.MapPath));
                }
                if (index.Entries.TryGetValue(WestTown, out var westPath))
                {
                    westPath = ResourcePath(westPath, "town", ".twn");
                    areas = areas.AddRange(ReadAreas(resources.ReadText(westPath, MaximumBytes), WestTown));
                    probes = probes.Add(resources.Probe(westPath));
                    foreach (var (key, value) in areas.Where(row => row.Key.Town == WestTown))
                    {
                        westMaps.Add(key.Area, resources.ReadText(value.MapPath, MaximumBytes));
                        probes = probes.Add(resources.Probe(value.MapPath));
                    }
                }
            }
            var parsed = ReadSnapshot(areas, outdoor, room, entrance, bridge, hendon, hendonMaps, westMaps);
            _snapshot = parsed with { Probes = probes };
            return _snapshot;
        }
    }

    /// <summary>Focused parser entry for synthetic texts; production must use the PVF-backed constructor.</summary>
    public static FocusedTownRoutes Parse(string townDefinition, string outdoorMap, string roomMap, string? entranceMap = null,
        string? bridgeMap = null, string? hendonTownDefinition = null, string? hendonMap = null,
        IReadOnlyDictionary<ushort, string>? hendonAreaMaps = null, string? westTownDefinition = null,
        IReadOnlyDictionary<ushort, string>? westAreaMaps = null, string? xui = null,
        string? teachingTownDefinition = null, string? teachingMap = null)
    {
        var areas = ReadAreas(townDefinition, LocalTown);
        if (areas.ContainsKey(new(LocalTown, 3)))
        {
            if (hendonTownDefinition is null) throw new InvalidDataException("Local bridge requires the town39 definition");
            areas = areas.AddRange(ReadAreas(hendonTownDefinition, HendonTown));
            if (westTownDefinition is not null) areas = areas.AddRange(ReadAreas(westTownDefinition, WestTown));
            else if (westAreaMaps is not null) throw new InvalidDataException("Local town40 maps lack their town definition");
        }
        else if (bridgeMap is not null || hendonTownDefinition is not null || hendonMap is not null || hendonAreaMaps is not null
                 || westTownDefinition is not null || westAreaMaps is not null)
            throw new InvalidDataException("Connection resources have no local bridge area");
        if (xui is not null || teachingTownDefinition is not null || teachingMap is not null)
        {
            if (xui is null || teachingTownDefinition is null || teachingMap is null)
                throw new InvalidDataException("Seria warp preparation requires its menu and town117 map definition");
            areas = areas.AddRange(ReadAreas(teachingTownDefinition, TeachingTown));
        }
        return new(ReadSnapshot(areas, outdoorMap, roomMap, entranceMap, bridgeMap, hendonMap, hendonAreaMaps, westAreaMaps,
            xui, teachingMap));
    }

    private static ImmutableDictionary<AreaKey, Area> ReadAreas(string text, ushort town)
    {
        Bounded(text);
        var areas = ImmutableDictionary.CreateBuilder<AreaKey, Area>();
        foreach (Match block in Matches(text, @"^\[area\]\s*(.*?)^\[/area\]"))
        {
            var header = Match(block.Groups[1].Value, @"^\s*(\d+)\s+`([^`]+\.map)`");
            if (!header.Success) throw new InvalidDataException("Invalid town area header");
            int id = Number(header.Groups[1].Value);
            if (town == LocalTown ? id is not (0 or 1 or 2 or 3) : town == TeachingTown ? id != 1 : id is < 0 or > 4) continue;
            string body = block.Groups[1].Value;
            if (Match(body, @"\[(?:need quest or|except quest)\]").Success)
                throw new InvalidDataException("Local town area has unsupported alternative quest permissions");
            ushort? requiredQuest = QuestCondition(body, "need quest");
            var minimum = Match(body, @"^\[need level\]\s*(\d+)(?=\s|$)");
            if (!minimum.Success || Number(minimum.Groups[1].Value) is < 1 or > byte.MaxValue)
                throw new InvalidDataException("Local town area lacks a valid minimum level");
            string map = ResourcePath(header.Groups[2].Value, "map", ".map", addPrefix: true);
            var home = Match(body, @"`\[gate\]`\s+(\d+)\s+(\d+)(?=\s|$)");
            bool room = town == LocalTown && id == 1;
            if (room != home.Success || room && !map.Contains("seria_room", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Local town room/gate definition is not confirmed");
            LocalTownPoint? gate = null;
            var dungeon = Match(body, @"`\[dungeon gate\]`\s+(\d+)(?=\s|$)");
            if (town == LocalTown && id == 2 && (!dungeon.Success || Number(dungeon.Groups[1].Value) != 2))
                throw new InvalidDataException("Local entrance must reference the Gran worldmap gate2");
            if (home.Success)
                gate = new(town, (ushort)id, Coordinate(home.Groups[1].Value), Coordinate(home.Groups[2].Value), 5);
            // Only the already-supported Gran gate is exposed to the dungeon owner.
            int? dungeonGate = town == LocalTown && id == 2 ? 2 : null;
            if (!areas.TryAdd(new(town, (ushort)id), new(map, (byte)Number(minimum.Groups[1].Value), room, gate,
                    dungeonGate, requiredQuest)))
                throw new InvalidDataException("Duplicate local town area");
        }
        if (town == TeachingTown ? !areas.ContainsKey(new(town, 1))
            : !areas.ContainsKey(new(town, 0)) || town == LocalTown && !areas.ContainsKey(new(town, 1)))
            throw new InvalidDataException("PVF lacks a required local town area");
        return areas.ToImmutable();
    }

    private static Snapshot ReadSnapshot(ImmutableDictionary<AreaKey, Area> areas, string outdoor, string room,
        string? entrance, string? bridge, string? hendon, IReadOnlyDictionary<ushort, string>? hendonAreaMaps,
        IReadOnlyDictionary<ushort, string>? westAreaMaps, string? xui = null, string? teachingMap = null)
    {
        Bounded(outdoor); Bounded(room);
        var outdoorRoutes = ReadMapRoutes(outdoor);
        if (!outdoorRoutes.Any(row => row.Town == LocalTown && row.Area == 1 && row.RequiredQuest is null))
            throw new InvalidDataException("PVF has no unqualified town38 outdoor-to-room edge");

        string roomRoutes = Block(room, "town movable area");
        if (!Match(roomRoutes, @"\A(?:\s+-?\d+)*\s*\z").Success && !Match(roomRoutes, @"\A-?\d+(?:\s+-?\d+)*\s*\z").Success)
            throw new InvalidDataException("Room route contains unsupported conditions or invalid token boundaries");
        var numbers = Matches(roomRoutes, @"-?\d+").Select(x => Number(x.Value)).ToArray();
        int at = 0;
        LocalTownPoint? exit = null;
        var roomDestinations = new Dictionary<AreaKey, LocalTownPoint>();
        while (at < numbers.Length)
        {
            if (numbers.Length - at < 6 || numbers.Skip(at).Take(4).Any(x => x < 0))
                throw new InvalidDataException("Truncated or invalid room route rectangle");
            at += 4;
            bool terminated = false;
            while (at < numbers.Length)
            {
                if (numbers.Length - at >= 2 && numbers[at] == -1 && numbers[at + 1] == -1)
                { at += 2; terminated = true; break; }
                if (numbers.Length - at < 6) throw new InvalidDataException("Truncated room route destination");
                int town = numbers[at], area = numbers[at + 1], x = numbers[at + 2], y = numbers[at + 3];
                bool ordinary = numbers[at + 4] == 0 && numbers[at + 5] == 0;
                at += 6;
                if (town is >= 0 and <= byte.MaxValue && area is >= 0 and <= byte.MaxValue && ordinary
                    && areas.TryGetValue(new((ushort)town, (ushort)area), out var destination) && !destination.Room)
                {
                    var key = new AreaKey((ushort)town, (ushort)area);
                    var point = new LocalTownPoint(key.Town, key.Area, Coordinate(x), Coordinate(y), 5);
                    if (roomDestinations.TryGetValue(key, out var prior) && prior != point)
                        throw new InvalidDataException("Ambiguous local room exit");
                    roomDestinations[key] = point;
                    if (town == LocalTown && area == 0) exit = point;
                }
            }
            if (!terminated) throw new InvalidDataException("Room route lacks its -1/-1 terminator");
        }
        if (exit is null) throw new InvalidDataException("PVF has no ordinary town38 room-to-outdoor exit");
        var edges = ImmutableDictionary.CreateBuilder<(AreaKey From, AreaKey To), ushort?>();
        var outsideKey = new AreaKey(LocalTown, 0);
        var roomKey = new AreaKey(LocalTown, 1);
        edges.Add((outsideKey, roomKey), null);
        foreach (var key in roomDestinations.Keys) edges.Add((roomKey, key), null);
        if (areas.ContainsKey(new(LocalTown, 2)))
        {
            bool entranceEdge = outdoorRoutes.Any(row => row.Town == LocalTown && row.Area == 2 && row.RequiredQuest is null);
            if (entrance is null || !entranceEdge) throw new InvalidDataException("Gran entrance lacks its outdoor route or map");
            var routes = ReadMapRoutes(entrance);
            bool selector = routes.Any(row => row.Town == -1 && row.Area == -1 && row.RequiredQuest is null);
            bool back = routes.Any(row => row.Town == LocalTown && row.Area == 0 && row.RequiredQuest is null);
            if (!selector || !back) throw new InvalidDataException("Gran entrance lacks selector or outdoor return");
            var entranceKey = new AreaKey(LocalTown, 2);
            edges.Add((outsideKey, entranceKey), null);
            edges.Add((entranceKey, outsideKey), null);
        }
        if (areas.ContainsKey(new(LocalTown, 3)))
        {
            if (bridge is null || hendon is null || !areas.ContainsKey(new(HendonTown, 0)))
                throw new InvalidDataException("Local bridge requires both connection maps and town39 area0");
            var bridgeRoutes = ReadMapRoutes(bridge);
            var hendonRoutes = ReadMapRoutes(hendon);
            var bridgeKey = new AreaKey(LocalTown, 3);
            var hendonKey = new AreaKey(HendonTown, 0);
            edges.Add((outsideKey, bridgeKey), RouteQuest(outdoorRoutes, bridgeKey));
            edges.Add((bridgeKey, outsideKey), RouteQuest(bridgeRoutes, outsideKey));
            edges.Add((bridgeKey, hendonKey), RouteQuest(bridgeRoutes, hendonKey));
            edges.Add((hendonKey, bridgeKey), RouteQuest(hendonRoutes, bridgeKey));
            var maps = new Dictionary<ushort, string> { [0] = hendon };
            foreach (var key in areas.Keys.Where(key => key.Town == HendonTown && key.Area != 0))
            {
                if (hendonAreaMaps is null || !hendonAreaMaps.TryGetValue(key.Area, out var map))
                    throw new InvalidDataException("Local town39 area lacks its map");
                maps.Add(key.Area, map);
            }
            if (hendonAreaMaps is not null && hendonAreaMaps.Keys.Any(area => area == 0 || !maps.ContainsKey(area)))
                throw new InvalidDataException("Local town39 map has no supported area definition");
            foreach (var (area, map) in maps)
            {
                var from = new AreaKey(HendonTown, area);
                var routes = ReadMapRoutes(map).AddRange(ReadAnimatedMapRoutes(map));
                foreach (var destination in routes.Where(row => row.Town is HendonTown or WestTown
                             || row.Town == LocalTown && row.Area == 1)
                             .Select(row => new AreaKey((ushort)row.Town, (ushort)row.Area)).Distinct())
                {
                    if (!areas.ContainsKey(destination)) continue;
                    if (destination == from || destination == roomKey && !roomDestinations.ContainsKey(from))
                        throw new InvalidDataException("Local town39 route lacks its matching room return or changes no area");
                    edges.Add((from, destination), RouteQuest(routes, destination));
                }
            }
            if (areas.ContainsKey(new(WestTown, 0)))
            {
                if (westAreaMaps is null || westAreaMaps.Keys.Any(area => !areas.ContainsKey(new(WestTown, area))))
                    throw new InvalidDataException("Local town40 maps lack matching supported area definitions");
                foreach (var key in areas.Keys.Where(key => key.Town == WestTown))
                {
                    if (!westAreaMaps.TryGetValue(key.Area, out var map))
                        throw new InvalidDataException("Local town40 area lacks its map");
                    var routes = ReadMapRoutes(map).AddRange(ReadAnimatedMapRoutes(map));
                    foreach (var destination in routes.Where(row => row.Town == WestTown
                                 || row.Town == HendonTown && row.Area == 0
                                 || row.Town == LocalTown && row.Area == 1)
                                 .Select(row => new AreaKey((ushort)row.Town, (ushort)row.Area)).Distinct())
                    {
                        if (!areas.ContainsKey(destination)) continue;
                        if (destination == key || destination == roomKey && !roomDestinations.ContainsKey(key))
                            throw new InvalidDataException("Local town40 route lacks its matching room return or changes no area");
                        edges.Add((key, destination), RouteQuest(routes, destination));
                    }
                }
                // The cross-town pair and shared room must be independently
                // declared. Missing evidence never authorizes a guessed return.
                var westKey = new AreaKey(WestTown, 0);
                if (!edges.ContainsKey((hendonKey, westKey)) || !edges.ContainsKey((westKey, hendonKey))
                    || !edges.ContainsKey((westKey, roomKey)) || !edges.ContainsKey((roomKey, westKey)))
                    throw new InvalidDataException("Local town40 lacks the Hendon connection or shared room return");
            }
        }
        if (areas.ContainsKey(new(TeachingTown, 1)))
        {
            if (teachingMap is null) throw new InvalidDataException("Local town117 area1 lacks its map");
            if (RouteQuest(ReadMapRoutes(teachingMap), roomKey) is not null)
                throw new InvalidDataException("Local town117 requires an unqualified shared room return");
            edges.Add((new(TeachingTown, 1), roomKey), null);
        }
        ImmutableArray<SeriaWarpCatalog.Warp> warps = [];
        if (xui is not null)
        {
            ReadAnimatedMapRoutes(room);
            warps = SeriaWarpCatalog.Read(xui, room);
        }
        return new(areas, edges.ToImmutable(), exit, warps, []);
    }

    private static ImmutableArray<MapRoute> ReadMapRoutes(string map)
    {
        Bounded(map);
        string text = Block(map, "town movable area");
        var routes = ImmutableArray.CreateBuilder<MapRoute>();
        int cursor = 0;
        // Ordinary rows are rectangle4 + town/area2; the next quest block qualifies that row.
        foreach (Match row in Matches(text,
                     @"(?:\G|\A)\s*(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)(\s*\[quest condition\].*?\[/quest condition\])?"))
        {
            if (row.Index != cursor) throw new InvalidDataException("Town route text has an unknown boundary");
            cursor = row.Index + row.Length;
            var values = Enumerable.Range(1, 6).Select(i => Number(row.Groups[i].Value)).ToArray();
            if (values.Take(4).Any(value => value < 0)) throw new InvalidDataException("Town route has an invalid rectangle");
            bool selector = values[4] == -1 && values[5] == -1;
            if (!selector && (values[4] is < 0 or > byte.MaxValue || values[5] is < 0 or > byte.MaxValue))
                throw new InvalidDataException("Town route has an invalid destination");
            routes.Add(new(values[4], values[5], QuestCondition(row.Groups[7].Value, "quest condition")));
        }
        if (text[cursor..].Trim().Length != 0) throw new InvalidDataException("Town route has an invalid token boundary");
        return routes.ToImmutable();
    }

    private static ImmutableArray<MapRoute> ReadAnimatedMapRoutes(string map)
    {
        const string tag = "town movable area with animation";
        if (Matches(map, @"\[" + tag + @"\]").Count == 0
            && Matches(map, @"\[/" + tag + @"\]").Count == 0) return [];
        string text = Block(map, tag);
        var blocks = Matches(text, @"^\[movable area\]\s*(.*?)^\[/movable area\]");
        if (blocks.Count != Matches(text, @"\[movable area\]").Count
            || blocks.Count != Matches(text, @"\[/movable area\]").Count
            || Regex.Replace(text, @"^\[movable area\]\s*(.*?)^\[/movable area\]", "",
                RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase,
                TimeSpan.FromSeconds(1)).Trim().Length != 0)
            throw new InvalidDataException("Animated town route has an invalid block boundary");
        var routes = ImmutableArray.CreateBuilder<MapRoute>();
        foreach (Match block in blocks)
        {
            string body = block.Groups[1].Value;
            // Seria-room warp animations have no fixed move town target. They
            // are not ordinary town edges and cannot authorize a guessed route.
            int targets = Matches(body, @"\[move town\]").Count;
            if (targets == 0) continue;
            var target = Match(body, @"^\[move town\]\s*(\d+)\s+(\d+)\s*(?=\[|\z)");
            var rectangle = Match(body, @"^\[area\]\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*(?=\[|\z)");
            if (targets != 1 || Matches(body, @"\[area\]").Count != 1 || !target.Success || !rectangle.Success)
                throw new InvalidDataException("Animated town route lacks a unique rectangle or destination");
            foreach (int field in Enumerable.Range(1, 4)) Coordinate(rectangle.Groups[field].Value);
            int town = Number(target.Groups[1].Value), area = Number(target.Groups[2].Value);
            if (town > byte.MaxValue || area > byte.MaxValue)
                throw new InvalidDataException("Animated town route has an invalid destination");
            if (Match(body, @"\[(?:quest condition or|except quest|need quest)\]").Success)
                throw new InvalidDataException("Animated town route has unsupported permissions");
            routes.Add(new(town, area, QuestCondition(body, "quest condition")));
        }
        return routes.ToImmutable();
    }

    private static ushort? RouteQuest(ImmutableArray<MapRoute> routes, AreaKey destination)
    {
        var conditions = routes.Where(row => row.Town == destination.Town && row.Area == destination.Area)
            .Select(row => row.RequiredQuest).Distinct().ToArray();
        if (conditions.Length != 1) throw new InvalidDataException("Local connection route is missing or ambiguous");
        return conditions[0];
    }

    private static ushort? QuestCondition(string text, string tag)
    {
        int opening = Matches(text, @"\[" + Regex.Escape(tag) + @"\]").Count;
        int closing = Matches(text, @"\[/" + Regex.Escape(tag) + @"\]").Count;
        if (opening == 0 && closing == 0) return null;
        if (opening != 1 || closing != 1) throw new InvalidDataException("Town quest condition is missing or duplicated");
        var block = Match(text, @"^\s*\[" + Regex.Escape(tag) + @"\]\s*(.*?)^\s*\[/" + Regex.Escape(tag) + @"\]");
        if (!block.Success) throw new InvalidDataException("Town quest condition has an invalid boundary");
        var quest = Match(block.Groups[1].Value, @"\A\s*(\d+)\s*\z");
        if (!quest.Success || Number(quest.Groups[1].Value) is <= 0 or >= 30000)
            throw new InvalidDataException("Only one valid completed quest condition is supported");
        return (ushort)Number(quest.Groups[1].Value);
    }

    private static string ResourcePath(string path, string category, string suffix, bool addPrefix = false)
    {
        path = path.Replace('\\', '/');
        if (addPrefix && !path.StartsWith(category + "/", StringComparison.OrdinalIgnoreCase)) path = category + "/" + path;
        if (!path.StartsWith(category + "/", StringComparison.OrdinalIgnoreCase) || !path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            || path.Contains(':') || path.Any(char.IsControl) || path.Split('/').Any(x => x is "" or "." or ".."))
            throw new InvalidDataException("Local town path leaves its resource namespace");
        return path;
    }
    private static string Block(string text, string tag)
    {
        // Count tags independent of line boundaries: a second opening tag may
        // follow another closing tag on the same line in malformed input.
        if (Matches(text, @"\[" + Regex.Escape(tag) + @"\]").Count != 1
            || Matches(text, @"\[/" + Regex.Escape(tag) + @"\]").Count != 1)
            throw new InvalidDataException("Missing or duplicate map tag: " + tag);
        var blocks = Matches(text, @"^\[" + Regex.Escape(tag) + @"\]\s*(.*?)^\[/" + Regex.Escape(tag) + @"\]");
        if (blocks.Count != 1) throw new InvalidDataException("Missing or duplicate map block: " + tag);
        return blocks[0].Groups[1].Value;
    }
    private static int Number(string value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result)
        ? result : throw new InvalidDataException("Town resource integer exceeds its boundary");
    private static ushort Coordinate(string value) => Coordinate(Number(value));
    private static ushort Coordinate(int value) => value is >= 0 and <= short.MaxValue ? (ushort)value
        : throw new InvalidDataException("Town resource coordinate exceeds the native signed limit");
    private static void Bounded(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaximumBytes) throw new InvalidDataException("Town text exceeds its bounded parser budget");
    }
    private static Match Match(string text, string expression) => Regex.Match(text, expression,
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static MatchCollection Matches(string text, string expression) => Regex.Matches(text, expression,
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}
