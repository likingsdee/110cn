using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    /// <summary>
    /// 角色在各 110CN 多难度白图中已解锁的最高难度索引（0=普通, 1=冒险, 2=勇士, 3=王者, 4=噩梦）。
    /// 普通/神界/升级白图未记录时默认解锁 0（普通）；8 张 110 英豪白图未记录时表示尚未解锁英豪模式。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<uint, byte>? DungeonUnlockedDifficulties { get; init; }
}

/// <summary>
/// 110CN 白图难度逐级解锁与 N5 权限编码规则（DNF.exe 0x3fb6bd0 / 0x3f178e0 实证）。
/// </summary>
public static class LocalDungeonDifficultyRules
{
    /// <summary>
    /// DNF.exe 0x3f17ba1 实证：110 英豪白图（IsHeroic110 == true）在 N5 中：
    /// 0 表示未解锁（GetDungeonPermission 返回 -1），-3 (0xFD) 表示已解锁英豪·普通（返回 0），1..4 表示英豪·冒险~噩梦。
    /// </summary>
    public const sbyte HeroicNormalWireLevel = -3;
    public const sbyte HeroicLockedWireLevel = 0;

    // 8 对 110 级普通白图 <-> 英豪白图配对（与 LocalDungeonCatalog.Client110NormalDungeons.cs 一致）
    private static readonly ImmutableDictionary<uint, uint> NormalToHeroic110 =
        ImmutableDictionary.CreateRange<uint, uint>(
        [
            new(100002950u, 100002951u), // 白色大地
            new(100002952u, 100002953u), // 圣殿贝里科蒂斯
            new(100002964u, 100002974u), // 王之摇篮
            new(100002965u, 100002969u), // 海伯伦的预言所
            new(100002676u, 400001567u), // 纳瑟乌森林
            new(400001565u, 400001566u), // 永恒之光研究所
            new(100002962u, 100002963u), // 柯涅恩山
            new(100002705u, 100002706u)  // 昆法特
        ]);

    private static readonly ImmutableHashSet<uint> Heroic110Ids =
        NormalToHeroic110.Values.ToImmutableHashSet();

    // 6 张神界白图（0..4：普通~噩梦）
    private static readonly ImmutableHashSet<uint> SeonNormalIds =
        ImmutableHashSet.Create(100003306u, 100003307u, 100003308u, 100003309u, 100003310u, 100003311u);

    // 10 张 100~109 升级白图（0..3：普通~王者）
    private static readonly ImmutableHashSet<uint> Leveling110Ids =
        ImmutableHashSet.Create(
            100002975u, 100003025u, 100002976u,
            100002977u, 100002978u, 100002979u,
            100002980u, 100002981u, 100002982u, 100002983u);

    public static bool IsHeroic110(uint dungeonId) => Heroic110Ids.Contains(dungeonId);

    public static bool TryGetHeroicPair(uint normalDungeonId, out uint heroicDungeonId)
        => NormalToHeroic110.TryGetValue(normalDungeonId, out heroicDungeonId);

    public static bool IsProgressionTracked(uint dungeonId)
        => NormalToHeroic110.ContainsKey(dungeonId)
           || Heroic110Ids.Contains(dungeonId)
           || SeonNormalIds.Contains(dungeonId)
           || Leveling110Ids.Contains(dungeonId);

    public static byte MaxDifficulty(uint dungeonId)
    {
        if (Leveling110Ids.Contains(dungeonId))
            return 3;
        if (NormalToHeroic110.ContainsKey(dungeonId) || Heroic110Ids.Contains(dungeonId) || SeonNormalIds.Contains(dungeonId))
            return 4;
        return 0;
    }

