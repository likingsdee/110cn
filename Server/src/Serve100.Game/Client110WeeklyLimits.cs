namespace Serve100.Game;

public enum Client110WeeklyContent : byte { None, Ispins, DimensionCloister, DuskyIsland, PreBakal, Bakal }

/// <summary>
/// 本服 110 周常。入场不扣周次数，奖励凭据和物品（含溢出邮件）同事务。
/// 以角色为单位，在本周固定槽位内查找。旧巴卡尔翻牌另按开团时间归周。
/// </summary>
public static class Client110WeeklyLimits
{
    private const string RewardPrefix = "weekly-reward:";
    private const string RefundPrefix = "bakal:rollback-ticket:";

    public static long Week(DateTimeOffset now)
    {
        // UTC+8 周四 06:00 刷新
        var shifted = now.ToUniversalTime().AddHours(2);
        int daysSinceThursday = ((int)shifted.DayOfWeek - (int)DayOfWeek.Thursday + 7) % 7;
        return shifted.Date.AddDays(-daysSinceThursday).Ticks;
    }

    // The native client uses the PVF capacity as the denominator. Only the
    // remaining count is sent for Machine Revolution. Legion sends zero used.
    public const byte MachineRevolutionEntries = 4;

    public static ushort RewardLimit(Client110WeeklyContent content) => content switch
    {
        Client110WeeklyContent.Bakal or Client110WeeklyContent.Ispins or Client110WeeklyContent.DimensionCloister
            or Client110WeeklyContent.DuskyIsland => 2,
        Client110WeeklyContent.PreBakal => 2,
        _ => throw new ArgumentOutOfRangeException(nameof(content))
    };

    // 只有溢出邮件而没有背包变动时也保留同一角色的凭据，避免删除邮件或重新登录恢复次数。
    public static bool KeepDirectReceipt(string deliveryKey) =>
        deliveryKey.StartsWith(RewardPrefix, StringComparison.Ordinal) || deliveryKey.StartsWith(RefundPrefix, StringComparison.Ordinal);

    // 旧翻牌没有周槽。开团扣票前在锁外核对本周已入场角色的凭据，背包与溢出邮件按同一键去重。
    public static ushort PriorBakalFlips(LocalAssetsSnapshot assets, LocalMailboxState mailbox, long week)
    {
        // Only the old format created both a weekly-entry slot and a dated
        // flip. Avoid scanning every receipt on new characters and weeks.
        if (!assets.Receipts.ContainsKey($"weekly-entry:{(byte)Client110WeeklyContent.Bakal}:{week}:0")) return 0;
        const string direct = "direct-reward:";
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in assets.Receipts.Keys.Concat(mailbox.DeliveryReceipts.Keys))
        {
            if (!raw.StartsWith("direct-reward:bakal-raid:", StringComparison.Ordinal)
                && !raw.StartsWith("bakal-raid:", StringComparison.Ordinal)) continue;
            var key = raw.StartsWith(direct, StringComparison.Ordinal) ? raw[direct.Length..] : raw;
            if (key.Split(':') is ["bakal-raid", _, var started, "flip", var character]
                && ushort.TryParse(character, out var id) && id == assets.CharacterId
                && long.TryParse(started, out var seconds) && seconds > 0 && seconds <= DateTimeOffset.MaxValue.AddHours(-2).ToUnixTimeSeconds()
                && Week(DateTimeOffset.FromUnixTimeSeconds(seconds)) == week && found.Add(key)
                && found.Count >= RewardLimit(Client110WeeklyContent.Bakal)) break;
        }
        return (ushort)found.Count;
    }

    public static (ushort Used, string? NextKey) Rewards(LocalAssetsSnapshot assets, Client110WeeklyContent content, long week,
        int phase, Func<string, bool>? pending = null, ushort priorBakalFlips = 0)
    {
        ushort limit = RewardLimit(content);
        bool shared = content is Client110WeeklyContent.PreBakal or Client110WeeklyContent.Bakal;
        ushort used = shared ? Math.Min(priorBakalFlips, limit) : (ushort)0;
        string? next = null;
        // 两种机械崛起共用同一投递键。旧开战四格和旧团本两格可能同号或有空洞，均按实际发放累加。
        void Scan(Client110WeeklyContent source, int slots, bool allocate)
        {
            for (int slot = 0; slot < slots && used < limit; slot++)
            {
                string key = $"{RewardPrefix}{(byte)source}:{week}:{phase}:{slot}:{assets.CharacterId}";
                if (assets.Receipts.ContainsKey("direct-reward:" + key) || pending?.Invoke(key) == true)
                    used++;
                else if (allocate && (!shared || slot >= priorBakalFlips))
                    next ??= key;
            }
        }
        if (shared)
            Scan(Client110WeeklyContent.PreBakal, 4, false);
        Scan(shared ? Client110WeeklyContent.Bakal : content, limit, true);
        return (used, used >= limit ? null : next);
    }

    public static string BakalSummary(ushort rewardUsed)
    {
        int cap = RewardLimit(Client110WeeklyContent.Bakal);
        return $"开战、巴卡尔不限入场次数，共享周奖励剩余 {Math.Max(0, cap - rewardUsed)}/{cap}"
            + (rewardUsed >= cap ? "（可挑战，无周奖励）" : "");
    }
}
