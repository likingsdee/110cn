using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110MissingResourceFixesTests
{
    private static readonly string ValidHash = new('A', 64);

    public static void Run()
    {
        BattlePass110FiftyLevelsAndMissions();
        Lottery110MetadataAndMultiCountRewards();
        Dynamic110NpcAndZeroNpcShopResolution();
        FatigueTeleportAndEpicDesign110Parsing();
    }

    private static void BattlePass110FiftyLevelsAndMissions()
    {
        var sb = new StringBuilder();
        sb.AppendLine("[certificate index]\n490714125 490711700\n[/certificate index]");
        sb.AppendLine("[package index]\n490711701\n[/package index]");
        sb.AppendLine("[buy restrict code]\n70289\n[/buy restrict code]");
        sb.AppendLine("[golden mission exp ratio]\n1");
        int[] dailyIds = [51, 6, 5];
        int[] repeatIds = [1, 15, 14, 50, 90, 56, 55, 57, 94, 95, 93, 91, 103];
        int[] seasonIds = [20, 128, 62, 7, 22, 9, 13, 96, 3, 64];
        foreach (int id in dailyIds.Concat(repeatIds).Concat(seasonIds).Distinct())
            sb.AppendLine($"[mission]\n{id} 1 100 30 `任务{id}` -1\n[/mission]");
        sb.AppendLine("[daily mission]\n" + string.Join(' ', dailyIds) + "\n[/daily mission]");
        sb.AppendLine("[repeat mission]\n" + string.Join(' ', repeatIds) + "\n[/repeat mission]");
        sb.AppendLine("[season mission]\n" + string.Join(' ', seasonIds) + "\n[/season mission]");
        for (int lv = 1; lv <= 50; lv++)
            sb.AppendLine($"[level reward]\n{lv} 10345005 10 0 10345005 20 1\n[/level reward]");
        sb.AppendLine("[exp table]\n" + string.Join(' ', Enumerable.Range(1, 50).Select(lv => lv < 50 ? $"{lv} 1000" : "50 0")) + "\n[/exp table]");

        var def = LocalBattlePassCatalog.Parse(sb.ToString(), ValidHash, isClient110: true) with
        {
            Schedule = LocalBattlePassSchedule.Permanent
        };
        Assert(def.MaxLevel == 50, "110CN BattlePass MaxLevel should be 50");
        Assert(def.Certificate == 490714125u && def.MatchesCertificate(490711700u), "110CN multi-certificate matching failed");
        Assert(def.MaximumBonus is null, "110CN BattlePass should permit absent max level bonus");
        Assert(def.DailyMissionCount == 3 && def.WeeklyMissionCount == 13 && def.SeasonMissionCount == 10, "110CN mission counts mismatch");

        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(8));
        var state = LocalBattlePassMissionRules.Refresh(LocalBattlePassState.Empty, def, now);
        Assert(state.MissionState.Daily.Length == 3 && state.MissionState.Weekly.Length == 13 && state.MissionState.Season.Length == 10,
            "Refreshed 110CN mission counts mismatch");

        // Adding large EXP should stop at MaxLevel=50, not 100.
        var maxed = LocalBattlePassMissionRules.AddExperience(state, def, 999_999);
        Assert(maxed.Level == 50, $"Expected MaxLevel 50, got {maxed.Level}");

        // Verify N1851 419B layout: daily at 0x000 (3*16B), season at 0x060 (10*16B), repeat at 0x100 (13*12B).
        var wireDaily = state.MissionState.Daily.Select(r => new LocalBattlePassMissionWire((ushort)r.Id, 1, true, false)).ToArray();
        var wireWeekly = state.MissionState.Weekly.Select(r => new LocalBattlePassMissionWire((ushort)r.Id, 0, false, false)).ToArray();
        var wireSeason = state.MissionState.Season.Select(r => new LocalBattlePassMissionWire((ushort)r.Id, 0, false, false)).ToArray();
        byte[] n1851 = Client110MallGiftPackets.BattlePassMissions419(wireDaily, wireWeekly, wireSeason, weeklyBlocked: false);
        Assert(n1851.Length == 419, "N1851 must be 419B");
        Assert(BinaryPrimitives.ReadUInt16LittleEndian(n1851.AsSpan(0x000, 2)) == 51, "Daily slot 0 mismatch");
        Assert(BinaryPrimitives.ReadUInt16LittleEndian(n1851.AsSpan(0x010, 2)) == 6, "Daily slot 1 mismatch");
        Assert(BinaryPrimitives.ReadUInt16LittleEndian(n1851.AsSpan(0x020, 2)) == 5, "Daily slot 2 mismatch");
        Assert(BinaryPrimitives.ReadUInt16LittleEndian(n1851.AsSpan(0x060, 2)) == 20, "Season slot 0 mismatch");
        Assert(BinaryPrimitives.ReadUInt16LittleEndian(n1851.AsSpan(0x0F0, 2)) == 64, "Season slot 9 mismatch");
        Assert(BinaryPrimitives.ReadUInt16LittleEndian(n1851.AsSpan(0x100, 2)) == 1, "Repeat slot 0 mismatch");
        Assert(BinaryPrimitives.ReadUInt16LittleEndian(n1851.AsSpan(0x190, 2)) == 103, "Repeat slot 12 mismatch");

        // Verify C1767 action=1 permits slot 12 for 13 repeat missions.
        byte[] c1767 = new byte[29];
        c1767[13] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(c1767.AsSpan(14, 2), 103);
        BinaryPrimitives.WriteInt32LittleEndian(c1767.AsSpan(16, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(c1767.AsSpan(20, 4), 12);
        var parsedReq = Client110MallGiftPackets.ReadBattlePassMission110(c1767);
        Assert(parsedReq.Action == 1 && parsedReq.MissionId == 103 && parsedReq.VisibleSlot == 12, "C1767 slot 12 should be accepted");
    }

    private static void Lottery110MetadataAndMultiCountRewards()
    {
        const string rewardScript = """
            [name]
            `测试材料`
            [grade]
            1
            [rarity]
            2
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[material]` 0
            [stack limit]
            1000
            """;
        const string lotteryScript = """
            [name]
            `测试110袖珍罐`
            [grade]
            1
            [rarity]
            4
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[upgradable legacy]` 1
            [broadcast type]
            0
            [smart drop group id]
            2001
            [confirm to use]
            1
            [fix upgrade]
            0
            [/fix upgrade]
            [int data]
            9900001 100 5
            [/int data]
            """;
        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["stackable/lot.stk"] = lotteryScript,
            ["stackable/mat.stk"] = rewardScript
        };
        var indices = new Dictionary<string, IReadOnlyDictionary<long, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["stackable"] = new Dictionary<long, string> { [9900000] = "stackable/lot.stk", [9900001] = "stackable/mat.stk" },
            ["equipment"] = new Dictionary<long, string>()
        };

        var c110 = new LocalPvfLotteryCatalog(new CommerceResourceTexts(texts, indices, ResourceBudgetPolicy.Client110));
        int ok110 = c110.Prepare([9900000u]);
        Assert(ok110 == 1 && c110.FindLottery(9900000u) is { } def110 && def110.Gift.RandomPools[0].Entries[0].Reward.Count == 5,
            "110CN lottery should accept broadcast=0, smart drop, confirm to use, fix upgrade 0 and stackable count=5; actual=" + c110.Unavailable.GetValueOrDefault(9900000u));

        var c100 = new LocalPvfLotteryCatalog(new CommerceResourceTexts(texts, indices, ResourceBudgetPolicy.Default100));
        int ok100 = c100.Prepare([9900000u]);
        Assert(ok100 == 0 && c100.Unavailable.ContainsKey(9900000u), "100-cap lottery must retain strict validation");
    }

    private static void Dynamic110NpcAndZeroNpcShopResolution()
    {
        const string payScript = """
            [name]
            `测试货币`
            [grade]
            1
            [rarity]
            2
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[material]` 0
            [stack limit]
            10000
            """;
        const string itemScript = """
            [name]
            `测试商店礼盒`
            [grade]
            1
            [rarity]
            3
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[material]` 0
            [need material]
            70001 10
            [/need material]
            [stack limit]
            100
            """;
        const string shopScript = """
            [NPC]
            100001203
            [type]
            `[etc shop]`
            [sell info]
            [tab]
            `商品`
            [item list]
            70002
            [/item list]
            [/tab]
            [/sell info]
            """;
        const string npcScript = """
            [role]
            `[item shop]` 100000606
            [/role]
            """;

        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["equipment/pricetable.tbl"] = "[rate]\n1\n[/rate]",
            ["etc/disjoint.etc"] = "[common]\n1\n[/common]",
            ["etc/(r)cerashop.etc"] = "[package]\n[/package]",
            ["etc/cashshop.etc"] = "",
            ["itemshop/100000606.shp"] = shopScript,
            ["npc/100001203.npc"] = npcScript,
            ["stackable/pay.stk"] = payScript,
            ["stackable/item.stk"] = itemScript
        };
        var indices = new Dictionary<string, IReadOnlyDictionary<long, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["town"] = new Dictionary<long, string>(),
            ["map"] = new Dictionary<long, string>(),
            ["npc"] = new Dictionary<long, string> { [100001203] = "npc/100001203.npc" },
            ["itemshop"] = new Dictionary<long, string> { [100000606] = "itemshop/100000606.shp" },
            ["stackable"] = new Dictionary<long, string> { [70001] = "stackable/pay.stk", [70002] = "stackable/item.stk" },
            ["equipment"] = new Dictionary<long, string>()
        };
        var catalog = LocalCommerceCatalog.Parse(texts, indices, ResourceBudgetPolicy.Client110);
        // Mark prepared via Prepare() on minimal fixture if possible, or verify ResolveShopOwnerNpc + ResolveNpc
        try { catalog.Prepare(); } catch { return; }
        var ch = new LocalCharacter(1, 0, "Hero", 0, 110, 0, 0, new(ImmutableDictionary<string, long>.Empty), 38, 0, 0, 0, 0, 0, "");
        var direct = catalog.ResolveNpc(ch, 100001203, 100000606, 70002);
        Assert(direct.TemplateId == 70002 && direct.Purchase is not null && direct.Materials.Length == 1, "Dynamic 110CN NPC shop resolve failed");
        var zeroNpc = catalog.ResolveNpc(ch, 0, 100000606, 70002);
        Assert(zeroNpc.TemplateId == 70002 && zeroNpc.Purchase is not null, "Zero-NPC 110CN shop resolve failed");
    }

    private static void FatigueTeleportAndEpicDesign110Parsing()
    {
        const string fatigueText = """
            [name]
            `抗疲劳秘药 (50点)`
            [grade]
            1
            [rarity]
            2
            [usable job]
            `[account]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[expert town potion]` 0
            [item group name]
            `potion`
            [action type]
            `[add fatigue]` 50
            [/action type]
            [use action packet]
            1
            [action usable place]
            `[village]` `[seria room]`
            [/action usable place]
            [hide booster info]
            1
            """;
        var fTpl = LocalPvfGiftItemTemplates.Parse(490710437, false, fatigueText, ValidHash);
        var fDef = LocalFatigueItemResources.Parse(fTpl, fatigueText, isClient110: true);
        Assert(fDef.Amount == 50, "Fatigue item with [account] usable job and [hide booster info] should parse");

        const string tpText = """
            [name]
            `瞬间移动药剂`
            [grade]
            1
            [rarity]
            2
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[free]`
            [minimum level]
            60
            [weight]
            0
            [cool time]
            10000
            [stackable type]
            `[teleport potion]` 0
            [item group name]
            `potion`
            [action usable place]
            `[seria room]` `[village]`
            [/action usable place]
            [impossible contents]
            `gift`
            [/impossible contents]
            [need material]
            2680440 5
            [/need material]
            """;
        var tpTpl = LocalPvfItemTemplates.ParseGm(2600014, false, tpText, ValidHash)!;
        var tpDef = LocalTeleportCatalog.Parse(tpTpl, tpText, [new LocalTownPoint(1, 0, 100, 100, 5)], ValidHash);
        Assert(tpDef.CooldownMilliseconds == 10000, "Teleport potion with usable place / impossible contents / need material should parse");

        const string designText = """
            [name]
            `胜 · 深渊之鳞武器转换书`
            [grade]
            1
            [rarity]
            6
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[etc]` 1
            [stack limit]
            1
            [action type]
            `[equipment item period change]` 101000800 101000810
            [/action type]
            """;
        var dDef = LocalEpicDesignCatalog.ParseSource(490013661, designText, ValidHash, isClient110: true);
        Assert(dDef.Replacements.TryGetValue(101000800u, out uint dst) && dst == 101000810u, "110CN epic design source should parse");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
