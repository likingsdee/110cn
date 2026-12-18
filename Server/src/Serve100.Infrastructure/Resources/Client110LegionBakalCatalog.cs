using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 110CN 军团玩法类型枚举（对应 DNF.exe g_RaidMgr->getCurrentContentType() / C2042~C2045 / N2262 槽位映射）。
/// </summary>
public enum Client110LegionType : uint
{
    Ispins = 0x65,              // 101: 失落之地：伊斯大陆 (N2262 slot 0)
    DimensionCloister = 0x66,   // 102: 大魔法师的次元回廊 (N2262 slot 1)
    DuskyIsland = 0x67,         // 103: 幽暗岛 (N2262 slot 2)
    None = 0x68                 // 104: 哨兵 / 无效值
}

/// <summary>
/// 巴卡尔攻坚战 17 张副本功能分类。
/// </summary>
public enum Client110BakalDungeonCategory
{
    CoreThrone,      // 核心王座（暴龙王巴卡尔）
    DragonHall,      // 三龙殿堂（狂龙/冰龙/邪龙）
    Gatekeeper,      // 守门领主（三将/守门龙女）
    AdvancePath,     // 进军通路（前哨/战车/传令/龙人防线）
    BufferZone,      // 缓冲区域（备战营地/补给/中转）
    FinaleCinematic  // 终结演出（终局通关演出）
}

/// <summary>伊斯大陆单条龙副本配置。</summary>
public sealed record Client110IspinsDragonEntry(
    int DragonIndex,
    uint DungeonId,
    string Code,
    string Name);

/// <summary>伊斯大陆作战难度档位配置。</summary>
public sealed record Client110IspinsOperationTier(
    short TierIndex,
    string Code,
    string Name,
    int RequiredFame,
    uint RewardBoxItemId,
    uint RewardBoxCount = 1);

/// <summary>失落之地：伊斯大陆（Channel 81, Town 146, Worldmap 330, LegionType 0x65）权威配置。</summary>
public sealed record Client110IspinsCatalog(
    ushort ChannelType,
    ushort TownId,
    ushort WorldmapId,
    Client110LegionType LegionType,
    ushort OpenEventId,
    ushort EntryFatigueCost,
    ushort WeeklyEntryLimit,
    ushort WeeklyPhaseRewardLimit,
    uint TotalRewardItemId,
    uint RewardDungeonId,
    ImmutableArray<Client110IspinsDragonEntry> Dragons,
    ImmutableArray<Client110IspinsOperationTier> OperationTiers,
    ImmutableArray<short> DefaultWeeklyBossOrder,
    string? PvfSourcePath = null)
{
    public bool IsLegionDungeon(uint dungeonId)
        => dungeonId == RewardDungeonId || (!Dragons.IsDefault && Dragons.Any(d => d.DungeonId == dungeonId));

    public bool TryGetDragonByDungeon(uint dungeonId, [NotNullWhen(true)] out Client110IspinsDragonEntry? dragon)
    {
        if (!Dragons.IsDefault)
        {
            foreach (var item in Dragons)
            {
                if (item.DungeonId == dungeonId)
                {
                    dragon = item;
                    return true;
                }
            }
        }
        dragon = null;
        return false;
    }

    public bool TryGetDragonByIndex(int index, [NotNullWhen(true)] out Client110IspinsDragonEntry? dragon)
    {
        if (!Dragons.IsDefault)
        {
            foreach (var item in Dragons)
            {
                if (item.DragonIndex == index)
                {
                    dragon = item;
                    return true;
                }
            }
        }
        dragon = null;
        return false;
    }

    public bool TryGetOperationTier(short tierIndex, [NotNullWhen(true)] out Client110IspinsOperationTier? tier)
    {
        if (!OperationTiers.IsDefault)
        {
            foreach (var item in OperationTiers)
            {
                if (item.TierIndex == tierIndex)
                {
                    tier = item;
                    return true;
                }
            }
        }
        tier = null;
        return false;
    }
}

/// <summary>大魔法师的次元回廊单 Boss 副本配置。</summary>
public sealed record Client110CloisterBossEntry(
    int BossIndex,
    uint DungeonId,
    string Code,
    string Name);

/// <summary>大魔法师的次元回廊难度档位（含第 4 档超越难度）。</summary>
public sealed record Client110CloisterOperationTier(
    short TierIndex,
    string Code,
    string Name,
    int RequiredFame,
    bool IsTranscendence,
    uint RewardBoxItemId,
    uint RewardBoxCount = 1);

/// <summary>大魔法师的次元回廊（Channel 84, Town 160, Worldmap 347, LegionType 0x66）权威配置。</summary>
public sealed record Client110DimensionCloisterCatalog(
    ushort ChannelType,
    ushort TownId,
    ushort WorldmapId,
    Client110LegionType LegionType,
    ushort OpenEventId,
    ushort EntryFatigueCost,
    ushort WeeklyEntryLimit,
    ushort WeeklyPhaseRewardLimit,
    int WeeklyRotationBossCount,
    uint RewardDungeonId,
    ImmutableArray<Client110CloisterBossEntry> Bosses,
    ImmutableArray<Client110CloisterOperationTier> OperationTiers,
    ImmutableArray<short> DefaultWeeklyBossOrder,
    string? PvfSourcePath = null)
{
    public bool IsCloisterDungeon(uint dungeonId)
        => dungeonId == RewardDungeonId || (!Bosses.IsDefault && Bosses.Any(b => b.DungeonId == dungeonId));

    public bool TryGetBossByDungeon(uint dungeonId, [NotNullWhen(true)] out Client110CloisterBossEntry? boss)
    {
        if (!Bosses.IsDefault)
        {
            foreach (var item in Bosses)
            {
                if (item.DungeonId == dungeonId)
                {
                    boss = item;
                    return true;
                }
            }
        }
        boss = null;
        return false;
    }

    public bool TryGetBossByIndex(int index, [NotNullWhen(true)] out Client110CloisterBossEntry? boss)
    {
        if (!Bosses.IsDefault)
        {
            foreach (var item in Bosses)
            {
                if (item.BossIndex == index)
                {
                    boss = item;
                    return true;
                }
            }
        }
        boss = null;
        return false;
    }

    public bool TryGetOperationTier(short tierIndex, [NotNullWhen(true)] out Client110CloisterOperationTier? tier)
    {
        if (!OperationTiers.IsDefault)
        {
            foreach (var item in OperationTiers)
            {
                if (item.TierIndex == tierIndex)
                {
                    tier = item;
                    return true;
                }
            }
        }
        tier = null;
        return false;
    }
}

