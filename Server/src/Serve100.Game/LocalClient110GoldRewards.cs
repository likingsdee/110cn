using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

/// <summary>110CN 全图金币。风暴航路已有独立的 50 倍规则，每笔只结算一次。</summary>
public static class LocalClient110GoldRewards
{
    public const uint GoldMultiplier = 50u;
    public const string GroundPolicy = "LocalClient110Gold/global50/v3";
    public const string CardPolicy = "LocalClient110CardGold/global50/v3";

    public static bool Supported(uint dungeonId) => dungeonId != 0 && !LocalStormLaneRules.Supported(dungeonId);
    public static uint MultiplierFor(uint dungeonId) => Supported(dungeonId) ? GoldMultiplier : 1u;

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
