using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110NightmareCloisterTests
{
    private const string ValidHash = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Client110NightmareCloister_WireCodecs_ExactNativeByteLayouts", VerifyWireCodecsAsync);
        yield return ("Client110NightmareCloister_Rules_FullLoopAndWeeklyRotation", VerifyRulesFullLoopAsync);
        yield return ("Client110NightmareCloister_CatalogParser_CosTables", VerifyCatalogParserAsync);
    }

    private static Task VerifyWireCodecsAsync()
    {
        // C2093: 13B header placeholder + I8 buffCardIndex
        var c2093 = new byte[16];
        c2093[13] = 12;
        if (Client110NightmareCloisterPackets.ReadSelectBuff(c2093).BuffCardIndex != 12)
            throw new Exception("C2093 buffCardIndex decode mismatch");
        var ack2093 = Client110NightmareCloisterPackets.SelectBuffAck(12);
        if (ack2093.Length != 6 || ack2093[0] != 1 || ack2093[5] != 12)
            throw new Exception("ACK2093 layout mismatch");

        // C2095: 13B header placeholder + U16 + I32 + I32 + U16 + U64 = 33B
        var c2095 = new byte[48];
        BinaryPrimitives.WriteUInt16LittleEndian(c2095.AsSpan(13, 2), 925);
        BinaryPrimitives.WriteInt32LittleEndian(c2095.AsSpan(15, 4), 37);
        BinaryPrimitives.WriteInt32LittleEndian(c2095.AsSpan(19, 4), 40);
        BinaryPrimitives.WriteUInt16LittleEndian(c2095.AsSpan(23, 2), 16);
        BinaryPrimitives.WriteUInt64LittleEndian(c2095.AsSpan(25, 8), 1234567890UL);
        var r2095 = Client110NightmareCloisterPackets.ReadResult(c2095);
        if (r2095.CounterRatePermille != 925 || r2095.ClearFloor != 16 || r2095.TotalDamage != 1234567890UL)
            throw new Exception("C2095 decode mismatch");

        // C2096: 13B header placeholder + I32 action + 7*I32 slots = 45B
        var c2096 = new byte[48];
        BinaryPrimitives.WriteInt32LittleEndian(c2096.AsSpan(13, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(c2096.AsSpan(17, 4), 10);
        BinaryPrimitives.WriteInt32LittleEndian(c2096.AsSpan(41, 4), 5);
        var r2096 = Client110NightmareCloisterPackets.ReadGrowthPoint(c2096);
        if (r2096.ActionType != 1 || r2096.Slot0 != 10 || r2096.Slot6 != 5)
            throw new Exception("C2096 decode mismatch");

        // S2C Notices exact byte lengths: N2409=56B, N2410=12B, N2411=21B, N2412=0B, N2413=111B
        var n2409 = Client110NightmareCloisterPackets.InfoNotice(new(9, 400002169, 40, [10, 10, 0, 0, 0, 0, 0], 20, 16, 180, 900, 20000));
        if (n2409.Length != 56 || BinaryPrimitives.ReadInt32LittleEndian(n2409.AsSpan(2, 4)) != 400002169)
            throw new Exception($"N2409 mismatch len={n2409.Length}");

        var n2410 = Client110NightmareCloisterPackets.DungeonInfoNotice(
            [(sbyte)1, (sbyte)2, (sbyte)3, (sbyte)4, (sbyte)5, (sbyte)6, (sbyte)7, (sbyte)8, (sbyte)9],
            [(sbyte)1, (sbyte)5, (sbyte)9]);
        if (n2410.Length != 12 || n2410[0] != 1 || n2410[8] != 9 || n2410[9] != 1 || n2410[10] != 5 || n2410[11] != 9)
            throw new Exception($"N2410 mismatch len={n2410.Length}");

        var n2411 = Client110NightmareCloisterPackets.DungeonResultNotice(new(9, 15, 180, 900, 37, 40, 1));
        if (n2411.Length != 21
            || BinaryPrimitives.ReadInt32LittleEndian(n2411.AsSpan(2, 4)) != 15
            || BinaryPrimitives.ReadInt32LittleEndian(n2411.AsSpan(12, 4)) != 37
            || n2411[20] != 1)
            throw new Exception($"N2411 mismatch len={n2411.Length}");

        if (Client110NightmareCloisterPackets.DungeonFailNotice().Length != 0)
            throw new Exception("N2412 must be 0B");

        var n2413 = Client110NightmareCloisterPackets.BookInfoNotice(new(
            0xFF, 2, 750,
            Enumerable.Range(0, 12).Select(i => new Client110NightmareBookMissionWire((ushort)i, 1, 0, 1)).ToArray()));
        if (n2413.Length != 111
            || BinaryPrimitives.ReadUInt32LittleEndian(n2413.AsSpan(0, 4)) != 0xFF
            || BinaryPrimitives.ReadUInt16LittleEndian(n2413.AsSpan(4, 2)) != 2
            || BinaryPrimitives.ReadInt32LittleEndian(n2413.AsSpan(6, 4)) != 750)
            throw new Exception($"N2413 mismatch len={n2413.Length}");

        return Task.CompletedTask;
    }

    private static Task VerifyCatalogParserAsync()
    {
        const string dungeonCos = """
            [weekly dungeon index]
            1 400002169
            2 400002170
            [/weekly dungeon index]
            [max clear dungeon count] 16
            [card buff data set]
             [index] 1
             [card type] 0
             [appendage] 10210 10211
             [probability] 25000
            [/card buff data set]
            [counter growth point weekly limit] 120
            [clear stage bonus point] 1000
            [counter attack success rate bonus point] 10
            [time bonus point] 10
            [dungeon time out] 600
            [counter growth acquire reward point]
             1 0 0
             9 17200 40
            [/counter growth acquire reward point]
            """;
        const string bookCos = """
            [max card size] 32
            [mission info]
             [id] 0
             [type] `Move Regional`
             [condition]
             `==` 181
             [/condition]
             [goal] 1
             [reward] 490031417 5
             [mission reset type] `Daily`
             [exp reward] 500
            [/mission info]
            [max step level] 10
            [exp reward step level up table]
            1 1500
            [/exp reward step level up table]
            [exp reward info]
             [step] 1
             [goal] 500
             [reward] 490032692 1
            [/exp reward info]
            """;

        var cat = Client110NightmareCloisterCatalog.Parse(dungeonCos, bookCos);
        if (cat.WeeklyDungeonIds.Length != 2 || cat.BuffCards.Count != 1 || cat.BuffCards[1].AppendageIds.Length != 2
            || cat.RankRewards.Length != 2 || cat.BookMissions.Length != 1 || cat.BookExpRewards.Length != 1)
            throw new Exception("Catalog parser did not extract expected NightmareCloister tables");
        return Task.CompletedTask;
    }

    private static Task VerifyRulesFullLoopAsync()
    {
        var coinTpl = new LocalItemTemplate(490031417, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 9999, 0, 1, ushort.MaxValue, ValidHash);
        var buffCards = ImmutableDictionary.CreateBuilder<sbyte, Client110NightmareBuffCardConfig>();
        for (sbyte id = 1; id <= 12; id++)
        {
            buffCards[id] = new(id, 0, id == 18 ? [] : [10210 + id], 25000);
        }
        buffCards[18] = new(18, 2, [], 35714); // 特殊无 appendage 卡应被抽卡池排除

        var cat = new Client110NightmareCloisterCatalogData(
            WeeklyDungeonIds: [400002169u, 400002170u],
            MaxClearFloorCount: 16,
            WeeklyGrowthPointLimit: 120,
            ClearStageBonusPoint: 1000,
            CounterRateBonusPoint: 10,
            TimeBonusPoint: 10,
            DungeonTimeoutSeconds: 600,
            BuffCards: buffCards.ToImmutable(),
            GrowthRequiredPoints: [10, 15, 25],
            RankRewards: [new(1, 0, 0), new(9, 17200, 40)],
            MaxCardCount: 32,
            MaxStepLevel: 10,
            StepLevelUpExp: [1500, 1500],
            BookMissions:
            [
                new(0, "Move Regional", 1, "Daily", false, new(490031417, 5), 500, 181, 0),
                new(7, "Dungeon Clear By Rank", 1, "Accumulate", true, new(490031417, 5), 70, 7, 0)
            ],
            BookExpRewards: [new(1, 500, new(490031417, 10))],
            RewardTemplates: ImmutableDictionary<uint, LocalItemTemplate>.Empty.Add(490031417, coinTpl));

        var offers = cat.DrawOfferBuffCards(new Random(42));
        if (offers.Length != 9 || offers.Any(c => c <= 0 || c == 18) || offers.Distinct().Count() != 9)
            throw new Exception($"DrawOfferBuffCards should draw 9 unique non-18 cards: [{string.Join(',', offers)}]");

        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.FromHours(8));
        var owner = Guid.NewGuid();
        var ch = new LocalCharacter(1, 0, "Hero", 0, 110, 0, 1,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 181, 0, 400, 250, 0, 0, ValidHash);
        var acc = new LocalAccountSnapshot("acc", owner, 1, LocalEntryPhase.TownReady, [ch], ch);
        var assets = new LocalAssetsSnapshot(owner, 1, 1, 1, []);

        var (p1, _) = Client110NightmareCloisterRules.Plan(
            new(1, Client110NightmareOperation.EnterTown181), acc, assets, Client110NightmareCloisterState.Empty, cat, null, now);
        if (p1 is null || !p1.Next.GetMission(0).IsCompleted)
            throw new Exception("EnterTown181 should complete mission 0");

        // Claim mission 0 (+500 exp triggers step 1 milestone 500 automatically)
        var (p2, _) = Client110NightmareCloisterRules.Plan(
            new(2, Client110NightmareOperation.ClaimBookMission, MissionId: 0), acc, assets, p1.Next, cat, null, now);
        if (p2 is null || !p2.AssetsChanged || !p2.Next.ClaimedExpRewardKeys.Contains("1:500"))
            throw new Exception("ClaimBookMission should auto-grant step 1 goal 500 milestone");

        // Finish 15F (EffectiveMaxClearFloor = 16 - 1 = 15) -> gets time bonus -> Rank 9 + 40 growth points + BreakCount preserved
        var (p3, _) = Client110NightmareCloisterRules.Plan(
            new(3, Client110NightmareOperation.FinishResult, CounterRatePermille: 800, CounterSuccessCount: 24, CounterTotalCount: 30, ClearFloor: 15, ElapsedSeconds: 180),
            acc, p2.Assets!, p2.Next, cat, null, now);
        if (p3 is null || p3.ResultSummary is not { Rank: 9, ClearFloor: 15, BreakCount: 24, GainedGrowthPoint: 40, IsNewRecord: true } || !p3.Next.GetMission(7).IsCompleted)
            throw new Exception("FinishResult 15F should trigger time bonus, grant Rank 9 + 40 growth points + preserve BreakCount + complete mission 7");

        // 0F early retreat must not overwrite best record or grant points
        var (pZero, _) = Client110NightmareCloisterRules.Plan(
            new(4, Client110NightmareOperation.FinishResult, CounterRatePermille: 0, CounterSuccessCount: 0, CounterTotalCount: 0, ClearFloor: 0, ElapsedSeconds: 20),
            acc, p2.Assets!, p3.Next, cat, null, now);
        if (pZero is null || pZero.ResultSummary is not { ClearFloor: 0, GainedGrowthPoint: 0, IsNewRecord: false } || pZero.Next.BestFloor != 15)
            throw new Exception("0F retreat should settle cleanly without overwriting existing best record");

        // Growth points over-spend rejected, valid save accepted, reset refunds all
        var (pOver, _) = Client110NightmareCloisterRules.Plan(
            new(5, Client110NightmareOperation.UpdateGrowthPoints, GrowthAction: 1, GrowthSlots: [50, 0, 0, 0, 0, 0, 0]),
            acc, p2.Assets!, pZero.Next, cat, null, now);
        if (pOver is not null)
            throw new Exception("Over-spend growth points must be rejected");

        var (pSave, _) = Client110NightmareCloisterRules.Plan(
            new(6, Client110NightmareOperation.UpdateGrowthPoints, GrowthAction: 1, GrowthSlots: [15, 10, 0, 0, 0, 0, 0]),
            acc, p2.Assets!, pZero.Next, cat, null, now);
        if (pSave is null || pSave.Next.RemainingGrowthPoints != 15)
            throw new Exception("Save growth points failed");

        var (pReset, _) = Client110NightmareCloisterRules.Plan(
            new(7, Client110NightmareOperation.UpdateGrowthPoints, GrowthAction: 2),
            acc, p2.Assets!, pSave.Next, cat, null, now);
        if (pReset is null || pReset.Next.RemainingGrowthPoints != 40)
            throw new Exception("Reset growth points failed");

        // Weekly rotation next Thursday
        var nextWeek = Client110NightmareCloisterRules.ApplyPeriodicResets(pReset.Next, cat, now.AddDays(7));
        if (nextWeek.WeekRotationIndex == pReset.Next.WeekRotationIndex || nextWeek.WeeklyGrowthEarned != 0 || nextWeek.TotalGrowthPoints != 40)
            throw new Exception("Weekly rotation reset mismatch");

        return Task.CompletedTask;
    }
}
