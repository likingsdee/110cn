using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ArbitratorGauge { get; init; }
}

/// <summary>
/// 110CN 均衡仲裁者（100003305）「仲裁者的天平」持久化与结算规则。
/// 数值严格对齐原生 PVF <c>Contents/2023/Arbitrator/Etc/Arbitrator.cos</c>：
/// - guide line value = 100（客户端 UI 100% 满格线，达到即触发保底与满格光效）
/// - max value = 200（允许溢出累积的最大储存上限）
/// - base rising value = 6，random rates = [0.9, 1.0, 1.2, 1.4]（单局稳定增加 5..8）
/// </summary>
public static class LocalArbitratorGaugeRules
{
    public const int GuideLine = 100;
    public const int Maximum = 200;
    public const int BaseRisingValue = 6;

    // 对应 Arbitrator.cos 中 base=6 与 random rates=[0.9, 1.0, 1.2, 1.4] 四舍五入后的单局增量。
    private static readonly int[] RisingStepTable = [5, 6, 7, 8];

    public static int Read(LocalGameplayProfile profile)
        => Math.Clamp(profile.ArbitratorGauge, 0, Maximum);

    public static bool IsFull(LocalGameplayProfile profile)
        => Read(profile) >= GuideLine;

    public static int ComputeGain(uint seed)
        => RisingStepTable[(int)(seed % (uint)RisingStepTable.Length)];

    public static LocalCharacter AdvanceOnClear(LocalCharacter character, uint seed)
    {
        int before = Read(character.Gameplay);
        int after = before >= GuideLine
            ? before - GuideLine
            : Math.Min(Maximum, before + ComputeGain(seed));
        return after == character.Gameplay.ArbitratorGauge
            ? character
            : character with { Gameplay = character.Gameplay with { ArbitratorGauge = after } };
    }

    /// <summary>
    /// 均衡仲裁者 (100003305) 单局深渊天平光效与基础出货档位（基于 run.Seed + 是否满天平 100% 确定性共享）。
    /// - R (0)：25% 普通光效，无基础史诗（仍保底出稀薄迷雾 + 概率材料/晶体/副产）；
    /// - SR (3)：60% 金光，必出 1 件史诗（85% 自定义 / 15% 武器，绝不空车）；
    /// - SSR (6)：满天平 100% 触发（额外保底自定义 + 70~75 高词条），普通局 15% 触发（10% 双黄含自定义 / 5% 单自定义 + 高价值大奖）。
    /// </summary>
    public readonly record struct PillarOutcome(byte HellGrade, int BaseEpicCount, bool GuaranteedSsrBonus);

    private const uint SsrDoubleEpicThreshold = 1000u; // 10%：双黄（含自定义）
    private const uint SsrBonusThreshold = 1500u;      // +5%：单自定义 + SSR 高价值大奖（小百变/锁1/400雾核/白海卡册）
    private const uint SrSingleEpicThreshold = 7500u;  // +60%：单史诗金光（总计 75% 至少 1 件史诗，期望 0.85 件/把）

    public static PillarOutcome PlanPillarOutcome(uint seed, bool arbitratorPity = false)
    {
        uint roll = MixSeed(seed) % 10_000u;
        int baseEpicCount = roll < SsrDoubleEpicThreshold
            ? 2
            : roll < SrSingleEpicThreshold
                ? 1
                : 0;
        bool guaranteedSsrBonus = !arbitratorPity && roll >= SsrDoubleEpicThreshold && roll < SsrBonusThreshold;
        byte hellGrade = arbitratorPity || roll < SsrBonusThreshold
            ? (byte)6
            : roll < SrSingleEpicThreshold
                ? (byte)3
                : (byte)0;
        return new(hellGrade, baseEpicCount, guaranteedSsrBonus);
    }

    public static byte HellGrade(uint seed, bool arbitratorPity = false)
        => PlanPillarOutcome(seed, arbitratorPity).HellGrade;

    private static uint MixSeed(uint seed)
    {
        uint x = seed ^ 0x9E3779B9u;
        x ^= x >> 16;
        x *= 0x85EBCA6Bu;
        x ^= x >> 13;
        x *= 0xC2B2AE35u;
        x ^= x >> 16;
        return x;
    }
}