/// <summary>幽暗岛单 Boss 副本配置。</summary>
public sealed record Client110DuskyBossEntry(
    int BossIndex,
    uint DungeonId,
    string Code,
    string Name);

/// <summary>幽暗岛难度档位（1~3 阶段 + 解放[因果毁灭]）。</summary>
public sealed record Client110DuskyOperationTier(
    short TierIndex,
    string Code,
    string Name,
    int RequiredFame,
    bool IsLiberation,
    uint RewardBoxItemId,
    uint RewardBoxCount = 1);

/// <summary>幽暗岛（Channel 91, Town 178, Worldmap 359, LegionType 0x67）权威配置。</summary>
public sealed record Client110DuskyIslandCatalog(
    ushort ChannelType,
    ushort TownId,
    ushort WorldmapId,
    Client110LegionType LegionType,
    ushort OpenEventId,
    ushort EntryFatigueCost,
    ushort WeeklyEntryLimit,
    ushort WeeklyPhaseRewardLimit,
    uint TotalRewardItemId,
    uint RewardDungeonId,
    ImmutableArray<Client110DuskyBossEntry> Bosses,
    ImmutableArray<Client110DuskyOperationTier> OperationTiers,
    ImmutableArray<short> DefaultWeeklyBossOrder,
    string? PvfSourcePath = null)
{
    public bool IsDuskyDungeon(uint dungeonId)
        => dungeonId == RewardDungeonId || (!Bosses.IsDefault && Bosses.Any(b => b.DungeonId == dungeonId));

    public bool TryGetBossByDungeon(uint dungeonId, [NotNullWhen(true)] out Client110DuskyBossEntry? boss)
    {
        if (!Bosses.IsDefault)
        {
            foreach (var item in Bosses)
            {
                if (item.DungeonId == dungeonId)
                {
                    boss = item;
                    return true;
                }
            }
        }
        boss = null;
        return false;
    }

    public bool TryGetBossByIndex(int index, [NotNullWhen(true)] out Client110DuskyBossEntry? boss)
    {
        if (!Bosses.IsDefault)
        {
            foreach (var item in Bosses)
            {
                if (item.BossIndex == index)
                {
                    boss = item;
                    return true;
                }
            }
        }
        boss = null;
        return false;
    }

    public bool TryGetOperationTier(short tierIndex, [NotNullWhen(true)] out Client110DuskyOperationTier? tier)
    {
        if (!OperationTiers.IsDefault)
        {
            foreach (var item in OperationTiers)
            {
                if (item.TierIndex == tierIndex)
                {
                    tier = item;
                    return true;
                }
            }
        }
        tier = null;
        return false;
    }
}

/// <summary>机械崛起：开战三龙配置（邪龙 / 冰龙 / 狂龙）。</summary>
public sealed record Client110PreBakalDragonEntry(
    byte DragonId,
    string Code,
    string Name,
    uint MaxGauge,
    byte MazeX,
    byte MazeY);

/// <summary>机械崛起：开战隐藏目标配置（3 隐藏目标，对应额外复活币 +1 与士气槽阶段提升）。</summary>
public sealed record Client110PreBakalHiddenObjective(
    byte ObjectiveId,
    string Code,
    string Name,
    byte BonusReviveCoins,
    uint MoraleThreshold);

/// <summary>机械崛起：开战（Channel 82, Town 161, Worldmap 339, DungeonId 100003219）权威配置。</summary>
public sealed record Client110PreBakalCatalog(
    ushort ChannelType,
    ushort TownId,
    ushort WorldmapId,
    uint ContentType,
    ushort OpenEventId,
    uint DungeonId,
    byte MazeWidth,
    byte MazeHeight,
    uint TimeLimitSeconds,
    int BaseReviveCoins,
    int BonusReviveCoins,
    int MoraleMin,
    int MoraleMax,
    int MinimumDragonKillsForReward,
    ushort EntryFatigueCost,
    ushort WeeklyEntryLimit,
    ushort WeeklyRewardLimit,
    int RequiredFame,
    uint ClearRewardBoxItemId,
    uint ClearRewardMaterialItemId,
    ImmutableArray<Client110PreBakalDragonEntry> ThreeDragons,
    ImmutableArray<Client110PreBakalHiddenObjective> HiddenObjectives,
    string PvfScriptPath)
{
    public int MaxReviveCoins => BaseReviveCoins + BonusReviveCoins;
}

/// <summary>巴卡尔攻坚战单张副本配置（覆盖 100003149~100003165 全部 17 张副本）。</summary>
public sealed record Client110BakalDungeonEntry(
    uint DungeonId,
    Client110BakalDungeonCategory Category,
    uint MonsterId,
    string Code,
    string Name,
    byte DefaultMapLocationId);