    /// <summary>
    /// 查询角色在指定白图中当前已解锁的最高难度索引；
    /// 英豪白图尚未解锁返回 null；普通/神界/升级白图未记录时默认返回 0（普通）；非白图返回 null。
    /// </summary>
    public static byte? UnlockedDifficulty(LocalCharacter character, uint dungeonId)
    {
        if (!IsProgressionTracked(dungeonId))
            return null;

        byte max = MaxDifficulty(dungeonId);
        var map = character.Gameplay.DungeonUnlockedDifficulties;
        if (map is not null && map.TryGetValue(dungeonId, out byte saved))
            return Math.Min(saved, max);

        return IsHeroic110(dungeonId) ? null : (byte)0;
    }

    /// <summary>
    /// 编码下发给 110CN 客户端 N5 的有符号难度权限值。
    /// 非 110 白图维持原值 1，确保其余副本选图行为零回归。
    /// </summary>
    public static sbyte WirePermissionLevel110(LocalCharacter character, uint dungeonId)
    {
        if (!IsProgressionTracked(dungeonId))
            return 1;

        byte? unlocked = UnlockedDifficulty(character, dungeonId);
        if (IsHeroic110(dungeonId))
        {
            if (unlocked is null)
                return HeroicLockedWireLevel;
            return unlocked.Value == 0 ? HeroicNormalWireLevel : checked((sbyte)unlocked.Value);
        }

        return checked((sbyte)(unlocked ?? 0));
    }

    public static bool CanEnterDifficulty(LocalCharacter character, uint dungeonId, byte requestedDifficulty, out string? reason)
    {
        if (!IsProgressionTracked(dungeonId))
        {
            reason = null;
            return true;
        }

        byte? unlocked = UnlockedDifficulty(character, dungeonId);
        if (unlocked is null)
        {
            reason = "请先通关对应普通地下城噩梦级以解锁英豪模式。";
            return false;
        }

        if (requestedDifficulty > unlocked.Value)
        {
            reason = "当前难度尚未解锁，请先通关前置难度。";
            return false;
        }

        reason = null;
        return true;
    }

    /// <summary>
    /// 通关后推进角色在该白图的已解锁最高难度；
    /// 8 张普通白图通关噩梦级（difficulty == 4）时同步解锁对应英豪白图的英豪·普通（N5 编码 -3）。
    /// </summary>
    public static (LocalCharacter Next, ImmutableArray<(uint DungeonId, sbyte WireLevel)> UnlockedDelta) AdvanceOnClear(
        LocalCharacter character,
        LocalDungeonDefinition definition)
    {
        if (!IsProgressionTracked(definition.Id))
            return (character, []);

        byte max = MaxDifficulty(definition.Id);
        var map = character.Gameplay.DungeonUnlockedDifficulties ?? ImmutableDictionary<uint, byte>.Empty;
        var nextMap = map;
        var delta = ImmutableArray.CreateBuilder<(uint DungeonId, sbyte WireLevel)>();

        // 1. 当前副本向下一难度推进（通关 d 解锁 d + 1）
        byte? current = UnlockedDifficulty(character, definition.Id);
        if (current is not null && definition.Difficulty < max)
        {
            byte candidate = (byte)Math.Min(max, definition.Difficulty + 1);
            if (candidate > current.Value)
            {
                nextMap = nextMap.SetItem(definition.Id, candidate);
                delta.Add((definition.Id, checked((sbyte)candidate)));
            }
        }

        // 2. 8 大 110 普通白图通关噩梦（4）时，解锁配对英豪白图的英豪·普通（存 0，N5 发 -3）
        if (definition.Difficulty >= 4
            && TryGetHeroicPair(definition.Id, out uint heroicId)
            && !nextMap.ContainsKey(heroicId))
        {
            nextMap = nextMap.SetItem(heroicId, 0);
            delta.Add((heroicId, HeroicNormalWireLevel));
        }

        if (delta.Count == 0)
            return (character, []);

        var nextCharacter = character with
        {
            Gameplay = character.Gameplay with { DungeonUnlockedDifficulties = nextMap }
        };
        return (nextCharacter, delta.ToImmutable());
    }
}
