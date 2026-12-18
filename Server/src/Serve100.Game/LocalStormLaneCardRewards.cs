using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

// Apply only while planning a new result. The result receipt and the session's
// pending preview retain these amounts across rollback, replay and reconnect.
public static class LocalStormLaneCardRewards
{
    public const string Version="LocalStormLaneCardGold/amount50/v1";
    public static LocalDungeonCardRewardPlan? Apply(LocalDungeonState run,LocalDungeonCardRewardPlan? reward)
    {
        if(reward is null||!LocalStormLaneRules.Supported(run.Definition?.Id??0)||reward.Gold==0)return reward;
        LocalDungeonSettlementRules.ValidateFreePlan(reward);
        return reward with {Gold=Gold(reward.Gold),ResourceHash=Hash(reward.ResourceHash)};
    }
    public static LocalDungeonPaidCardRewardPlan? Apply(LocalDungeonState run,LocalDungeonPaidCardRewardPlan? reward)
    {
        if(reward is null||!LocalStormLaneRules.Supported(run.Definition?.Id??0)||reward.Gold==0)return reward;
        LocalDungeonSettlementRules.ValidatePaidPlan(reward);
        return reward with {Gold=Gold(reward.Gold),ResourceHash=Hash(reward.ResourceHash)};
    }
    private static uint Gold(uint value)
    {
        if(value>uint.MaxValue/LocalStormLaneRules.RewardMultiplier)
            throw new InvalidDataException("Storm Lane card gold exceeds its supported amount");
        return value*LocalStormLaneRules.RewardMultiplier;
    }
    private static string Hash(string source)
        =>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Version+"\n"+source)));
}