/// <summary>机械崛起：巴卡尔攻坚战（Channel 83, Town 152, Worldmap 198/118/119, RaidType 8）权威配置。</summary>
public sealed record Client110BakalRaidCatalog(
    ushort ChannelType,
    ushort TownId,
    ImmutableArray<ushort> WorldmapIds,
    byte RaidType,
    ushort OpenEventId,
    uint EntryTicketItemId,
    int NormalRequiredFame,
    int HardRequiredFame,
    int MaxReviveCoins,
    uint AuctionBoxItemId,
    ImmutableArray<uint> BasicFlipRewardPool,
    ImmutableArray<uint> SpecialFlipRewardPool,
    uint HardModeBonusRewardItemId,
    ImmutableArray<Client110BakalDungeonEntry> Dungeons,
    string? PvfSourcePath = null,
    uint MaxPotionCount = 10,
    uint GuaranteePartyPotionCount = 5,
    ImmutableHashSet<uint>? LimitedPotionItemIds = null,
    uint GuaranteePartyCoinCount = 2)
{
    public bool IsBakalDungeon(uint dungeonId)
        => !Dungeons.IsDefault && Dungeons.Any(d => d.DungeonId == dungeonId);

    public bool TryGetDungeon(uint dungeonId, [NotNullWhen(true)] out Client110BakalDungeonEntry? entry)
    {
        if (!Dungeons.IsDefault)
        {
            foreach (var item in Dungeons)
            {
                if (item.DungeonId == dungeonId)
                {
                    entry = item;
                    return true;
                }
            }
        }
        entry = null;
        return false;
    }

    public ImmutableArray<uint> AllFlipRewardPool
        => BasicFlipRewardPool.AddRange(SpecialFlipRewardPool).Add(HardModeBonusRewardItemId);
}

/// <summary>
/// 110CN 军团本（伊斯大陆 / 次元回廊 / 幽暗岛）与机械崛起：开战翻牌装备与专属融合贴膜池。
/// 运行在 110CN PVF 环境时由 <see cref="Client110LegionBakalCatalog.Load"/> 自动从 PVF 装备索引提取并缓存；
/// 无 PVF 环境回退至经真实 110CN PVF 核验的默认 ID 集合。
/// </summary>
public sealed record Client110LegionEquipmentRewardPool(
    ImmutableArray<uint> FixedEpics,
    ImmutableArray<uint> CustomEpics,
    ImmutableArray<uint> IspinsFusions,
    ImmutableArray<uint> CloisterFusions,
    ImmutableArray<uint> DuskyFusions,
    ImmutableArray<uint> BakalFusions)
{
    public static Client110LegionEquipmentRewardPool Default { get; } = new(
        FixedEpics:
        [
            100090737u, 100051162u, 100051112u, 100080937u,
            100051140u, 100140712u, 100190655u, 100240662u,
            100290698u, 100301494u, 100345698u, 100390750u
        ],
        CustomEpics:
        [
            100120885u, 100120886u, 100120894u, 100120937u, 100120973u
        ],
        IspinsFusions:
        [
            100301597u, 100301598u, 100301599u, 100301600u
        ],
        CloisterFusions:
        [
            100345736u, 100345737u, 100345738u, 100345739u
        ],
        DuskyFusions:
        [
            100301750u, 100301752u, 100301763u, 100301764u, 100301765u
        ],
        BakalFusions:
        [
            100120948u, 100120949u, 100120950u, 100120951u
        ]);
}

/// <summary>
/// 110CN 军团（伊斯大陆 / 次元回廊）、机械崛起：开战与巴卡尔攻坚战只读 PVF 配置目录。
/// 当提供 110CN <see cref="PvfResourceProvider"/> 时只读解析对应 `.etc`/`.cos` 校验或覆盖动态参数；
/// 在 100 级 PVF、缺文件或空提供器环境下安全优雅降级至内置权威默认值，绝不影响启动。
/// </summary>
public sealed class Client110LegionBakalCatalog
{
    public const ushort OpenEventIspins = 776;            // 0x308 - 失落之地：伊斯大陆 (ch81)
    public const ushort OpenEventBakalRaid = 640;         // 0x280 - 机械崛起：巴卡尔攻坚战 (ch83)
    public const ushort OpenEventPreBakal = 641;          // 0x281 - 机械崛起：开战 (ch82)
    public const ushort OpenEventDimensionCloister = 621; // 0x26d - 大魔法师的次元回廊 (ch84)
    public const ushort OpenEventDuskyIsland = 642;       // 0x282 - 幽暗岛 (ch91)

    public static ImmutableArray<ushort> AllOpenEventIds { get; } =
    [
        OpenEventIspins,
        OpenEventPreBakal,
        OpenEventBakalRaid,
        OpenEventDimensionCloister,
        OpenEventDuskyIsland
    ];

    public const string PreBakalScriptPath = "Contents/2022/MachineRevolution/Etc/MachineRevolution.cos";

    private static readonly string[] IspinsCandidatePaths =
    [
        "etc/legion/ispins.etc",
        "etc/ispins.etc",
        "Contents/2022/Ispins/Etc/Ispins.cos",
        "Contents/2022/StolenLandIspins/Etc/StolenLandIspins.cos"
    ];

    private static readonly string[] CloisterCandidatePaths =
    [
        "etc/legion/dimensioncloister.etc",
        "etc/dimensioncloister.etc",
        "Contents/2022/DimensionCloister/Etc/DimensionCloister.cos",
        "Contents/2023/DimensionCloister/Etc/DimensionCloister.cos"
    ];

    private static readonly string[] PreBakalCandidatePaths =
    [
        PreBakalScriptPath,
        "contents/2022/machinerevolution/etc/machinerevolution.cos",
        "etc/machinerevolution.etc"
    ];

    private static readonly string[] BakalRaidCandidatePaths =
    [
        "Contents/2022/BakalRaid/Etc/Bakal.etc",
        "contents/2022/bakalraid/etc/bakal.etc",
        "Contents/2022/BakalRaid/Etc/BakalRaid.cos",
        "contents/2022/bakalraid/etc/bakalraid.cos",
        "etc/raid/bakalraid.etc",
        "etc/bakalraid.etc"
    ];

    private static readonly string[] StackableDungeonLimitCandidatePaths =
    [
        "etc/stackabledungeonlimit.etc",
        "Etc/StackableDungeonLimit.etc"
    ];

    public static Client110LegionBakalCatalog Default { get; } = CreateDefault();

    public Client110IspinsCatalog Ispins { get; }
    public Client110DimensionCloisterCatalog DimensionCloister { get; }
    public Client110DuskyIslandCatalog DuskyIsland { get; }
    public Client110PreBakalCatalog PreBakal { get; }
    public Client110BakalRaidCatalog BakalRaid { get; }
    public Client110LegionEquipmentRewardPool EquipmentRewards { get; }
    public bool LoadedFromPvf { get; }
    public ImmutableArray<string> LoadedPvfPaths { get; }

