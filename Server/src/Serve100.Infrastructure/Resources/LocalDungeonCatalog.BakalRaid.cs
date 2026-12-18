using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    internal static readonly ImmutableHashSet<int> BakalRaidGates = [198, 118, 119];

    private const uint BakalFirstDungeonId = 100003149u;
    private const uint BakalLastDungeonId = 100003165u;
    private const string BakalMonsterScriptPath = "contents/2022/bakalraid/etc/bakalmonster.cos";

    // 原生 PVF contents/2022/bakalraid/etc/bakalmonster.cos + bakal.etc 实证映射：
    // 动态刷怪副本（四龙与四守门将）及任意缺少静态 Boss 的房间由此按真实原生 monster index 注入 Boss。
    private static readonly ImmutableDictionary<uint, (string MonsterType, uint FallbackCode)> BakalDungeonBossMap =
        ImmutableDictionary.CreateRange(new KeyValuePair<uint, (string, uint)>[]
        {
            new(100003149u, ("bakal", 109014482u)),
            new(100003150u, ("skasa", 109014476u)),
            new(100003151u, ("sparazzi", 109014470u)),
            new(100003152u, ("hisma", 109014477u)),
            new(100003153u, ("swan", 109014474u)),
            new(100003154u, ("blona", 109014473u)),
            new(100003155u, ("steich", 109014468u)),
            new(100003156u, ("gerda", 109014472u)),
            new(100003157u, ("basilisk", 109014480u)),
            new(100003158u, ("nympha", 109014478u)),
            new(100003159u, ("eclair", 109014469u)),
            new(100003160u, ("brute", 109014471u)),
            new(100003161u, ("steel dragon", 109014479u)),
            new(100003162u, ("zamir", 109014481u)),
            new(100003163u, ("routund", 109014350u)),
            new(100003164u, ("normal monsters", 109015360u)),
            new(100003165u, ("bakal", 109014482u))
        });

    private static readonly ImmutableArray<byte> BakalSelectableDifficulties = [0, 1, 2, 3, 4];

    // 原生 Script.pvf 实证：三龙女图(100003153/3155/3159)与五条走廊图(100003160..3164)静态配置的四种龙人杂兵
    // 均带有 [init visible hide]（初始隐身不可见/不可击杀，属演出/增援占位），
    // 若保持 BlocksRoom=true 会锁死过渡房门并导致击杀三龙女 Boss 后永不判定清图发 Buff。
    private static readonly ImmutableHashSet<uint> BakalInitVisibleHideDragonMobs =
        [109014490u, 109014491u, 109014492u, 109014525u];

    private ImmutableDictionary<uint, LocalDungeonDefinition> PrepareBakalRaid(
        ResourceIndex worlds,
        ResourceIndex dungeons,
        ResourceIndex maps,
        ResourceIndex monsters,
        LocalMonsterObjectTypes objectTypes,
        int scriptBudget)
    {
        var ids = new SortedSet<uint>();
        foreach (int gate in BakalRaidGates)
        {
            if (!worlds.Entries.TryGetValue((uint)gate, out var worldPath))
                continue;
            try
            {
                string worldText = resources.ReadText(worldPath, scriptBudget);
                long[] values = Numbers(Block(worldText, "dungeon").Split("[in progress]", StringSplitOptions.None)[0]);
                foreach (var pair in values.Chunk(2))
                {
                    if (pair.Length == 2 && pair[0] is >= BakalFirstDungeonId and <= BakalLastDungeonId)
                        ids.Add((uint)pair[0]);
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException)
            {
                // Worldmap entry absent or unreadable; continue with other gates/fallback range.
            }
        }

        // 确保包含全部 17 张原生巴卡尔副本（含终结演出 100003165）。
        for (uint id = BakalFirstDungeonId; id <= BakalLastDungeonId; id++)
        {
            if (dungeons.Entries.ContainsKey(id))
                ids.Add(id);
        }

        if (ids.Count == 0)
            return ImmutableDictionary<uint, LocalDungeonDefinition>.Empty;

        var dynamicMonsterIndexByType = ReadBakalDynamicMonsterTable(scriptBudget);
        var builder = ImmutableDictionary.CreateBuilder<uint, LocalDungeonDefinition>();

        foreach (uint id in ids)
        {
            if (!dungeons.Entries.TryGetValue(id, out var dgnPath))
                continue;
            try
            {
                string dgnText = NormalizeBakalGreedGrid(resources.ReadText(dgnPath, scriptBudget));
                var parsed = ParseDefinition(
                    id,
                    dgnText,
                    mapId => maps.Entries.TryGetValue(mapId, out var mapPath)
                        ? resources.ReadText(mapPath, scriptBudget)
                        : throw new InvalidDataException($"Bakal map {mapId} is missing"),
                    code => monsters.Entries.ContainsKey(code),
                    mazeIndex: 0,
                    mainline: true,
                    objectTypes: objectTypes.Lookup,
                    optionalRank: true,
                    isClient110: true);
                if (parsed is null)
                    continue;

                parsed = SelectReachableBakalStart(parsed, dgnText);
                // 解除三龙女图与走廊图中 [init visible hide] 隐身龙人杂兵的房间阻挡，避免锁门与阻断三龙女击杀清图发 Buff。
                parsed = ClearBakalHiddenDragonBlocking(parsed);
                // 仅对四龙(100003149..3152)、四守门将(3154/3156/3157/3158)与三龙女(3153/3155/3159)注入带 NativeSpawnIndex=10000 的敌方事件 Boss；
                // 通路图(100003160..3164)保持原生小怪配置，绝不强插假想 Boss 阻塞过门。
                parsed = EnsureBakalBossSpawn(parsed, dynamicMonsterIndexByType, monsters.Entries);
                var bound = parsed with
                {
                    MinimumLevel = 1,
                    Difficulty = 0,
                    SelectableDifficulties = BakalSelectableDifficulties,
                    EntryFatigueCost = 0,
                    RoomFatigueCost = 0,
                    DisableDrops = true,
                    DisableClearReward = true,
                    DisableExperience = true,
                    UsesOrdinaryRewards = false,
                    UsesOrdinaryMonsterDrops = false,
                    ExperienceMultiplier = 0,
                    MaximumPartyMembers = 4
                };
                LocalDungeonNavigation.OrderedRooms(bound);
                builder[id] = bound;
            }
            catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or OverflowException)
            {
                // 单张异常副本绝不阻断其余巴卡尔副本与宿主启动。
            }
        }

        return builder.ToImmutable();
    }

    private Dictionary<string, uint> ReadBakalDynamicMonsterTable(int scriptBudget)
    {
        var table = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string text = resources.ReadText(BakalMonsterScriptPath, scriptBudget);
            foreach (Match block in Regex.Matches(
                text,
                @"\[MONSTER INFO\](.*?)\[/MONSTER INFO\]",
                RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1)))
            {
                string body = block.Groups[1].Value;
                var typeMatch = Regex.Match(body, @"\[MONSTER TYPE\]\s*`([^`]+)`", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                var indexMatch = Regex.Match(body, @"\[MONSTER INDEX\]\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (typeMatch.Success && indexMatch.Success
                    && uint.TryParse(indexMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint code)
                    && code > 0)
                {
                    table[typeMatch.Groups[1].Value.Trim()] = code;
                }
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or RegexMatchTimeoutException)
        {
            // Fallback table covers all 17 dungeons cleanly.
        }
        return table;
    }

    internal static LocalDungeonDefinition ClearBakalHiddenDragonBlocking(LocalDungeonDefinition definition)
    {
        bool isDragonLadyOrCorridor = definition.Id is 100003153u or 100003155u or 100003159u
            or (>= 100003160u and <= 100003164u);
        if (!isDragonLadyOrCorridor)
            return definition;

        bool anyChanged = false;
        var updatedRooms = ImmutableArray.CreateBuilder<LocalDungeonRoom>(definition.Rooms.Length);
        foreach (var room in definition.Rooms)
        {
            bool roomChanged = false;
            var monsters = ImmutableArray.CreateBuilder<LocalDungeonMonster>(room.Monsters.Length);
            foreach (var monster in room.Monsters)
            {
                if (monster.BlocksRoom && BakalInitVisibleHideDragonMobs.Contains(monster.Code))
                {
                    monsters.Add(monster with { BlocksRoom = false });
                    roomChanged = true;
                }
                else
                {
                    monsters.Add(monster);
                }
            }
            if (roomChanged)
            {
                updatedRooms.Add(room with { Monsters = monsters.MoveToImmutable() });
                anyChanged = true;
            }
            else
            {
                updatedRooms.Add(room);
            }
        }

        if (!anyChanged)
            return definition;

        var finalRooms = updatedRooms.MoveToImmutable();
        var updatedStart = finalRooms.FirstOrDefault(r => r.X == definition.Start.X && r.Y == definition.Start.Y)
            ?? definition.Start;
        return definition with { Rooms = finalRooms, Start = updatedStart };
    }

    private static LocalDungeonDefinition EnsureBakalBossSpawn(
        LocalDungeonDefinition definition,
        IReadOnlyDictionary<string, uint> dynamicMonsterByType,
        IReadOnlyDictionary<long, string> knownMonsters)
    {
        // 爆龙王正殿（100003149）原生双九宫格（3x7）实证：
        // - 1 阶段中心王座 (1,1) = 100007434 刷 1 阶段巴卡尔 109014482（锁血 50% 后由 109105723 发 C2069(1,5) 转 2 阶段）；
        // - 2 阶段中心王座 (1,5) = 100007763 刷 2 阶段巴卡尔 109014483（[clear condition] [hunt monster] 109014483 1）；
        // - .dgn 的 [boss map] 2 6 仅为语法占位，绝不在 (2,6) 刷假 Boss；BossX/BossY 对齐 2 阶段终结房 (1,5)。
        if (definition.Id == 100003149u)
        {
            byte palaceLevel = definition.BasisLevel > 0 ? definition.BasisLevel : (byte)140;
            uint phase1Code = dynamicMonsterByType.TryGetValue("bakal", out uint parsedP1) && knownMonsters.ContainsKey(parsedP1)
                ? parsedP1
                : 109014482u;
            uint phase2Code = 109014483u;

            var rooms = definition.Rooms;
            bool changed = false;

            if (knownMonsters.ContainsKey(phase1Code))
            {
                var p1Room = rooms.FirstOrDefault(r => r.X == 1 && r.Y == 1);
                if (p1Room is not null && !p1Room.Monsters.Any(m => m.Code == phase1Code && m.Type == 3 && !m.Dummy))
                {
                    var p1Boss = new LocalDungeonMonster(phase1Code, palaceLevel, Type: 3, BlocksRoom: true) { NativeSpawnIndex = 10000u };
                    var updatedP1 = p1Room with { Monsters = p1Room.Monsters.Add(p1Boss) };
                    rooms = rooms.Select(r => r.X == 1 && r.Y == 1 ? updatedP1 : r).ToImmutableArray();
                    changed = true;
                }
            }

            if (knownMonsters.ContainsKey(phase2Code))
            {
                var p2Room = rooms.FirstOrDefault(r => r.X == 1 && r.Y == 5);
                if (p2Room is not null && !p2Room.Monsters.Any(m => m.Code == phase2Code && m.Type == 3 && !m.Dummy))
                {
                    var p2Boss = new LocalDungeonMonster(phase2Code, palaceLevel, Type: 3, BlocksRoom: true) { NativeSpawnIndex = 10000u };
                    var updatedP2 = p2Room with { Monsters = p2Room.Monsters.Add(p2Boss) };
                    rooms = rooms.Select(r => r.X == 1 && r.Y == 5 ? updatedP2 : r).ToImmutableArray();
                    changed = true;
                }
            }

            var startRoom = rooms.FirstOrDefault(r => r.X == 1 && r.Y == 1)
                ?? rooms.FirstOrDefault(r => r.X == definition.Start.X && r.Y == definition.Start.Y)
                ?? definition.Start;
            bool hasP2Room = rooms.Any(r => r.X == 1 && r.Y == 5);
            return definition with
            {
                Rooms = changed ? rooms : definition.Rooms,
                Start = startRoom,
                BossX = hasP2Room ? (byte)1 : definition.BossX,
                BossY = hasP2Room ? (byte)5 : definition.BossY
            };
        }

        var bossRoom = definition.Rooms.FirstOrDefault(r => r.X == definition.BossX && r.Y == definition.BossY);
        if (bossRoom is null)
            return definition;

        bool hasBlockingBoss = bossRoom.Monsters.Any(m => m.Type == 3 && m.BlocksRoom && !m.Dummy);
        if (hasBlockingBoss)
            return definition;

        // 仅对国服开团 11 张带大地图领主/门将/龙女的副本注入事件 Boss；通路图(100003160..3164)与终结演出(100003165)绝不强插。
        if (definition.Id is >= 100003160u and <= 100003165u)
            return definition;

        uint bossCode = 0;
        if (BakalDungeonBossMap.TryGetValue(definition.Id, out var spec))
        {
            if (!dynamicMonsterByType.TryGetValue(spec.MonsterType, out bossCode) || !knownMonsters.ContainsKey(bossCode))
                bossCode = spec.FallbackCode;
        }
        if (bossCode == 0 || !knownMonsters.ContainsKey(bossCode))
            return definition;

        byte bossLevel = definition.BasisLevel > 0 ? definition.BasisLevel : (byte)140;
        // 必须携带 NativeSpawnIndex=10000 走客户端事件刷怪路径并自动赋 team=100（敌方可攻击），避免 team=0 友军或越界不刷。
        var injectedBoss = new LocalDungeonMonster(bossCode, bossLevel, Type: 3, BlocksRoom: true) { NativeSpawnIndex = 10000u };
        var updatedBossRoom = bossRoom with { Monsters = bossRoom.Monsters.Add(injectedBoss) };
        var updatedRooms = definition.Rooms
            .Select(r => r.X == updatedBossRoom.X && r.Y == updatedBossRoom.Y ? updatedBossRoom : r)
            .ToImmutableArray();
        var updatedStart = definition.Start.X == updatedBossRoom.X && definition.Start.Y == updatedBossRoom.Y
            ? updatedBossRoom
            : definition.Start;
        return definition with { Rooms = updatedRooms, Start = updatedStart };
    }

    // 巴卡尔四龙与四守门将（100003150~3152, 3154, 3156~3158）在原生 .dgn 的 [start map] 中
    // 第一对坐标为 (0,0) 复活/安全补给房，与 Boss 房无直接门连通；第二对坐标才是可达 Boss 战斗房的入口。
    // 爆龙王正殿（100003149）为双阶段双九宫格：1 阶段在上半区 (1,1)，转 2 阶段通过 C2069(1,5) 跨区切入下半区，
    // 因此正殿保持默认上半区 (1,1) 不强改到下半区。
    private static LocalDungeonDefinition SelectReachableBakalStart(LocalDungeonDefinition definition, string dgnText)
    {
        if (definition.Id == 100003149u)
        {
            var p1Center = definition.Rooms.FirstOrDefault(r => r.X == 1 && r.Y == 1);
            return p1Center is not null ? definition with { Start = p1Center } : definition;
        }

        if (LocalDungeonNavigation.CanReachBossByGates(definition, definition.Start))
            return definition;

        long[] startCoords = Numbers(Block(dgnText, "start map", optional: true));
        for (int i = 0; i + 1 < startCoords.Length; i += 2)
        {
            long sx = startCoords[i], sy = startCoords[i + 1];
            var candidate = definition.Rooms.FirstOrDefault(r => r.X == sx && r.Y == sy);
            if (candidate is not null && LocalDungeonNavigation.CanReachBossByGates(definition, candidate))
                return definition with { Start = candidate };
        }
        return definition;
    }

    // 原生 100003156_gerda.dgn 存在官方笔误：[size] 2 2 搭配 stride=2 的 [greed] 省略了末尾空洞 (1,1) 的 "AA"（仅 6 字符）。
    // 仅当 stride=2 网格末尾缺少空洞填充字符时补齐 'A'（无门），保持所有有效房间门位与原文件 100% 一致。
    private static string NormalizeBakalGreedGrid(string dgnText)
    {
        var sizeMatch = Regex.Match(dgnText, @"(?im)^\[size\]\s*(\d+)\s+(\d+)");
        var greedMatch = Regex.Match(dgnText, @"(?ims)^(\[greed\]\s*`)([^`]+)(`)");
        if (!sizeMatch.Success || !greedMatch.Success)
            return dgnText;
        if (!int.TryParse(sizeMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int w)
            || !int.TryParse(sizeMatch.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int h)
            || w <= 0 || h <= 0)
            return dgnText;
        string compact = Regex.Replace(greedMatch.Groups[2].Value, @"[\s`,]", "");
        int stride2Len = w * h * 2;
        if (compact.Length > w * h && compact.Length < stride2Len && compact.Length % 2 == 0)
        {
            string padded = compact + new string('A', stride2Len - compact.Length);
            return dgnText[..greedMatch.Index]
                + greedMatch.Groups[1].Value + padded + greedMatch.Groups[3].Value
                + dgnText[(greedMatch.Index + greedMatch.Length)..];
        }
        return dgnText;
    }
}
