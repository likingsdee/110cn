using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    internal const int SanctuaryOutermostGate = 324;
    internal const int DestroyedCastleScenarioGate = 326;
    internal const int EternalFlameLabGate = 327;
    internal const int NoblesseCodeScenarioGate = 329;
    internal const int SeonWhiteCloudValleyGate = 352;
    internal const int SeonTheBorderlineGate = 353;
    internal const int SeonSolidarisGate = 354;
    internal const int SeonWhiteCloudValleyScenario2Gate = 372;

    // 110 级 8 大普通/英豪白图末尾挂载的孤立紧急任务占位房（SuddenDungeonMissionSystem/Map/400004859_Dummy.map）。
    private const uint SuddenDungeonMissionDummyMapId = 400004859u;
    private const string Client110DungeonFamePath = "etc/dungeonetc/antievilinfo.etc";
    private static readonly string[] DifficultyNames = ["normal", "expert", "master", "king", "slayer"];

    private sealed record Client110NormalDungeon(
        ImmutableDictionary<int, LocalDungeonDefinition> Mazes,
        ImmutableArray<ImmutableArray<(int Maze, uint Weight)>> Layouts)
    {
        public LocalDungeonDefinition Default => Mazes[0];

        public LocalDungeonDefinition? Select(byte difficulty, uint seed)
        {
            if (difficulty >= Layouts.Length)
                return null;
            var available = Layouts[difficulty];
            if (available.IsEmpty)
                return null;
            ulong pick = seed % (ulong)available.Sum(row => (long)row.Weight);
            foreach (var (maze, weight) in available)
            {
                if (pick < weight)
                    return Mazes[maze].SelectDifficulty(difficulty);
                pick -= weight;
            }
            throw new InvalidDataException("Invalid 110CN normal dungeon layout weights");
        }
    }

    private static readonly (int Gate, uint[] DungeonIds)[] Client110NormalDungeonGateMap =
    [
        // 雷米迪奥斯的圣域（WM 324）：白色大地/圣殿贝里科蒂斯（普通+英豪）+ 100~101 升级白图
        (SanctuaryOutermostGate, [100002950u, 100002951u, 100002952u, 100002953u, 100002975u, 100003025u, 100002976u]),
        // 毁坏的寂静城（WM 326）：王之摇篮/海伯伦的预言所（普通+英豪）+ 106~107 升级白图
        (DestroyedCastleScenarioGate, [100002964u, 100002974u, 100002965u, 100002969u, 100002980u, 100002981u]),
        // 永恒之光研究所（WM 327）：纳瑟乌森林/永恒之光研究所（普通+英豪）+ 108~109 升级白图
        (EternalFlameLabGate, [100002676u, 400001567u, 400001565u, 400001566u, 100002982u, 100002983u]),
        // 诺斯匹斯（WM 329）：柯涅恩山/昆法特（普通+英豪）+ 102~105 升级白图
        (NoblesseCodeScenarioGate, [100002962u, 100002963u, 100002705u, 100002706u, 100002977u, 100002978u, 100002979u]),
        // 神界：白云溪谷（WM 352 / 372）：白云灯塔/流雨瀑布
        (SeonWhiteCloudValleyGate, [100003306u, 100003307u]),
        (SeonWhiteCloudValleyScenario2Gate, [100003306u, 100003307u]),
        // 神界：迷雾高原（WM 353）：幻影幽暗岛/迷雾高原
        (SeonTheBorderlineGate, [100003308u, 100003309u]),
        // 神界：索利达里斯（WM 354）：战伐双角兽/蛇之树
        (SeonSolidarisGate, [100003310u, 100003311u])
    ];

    private ImmutableDictionary<int, ImmutableDictionary<uint, Client110NormalDungeon>> PrepareClient110NormalDungeons(
        ResourceIndex dungeons,
        ResourceIndex maps,
        ResourceIndex monsters,
        ResourceIndex? aics,
        LocalMonsterObjectTypes objectTypes,
        int scriptBudget)
    {
        var ids = Client110NormalDungeonGateMap.SelectMany(row => row.DungeonIds).ToHashSet();
        string fameText;
        try { fameText = resources.ReadText(Client110DungeonFamePath, scriptBudget); }
        catch (FileNotFoundException)
        {
            return ImmutableDictionary<int, ImmutableDictionary<uint, Client110NormalDungeon>>.Empty;
        }
        var fameByDungeon = ReadClient110DungeonFame(fameText, ids);
        var parsedCache = new Dictionary<uint, Client110NormalDungeon?>();
        var byGate = ImmutableDictionary.CreateBuilder<int, ImmutableDictionary<uint, Client110NormalDungeon>>();

        foreach (var (gate, dungeonIds) in Client110NormalDungeonGateMap)
        {
            var gateBuilder = ImmutableDictionary.CreateBuilder<uint, Client110NormalDungeon>();
            foreach (uint id in dungeonIds)
            {
                if (!parsedCache.TryGetValue(id, out var bound))
                {
                    bound = fameByDungeon.TryGetValue(id, out var fame)
                        ? TryParseClient110NormalDungeon(id, dungeons, maps, monsters, aics, objectTypes, scriptBudget, fame)
                        : null;
                    parsedCache[id] = bound;
                }

                if (bound is not null)
                    gateBuilder[id] = bound;
            }

            if (gateBuilder.Count > 0)
                byGate[gate] = gateBuilder.ToImmutable();
        }

        return byGate.ToImmutable();
    }

    private static Dictionary<uint, ImmutableArray<uint?>> ReadClient110DungeonFame(string text, IReadOnlySet<uint> ids)
    {
        var result = new Dictionary<uint, ImmutableArray<uint?>>();
        foreach (var section in Matches(text, @"^\[specific info\]\s*([\s\S]*?)^\[/specific info\]"))
        {
            string row = section.Groups[1].Value;
            var identity = Numbers(Section(row, "dungeon index", optional: true));
            if (identity is not [> 0 and <= uint.MaxValue] || !ids.Contains((uint)identity[0]))
                continue;
            string thresholds = Block(row, "difficult", optional: true);
            if (string.IsNullOrWhiteSpace(thresholds))
                continue;

            var fame = new uint?[DifficultyNames.Length];
            uint? anyDifficulty = null;
            foreach (var pair in Matches(thresholds, @"`([a-z]+)`\s+(\d+)"))
            {
                string difficulty = pair.Groups[1].Value;
                if (!uint.TryParse(pair.Groups[2].Value, out uint value))
                    throw new InvalidDataException($"Invalid 110CN dungeon fame row {identity[0]}");
                if (difficulty == "all" && anyDifficulty is null)
                {
                    anyDifficulty = value;
                    continue;
                }
                int slot = Array.IndexOf(DifficultyNames, difficulty);
                if (slot < 0 || fame[slot] is not null)
                    throw new InvalidDataException($"Invalid 110CN dungeon fame row {identity[0]}");
                fame[slot] = value;
            }
            if (!result.TryAdd((uint)identity[0], fame.Select(value => value ?? anyDifficulty).ToImmutableArray()))
                throw new InvalidDataException($"Duplicate 110CN dungeon fame row {identity[0]}");
        }
        return result;
    }

    private static ImmutableArray<ImmutableArray<(int Maze, uint Weight)>> ReadClient110NormalLayouts(string text)
    {
        long[] fixedMazes = Numbers(Section(text, "difficulty maze", optional: true));
        long[] weightedMazes = Numbers(Block(text, "difficulty random maze", optional: true));
        if (weightedMazes.Length != 0)
        {
            int offset = 0;
            var layouts = ImmutableArray.CreateBuilder<ImmutableArray<(int, uint)>>(DifficultyNames.Length);
            for (int slot = 0; slot < DifficultyNames.Length; slot++)
            {
                if (weightedMazes.Length - offset < 2)
                    throw new InvalidDataException("Incomplete 110CN normal dungeon random maze row");
                int first = Width(weightedMazes[offset++]);
                int last = Width(weightedMazes[offset++]);
                if (last < first || weightedMazes.Length - offset < last - first + 1)
                    throw new InvalidDataException("Invalid 110CN normal dungeon random maze range");
                var weights = ImmutableArray.CreateBuilder<(int, uint)>();
                for (int maze = first; maze <= last; maze++)
                {
                    uint weight = checked((uint)weightedMazes[offset++]);
                    if (weight != 0)
                        weights.Add((maze, weight));
                }
                if (weights.Count == 0)
                    throw new InvalidDataException("Empty 110CN normal dungeon random maze distribution");
                layouts.Add(weights.ToImmutable());
            }
            if (offset != weightedMazes.Length)
                throw new InvalidDataException("Unexpected 110CN normal dungeon random maze tail");
            return layouts.ToImmutable();
        }

        if (fixedMazes.Length != 0 && fixedMazes.Length != DifficultyNames.Length)
            throw new InvalidDataException("Invalid 110CN normal dungeon fixed maze table");
        return Enumerable.Range(0, DifficultyNames.Length)
            .Select(slot => ImmutableArray.Create<(int Maze, uint Weight)>((fixedMazes.Length == 0 ? 0 : Width(fixedMazes[slot]), 1)))
            .ToImmutableArray();
    }

    private Client110NormalDungeon? TryParseClient110NormalDungeon(
        uint id,
        ResourceIndex dungeons,
        ResourceIndex maps,
        ResourceIndex monsters,
        ResourceIndex? aics,
        LocalMonsterObjectTypes objectTypes,
        int scriptBudget,
        ImmutableArray<uint?> fame)
    {
        if (!dungeons.Entries.TryGetValue(id, out var dgnPath))
            return null;

        try
        {
            string dgnText = resources.ReadText(dgnPath, scriptBudget);
            var layouts = ReadClient110NormalLayouts(dgnText);
            var mazes = ImmutableDictionary.CreateBuilder<int, LocalDungeonDefinition>();
            LocalDungeonDefinition ParseMaze(int maze)
            {
                var parsed = ParseDefinition(
                    id,
                    dgnText,
                    mapId => maps.Entries.TryGetValue(mapId, out var mapPath)
                        ? resources.ReadDungeonMapText(mapPath, scriptBudget)
                        : throw new InvalidDataException($"110CN normal dungeon map {mapId} is missing"),
                    code => monsters.Entries.ContainsKey(code),
                    mazeIndex: maze,
                    mainline: true,
                    knownAic: aics is null ? null : code => aics.Entries.ContainsKey(code),
                    objectTypes: objectTypes.Lookup,
                    optionalRank: true,
                    isClient110: true) ?? throw new InvalidDataException($"Missing 110CN normal dungeon {id}/{maze}");

                parsed = StripIsolatedSuddenMissionDummyRooms(parsed) with { Client110FameByDifficulty = fame };
                LocalMainlineDungeonCatalog.RequireReachable(parsed);
                return parsed;
            }

            var primary = ParseMaze(0);
            mazes.Add(0, primary);
            var available = layouts.Select((rows, slot) => fame[slot] is not null
                && primary.SelectDifficulty((byte)slot) is not null ? rows : []).ToImmutableArray();
            foreach (int maze in available.SelectMany(rows => rows).Select(row => row.Maze).Distinct().Where(maze => maze != 0))
            {
                try { mazes.Add(maze, ParseMaze(maze)); }
                catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or OverflowException)
                {
                    // Some optional layouts require a script-only room transition. Keep
                    // the reachable layouts for this exact difficulty and omit this variant.
                }
            }
            available = available.Select(rows => rows.Where(row => mazes.ContainsKey(row.Maze)).ToImmutableArray()).ToImmutableArray();
            return new(mazes.ToImmutable(), available);
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or OverflowException)
        {
            // 单张异常白图绝不阻断其余 110CN 白图与宿主启动。
            return null;
        }
    }

    /// <summary>
    /// 110 级 8 大白图（普通+英豪）在 [map specification] 末尾附带一张孤立的紧急任务占位虚房 400004859。
    /// 从 Start 做双向门 BFS：若不可达房间全部为该占位虚房且 Boss 房可达，则剔除占位虚房以保持主路径完整连通。
    /// </summary>
    internal static LocalDungeonDefinition StripIsolatedSuddenMissionDummyRooms(LocalDungeonDefinition definition)
    {
        var roomsByPos = definition.Rooms.ToDictionary(r => ((int)r.X, (int)r.Y));
        var visited = new HashSet<(int, int)> { (definition.Start.X, definition.Start.Y) };
        var queue = new Queue<LocalDungeonRoom>();
        queue.Enqueue(definition.Start);
        while (queue.TryDequeue(out var room))
        {
            foreach (var (dx, dy, exit, entry) in new[] { (1, 0, 1, 4), (0, -1, 2, 8), (-1, 0, 4, 1), (0, 1, 8, 2) })
            {
                var next = (room.X + dx, room.Y + dy);
                if ((room.Gates & exit) != 0 && roomsByPos.TryGetValue(next, out var target) && (target.Gates & entry) != 0 && visited.Add(next))
                    queue.Enqueue(target);
            }
        }

        if (visited.Count == definition.Rooms.Length)
            return definition;

        if (!visited.Contains((definition.BossX, definition.BossY)))
            return definition;

        var unreachable = definition.Rooms.Where(r => !visited.Contains((r.X, r.Y))).ToArray();
        if (unreachable.Any(r => r.MapId != SuddenDungeonMissionDummyMapId))
            return definition;

        var reachableRooms = definition.Rooms.Where(r => visited.Contains((r.X, r.Y))).ToImmutableArray();
        var start = reachableRooms.Single(r => r.X == definition.Start.X && r.Y == definition.Start.Y);
        return definition with { Rooms = reachableRooms, Start = start };
    }
}