    private Client110LegionBakalCatalog(
        Client110IspinsCatalog ispins,
        Client110DimensionCloisterCatalog dimensionCloister,
        Client110DuskyIslandCatalog duskyIsland,
        Client110PreBakalCatalog preBakal,
        Client110BakalRaidCatalog bakalRaid,
        bool loadedFromPvf,
        ImmutableArray<string> loadedPvfPaths,
        Client110LegionEquipmentRewardPool? equipmentRewards = null)
    {
        Ispins = ispins;
        DimensionCloister = dimensionCloister;
        DuskyIsland = duskyIsland;
        PreBakal = preBakal;
        BakalRaid = bakalRaid;
        EquipmentRewards = equipmentRewards ?? Client110LegionEquipmentRewardPool.Default;
        LoadedFromPvf = loadedFromPvf;
        LoadedPvfPaths = loadedPvfPaths;
    }

    public bool IsSpecialContentChannel(int channelType)
        => channelType == Ispins.ChannelType
            || channelType == DimensionCloister.ChannelType
            || channelType == DuskyIsland.ChannelType
            || channelType == PreBakal.ChannelType
            || channelType == BakalRaid.ChannelType;

    public bool IsLegionOrPreBakalChannel(int channelType)
        => channelType == Ispins.ChannelType
            || channelType == DimensionCloister.ChannelType
            || channelType == DuskyIsland.ChannelType
            || channelType == PreBakal.ChannelType;

    public bool IsManagedDungeon(uint dungeonId)
        => Ispins.IsLegionDungeon(dungeonId)
            || DimensionCloister.IsCloisterDungeon(dungeonId)
            || DuskyIsland.IsDuskyDungeon(dungeonId)
            || dungeonId == PreBakal.DungeonId
            || BakalRaid.IsBakalDungeon(dungeonId);

    /// <summary>
    /// 只读尝试从 110CN PVF 覆盖动态配置；对 null、非 PvfResourceProvider、100 级 PVF 或缺失脚本安全降级至 <see cref="Default"/>。
    /// </summary>
    public static Client110LegionBakalCatalog Load(IResourceProvider? resources)
    {
        var baseline = Default;
        if (resources is not PvfResourceProvider pvf)
            return baseline;

        // 100 级 PVF 绝不存在 110CN 军团/开战/巴卡尔脚本，快速零开销返回内置权威默认值。
        if (!pvf.BudgetPolicy.IsClient110)
            return baseline;

        var loadedPaths = ImmutableArray.CreateBuilder<string>();
        var ispins = baseline.Ispins;
        var cloister = baseline.DimensionCloister;
        var preBakal = baseline.PreBakal;
        var bakal = baseline.BakalRaid;

        if (TryReadFirstText(pvf, IspinsCandidatePaths, out string? ispinsPath, out string? ispinsText))
        {
            loadedPaths.Add(ispinsPath);
            ispins = ApplyIspinsPvfOverrides(ispins, ispinsPath, ispinsText);
        }

        if (TryReadFirstText(pvf, CloisterCandidatePaths, out string? cloisterPath, out string? cloisterText))
        {
            loadedPaths.Add(cloisterPath);
            cloister = ApplyCloisterPvfOverrides(cloister, cloisterPath, cloisterText);
        }

        if (TryReadFirstText(pvf, PreBakalCandidatePaths, out string? preBakalPath, out string? preBakalText))
        {
            loadedPaths.Add(preBakalPath);
            preBakal = ApplyPreBakalPvfOverrides(preBakal, preBakalPath, preBakalText);
        }

        if (TryReadFirstText(pvf, BakalRaidCandidatePaths, out string? bakalPath, out string? bakalText))
        {
            loadedPaths.Add(bakalPath);
            bakal = ApplyBakalPvfOverrides(bakal, bakalPath, bakalText);
        }

        if (TryReadFirstText(pvf, StackableDungeonLimitCandidatePaths, out string? potionLimitPath, out string? potionLimitText))
        {
            loadedPaths.Add(potionLimitPath);
            bakal = ApplyBakalPotionLimitOverrides(bakal, potionLimitText);
        }

        var equipmentRewards = LoadEquipmentRewardsFromPvf(pvf, baseline.EquipmentRewards);

        if (loadedPaths.Count == 0 && ReferenceEquals(equipmentRewards, baseline.EquipmentRewards))
            return baseline;

        return new Client110LegionBakalCatalog(
            ispins,
            cloister,
            baseline.DuskyIsland,
            preBakal,
            bakal,
            loadedFromPvf: loadedPaths.Count > 0,
            loadedPaths.ToImmutable(),
            equipmentRewards);
    }

    private static readonly string[] IspinsFusionPrefixes = ["火龙 :", "真龙 :", "黑龙 :", "金龙 :", "天界联合军 :"];
    private static readonly string[] CloisterFusionPrefixes = ["深渊结集 :", "灵魂拘束 :", "卓越 :", "光辉 :", "罪恶支配 :"];
    private static readonly string[] DuskyFusionPrefixes = ["孤岛 :", "监视 :", "怪异 :", "斗志 :", "无信 :", "烈炎 :", "因果毁灭 :", "幽暗 :"];
    private static readonly string[] BakalFusionPrefixes = ["冰花 :", "暴怒 :", "猎食 :", "灵通 :", "雷光 :"];

