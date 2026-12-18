using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class FixedExpirationAndRuneGmTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Rune random box C27 ensures unprepared gift box definition on demand", RuneBoxOnDemandEnsure);
        yield return ("GM ParseGm routes rune stones and talismans away from ordinary inventory templates", ParseGmRejectsRuneAndTalisman);
        yield return ("Legacy rune import migrates bag runes and talismans into list46 respecting capacity and locks", LegacyRuneImportRulesContract);
        yield return ("Fixed expiration policy strips fixed dates and monthly delete while keeping relative daily weekly lifetimes and legacy view cleanup", FixedExpirationPolicyContract);
        yield return ("Client110 fixed expiration catalog caches across warm restarts and extends wire expiry to 2037-12-31 for ordinary, special and ground drops", Client110FixedExpirationCatalogAndWireExtensionContract);
        yield return ("Legacy fixed expiration business guards respect unified policy across collect box and equipment equip", LegacyFixedExpiryBusinessGuardsContract);
    }

    public static IEnumerable<(string, Func<Task>)> FullCases()
    {
        yield return ("Actual PVF 10321125 rune box opens on demand and fixed-expiration policy removes past and monthly expirations", ActualRuneBox10321125AndFixedExpiry);
        yield return ("Actual PVF GM rune and talisman direct grants and legacy bag import commit atomically in MySQL", ActualGmRuneAndLegacyImportMySql);
        yield return ("Actual patched fixed-expiration-free PVF loads all core server catalogs without error", ActualPatchedPvfFullCatalogSmoke);
    }

    private sealed class OnDemandRuneCatalog(LocalGiftBoxDefinition box) : ILocalCommerceCatalog, ILocalLotteryCatalog
    {
        public int EnsureCalls;
        private bool _prepared;
        public LocalGiftBoxDefinition? FindGiftBox(uint id) => _prepared && id == box.Template.TemplateId ? box : null;
        public LocalGiftBoxDefinition? EnsureGiftBox(uint id)
        {
            if (id != box.Template.TemplateId) return null;
            EnsureCalls++;
            _prepared = true;
            return box;
        }
        public LocalLotteryDefinition? FindLottery(uint id) => null;
        public LocalNpcOffer ResolveNpc(LocalCharacter c, uint npc, uint shop, uint id) => throw new InvalidDataException();
        public LocalCashOffer ResolveCash(LocalCharacter c, uint commodity) => throw new InvalidDataException();
        public uint SalePrice(uint id) => 0;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint id, Random? random = null) => throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c, uint npc) => throw new InvalidDataException();
    }

    private sealed class StubInner : ICommandExecutor
    {
        public List<SessionCommand> Calls { get; } = [];
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            Calls.Add(command);
            return ValueTask.FromResult(new CommandEffect("NormalizedRune"));
        }
    }

    private sealed class StubReadOnlyAssetsStore(LocalAssetsSnapshot snapshot) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token) => Task.FromResult(snapshot);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => throw new NotSupportedException();
    }

    private static LocalGiftSpecialProduct SyntheticRuneStone(uint id = 10600191)
    {
        string hash = new('A', 64);
        string text = """
            [name]
            `测试符文`
            [explain]
            `测试`
            [grade]
            1
            [rarity]
            3
            [usable job]
            `[swordman]`
            [/usable job]
            [attach type]
            `[trade]`
            [minimum level]
            100
            [stackable type]
            `[rune]` 0
            [usable first growtype]
            1
            [/usable first growtype]
            [rune skillIndex]
            109
            [rune option]
            `terracotta` 3
            [equipment parameter]
            [skill data up]
            `[swordman]` 109 `[all]` `[skill attack data]` 0 `%` 5
            [/skill data up]
            [/equipment parameter]
            """;
        return LocalRuneStoneResources.ParseProduct(id, text, hash);
    }

    private static LocalGiftSpecialProduct SyntheticTalisman(uint id = 100400002)
    {
        string hash = new('B', 64);
        string text = """
            [name]
            `测试护石`
            [grade]
            1
            [rarity]
            3
            [usable job]
            `[swordman]`
            [/usable job]
            [attach type]
            `[trade]`
            [minimum level]
            100
            [equipment type]
            `[talisman]` 16
            [useable growtype]
            1
            [/useable growtype]
            [rune skillIndex]
            109
            [talisman group]
            `exile`
            [skill data up]
            `[swordman]` 109 `[all]` `[skill attack data]` 0 `%` 10
            [/skill data up]
            """;
        return LocalRuneGiftCatalog.ParseProduct(id, text, hash);
    }

    private static async Task RuneBoxOnDemandEnsure()
    {
        var stone = SyntheticRuneStone();
        var sourceTemplate = new LocalItemTemplate(10321125, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, new('C', 64))
        { PvfGiftItem = true, WeaponQualification = LocalWeaponQualification.None };
        var runeDef = new LocalRuneRandomBoxDefinition(sourceTemplate, 0, 9, 10000, [new(3, 10000)],
            [new(stone.Template.TemplateId, 0, 1, 3, 0, 109, stone)]);
        var box = new LocalGiftBoxDefinition(sourceTemplate, 0, []) { RandomUse = true, RuneRandom = runeDef };

        var owner = Guid.NewGuid();
        var template = new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character = new LocalCharacter(1, 0, "OnDemandRune", 0, 100, 0, 1, template.Stats, 38, 0, 450, 234, 5, 0, template.SourceHash)
        { Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Progression = LocalProgressionState.Empty with { Hp = 100, Mp = 80 } } };
        var account = new LocalAccountSnapshot("local", owner, 1, LocalEntryPhase.TownReady, [character], character);
        var grant = LocalGiftBoxRules.Grant(sourceTemplate, 1, new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.FromHours(8)));
        var source = new LocalItemAsset(Guid.NewGuid(), sourceTemplate, 1, 0, 65, grant.Attributes, grant.Raw119, []);
        var assets = new LocalAssetsSnapshot(owner, 1, 1, character.Revision, []) { Items = [source] };

        var catalog = new OnDemandRuneCatalog(box);
        var inner = new StubInner();
        var executor = new LocalRuneGiftExecutor(new StubReadOnlyAssetsStore(assets), catalog, inner);
        var modules = ImmutableDictionary<Type, IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot), account)
            .Add(typeof(LocalAssetsSnapshot), assets);
        var ctx = new CommandContext(owner, new(true, 0, null, modules));

        Check.True(catalog.FindGiftBox(10321125) is null);
        _ = await executor.ExecuteAsync(new LocalLotteryOpenCommand(77, 65), ctx, default);
        Check.Equal(1, catalog.EnsureCalls);
        Check.Equal(new LocalCashPackageOpenCommand(77, 65) { RequestOpcode = 160, RandomRequest = true }, inner.Calls.Single());
    }

    private static Task ParseGmRejectsRuneAndTalisman()
    {
        string hash = new('D', 64);
        string runeText = """
            [name]
            `测试符文`
            [usable job]
            `[swordman]`
            [/usable job]
            [attach type]
            `[trade]`
            [minimum level]
            95
            [stackable type]
            `[rune]` 0
            """;
        string talismanText = """
            [name]
            `测试护石`
            [usable job]
            `[swordman]`
            [/usable job]
            [attach type]
            `[trade]`
            [minimum level]
            100
            [equipment type]
            `[talisman]` 16
            """;
        Check.True(LocalPvfItemTemplates.ParseGm(10600191, false, runeText, hash) is null);
        Check.True(LocalPvfItemTemplates.ParseGm(100400002, true, talismanText, hash) is null);
        return Task.CompletedTask;
    }

    private static Task LegacyRuneImportRulesContract()
    {
        var now = new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.FromHours(8));
        var stone = SyntheticRuneStone(10600191);
        var talisman = SyntheticTalisman(100400002);
        LocalGiftSpecialProduct? Resolve(uint id) => id == stone.Template.TemplateId ? stone : id == talisman.Template.TemplateId ? talisman : null;

        var legacyRuneTemplate = new LocalItemTemplate(10600191, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 95, 1, new('1', 64))
        { PvfGiftItem = true, WeaponQualification = LocalWeaponQualification.None };
        var potionTemplate = new LocalItemTemplate(1107, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, new('2', 64))
        { WeaponQualification = LocalWeaponQualification.None };
        var legacyTalismanTemplate = new LocalItemTemplate(100400002, LocalItemKind.Equipment, 9, 64, 14, 1, 45, 100, 1, new('3', 64))
        { WornSlotIsNative = true, WeaponQualification = LocalWeaponQualification.None };

        var owner = Guid.NewGuid();
        var template = new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character = new LocalCharacter(1, 0, "LegacyRune", 0, 100, 0, 1, template.Stats, 38, 0, 450, 234, 5, 0, template.SourceHash)
        { Gameplay = LocalGameplayProfile.Empty with { Initialized = true } };
        var account = new LocalAccountSnapshot("local", owner, 1, LocalEntryPhase.TownLoading, [character], character);

        var row1 = new LocalItemAsset(Guid.NewGuid(), legacyRuneTemplate, 3, 0, 65, new(0, 0), ImmutableArray.CreateRange(new byte[119]), []);
        var row2 = new LocalItemAsset(Guid.NewGuid(), legacyRuneTemplate, 2, 0, 66, new(0, 0), ImmutableArray.CreateRange(new byte[119]), []);
        var lockedRune = new LocalItemAsset(Guid.NewGuid(), legacyRuneTemplate, 4, 0, 67, new(0, 0, Locked: true), ImmutableArray.CreateRange(new byte[119]), []);
        var potion = new LocalItemAsset(Guid.NewGuid(), potionTemplate, 10, 0, 68, new(0, 0), ImmutableArray.CreateRange(new byte[119]), []);
        var oldTalisman = new LocalItemAsset(Guid.NewGuid(), legacyTalismanTemplate, 1, 0, 9, new(12345, 45), ImmutableArray.CreateRange(new byte[119]), []);
        var before = new LocalAssetsSnapshot(owner, 1, 1, character.Revision, []) { Items = [row1, row2, lockedRune, potion, oldTalisman] };

        // 场景 A：正常迁移（5 个符文 + 1 个护石迁入 list=46，锁定的符文与普通药水保持原位）
        var (afterChar, afterAssets) = LocalLegacyRuneImportRules.Import(account, before, Resolve, now);
        Check.Equal(5, afterChar.Gameplay.SpecialAssets.Items.Count(r => r.Template.Kind == LocalSpecialItemKind.RuneStone && r.Location == 46 && r.Slot is >= 80 and <= 319));
        Check.Equal(1, afterChar.Gameplay.SpecialAssets.Items.Count(r => r.Template.Kind == LocalSpecialItemKind.RuneTotem && r.Location == 46 && r.Slot == 0));
        Check.Equal(2, afterAssets.Items.Length);
        Check.True(afterAssets.Items.Any(r => r.InstanceId == lockedRune.InstanceId && r.Count == 4));
        Check.True(afterAssets.Items.Any(r => r.InstanceId == potion.InstanceId && r.Count == 10));

        // 幂等重跑（将 pending 实体化后再次入城）：无待迁行，零写返回原引用
        var materializedChar = afterChar with
        {
            Revision = afterChar.Revision + 1,
            Gameplay = afterChar.Gameplay.MaterializeSpecialAssets(Guid.NewGuid, () => 1u)
        };
        var materializedAccount = account with { Selected = materializedChar, Characters = [materializedChar] };
        var materializedAssets = afterAssets with { Revision = materializedChar.Revision };
        var (secondChar, secondAssets) = LocalLegacyRuneImportRules.Import(materializedAccount, materializedAssets, Resolve, now);
        Check.True(ReferenceEquals(materializedChar, secondChar) && ReferenceEquals(materializedAssets, secondAssets));

        // 场景 B：栏满保护（list=46 已有 238 个符文，仅剩 2 空格，背包 5 个堆叠符文 -> 仅迁 2 个，背包保留 3 个不丢）
        var filledStones = Enumerable.Range(80, 238).Select(slot =>
        {
            var g = LocalGiftSpecialRewards.Create(stone, 0, now, 1);
            return new LocalSpecialAsset(Guid.NewGuid(), g.Template, 46, (ushort)slot, g.Attributes, g.Core153)
            { RuneStone = new(Guid.NewGuid()) };
        }).ToImmutableArray();
        var almostFullChar = character with { Gameplay = character.Gameplay with { SpecialAssets = new(filledStones) } };
        var almostFullAccount = account with { Selected = almostFullChar, Characters = [almostFullChar] };
        var fiveRunes = new LocalItemAsset(Guid.NewGuid(), legacyRuneTemplate, 5, 0, 65, new(0, 0), ImmutableArray.CreateRange(new byte[119]), []);
        var almostFullAssets = new LocalAssetsSnapshot(owner, 1, 1, almostFullChar.Revision, []) { Items = [fiveRunes] };

        var (partialChar, partialAssets) = LocalLegacyRuneImportRules.Import(almostFullAccount, almostFullAssets, Resolve, now);
        Check.Equal(240, partialChar.Gameplay.SpecialAssets.Items.Length);
        var leftover = partialAssets.Items.Single();
        Check.Equal(fiveRunes.InstanceId, leftover.InstanceId);
        Check.Equal(3u, leftover.Count);

        // 全满 240 个时零改动
        var fullChar = partialChar with
        {
            Revision = partialChar.Revision + 1,
            Gameplay = partialChar.Gameplay.MaterializeSpecialAssets(Guid.NewGuid, () => 1u)
        };
        var fullAccount = account with { Selected = fullChar, Characters = [fullChar] };
        var fullAssets = partialAssets with { Revision = fullChar.Revision };
        var (unchangedChar, unchangedAssets) = LocalLegacyRuneImportRules.Import(fullAccount, fullAssets, Resolve, now);
        Check.True(ReferenceEquals(fullChar, unchangedChar) && ReferenceEquals(fullAssets, unchangedAssets));
        return Task.CompletedTask;
    }

    private static Task FixedExpirationPolicyContract()
    {
        bool previous = LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            string hash = new('E', 64);
            var now = new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.FromHours(8));

            // 1. 2015 年已过期固定日期与月删道具：去除固定期限，保留资源哈希，可正常发放且 Core56=0
            string expired2015 = """
                [name]
                `2015活动盒`
                [usable job]
                `[all]`
                [/usable job]
                [attach type]
                `[account]`
                [minimum level]
                1
                [stackable type]
                `[waste]` 0
                [expiration date]
                `2015-05-01 06:00:00`
                """;
            var t2015 = LocalPvfGiftItemTemplates.Parse(490000999, false, expired2015, hash);
            Check.True(t2015.ResourceExpiration is null);
            Check.Equal(hash, t2015.ResourceHash);
            var g2015 = LocalGiftBoxRules.Grant(t2015, 1, now);
            Check.True(g2015.Attributes.ExpiresAt is null);
            Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(g2015.Raw119.AsSpan(56, 4)));

            string monthlyBox = """
                [name]
                `月删符文盒`
                [usable job]
                `[all]`
                [/usable job]
                [attach type]
                `[account]`
                [minimum level]
                1
                [stackable type]
                `[waste]` 0
                [fatiguetime monthly delete]
                """;
            var tMonthly = LocalPvfGiftItemTemplates.Parse(10321125, false, monthlyBox, hash);
            Check.True(!tMonthly.FatigueTimeMonthlyDeletion && tMonthly.ResourceExpiration is null);
            var gMonthly = LocalGiftBoxRules.Grant(tMonthly, 1, now);
            Check.True(gMonthly.Attributes.ExpiresAt is null);
            Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(gMonthly.Raw119.AsSpan(56, 4)));

            // 2. 相对期限 [usable period]、每日 [daily delete item]、每周 [weekly delete item] 严格保留
            string relativeText = """
                [name]
                `7天道具`
                [usable job]
                `[all]`
                [/usable job]
                [attach type]
                `[account]`
                [minimum level]
                1
                [stackable type]
                `[waste]` 0
                [usable period]
                7
                """;
            var tRel = LocalPvfGiftItemTemplates.Parse(490001001, false, relativeText, hash);
            Check.Equal(7u * 86400u, tRel.RelativeLifetimeSeconds);
            var gRel = LocalGiftBoxRules.Grant(tRel, 1, now);
            Check.Equal(now.AddDays(7).ToUnixTimeSeconds(), gRel.Attributes.ExpiresAt!.Value);

            string dailyText = relativeText.Replace("[usable period]\n7", "[daily delete item]\n1");
            var tDaily = LocalPvfGiftItemTemplates.Parse(490001002, false, dailyText, hash);
            Check.True(tDaily.DailyDeletion);
            Check.True(LocalGiftBoxRules.Grant(tDaily, 1, now).Attributes.ExpiresAt > now.ToUnixTimeSeconds());

            string weeklyText = relativeText.Replace("[usable period]\n7", "[weekly delete item]\n4");
            var tWeekly = LocalPvfGiftItemTemplates.Parse(490001003, false, weeklyText, hash);
            Check.True(tWeekly.WeeklyDeletionDay is not null);
            Check.True(LocalGiftBoxRules.Grant(tWeekly, 1, now).Attributes.ExpiresAt > now.ToUnixTimeSeconds());

            // 3. 旧存档中带有已过期固定日期的实例：视图投影 Core56=0、原存档行不篡改、SameBoxSourceTemplate/CheckSource/PlanChange 均放行
            var oldTemplate = new LocalItemTemplate(10321125, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, new('1', 64))
            { PvfGiftItem = true, FatigueTimeMonthlyDeletion = true, WeaponQualification = LocalWeaponQualification.None };
            var newPatchedTemplate = oldTemplate with { FatigueTimeMonthlyDeletion = false, ResourceHash = new('2', 64) };
            Check.True(LocalItemRules.SameBoxSourceTemplate(oldTemplate, newPatchedTemplate));

            long oldDeadline = new DateTimeOffset(2020, 12, 1, 6, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeSeconds();
            var raw = new byte[119];
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56, 4), checked((int)oldDeadline));
            var legacyRow = new LocalItemAsset(Guid.NewGuid(), oldTemplate, 100, 0, 65, new(0, 0, ExpiresAt: oldDeadline), raw.ToImmutableArray(), []);
            Check.True(LocalItemRules.OrdinaryCore(legacyRow));
            var view = LocalAssetsModule.ItemView(legacyRow);
            Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(view.Raw119.AsSpan(56, 4)));
            // 原始存档行字节保持不变
            Check.Equal(oldDeadline, BinaryPrimitives.ReadInt32LittleEndian(legacyRow.Raw119.AsSpan(56, 4)));

            var tplChar = new LocalEntryTests.SyntheticTemplates().Get(0)!;
            var ch = new LocalCharacter(1, 0, "LegacyBox", 0, 100, 0, 1, tplChar.Stats, 38, 0, 450, 234, 5, 0, tplChar.SourceHash)
            { Gameplay = LocalGameplayProfile.Empty with { Initialized = true } };
            LocalGiftBoxRules.CheckSource(legacyRow, ch, now.ToUnixTimeSeconds(), resourceEnd: oldDeadline);
            var acc = new LocalAccountSnapshot("local", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [ch], ch);
            var snap = new LocalAssetsSnapshot(acc.OwnerGuid, 1, 1, ch.Revision, []) { Items = [legacyRow] };
            var consumed = LocalAssetMutations.PlanChange(acc, snap, [new(legacyRow.InstanceId, 1, legacyRow)], [], new(), debitTime: now);
            Check.Equal(99u, consumed.Items.Single().Count);

            // 4. 补丁后无 [expiration date] 的现金包也能正常解析与开启
            string cashPkgText = """
                [name]
                `测试礼包`
                [stackable type]
                `[usable cera package]` 0
                [attach type]
                `[account]`
                [usable job]
                `[all]`
                [minimum level]
                1
                [package data]
                490709750 1
                [/package data]
                """;
            var pkgTpl = LocalPvfCashPackageTemplates.Parse(490709749, cashPkgText, hash);
            Check.True(pkgTpl.CashPackage && pkgTpl.ResourceExpiration is null);
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = previous;
        }
        return Task.CompletedTask;
    }

    private static Task Client110FixedExpirationCatalogAndWireExtensionContract()
    {
        bool prevDisable = LocalFixedExpirationPolicy.DisableFixedExpirations;
        bool prevExtend = LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire = true;

            // 1. 合成 PVF：覆盖 [expiration date]、[title expiry date]、[fatiguetime monthly delete]、[monthly delete]，
            //    并验证 [usable period] / [daily delete item] / [weekly delete item] 不被误标；热启走缓存零解压脚本 Chunk。
            const uint eqFixedId = 499900001u;
            const uint eqTitleId = 499900002u;
            const uint eqRelativeId = 499900003u;
            const uint stkFixedId = 499900004u;
            const uint stkFatigueMonthlyId = 499900005u;
            const uint stkMonthlyId = 499900006u;
            const uint stkDailyId = 499900007u;
            const uint specialGiftAvatarId = 499900008u;

            static (string Path, byte[] Body, int Type) Entry(string path, string value)
                => (path, Encoding.ASCII.GetBytes(value), 0);

            string cacheDir = Path.Combine(Program.Work, "fixed-expiry-catalog-cache");
            if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, recursive: true);

            string source = ResourceCacheTests.Write("fixed-expiry-catalog-pvf",
                Entry("list/equipment.lst",
                    $"{eqFixedId} `equipment/e1.equ`\n" +
                    $"{eqTitleId} `equipment/e2.equ`\n" +
                    $"{eqRelativeId} `equipment/e3.equ`\n"),
                Entry("list/stackable.lst",
                    $"{stkFixedId} `stackable/s1.stk`\n" +
                    $"{stkFatigueMonthlyId} `stackable/s2.stk`\n" +
                    $"{stkMonthlyId} `stackable/s3.stk`\n" +
                    $"{stkDailyId} `stackable/s4.stk`\n"),
                Entry("equipment/e1.equ", "[name]\n`exp eq`\n[expiration date]\n`2023-06-01 06:00:00`\n"),
                Entry("equipment/e2.equ", "[name]\n`title eq`\n[title expiry date]\n`2024-01-01 06:00:00`\n"),
                Entry("equipment/e3.equ", "[name]\n`rel eq`\n[usable period]\n15\n"),
                Entry("stackable/s1.stk", "[name]\n`exp stk`\n[expiration date]\n`2024-05-01 06:00:00`\n"),
                Entry("stackable/s2.stk", "[name]\n`fm stk`\n[fatiguetime monthly delete]\n"),
                Entry("stackable/s3.stk", "[name]\n`m stk`\n[monthly delete]\n"),
                Entry("stackable/s4.stk", "[name]\n`d stk`\n[daily delete item]\n1\n"));
            string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));

            using (var cold = new PvfResourceProvider(source, null, cacheDir, sha, budgetPolicy: ResourceBudgetPolicy.Client110))
            {
                int count = LocalFixedExpirationCatalog.Prepare(cold);
                Check.Equal(5, count);
                cold.FlushPreparationCache();
            }

            Check.True(LocalFixedExpirationPolicy.IsFixedExpirationTemplate(eqFixedId));
            Check.True(LocalFixedExpirationPolicy.IsFixedExpirationTemplate(eqTitleId));
            Check.True(LocalFixedExpirationPolicy.IsFixedExpirationTemplate(stkFixedId));
            Check.True(LocalFixedExpirationPolicy.IsFixedExpirationTemplate(stkFatigueMonthlyId));
            Check.True(LocalFixedExpirationPolicy.IsFixedExpirationTemplate(stkMonthlyId));
            Check.True(!LocalFixedExpirationPolicy.IsFixedExpirationTemplate(eqRelativeId));
            Check.True(!LocalFixedExpirationPolicy.IsFixedExpirationTemplate(stkDailyId));

            // 热启动命中 fixed-expiration-templates-v1 缓存，不重新加载任何脚本 chunk (2..8)
            var warmChunks = new HashSet<int>();
            using (var warm = new PvfResourceProvider(source, null, ResourceCacheSettings.Default,
                new ResourceLoadObserver(Chunk: c => warmChunks.Add(c)), cacheDir, sha, budgetPolicy: ResourceBudgetPolicy.Client110))
            {
                int warmCount = LocalFixedExpirationCatalog.Prepare(warm);
                Check.Equal(5, warmCount);
                Check.True(warm.PreparationCacheInfo.Hits >= 1);
                for (int chunk = 2; chunk <= 8; chunk++)
                    Check.True(!warmChunks.Contains(chunk), $"Warm cache hit must not reread script chunk {chunk}");
            }

            // 2. LocalPvfSpecialTemplates.ParseGift 对带 [expiration date] 的时装自动登记固定期限模板
            string hash = new('F', 64);
            string expiredAvatarText = """
                [name]
                `限时活动时装`
                [usable job]
                `[swordman]`
                [/usable job]
                [attach type]
                `[trade]`
                [minimum level]
                1
                [equipment type]
                `[coat avatar]` 0
                [expiration date]
                `2024-02-01 06:00:00`
                """;
            var parsedAvatar = LocalPvfSpecialTemplates.ParseGift(specialGiftAvatarId, expiredAvatarText, hash, out _);
            Check.True(parsedAvatar.ResourceExpiration is null);
            Check.True(LocalFixedExpirationPolicy.IsFixedExpirationTemplate(specialGiftAvatarId));

            // 3. 存量历史过期（2024 年）的普通物品与特殊物品：
            //    模板 ResourceExpiration 为 null 但模板已标记 -> IsLegacyFixedExpiry=true、IsExpired=false，
            //    且 110CN 发包层（ExtendFixedExpirationsOnWire=true）写入 2037-12-31 23:59:59 (2145887999u)，
            //    原始存档 Raw119/Core153 字节不被篡改；100 级模式（false）保持 0 零回归。
            long now = new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeSeconds();
            long past2024 = new DateTimeOffset(2024, 2, 1, 6, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeSeconds();
            var fixedStkTemplate = new LocalItemTemplate(stkFixedId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, hash)
            { WeaponQualification = LocalWeaponQualification.None };
            var raw119 = new byte[119];
            BinaryPrimitives.WriteUInt32LittleEndian(raw119.AsSpan(56, 4), checked((uint)past2024));
            var legacyOrdinary = new LocalItemAsset(Guid.NewGuid(), fixedStkTemplate, 5, 0, 65, new(0, 0, ExpiresAt: past2024), raw119.ToImmutableArray(), []);

            Check.True(LocalFixedExpirationPolicy.IsLegacyFixedExpiry(legacyOrdinary));
            Check.True(!LocalFixedExpirationPolicy.IsExpired(legacyOrdinary, now));
            var ordinaryView110 = LocalAssetsModule.ItemView(legacyOrdinary);
            Check.Equal(LocalFixedExpirationPolicy.Client110ExtendedFixedExpirySeconds,
                BinaryPrimitives.ReadUInt32LittleEndian(ordinaryView110.Raw119.AsSpan(56, 4)));
            // 存档原字节保持不变
            Check.Equal(checked((uint)past2024), BinaryPrimitives.ReadUInt32LittleEndian(legacyOrdinary.Raw119.AsSpan(56, 4)));

            var core153 = new byte[153];
            BinaryPrimitives.WriteUInt32LittleEndian(core153.AsSpan(56, 4), checked((uint)past2024));
            var legacySpecial = new LocalSpecialAsset(Guid.NewGuid(), parsedAvatar, 1, 0, new(0, 0, ExpiresAt: past2024), core153.ToImmutableArray())
            { Avatar = new(Guid.NewGuid(), ImmutableArray<byte>.Empty, ImmutableArray<byte>.Empty, 0) };
            Check.True(LocalFixedExpirationPolicy.IsLegacyFixedExpiry(legacySpecial));
            Check.True(!LocalFixedExpirationPolicy.IsExpired(legacySpecial, now));
            var specialView110 = LocalSpecialAssetsModule.ItemView(legacySpecial);
            Check.Equal(LocalFixedExpirationPolicy.Client110ExtendedFixedExpirySeconds,
                BinaryPrimitives.ReadUInt32LittleEndian(specialView110.Core153.AsSpan(56, 4)));
            Check.Equal(0, specialView110.AvatarLifetimeSeconds);

            // 相对期限道具原样保留，不覆写为 2037
            long future7d = now + 7 * 86400;
            var relTemplate = new LocalItemTemplate(eqRelativeId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, hash)
            { RelativeLifetimeSeconds = 7u * 86400u, WeaponQualification = LocalWeaponQualification.None };
            var relRaw = new byte[119];
            BinaryPrimitives.WriteUInt32LittleEndian(relRaw.AsSpan(56, 4), checked((uint)future7d));
            var relRow = new LocalItemAsset(Guid.NewGuid(), relTemplate, 1, 0, 66, new(0, 0, ExpiresAt: future7d), relRaw.ToImmutableArray(), []);
            Check.Equal(checked((uint)future7d), BinaryPrimitives.ReadUInt32LittleEndian(LocalAssetsModule.ItemView(relRow).Raw119.AsSpan(56, 4)));

            // 4. 地面掉落 N38：堆叠固定期限物品自动填入 2037-12-31；非固定期限保持 null
            var fixedDrop = new LocalDungeonGroundDrop(1001, 0, 0, 1, 1, "m1",
                new LocalDungeonDropReward(0, fixedStkTemplate) { StackCount = 1 });
            var fixedWire = LocalDungeonDropsModule.Wire(fixedDrop);
            Check.Equal(checked((int)LocalFixedExpirationPolicy.Client110ExtendedFixedExpirySeconds), fixedWire.ExpiresAt!.Value);

            var dailyTemplate = new LocalItemTemplate(stkDailyId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, hash)
            { DailyDeletion = true, WeaponQualification = LocalWeaponQualification.None };
            var dailyDrop = new LocalDungeonGroundDrop(1002, 0, 0, 1, 1, "m2",
                new LocalDungeonDropReward(0, dailyTemplate) { StackCount = 1 });
            Check.True(LocalDungeonDropsModule.Wire(dailyDrop).ExpiresAt is null);

            // 5. 100 级模式（ExtendFixedExpirationsOnWire=false）保持 0 零回归
            LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire = false;
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(LocalAssetsModule.ItemView(legacyOrdinary).Raw119.AsSpan(56, 4)));
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(LocalSpecialAssetsModule.ItemView(legacySpecial).Core153.AsSpan(56, 4)));
            Check.True(LocalDungeonDropsModule.Wire(fixedDrop).ExpiresAt is null);
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = prevDisable;
            LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire = prevExtend;
        }
        return Task.CompletedTask;
    }

    private static Task LegacyFixedExpiryBusinessGuardsContract()
    {
        bool prevDisable = LocalFixedExpirationPolicy.DisableFixedExpirations;
        bool prevExtend = LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire;
        try
        {
            const uint beadId = 499900010u;
            const uint titleEqId = 499900011u;
            LocalFixedExpirationPolicy.MarkFixedExpirationTemplates([beadId, titleEqId]);

            var now = new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.FromHours(8));
            long past2023 = new DateTimeOffset(2023, 8, 1, 6, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeSeconds();
            string hash = new('A', 64);

            var beadTemplate = new LocalItemTemplate(beadId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, hash)
            { WeaponQualification = LocalWeaponQualification.None };
            var raw = new byte[119];
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(56, 4), checked((uint)past2023));
            var legacyBead = new LocalItemAsset(Guid.NewGuid(), beadTemplate, 1, 0, 65, new(0, 0, ExpiresAt: past2023), raw.ToImmutableArray(), []);

            var titleTemplate = new LocalItemTemplate(titleEqId, LocalItemKind.Equipment, 9, 64, 13, 1, 35, 1, ushort.MaxValue, hash)
            { WornSlotIsNative = true, WeaponQualification = LocalWeaponQualification.None };
            var legacyTitle = new LocalItemAsset(Guid.NewGuid(), titleTemplate, 1, 0, 9, new(12345, 35, ExpiresAt: past2023), raw.ToImmutableArray(), []);

            var tplChar = new LocalEntryTests.SyntheticTemplates().Get(0)!;
            var ch = new LocalCharacter(1, 0, "LegacyGuard", 0, 100, 0, 1, tplChar.Stats, 38, 0, 450, 234, 5, 0, tplChar.SourceHash)
            { Gameplay = LocalGameplayProfile.Empty with { Initialized = true } };
            var acc = new LocalAccountSnapshot("local", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [ch], ch);
            var assets = new LocalAssetsSnapshot(acc.OwnerGuid, 1, 1, ch.Revision, []) { Items = [legacyTitle] };

            // 开启策略：收集箱宝珠视为有效，历史过期固定期限称号可正常穿戴
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire = true;
            Check.True(LocalCollectBoxRules.Active(legacyBead, now));
            var equipReq = new LocalAssetMove(1, 0, 9, titleEqId, 1, 3, 13, 0, 0, uint.MaxValue, 0, 0);
            var (equipped, _) = LocalAssetsRules.PlanContainerMove(acc, assets, equipReq);
            Check.Equal((byte)3, equipped.Items.Single().Location);
            Check.Equal((ushort)13, equipped.Items.Single().Slot);

            // 关闭策略：同样历史过期物品严格判为过期并拒绝穿戴
            LocalFixedExpirationPolicy.DisableFixedExpirations = false;
            LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire = false;
            Check.True(!LocalCollectBoxRules.Active(legacyBead, now));
            Check.Throws<InvalidDataException>(() =>
                LocalAssetsRules.PlanContainerMove(acc, assets, equipReq));
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = prevDisable;
            LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire = prevExtend;
        }
        return Task.CompletedTask;
    }

    private static async Task ActualRuneBox10321125AndFixedExpiry()
    {
        bool previous = LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            // 1. 先在旧规则（DisableFixedExpirations=false）下真实写入带有 2026-12-01 月删期限的 10321125 存档行
            LocalFixedExpirationPolicy.DisableFixedExpirations = false;
            using var config = EffectiveConfiguration.Load(Program.Root);
            using var provider = new PvfResourceProvider(config.PvfPath, config.ClientProfilePath);
            var legacyItems = new LocalPvfItemTemplates(provider);
            legacyItems.PrepareGm(10321125);
            var legacyTemplate = legacyItems.GetGm(10321125)!;
            Check.True(legacyTemplate.FatigueTimeMonthlyDeletion);
            var legacyGrant = LocalGiftBoxRules.Grant(legacyTemplate, 2, new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.FromHours(8)));
            Check.True(legacyGrant.Attributes.ExpiresAt is > 0);

            await using var f = await LocalGmGameTests.NewMySql();
            var ch = f.Account.Selected! with { Level = 100, Gameplay = f.Account.Selected.Gameplay with { Progression = f.Account.Selected.Gameplay.Progression with { GrowType = 1 } } };
            var pendingLegacyBox = new LocalItemAsset(Guid.Empty, legacyTemplate, 2, 0, 65, legacyGrant.Attributes, legacyGrant.Raw119, []);
            await f.Save(ch, f.Assets with { Items = [pendingLegacyBox] });
            var savedLegacyBox = f.Assets.Items.Single();

            // 2. 切换至新规则（DisableFixedExpirations=true），故意不预先 PrepareGiftBoxes([10321125])
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            var items = new LocalPvfItemTemplates(provider);
            var commerce = new LocalCommerceCatalog(provider);
            Check.True(commerce.FindGiftBox(10321125) is null);
            items.PrepareGm(10321125);
            var boxTemplate = items.GetGm(10321125)!;
            Check.True(!boxTemplate.FatigueTimeMonthlyDeletion && boxTemplate.ResourceExpiration is null);

            // 视图层 Core56 清零，而原存档字节不篡改
            Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(LocalAssetsModule.ItemView(savedLegacyBox).Raw119.AsSpan(56, 4)));
            Check.Equal(legacyGrant.Attributes.ExpiresAt!.Value, BinaryPrimitives.ReadInt32LittleEndian(savedLegacyBox.Raw119.AsSpan(56, 4)));

            // 3. 在 2027-01-01（晚于旧到期日 2026-12-01）按需预热并成功开盒
            var futureNow = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.FromHours(8));
            var commerceExec = new LocalCommerceExecutor(f.AssetsStore, commerce, items, new FoundationExecutor(), clock: () => futureNow);
            var runeExec = new LocalRuneGiftExecutor(f.AssetsStore, commerce, commerceExec);

            var effect = await runeExec.ExecuteAsync(new LocalLotteryOpenCommand(101, 65), f.Context, default);
            var outcome = (LocalCommerceOutcome)f.Apply(effect).Outcome!;
            Check.Equal(LocalCommerceStatus.PackageOpened, outcome.Result);
            Check.True(commerce.FindGiftBox(10321125)?.RuneRandom is not null);
            Check.Equal(1u, f.Assets.Items.Single(r => r.Template.TemplateId == 10321125).Count);
            var awardedRune = f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
            Check.Equal((byte)46, awardedRune.Location);
            Check.Equal(LocalSpecialItemKind.RuneStone, awardedRune.Template.Kind);
            Check.True(awardedRune.Slot is >= 80 and <= 319);
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = previous;
        }
    }

    private static async Task ActualGmRuneAndLegacyImportMySql()
    {
        using var config = EffectiveConfiguration.Load(Program.Root);
        using var provider = new PvfResourceProvider(config.PvfPath, config.ClientProfilePath);
        var items = new LocalPvfItemTemplates(provider);
        var commerce = new LocalCommerceCatalog(provider);

        const uint runeId = 10600191;
        // 从真实 PVF 找到任意一个可解析护石 ID（[talisman] 16）
        var equipIndex = provider.ReadCommerceIndex("equipment");
        uint talismanId = 0;
        foreach (var pair in equipIndex.Entries.Where(p => p.Value.Contains("talisman", StringComparison.OrdinalIgnoreCase)).OrderBy(p => p.Key))
        {
            uint candidate = checked((uint)pair.Key);
            if (commerce.TryPrepareGmRuneOrTalisman(candidate) is { Template.Kind: LocalSpecialItemKind.RuneTotem })
            {
                talismanId = candidate;
                break;
            }
        }
        Check.True(talismanId != 0, "Expected at least one valid talisman in actual PVF");
        items.PrepareGm(runeId);
        items.PrepareGm(talismanId);
        Check.True(items.GetGm(runeId) is null && items.GetGm(talismanId) is null);
        commerce.PrepareGmSpecialItem(runeId);
        commerce.PrepareGmSpecialItem(talismanId);
        var runeProduct = commerce.FindGmSpecialItem(runeId)!;
        var talismanProduct = commerce.FindGmSpecialItem(talismanId)!;
        Check.Equal(LocalSpecialItemKind.RuneStone, runeProduct.Template.Kind);
        Check.Equal(LocalSpecialItemKind.RuneTotem, talismanProduct.Template.Kind);

        await using var f = await LocalGmGameTests.NewMySql();
        var gmExec = new LocalGmExecutor(f.AssetsStore, new LocalGameplayRulesTests.QuestCatalog(), items.GetGm, new(["local"]), new FoundationExecutor(),
            specialItems: commerce.FindGmSpecialItem);

        // 1. 游戏内 //item 发放 3 个符文 + 1 个护石 -> 全进 list=46
        var r1 = (LocalGmOutcome)f.Apply(await gmExec.ExecuteAsync(new LocalGmCommand($"//item {runeId} 3", Guid.NewGuid().ToString("N")), f.Context, default)).Outcome!;
        Check.Equal(LocalGmStatus.Granted, r1.Result);
        Check.True(r1.RefreshSpecialAssets);
        Check.Equal(3, r1.SpecialGrants.Length);
        var r2 = (LocalGmOutcome)f.Apply(await gmExec.ExecuteAsync(new LocalGmCommand($"//item {talismanId} 1", Guid.NewGuid().ToString("N")), f.Context, default)).Outcome!;
        Check.Equal(LocalGmStatus.Granted, r2.Result);
        Check.True(f.Assets.Items.IsEmpty);
        Check.Equal(3, f.Account.Selected!.Gameplay.SpecialAssets.Items.Count(x => x.Template.TemplateId == runeId && x.Location == 46 && x.Slot is >= 80 and <= 319));
        Check.Equal(1, f.Account.Selected!.Gameplay.SpecialAssets.Items.Count(x => x.Template.TemplateId == talismanId && x.Location == 46 && x.Slot <= 79));

        // 2. 在线 GM Mail/Web 通道发符文 -> 直达 list=46 且 MailId == 0，重放幂等
        var webIntent = new LocalGmMailGrantCommand("local", f.Account.Selected!.Id, runeId, 2, Guid.NewGuid(), "GM web rune direct");
        var r3 = (LocalGmOutcome)f.Apply(await gmExec.ExecuteAsync(webIntent, f.Context, default)).Outcome!;
        Check.Equal(LocalGmStatus.Granted, r3.Result);
        Check.Equal(5, f.Account.Selected!.Gameplay.SpecialAssets.Items.Count(x => x.Template.TemplateId == runeId));
        var webReceipt = JsonSerializer.Deserialize<LocalGmMailAuditResult>(f.Assets.Receipts[$"gm-mail:{webIntent.OperationId:N}"].Result)!;
        Check.Equal(0L, webReceipt.MailId);
        var r3Replay = (LocalGmOutcome)f.Apply(await gmExec.ExecuteAsync(webIntent, f.Context, default)).Outcome!;
        Check.Equal(LocalGmStatus.Replay, r3Replay.Result);
        Check.Equal(5, f.Account.Selected!.Gameplay.SpecialAssets.Items.Count(x => x.Template.TemplateId == runeId));

        // 3. 历史误发在普通消耗品栏的堆叠符文（4 个）-> 入城自动迁入 list=46 并原子落库
        var legacyRuneTpl = new LocalItemTemplate(runeId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 95, runeProduct.Template.UsableJobs, runeProduct.Template.ResourceHash)
        { PvfGiftItem = true, WeaponQualification = LocalWeaponQualification.None };
        var legacyRow = new LocalItemAsset(Guid.Empty, legacyRuneTpl, 4, 0, 65, new(0, 0), ImmutableArray.CreateRange(new byte[119]), []);
        await f.Save(f.Account.Selected!, f.Assets with { Items = [legacyRow] });
        var arrival = new LocalInitialTownArrival(f.Account.OwnerGuid, f.Account.Epoch, f.Account.Selected!.Id, LocalTownRules.Point(f.Account.Selected!));
        var loadingModules = ImmutableDictionary<Type, IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot), f.Account)
            .Add(typeof(LocalAssetsSnapshot), f.Assets)
            .Add(typeof(LocalInitialTownArrival), arrival);
        var loadingCtx = new CommandContext(f.Account.OwnerGuid, new(true, 0, null, loadingModules));
        var assetsExec = new LocalAssetsExecutor(f.AssetsStore, new FoundationExecutor(), items, legacyRuneResolver: commerce.TryPrepareGmRuneOrTalisman);
        var importEffect = await assetsExec.ExecuteAsync(new LocalLegacyRuneImportCommand(), loadingCtx, default);
        var importOutcome = (LocalAssetsOutcome)f.Apply(importEffect).Outcome!;
        Check.Equal(LocalAssetsStatus.Projected, importOutcome.Result);
        Check.True(f.Assets.Items.IsEmpty);
        Check.Equal(9, f.Account.Selected!.Gameplay.SpecialAssets.Items.Count(x => x.Template.TemplateId == runeId && x.Location == 46 && x.Slot is >= 80 and <= 319));
        var coldAccount = await LocalGmGameTests.ColdAccount(f);
        Check.Equal(9, coldAccount.Selected!.Gameplay.SpecialAssets.Items.Count(x => x.Template.TemplateId == runeId));

        // 4. 离线 MySQL 直发符文（ILocalGmOfflineGrantStore.GrantSpecialMailAsync）
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid, default);
        var offlineStore = (ILocalGmOfflineGrantStore)(object)new MySqlStateStore(f.Lease!);
        var offlineIntent = new LocalGmMailGrantCommand("local", f.Account.Selected!.Id, runeId, 2, Guid.NewGuid(), "Offline GM rune direct");
        var off1 = await offlineStore.GrantSpecialMailAsync(offlineIntent, runeProduct, default);
        Check.Equal(LocalGmOfflineGrantStatus.Granted, off1.Status);
        Check.True(off1.ReadBack);
        Check.Equal(11, off1.Account!.Selected!.Gameplay.SpecialAssets.Items.Count(x => x.Template.TemplateId == runeId));
        var offReplay = await offlineStore.GrantSpecialMailAsync(offlineIntent, runeProduct, default);
        Check.Equal(LocalGmOfflineGrantStatus.Replay, offReplay.Status);
        Check.Equal(11, offReplay.Account!.Selected!.Gameplay.SpecialAssets.Items.Count(x => x.Template.TemplateId == runeId));
    }

    private static Task ActualPatchedPvfFullCatalogSmoke()
    {
        string? patchedPath = Environment.GetEnvironmentVariable("SERVE100_PATCHED_PVF");
        if (string.IsNullOrWhiteSpace(patchedPath) || !File.Exists(patchedPath))
            return Task.CompletedTask;

        bool previous = LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            using var config = EffectiveConfiguration.Load(Program.Root);
            using var provider = new PvfResourceProvider(patchedPath, config.ClientProfilePath);

            var items = new LocalPvfItemTemplates(provider);
            var commerce = new LocalCommerceCatalog(provider);
            var craft = new LocalEquipmentCraftCatalog(provider, commerce);
            var towns = new LocalTownRoutes(provider);
            var skills = new LocalSkillCatalog(provider);
            var progression = new LocalProgressionCatalog(provider);
            var quests = new LocalQuestCatalog(provider, 1);

            commerce.Prepare();
            items.Prepare(commerce.NpcPurchaseTemplates.Select(t => t.TemplateId).Concat(commerce.GiftTemplateIds));
            Check.True(commerce.SeriaExchange is not null, "Seria exchange must load on patched PVF");
            commerce.PrepareQualityBoxes(items.PreparedTemplateIds, items);

            var cargoGift = new LocalPvfCargoStageGiftCatalog(provider);
            cargoGift.Prepare();
            Check.True(cargoGift.Source is not null && cargoGift.Source.ResourceExpiration is null);

            var bg = new LocalBackgroundResources(provider);
            Check.Equal(1, bg.Prepare([490708649]));
            Check.True(bg.GetSource(490708649)!.Template.ResourceExpiration is null);

            var mileage = new LocalMileageResources(provider);
            Check.Equal(2, mileage.Prepare([490707939, 490709750]));

            var wisdomMaterials = LocalWisdomMaterialCatalog.Prepare(provider);
            Check.Equal(3, wisdomMaterials.Length);

            var fate = new LocalFateCatalog(provider);
            fate.Prepare();
            var fateExchange = new LocalFateExchangeCatalog(provider, fate.Definition);
            Check.Equal(1, fateExchange.Prepare());
            Check.True(fateExchange.Definition is not null);
            var fateBoxes = new LocalFateRewardBoxCatalog(provider, fateExchange.Definition);
            Check.Equal(1, fateBoxes.Prepare());
            Check.True(fateBoxes.Definition is not null);

            // 验证 10321125 在补丁 PVF 中无月删且按需预热成功
            var runeBox = commerce.EnsureGiftBox(10321125);
            Check.True(runeBox?.RuneRandom is not null && !runeBox.Template.FatigueTimeMonthlyDeletion && runeBox.Template.ResourceExpiration is null);

            // 验证品质箱事件源均已无固定期限并成功加载
            foreach (uint qid in new uint[] { 490013009, 490013699, 490709514 })
            {
                var qsrc = commerce.QualityBoxes.Source(qid);
                Check.True(qsrc is not null && qsrc.ResourceExpiration is null, $"Quality box {qid} must load cleanly on patched PVF");
            }

            // 验证部分 2015 年原已过期道具可正常 PrepareGm 且无期限
            items.PrepareGm(10321125);
            Check.True(items.GetGm(10321125)?.ResourceExpiration is null);
            Check.True(skills is not null && progression is not null && quests is not null && craft is not null);
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = previous;
        }
        return Task.CompletedTask;
    }
}
