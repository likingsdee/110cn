using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

/// <summary>
/// 110 级普通/英豪/神界白图、风暴逆鳞与风暴幽城的分层金币产出倍率规则：
/// 110 白图与风暴逆鳞统一 ×4，专属搬砖本风暴幽城普通 ×20、冒险 ×25，
/// 覆盖地上怪物/物件金币与通关免费/付费翻牌金币；100 级副本及风暴航路保持原有规则不变。
/// </summary>
public static class LocalClient110GoldRewards
{
    public const uint StormCastleNormalDungeonId = 400002192u;
    public const uint StormCastleAdventureDungeonId = 400002193u;

    public const uint NormalGoldMultiplier = 4u;
    public const uint StormCastleNormalGoldMultiplier = 20u;
    public const uint StormCastleAdventureGoldMultiplier = 25u;

    public const string GroundPolicy = "LocalClient110Gold/tiered-normal4-castle20-25/v2";
    public const string CardPolicy = "LocalClient110CardGold/tiered-normal4-castle20-25/v2";

    private static readonly ImmutableHashSet<uint> SupportedIds =
    [
        // 雷米迪奥斯的圣域（WM 324）：白色大地/圣殿贝里科蒂斯（普通+英豪）+ 100~101 升级白图
        100002950u, 100002951u, 100002952u, 100002953u, 100002975u, 100003025u, 100002976u,
        // 毁坏的寂静城（WM 326）：王之摇篮/海伯伦的预言所（普通+英豪）+ 106~107 升级白图
        100002964u, 100002974u, 100002965u, 100002969u, 100002980u, 100002981u,
        // 永恒之光研究所（WM 327）：纳瑟乌森林/永恒之光研究所（普通+英豪）+ 108~109 升级白图
        100002676u, 400001567u, 400001565u, 400001566u, 100002982u, 100002983u,
        // 诺斯匹斯（WM 329）：柯涅恩山/昆法特（普通+英豪）+ 102~105 升级白图
        100002962u, 100002963u, 100002705u, 100002706u, 100002977u, 100002978u, 100002979u,
        // 神界白海 6 张普通地下城（WM 352/372/353/354）
        100003306u, 100003307u, 100003308u, 100003309u, 100003310u, 100003311u,
        // 风暴幽城（普通/冒险）
        StormCastleNormalDungeonId, StormCastleAdventureDungeonId,
        // 风暴逆鳞（每周/普通）
        100003221u, 100003220u, 100003294u, 100003295u, 100003296u, 100003297u
    ];

    public static bool Supported(uint dungeonId) => SupportedIds.Contains(dungeonId);

    public static uint MultiplierFor(uint dungeonId) => dungeonId switch
    {
        StormCastleNormalDungeonId => StormCastleNormalGoldMultiplier,
        StormCastleAdventureDungeonId => StormCastleAdventureGoldMultiplier,
        _ when SupportedIds.Contains(dungeonId) => NormalGoldMultiplier,
        _ => 1u
    };

    public static ImmutableArray<LocalDungeonDropReward> GoldRewards(
        LocalDungeonState run,
        ImmutableArray<LocalDungeonDropReward> rewards)
    {
        uint multiplier = MultiplierFor(run.Definition?.Id ?? 0u);
        if (multiplier <= 1u || rewards.IsDefaultOrEmpty || !rewards.Any(reward => reward.IsGold && reward.Gold > 0))
            return rewards;
        return rewards.Select(reward =>
        {
            if (!reward.IsGold || reward.Gold == 0)
                return reward;
            if (reward.Gold > uint.MaxValue / multiplier)
                throw new InvalidDataException("Client110 gold reward exceeds its supported amount");
            return reward with { Gold = reward.Gold * multiplier };
        }).ToImmutableArray();
    }

    public static LocalDungeonCardRewardPlan? Apply(LocalDungeonState run, LocalDungeonCardRewardPlan? reward)
    {
        uint multiplier = MultiplierFor(run.Definition?.Id ?? 0u);
        if (reward is null || multiplier <= 1u || reward.Gold == 0)
            return reward;
        LocalDungeonSettlementRules.ValidateFreePlan(reward);
        return reward with { Gold = Scale(reward.Gold, multiplier), ResourceHash = Hash(reward.ResourceHash, multiplier) };
    }

    public static LocalDungeonPaidCardRewardPlan? Apply(LocalDungeonState run, LocalDungeonPaidCardRewardPlan? reward)
    {
        uint multiplier = MultiplierFor(run.Definition?.Id ?? 0u);
        if (reward is null || multiplier <= 1u || reward.Gold == 0)
            return reward;
        LocalDungeonSettlementRules.ValidatePaidPlan(reward);
        return reward with { Gold = Scale(reward.Gold, multiplier), ResourceHash = Hash(reward.ResourceHash, multiplier) };
    }

    private static uint Scale(uint value, uint multiplier)
    {
        if (value > uint.MaxValue / multiplier)
            throw new InvalidDataException("Client110 card gold exceeds its supported amount");
        return value * multiplier;
    }

    private static string Hash(string source, uint multiplier)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{CardPolicy}:x{multiplier}\n{source}")));
}