    private static Client110LegionEquipmentRewardPool LoadEquipmentRewardsFromPvf(
        PvfResourceProvider pvf,
        Client110LegionEquipmentRewardPool fallback)
    {
        try
        {
            return pvf.Cached("client110-legion-equipment-pool", "v3", () =>
            {
                var eqEntries = pvf.ReadCommerceIndex("equipment").Entries
                    .Where(kv => kv.Key >= 100_000_000)
                    .OrderBy(kv => kv.Key)
                    .ToArray();
                if (eqEntries.Length == 0)
                    return fallback;

                int maxBytes = Math.Min(pvf.BudgetPolicy.MaxScriptBytes, 65536);
                var fixedEpics = ImmutableArray.CreateBuilder<uint>();
                var customEpics = ImmutableArray.CreateBuilder<uint>();
                var ispinsFusions = ImmutableArray.CreateBuilder<uint>();
                var cloisterFusions = ImmutableArray.CreateBuilder<uint>();
                var duskyFusions = ImmutableArray.CreateBuilder<uint>();
                var bakalFusions = ImmutableArray.CreateBuilder<uint>();

                ResourcePreparationBatch.Run(eqEntries, entry =>
                {
                    try
                    {
                        string text = pvf.ReadText(entry.Value, maxBytes);
                        if (LocalClient110EpicDropCatalog.TryClassify105Epic(text, out bool isCustom))
                            return ((uint)entry.Key, isCustom ? 2 : 1);

                        var nameMatch = Regex.Match(text, @"\[name\]\s*`([^`]*)`", RegexOptions.CultureInvariant);
                        if (!nameMatch.Success) return ((uint Id, int Bucket)?)null;
                        string name = nameMatch.Groups[1].Value.Trim();
                        if (name.Length == 0 || name.StartsWith("神 :", StringComparison.Ordinal))
                            return null;

                        var rarMatch = Regex.Match(text, @"\[rarity\]\s*(\d+)", RegexOptions.CultureInvariant);
                        if (!rarMatch.Success || rarMatch.Groups[1].Value != "4")
                            return null;

                        if (StartsWithAny(name, IspinsFusionPrefixes)) return ((uint)entry.Key, 3);
                        if (StartsWithAny(name, CloisterFusionPrefixes)) return ((uint)entry.Key, 4);
                        if (StartsWithAny(name, DuskyFusionPrefixes)) return ((uint)entry.Key, 5);
                        if (StartsWithAny(name, BakalFusionPrefixes)) return ((uint)entry.Key, 6);
                        return null;
                    }
                    catch (InvalidDataException) { return null; }
                    catch (FileNotFoundException) { return null; }
                }, row =>
                {
                    if (row is not { } item) return;
                    switch (item.Bucket)
                    {
                        case 1: fixedEpics.Add(item.Id); break;
                        case 2: customEpics.Add(item.Id); break;
                        case 3: ispinsFusions.Add(item.Id); break;
                        case 4: cloisterFusions.Add(item.Id); break;
                        case 5: duskyFusions.Add(item.Id); break;
                        case 6: bakalFusions.Add(item.Id); break;
                    }
                }, CancellationToken.None, concurrency: Math.Clamp(Environment.ProcessorCount, 1, 8));

                return new Client110LegionEquipmentRewardPool(
                    FixedEpics: fixedEpics.Count > 0 ? fixedEpics.Order().ToImmutableArray() : fallback.FixedEpics,
                    CustomEpics: customEpics.Count > 0 ? customEpics.Order().ToImmutableArray() : fallback.CustomEpics,
                    IspinsFusions: ispinsFusions.Count > 0 ? ispinsFusions.Order().ToImmutableArray() : fallback.IspinsFusions,
                    CloisterFusions: cloisterFusions.Count > 0 ? cloisterFusions.Order().ToImmutableArray() : fallback.CloisterFusions,
                    DuskyFusions: duskyFusions.Count > 0 ? duskyFusions.Order().ToImmutableArray() : fallback.DuskyFusions,
                    BakalFusions: bakalFusions.Count > 0 ? bakalFusions.Order().ToImmutableArray() : fallback.BakalFusions);
            });
        }
        catch (Exception)
        {
            return fallback;
        }
    }

    private static bool StartsWithAny(string value, string[] prefixes)
    {
        for (int i = 0; i < prefixes.Length; i++)
        {
            if (value.StartsWith(prefixes[i], StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool TryReadFirstText(
        PvfResourceProvider pvf,
        string[] candidatePaths,
        [NotNullWhen(true)] out string? matchedPath,
        [NotNullWhen(true)] out string? content)
    {
        int budget = pvf.BudgetPolicy.MaxScriptBytes;
        for (int i = 0; i < candidatePaths.Length; i++)
        {
            string path = candidatePaths[i];
            try
            {
                string text = pvf.ReadText(path, budget);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    matchedPath = path;
                    content = text;
                    return true;
                }
            }
            catch (FileNotFoundException)
            {
                // 正常缺失：尝试下一个候选路径。
            }
            catch (Exception)
            {
                // 任何 PVF 解码/预算/IO 异常均优雅降级，绝不中断宿主启动。
            }
        }

        matchedPath = null;
        content = null;
        return false;
    }

    private static Client110IspinsCatalog ApplyIspinsPvfOverrides(Client110IspinsCatalog current, string path, string text)
    {
        ushort fatigue = TryParseBoundedU16(text, @"\[fatigue\]\s*(\d+)", 1, 156) ?? current.EntryFatigueCost;
        ushort weeklyEntry = TryParseBoundedU16(text, @"\[(?:weekly\s+)?enter\s+count\]\s*(\d+)", 1, 20) ?? current.WeeklyEntryLimit;
        ushort weeklyReward = TryParseBoundedU16(text, @"\[(?:weekly\s+)?reward\s+count\]\s*(\d+)", 1, 20) ?? current.WeeklyPhaseRewardLimit;
        return current with
        {
            EntryFatigueCost = fatigue,
            WeeklyEntryLimit = weeklyEntry,
            WeeklyPhaseRewardLimit = weeklyReward,
            PvfSourcePath = path
        };
    }

    private static Client110DimensionCloisterCatalog ApplyCloisterPvfOverrides(Client110DimensionCloisterCatalog current, string path, string text)
    {
        ushort fatigue = TryParseBoundedU16(text, @"\[fatigue\]\s*(\d+)", 1, 156) ?? current.EntryFatigueCost;
        ushort weeklyEntry = TryParseBoundedU16(text, @"\[(?:weekly\s+)?enter\s+count\]\s*(\d+)", 1, 20) ?? current.WeeklyEntryLimit;
        ushort weeklyReward = TryParseBoundedU16(text, @"\[(?:weekly\s+)?reward\s+count\]\s*(\d+)", 1, 20) ?? current.WeeklyPhaseRewardLimit;
        return current with
        {
            EntryFatigueCost = fatigue,
            WeeklyEntryLimit = weeklyEntry,
            WeeklyPhaseRewardLimit = weeklyReward,
            PvfSourcePath = path
        };
    }

    private static Client110PreBakalCatalog ApplyPreBakalPvfOverrides(Client110PreBakalCatalog current, string path, string text)
    {
        uint timeLimit = TryParseBoundedU32(text, @"\[(?:limit|clear)\s+time\]\s*(\d+)", 300, 7200) ?? current.TimeLimitSeconds;
        ushort fatigue = TryParseBoundedU16(text, @"\[fatigue\]\s*(\d+)", 1, 156) ?? current.EntryFatigueCost;
        int minKills = TryParseBoundedInt(text, @"\[(?:min|clear)\s+dragon\s+count\]\s*(\d+)", 1, 3) ?? current.MinimumDragonKillsForReward;
        return current with
        {
            TimeLimitSeconds = timeLimit,
            EntryFatigueCost = fatigue,
            MinimumDragonKillsForReward = minKills,
            PvfScriptPath = path
        };
    }

    private static Client110BakalRaidCatalog ApplyBakalPvfOverrides(Client110BakalRaidCatalog current, string path, string text)
    {
        int maxCoins = TryParseBoundedInt(text, @"\[(?:party\s+coin\s+limit|(?:revive|coin)\s+(?:limit|count))\]\s*(\d+)", 1, 99) ?? current.MaxReviveCoins;
        int hardFame = TryParseBoundedInt(text, @"\[hard\s+(?:limit\s+fame|(?:mode\s+)?(?:fame|anti\s+evil))\]\s*(\d+)", 10000, 200000) ?? current.HardRequiredFame;
        uint ticketId = TryParseBoundedU32(text, @"\[entry\s+cost\]\s*(\d+)", 1, uint.MaxValue - 1) ?? current.EntryTicketItemId;
        uint guaranteePotion = TryParseBoundedU32(text, @"\[guarantee\s+party\s+potion\]\s*(\d+)", 1, 99) ?? current.GuaranteePartyPotionCount;
        uint guaranteeCoin = TryParseBoundedU32(text, @"\[guarantee\s+party\s+coin\]\s*(\d+)", 0, 99) ?? current.GuaranteePartyCoinCount;
        return current with
        {
            EntryTicketItemId = ticketId,
            MaxReviveCoins = maxCoins,
            HardRequiredFame = hardFame,
            GuaranteePartyPotionCount = guaranteePotion,
            GuaranteePartyCoinCount = guaranteeCoin,
            PvfSourcePath = path
        };
    }

    private static Client110BakalRaidCatalog ApplyBakalPotionLimitOverrides(Client110BakalRaidCatalog current, string text)
    {
        uint maxPotion = current.MaxPotionCount;
        var raidListMatch = Regex.Match(text, @"\[raid\s+list\](.*?)\[/raid\s+list\]", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500));
        if (raidListMatch.Success)
        {
            var nums = Regex.Matches(raidListMatch.Groups[1].Value, @"\d+", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500));
            for (int i = 0; i + 1 < nums.Count; i += 2)
            {
                if (uint.TryParse(nums[i].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint raidType)
                    && raidType == current.RaidType
                    && uint.TryParse(nums[i + 1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint limit)
                    && limit is >= 1 and <= 99)
                {
                    maxPotion = limit;
                    break;
                }
            }
        }

        ImmutableHashSet<uint>? potionIds = current.LimitedPotionItemIds;
        var potionListMatch = Regex.Match(text, @"\[potion\s+list\](.*?)\[/potion\s+list\]", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500));
        if (potionListMatch.Success)
        {
            var builder = ImmutableHashSet.CreateBuilder<uint>();
            foreach (Match m in Regex.Matches(potionListMatch.Groups[1].Value, @"\d+", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500)))
            {
                if (uint.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint itemId) && itemId > 0)
                    builder.Add(itemId);
            }
            if (builder.Count > 0)
                potionIds = builder.ToImmutable();
        }

        return current with
        {
            MaxPotionCount = maxPotion,
            LimitedPotionItemIds = potionIds
        };
    }

    private static ushort? TryParseBoundedU16(string text, string pattern, int min, int max)
    {
        int? val = TryParseBoundedInt(text, pattern, min, max);
        return val.HasValue ? (ushort)val.Value : null;
    }

    private static uint? TryParseBoundedU32(string text, string pattern, uint min, uint max)
    {
        var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        if (match.Success
            && uint.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint value)
            && value >= min && value <= max)
        {
            return value;
        }
        return null;
    }

    private static int? TryParseBoundedInt(string text, string pattern, int min, int max)
    {
        var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        if (match.Success
            && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            && value >= min && value <= max)
        {
            return value;
        }
        return null;
    }

    private static Client110LegionBakalCatalog CreateDefault()
    {
        // 1. 失落之地：伊斯大陆（Channel 81, Town 146, Worldmap 330, LegionType 0x65=101）
        // 奖励均使用真实 PVF 材料道具（分裂/融合的四方龙息、勇者光迹-伊斯大陆），避免原 booster 母体无法进入背包。
        var ispins = new Client110IspinsCatalog(
            ChannelType: 81,
            TownId: 146,
            WorldmapId: 330,
            LegionType: Client110LegionType.Ispins,
            OpenEventId: OpenEventIspins,
            EntryFatigueCost: 30,
            WeeklyEntryLimit: 3,
            WeeklyPhaseRewardLimit: 1,
            TotalRewardItemId: 10332475u, // 勇者光迹 - 失落之地 : 伊斯大陆
            RewardDungeonId: 100003223u,
            Dragons:
            [
                new Client110IspinsDragonEntry(0, 100002985u, "fire_dragon", "火龙艾斯库尔"),
                new Client110IspinsDragonEntry(1, 100002986u, "true_dragon", "真龙利特雷诺"),
                new Client110IspinsDragonEntry(2, 100002987u, "gold_dragon", "金龙雷纳克"),
                new Client110IspinsDragonEntry(3, 100002988u, "black_dragon", "黑龙奈伊泽")
            ],
            OperationTiers:
            [
                new Client110IspinsOperationTier(0, "tier1", "一阶段作战", 33043, 10334652u, 60), // 分裂的四方龙息 x60 (40+20)
                new Client110IspinsOperationTier(1, "tier2", "二阶段作战", 36268, 10334652u, 54), // 分裂的四方龙息 x54 (34+20)
                new Client110IspinsOperationTier(2, "tier3", "三阶段作战", 38243, 10334653u, 12)  // 融合的四方龙息 x12 (+分裂48)
            ],
            DefaultWeeklyBossOrder: [0, 1, 2, 3]);

        // 2. 大魔法师的次元回廊（Channel 84, Town 160, Worldmap 347, LegionType 0x66=102）
        var cloister = new Client110DimensionCloisterCatalog(
            ChannelType: 84,
            TownId: 160,
            WorldmapId: 347,
            LegionType: Client110LegionType.DimensionCloister,
            OpenEventId: OpenEventDimensionCloister,
            EntryFatigueCost: 30,
            WeeklyEntryLimit: 3,
            WeeklyPhaseRewardLimit: 1,
            WeeklyRotationBossCount: 3,
            RewardDungeonId: 100003213u,
            Bosses:
            [
                new Client110CloisterBossEntry(0, 100003180u, "moros_memory", "枯萎的记忆"),
                new Client110CloisterBossEntry(1, 100003185u, "charon", "门将卡隆"),
                new Client110CloisterBossEntry(2, 100003190u, "abyss_conglomerate", "深渊之结集"),
                new Client110CloisterBossEntry(3, 100003195u, "transcendent_myre", "超越之记忆"),
                new Client110CloisterBossEntry(4, 100003200u, "light_woman", "光之女")
            ],
            OperationTiers:
            [
                new Client110CloisterOperationTier(0, "stage1", "一阶段回忆", 38095, IsTranscendence: false, 10338507u, 60), // 朦胧的记忆碎片 x60 (40+20)
                new Client110CloisterOperationTier(1, "stage2", "二阶段回忆", 40039, IsTranscendence: false, 10338507u, 54), // 朦胧的记忆碎片 x54 (34+20)
                new Client110CloisterOperationTier(2, "stage3", "三阶段回忆", 42067, IsTranscendence: false, 10338508u, 12), // 耀眼的记忆碎片 x12 (+朦胧48)
                new Client110CloisterOperationTier(3, "transcendence", "超越难度", 45000, IsTranscendence: true, 10338517u, 1) // 勇者光迹 - 次元回廊 x1
            ],
            DefaultWeeklyBossOrder: [0, 1, 2, -1]);

        // 2.5 幽暗岛（Channel 91, Town 178, Worldmap 359, LegionType 0x67=103）
        var duskyIsland = new Client110DuskyIslandCatalog(
            ChannelType: 91,
            TownId: 178,
            WorldmapId: 359,
            LegionType: Client110LegionType.DuskyIsland,
            OpenEventId: OpenEventDuskyIsland,
            EntryFatigueCost: 30,
            WeeklyEntryLimit: 3,
            WeeklyPhaseRewardLimit: 1,
            TotalRewardItemId: 10350727u, // 勇者光迹 - 幽暗岛
            RewardDungeonId: 100003434u,
            Bosses:
            [
                new Client110DuskyBossEntry(0, 100003431u, "faded_historic_site", "褪色的古迹"),
                new Client110DuskyBossEntry(1, 100003432u, "purple_sea", "幽紫之海"),
                new Client110DuskyBossEntry(2, 100003433u, "deceitful_watchtower", "欺诈监视塔")
            ],
            OperationTiers:
            [
                new Client110DuskyOperationTier(0, "stage1", "一阶段", 50248, IsLiberation: false, 10350666u, 39), // 沉淀的幽紫妖气 x39 (10+29)
                new Client110DuskyOperationTier(1, "stage2", "二阶段", 52248, IsLiberation: false, 10350666u, 37), // 沉淀的幽紫妖气 x37 (8+29)
                new Client110DuskyOperationTier(2, "stage3", "三阶段", 54098, IsLiberation: false, 10350667u, 4),  // 飘浮的幽紫妖气 x4 (+沉淀35)
                new Client110DuskyOperationTier(3, "liberation", "因果毁灭", 57067, IsLiberation: true, 10350728u, 1) // 制胜者奖章 - 幽暗岛 x1
            ],
            DefaultWeeklyBossOrder: [0, 1, 2, -1]);

        // 3. 机械崛起：开战（Channel 83, Town 161, Worldmap 339, DungeonId 100003219）
        // 三龙真实迷宫坐标与 MachineRevolution.cos + MachineRevolution.dgn 严格对齐：邪龙(2,1)、冰龙(5,3)、狂龙(2,5)。
        var preBakal = new Client110PreBakalCatalog(
            ChannelType: 83,
            TownId: 161,
            WorldmapId: 339,
            ContentType: 0x10u,
            OpenEventId: OpenEventPreBakal,
            DungeonId: 100003219u,
            MazeWidth: 7,
            MazeHeight: 7,
            TimeLimitSeconds: 2100u,
            BaseReviveCoins: 1,
            BonusReviveCoins: 3,
            MoraleMin: 0,
            MoraleMax: 3,
            MinimumDragonKillsForReward: 2,
            EntryFatigueCost: 30,
            WeeklyEntryLimit: 3,
            WeeklyRewardLimit: 1,
            RequiredFame: 34308,
            ClearRewardBoxItemId: 10336284u,      // 爆龙王印章
            ClearRewardMaterialItemId: 10337789u, // 龙之业火
            ThreeDragons:
            [
                // 与 MachineRevolution.cos [dragon] [id] 1/2/3 及 DNF.exe 0xe1cd4d (map[rsi+0x390]) 严格对齐
                new Client110PreBakalDragonEntry(1, "evil_dragon", "邪龙斯皮兹", 10000u, 2, 1),
                new Client110PreBakalDragonEntry(2, "ice_dragon", "冰龙斯卡萨", 10000u, 5, 3),
                new Client110PreBakalDragonEntry(3, "berserk_dragon", "狂龙赫斯", 10000u, 2, 5)
            ],
            HiddenObjectives:
            [
                new Client110PreBakalHiddenObjective(0, "hidden_obj_1", "截击前哨补给", BonusReviveCoins: 1, MoraleThreshold: 1),
                new Client110PreBakalHiddenObjective(1, "hidden_obj_2", "瓦解龙族防线", BonusReviveCoins: 1, MoraleThreshold: 2),
                new Client110PreBakalHiddenObjective(2, "hidden_obj_3", "夺取战略枢纽", BonusReviveCoins: 1, MoraleThreshold: 3)
            ],
            PvfScriptPath: PreBakalScriptPath);

        // 4. 巴卡尔攻坚战（Channel 82, Town 152, Worldmap 198/118/119, RaidType 8）
        // 覆盖全部 17 张副本（100003149 ~ 100003165），含类别与主领主 MonsterId。
        var bakal = new Client110BakalRaidCatalog(
            ChannelType: 82,
            TownId: 152,
            WorldmapIds: [198, 118, 119],
            RaidType: 8,
            OpenEventId: OpenEventBakalRaid,
            EntryTicketItemId: 10337790u,
            NormalRequiredFame: 40047,
            HardRequiredFame: 45142,
            MaxReviveCoins: 8,
            AuctionBoxItemId: 10337823u,
            BasicFlipRewardPool:
            [
                // 全部采用真实可落库 PVF 材料道具（避免原 10337792..10337808 / 10344975 booster 掉落母体模板缺失）
                10336284u, // 爆龙王印章
                10336285u, // 燃烧的爆龙王印章
                10336319u, // 勇者光迹 - 机械崛起
                10327283u  // 金绿柱石
            ],
            SpecialFlipRewardPool:
            [
                10345004u, // 雾核
                10158124u, // 史诗灵魂
                10337982u, // 机械崛起耳环宝珠 (四维 +175)
                10337983u, // 机械崛起耳环宝珠 (全属强 +11)
                10337702u, // 绝灭之爆龙王巴卡尔 卡片
                10337703u  // 绝灭之爆龙王巴卡尔 宝珠
            ],
            HardModeBonusRewardItemId: 10337789u, // 龙之业火
            Dungeons:
            [
                // 核心王座 (1) —— 真格 24, bakalmonster.cos bakal = 109014482
                new Client110BakalDungeonEntry(100003149u, Client110BakalDungeonCategory.CoreThrone, 109014482u, "bakal", "爆龙王正殿", 24),
                // 三龙殿堂 (3) —— 冰龙 100003150(格26), 邪龙 100003151(格12), 狂龙 100003152(格40)
                new Client110BakalDungeonEntry(100003150u, Client110BakalDungeonCategory.DragonHall, 109014476u, "skasa", "冰龙的彻寒堂", 26),
                new Client110BakalDungeonEntry(100003151u, Client110BakalDungeonCategory.DragonHall, 109014470u, "sparazzi", "邪龙的魂魄堂", 12),
                new Client110BakalDungeonEntry(100003152u, Client110BakalDungeonCategory.DragonHall, 109014477u, "hisma", "狂龙的灭尽堂", 40),
                // 守门将领主 (4) —— blona(格7), gerda(格25), basilisk(格23), nympha(格47)
                new Client110BakalDungeonEntry(100003154u, Client110BakalDungeonCategory.Gatekeeper, 109014473u, "blona", "虚空魂仓", 7),
                new Client110BakalDungeonEntry(100003156u, Client110BakalDungeonCategory.Gatekeeper, 109014472u, "gerda", "永滞之湖", 25),
                new Client110BakalDungeonEntry(100003157u, Client110BakalDungeonCategory.Gatekeeper, 109014480u, "basilisk", "爆龙王正殿入口", 23),
                new Client110BakalDungeonEntry(100003158u, Client110BakalDungeonCategory.Gatekeeper, 109014478u, "nympha", "废墟之花园", 47),
                // 外围/进军通路 (8) —— clientbakalslotscript.cos 真实代表格子（三龙女对齐 [boss map] 格 2/28/35）
                new Client110BakalDungeonEntry(100003153u, Client110BakalDungeonCategory.AdvancePath, 109014474u, "swan", "褪色的贮金库", 2),
                new Client110BakalDungeonEntry(100003155u, Client110BakalDungeonCategory.AdvancePath, 109014468u, "steich", "雾中楼阁", 28),
                new Client110BakalDungeonEntry(100003159u, Client110BakalDungeonCategory.AdvancePath, 109014469u, "eclair", "恶斗之狱", 35),
                new Client110BakalDungeonEntry(100003160u, Client110BakalDungeonCategory.AdvancePath, 109014471u, "kingsroad", "爆龙王御道", 19),
                new Client110BakalDungeonEntry(100003161u, Client110BakalDungeonCategory.AdvancePath, 109014479u, "northroad", "龙牙廊入口", 8),
                new Client110BakalDungeonEntry(100003162u, Client110BakalDungeonCategory.BufferZone, 109014481u, "southroad", "龙牙廊（南）", 48),
                new Client110BakalDungeonEntry(100003163u, Client110BakalDungeonCategory.BufferZone, 109014350u, "northarea", "龙牙廊（北）", 13),
                new Client110BakalDungeonEntry(100003164u, Client110BakalDungeonCategory.BufferZone, 109015360u, "southarea", "龙爪廊", 41),
                // 终结演出 (1)
                new Client110BakalDungeonEntry(100003165u, Client110BakalDungeonCategory.FinaleCinematic, 109014482u, "bakal_finale", "最后一击", 2)
            ]);

        return new Client110LegionBakalCatalog(
            ispins,
            cloister,
            duskyIsland,
            preBakal,
            bakal,
            loadedFromPvf: false,
            ImmutableArray<string>.Empty);
    }
}
