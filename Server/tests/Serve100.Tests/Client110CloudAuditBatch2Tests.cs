using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// 2026-12-01 云服审计批量修复 Batch 2（A2 / A4 / A5）专项回归测试：
/// - A2: C705 背包整理锁定在城镇特殊场景 (ValidateGameplayPlan) 与普通频道 (ConservesMoveQuantities) 双路径通过，
///       支持普通背包(0)/个人仓库(2)/账号金库(12)/扩展个人仓库(0x31)并校验容量边界与 C20 整理跳过，拒绝其他冻结字段篡改；
/// - A4: C507 疲劳药 110CN PVF 哈希更新兼容（含带日限/冷却）、历史无期限与整理锁兼容、安全红线（真实过期/锁定/跨模板拒绝）
///       以及拒绝日志输出 TemplateId + DiagnosticCode + SubReason 与登录自动退休检测；
/// - A5.1: C19 登录自动脱武器 (0:9(0) count=1 -> 3:12(wornTid)) 在 0:9 被占用时安全回退至装备栏首个空槽；
/// - A5.2: C22 出售锁定/过期物品严格安全拦截并输出诊断明细；
/// - A5.3: C2134 仙界装备升神在背包与账号金库缺材时自动扣除个人仓库(2)/扩展个人仓库(0x31)材料并生成对应 N13 刷新。
/// </summary>
public static class Client110CloudAuditBatch2Tests
{
    private static readonly string HashA = new('A', 64);
    private static readonly string HashB = new('B', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("A2: C705 bag sort lock passes ValidateGameplayPlan & ConservesMoveQuantities and supports cargo containers 0/2/12/0x31",
            BagSortLockTownSceneAndCargoContainersAsync);
        yield return ("A4: C507 fatigue item hash/legacy/sort-lock compatibility, strict expiry/lock safety and diagnostic logging",
            FatigueItemCompatibilityAndDiagnosticsAsync);
        yield return ("A5.1: C19 login auto-unequip 0:9->3:12 safely relocates to first empty bag slot without overwriting occupant",
            LoginAutoUnequipOccupiedSlotFallback);
        yield return ("A5.2: C22 shop sell strictly blocks locked/expired items and records diagnostic item details",
            NpcSellRejectedDiagnosticsAndExpiredSafetyAsync);
        yield return ("A5.3: C2134 Seon upgrade debits personal/extended cargo materials and produces N13 cargo refresh",
            SeonUpgradeDebitsPersonalAndExtendedCargo);
    }

    // ======================== 共享构造辅助 ========================

    private static LocalAccountSnapshot BuildTownAccount(
        Guid owner,
        LocalEntryPhase phase = LocalEntryPhase.TownReady,
        ushort town = 38,
        ushort area = 1,
        ushort fatigue = 20,
        long fatigueDay = 20261201,
        params LocalItemAsset[] worn)
    {
        var wornWeapon = worn.SingleOrDefault(r => r.Template.Kind == LocalItemKind.Weapon);
        var character = new LocalCharacter(
            Id: 61, StorageSlot: 0, Name: "AuditBatch2", Job: 0, Level: 110, Created: 1,
            Revision: 10, Stats: new LocalCharacterStats(ImmutableDictionary<string, long>.Empty),
            Town: town, Area: area, X: 561, Y: 234, Direction: 5, State: 0, StoredResourceHash: HashA)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { Hp = 1000, Fatigue = fatigue, FatigueDay = fatigueDay }
            },
            Weapon = wornWeapon is null ? null : LocalItemRules.ToWeapon(wornWeapon).Weapon,
            Worn = worn.ToImmutableArray()
        };
        return new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, owner, 1, phase, [character], character);
    }

    private static LocalAssetsSnapshot BuildAssets(
        LocalAccountSnapshot account,
        long gold = 1_000_000,
        ushort personalCargo = 40,
        ushort accountCargo = 24,
        params LocalItemAsset[] items)
        => LocalItemRules.WithItems(
            new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, account.Selected!.Id, account.Selected.Revision, [])
            {
                Gold = gold,
                PersonalCargoCapacity = personalCargo,
                AccountCargoCapacity = accountCargo
            },
            items);

    private static LocalItemTemplate StackTemplate(
        uint id,
        ushort firstSlot = 65,
        ushort lastSlot = 120,
        string? hash = null,
        uint stackLimit = 99,
        bool dailyDeletion = false,
        bool pvfGift = false,
        LocalItemTradePolicy? tradePolicy = null)
        => new(id, LocalItemKind.Stackable, firstSlot, lastSlot, ushort.MaxValue, stackLimit, 0, 1, ushort.MaxValue, hash ?? HashA)
        {
            DailyDeletion = dailyDeletion,
            PvfGiftItem = pvfGift || dailyDeletion || tradePolicy is not null,
            AccountAfterFirstTrade = tradePolicy?.AccountAfterTrade == true,
            TradePolicy = tradePolicy
        };

    private static LocalItemAsset MakeStack(
        LocalItemTemplate template,
        byte location,
        ushort slot,
        uint count = 3,
        bool locked = false,
        long? expiresAt = null,
        byte sortLock = 0)
    {
        var raw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), template.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), count);
        if (expiresAt is { } exp)
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56), checked((int)exp));
        raw[0x60] = sortLock;
        var attrs = new LocalItemAttributes(0, 0) { Locked = locked, ExpiresAt = expiresAt };
        return new LocalItemAsset(Guid.NewGuid(), template, count, location, slot, attrs, raw.ToImmutableArray(), []);
    }

    private static LocalItemTemplate EquipTemplate(uint id, LocalItemKind kind, ushort wornSlot, byte minLevel = 105)
        => new(id, kind, 9, 64, wornSlot, 1, 50, minLevel, ushort.MaxValue, HashA)
        {
            WornSlotIsNative = kind != LocalItemKind.Weapon,
            WeaponQualification = LocalWeaponQualification.None
        };

    private static LocalItemAsset MakeEquip(
        uint id,
        byte location,
        ushort slot,
        LocalItemKind kind,
        ushort wornSlot,
        byte minLevel = 105,
        LocalEpic110OptionState? epic110 = null)
    {
        var tpl = EquipTemplate(id, kind, wornSlot, minLevel);
        var raw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), id);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), 12345u);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), 50);
        var attrs = new LocalItemAttributes(12345, 50) { Epic110Options = epic110 };
        return new LocalItemAsset(Guid.NewGuid(), tpl, 1, location, slot, attrs, raw.ToImmutableArray(), []);
    }

    // ======================== A2: C705 背包整理锁定 ========================

    private static Task BagSortLockTownSceneAndCargoContainersAsync()
    {
        var tpl = StackTemplate(10334910u);
        var bagItem = MakeStack(tpl, 0, 70, 2);
        var personalItem = MakeStack(tpl, 2, 10, 2);
        var accountItem = MakeStack(tpl, 12, 5, 2);
        var extItem = MakeStack(tpl, LocalItemRules.ExtendedPersonalCargoLocation, 3, 2);
        var wornItem = MakeEquip(100051198u, 3, 14, LocalItemKind.Equipment, 14);

        var owner = Guid.NewGuid();
        var townAccount = BuildTownAccount(owner, LocalEntryPhase.TownReady, worn: wornItem);
        var specialAccount = BuildTownAccount(owner, LocalEntryPhase.Selected, town: 78, area: 0, worn: wornItem);
        var townScene = new LocalChannelTownScene(owner, 1, specialAccount.Selected!.Id, new LocalTownPoint(126, 0, 500, 330, 5))
        {
            Kind = LocalChannelKind.SpecialLobby,
            ChannelId = 69,
            RelaxedClient110Admission = true
        };
        var before = BuildAssets(townAccount, personalCargo: 40, accountCargo: 24, items: [bagItem, personalItem, accountItem, extItem, wornItem]);

        // 1) 普通背包(0)、个人仓库(2)、账号金库(12)、扩展仓库(0x31) 均支持整理锁并同时通过 ValidateGameplayPlan 与 ConservesMoveQuantities
        foreach (var (list, slot) in new (byte, ushort)[]
        {
            (0, 70),
            (2, 10),
            (12, 5),
            (LocalItemRules.ExtendedPersonalCargoLocation, 3)
        })
        {
            var locked = LocalInventorySortRules.PlanClient110BagSortLock(before, new LocalClient110BagSortLockCommand(list, slot, true));
            var lockedRow = LocalItemRules.All(locked).Single(r => r.Location == list && r.Slot == slot);
            Check.Equal((byte)1, lockedRow.Raw119[0x60]);
            LocalAssetsRules.ValidateGameplayPlan(specialAccount, before, specialAccount.Selected!, locked, townScene: townScene);
            Check.True(LocalAssetsRules.ConservesMoveQuantities(townAccount, before, locked),
                $"List {list} sort-lock must pass ConservesMoveQuantities");

            var unlocked = LocalInventorySortRules.PlanClient110BagSortLock(locked, new LocalClient110BagSortLockCommand(list, slot, false));
            var unlockedRow = LocalItemRules.All(unlocked).Single(r => r.Location == list && r.Slot == slot);
            Check.Equal((byte)0, unlockedRow.Raw119[0x60]);
            LocalAssetsRules.ValidateGameplayPlan(specialAccount, locked, specialAccount.Selected!, unlocked, townScene: townScene);
            Check.True(LocalAssetsRules.ConservesMoveQuantities(townAccount, locked, unlocked),
                $"List {list} sort-unlock must pass ConservesMoveQuantities");
        }

        // 2) 安全红线：修改除 Raw119[0x60] 之外的字节或写入非法值 2，ValidateGameplayPlan 与 ConservesMoveQuantities 均严格拒绝
        var tamperedReinforce = LocalItemRules.WithItems(before,
            LocalItemRules.All(before).Select(r => r.InstanceId == bagItem.InstanceId
                ? r with { Raw119 = r.Raw119.SetItem(10, 12) }
                : r)) with { Revision = before.Revision + 1 };
        Check.Throws<InvalidDataException>(() =>
            LocalAssetsRules.ValidateGameplayPlan(specialAccount, before, specialAccount.Selected!, tamperedReinforce, townScene: townScene));
        Check.True(!LocalAssetsRules.ConservesMoveQuantities(townAccount, before, tamperedReinforce));

        var tamperedFlag2 = LocalItemRules.WithItems(before,
            LocalItemRules.All(before).Select(r => r.InstanceId == bagItem.InstanceId
                ? r with { Raw119 = r.Raw119.SetItem(0x60, 2) }
                : r)) with { Revision = before.Revision + 1 };
        Check.Throws<InvalidDataException>(() =>
            LocalAssetsRules.ValidateGameplayPlan(specialAccount, before, specialAccount.Selected!, tamperedFlag2, townScene: townScene));
        Check.True(!LocalAssetsRules.ConservesMoveQuantities(townAccount, before, tamperedFlag2));

        // 3) 容量边界与非法容器校验
        Check.Throws<InvalidDataException>(() =>
            LocalInventorySortRules.PlanClient110BagSortLock(before, new LocalClient110BagSortLockCommand(3, 14, true)));
        Check.Throws<InvalidDataException>(() =>
            LocalInventorySortRules.PlanClient110BagSortLock(before, new LocalClient110BagSortLockCommand(12, 24, true)));
        Check.Throws<InvalidDataException>(() =>
            LocalInventorySortRules.PlanClient110BagSortLock(before, new LocalClient110BagSortLockCommand(LocalItemRules.ExtendedPersonalCargoLocation, 8, true)));

        // 4) 账号金库(12)与扩展仓库(0x31)整理锁在 C20 置换整理时必须跳过锁定槽位
        var lockedAccountCargo = LocalInventorySortRules.PlanClient110BagSortLock(before, new LocalClient110BagSortLockCommand(12, 5, true));
        var lockedAccount = townAccount with { Selected = townAccount.Selected! with { Revision = lockedAccountCargo.Revision } };
        var cargoPositions = Enumerable.Range(0, 24).Select(i => (ushort)i).ToArray();
        (cargoPositions[5], cargoPositions[6]) = (cargoPositions[6], cargoPositions[5]);
        var afterBlockedSort = LocalInventorySortRules.PlanClient110Permutation(
            lockedAccount, lockedAccountCargo, new LocalClient110PermutationSortCommand(12, 20, [.. cargoPositions]));
        Check.Equal((ushort)5, LocalItemRules.All(afterBlockedSort).Single(r => r.InstanceId == accountItem.InstanceId).Slot);

        var unlockedAccountCargo = LocalInventorySortRules.PlanClient110BagSortLock(lockedAccountCargo, new LocalClient110BagSortLockCommand(12, 5, false));
        var unlockedAccount = townAccount with { Selected = townAccount.Selected! with { Revision = unlockedAccountCargo.Revision } };
        var afterSort = LocalInventorySortRules.PlanClient110Permutation(
            unlockedAccount, unlockedAccountCargo, new LocalClient110PermutationSortCommand(12, 20, [.. cargoPositions]));
        Check.Equal((ushort)6, LocalItemRules.All(afterSort).Single(r => r.InstanceId == accountItem.InstanceId).Slot);

        return Task.CompletedTask;
    }

    // ======================== A4: C507 疲劳药兼容与诊断 ========================

    private sealed class StubTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => town == 38 && area == 1;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => true;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => false;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
    }

    private sealed class StubFatigueCatalog(LocalFatigueItemDefinition def) : ILocalFatigueItemCatalog
    {
        public LocalFatigueItemDefinition Current { get; set; } = def;
        public LocalFatigueItemDefinition? GetFatigueItem(uint template) => template == Current.Template.TemplateId ? Current : null;
    }

    private sealed record SeedCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : SessionCommand;

    private sealed record SeedOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets];
    }

    private sealed class SeedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.Account, seed.Assets)))
                : throw new InvalidOperationException("Unexpected command: " + command.GetType().Name);
    }

    private sealed class SimpleAssetsStore : ILocalAssetsStore
    {
        public LocalAccountSnapshot Account { get; private set; } = null!;
        public LocalAssetsSnapshot Assets { get; private set; } = null!;
        public void Seed(LocalAccountSnapshot account, LocalAssetsSnapshot assets) { Account = account; Assets = assets; }
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => Task.FromResult(Assets with { Owner = expected.OwnerGuid, Epoch = expected.Epoch, CharacterId = expected.Selected!.Id, Revision = expected.Selected.Revision });
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => PrepareGameplayChangeAsync(expected, before, expected.Selected!, next, token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
        {
            var proposedAssets = next with { Revision = before.Revision + 1 };
            var proposedAccount = LocalAssetsRules.ProposedGameplayAccount(expected, before, nextCharacter, proposedAssets);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this, proposedAccount, proposedAssets));
        }
        private sealed class Write(SimpleAssetsStore store, LocalAccountSnapshot acc, LocalAssetsSnapshot assets) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => acc;
            public LocalAssetsSnapshot ProposedAssets => assets;
            public void Commit() { store.Account = acc; store.Assets = assets; }
            public void Dispose() { }
        }
    }

    private static async Task FatigueItemCompatibilityAndDiagnosticsAsync()
    {
        bool priorDisableFixed = LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            long nowMs = new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
            long nowSec = nowMs / 1000;
            var towns = new StubTowns();

            // 1) DisableFixedExpirations=false (100 级既有红线): 带冷却的疲劳药改 ResourceHash 仍必须严格拒绝
            LocalFixedExpirationPolicy.DisableFixedExpirations = false;
            var oldTpl = StackTemplate(490709073u, hash: HashA, tradePolicy: new LocalItemTradePolicy(1, true, HashA));
            var newTpl = StackTemplate(490709073u, hash: HashB, tradePolicy: new LocalItemTradePolicy(1, true, HashB));
            var defWithCooldown = new LocalFatigueItemDefinition(newTpl, 30, 110, 1000, null, ["village", "seria room"]) { DailyLimit = 3 };
            var owner = Guid.NewGuid();
            var acc = BuildTownAccount(owner);
            var oldBottle = MakeStack(oldTpl, 0, 68, 2);
            var assets = BuildAssets(acc, items: [oldBottle]);
            Check.Throws<InvalidDataException>(() =>
                LocalFatigueItemRules.Plan(acc, assets, new LocalFatigueItemCommand(1, 68, 0), defWithCooldown, towns, nowMs));

            // 2) DisableFixedExpirations=true (110CN 云服): 同模板带日限/冷却的旧疲劳药在 PVF Hash 更新后放行
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            var plannedHashCompat = LocalFatigueItemRules.Plan(acc, assets, new LocalFatigueItemCommand(2, 68, 0), defWithCooldown, towns, nowMs);
            Check.Equal((ushort)50, plannedHashCompat.Character.Gameplay.Progression.Fatigue);

            // 3) 打了 C705 整理锁 (Raw119[0x60]=1) 的疲劳药仍可饮用
            var sortLockedBottle = MakeStack(newTpl, 0, 68, 2, sortLock: 1);
            var sortLockedAssets = BuildAssets(acc, items: [sortLockedBottle]);
            var plannedSortLocked = LocalFatigueItemRules.Plan(acc, sortLockedAssets, new LocalFatigueItemCommand(3, 68, 0), defWithCooldown, towns, nowMs);
            Check.Equal((ushort)50, plannedSortLocked.Character.Gameplay.Progression.Fatigue);

            // 4) 历史无期限发放 (ExpiresAt=null, Raw119[56..60]=0) 的每日删除疲劳药兼容放行
            var dailyTpl = StackTemplate(490709073u, hash: HashB, dailyDeletion: true);
            var dailyDef = new LocalFatigueItemDefinition(dailyTpl, 30, 110, 1000, null, ["village", "seria room"]) { DailyLimit = 3 };
            var legacyNoExpiryBottle = MakeStack(dailyTpl, 0, 68, 2, expiresAt: null);
            var legacyAssets = BuildAssets(acc, items: [legacyNoExpiryBottle]);
            var plannedLegacy = LocalFatigueItemRules.Plan(acc, legacyAssets, new LocalFatigueItemCommand(4, 68, 0), dailyDef, towns, nowMs);
            Check.Equal((ushort)50, plannedLegacy.Character.Gameplay.Progression.Fatigue);

            // 5) 安全红线：真实过期 / 锁定 / 非法改 StackLimit 仍必须严格拒绝，且诊断与日志携带 TemplateId 与 SubReason
            var expiredBottle = MakeStack(dailyTpl, 0, 68, 1, expiresAt: nowSec - 60);
            var lockedBottle = MakeStack(newTpl, 0, 69, 1, locked: true);
            var crossStackTpl = newTpl with { StackLimit = 50 };
            var crossBottle = MakeStack(crossStackTpl, 0, 70, 1);

            Check.True(LocalInventoryExpiryRules.HasRetirableExpired(BuildAssets(acc, items: [expiredBottle]), DateTimeOffset.FromUnixTimeSeconds(nowSec)));
            Check.True(!LocalInventoryExpiryRules.HasRetirableExpired(BuildAssets(acc, items: [legacyNoExpiryBottle]), DateTimeOffset.FromUnixTimeSeconds(nowSec)));

            var store = new SimpleAssetsStore();
            var catalog = new StubFatigueCatalog(dailyDef);
            await using var session = new GameSession(16, new LocalFatigueItemExecutor(store, catalog, towns, new SeedExecutor(), () => nowMs));
            var sessionAcc = BuildTownAccount(session.Id);
            var sessionAssets = BuildAssets(sessionAcc, items: [expiredBottle, lockedBottle, crossBottle]);
            store.Seed(sessionAcc, sessionAssets);
            await session.SubmitAsync(new SeedCommand(sessionAcc, sessionAssets));

            var recorded = new List<(string Name, string Detail)>();
            var ctx = new RouteContext(
                session,
                (_, _) => ValueTask.CompletedTask,
                (name, detail) => { recorded.Add((name, detail ?? "")); return ValueTask.CompletedTask; })
            { Client110Bridge = true };

            var handlers = Client110FestivalItemsModule.BuildCommandHandlers(Client110FestivalCatalog.Empty, null, () => DateTimeOffset.FromUnixTimeMilliseconds(nowMs));
            byte[] MakeC507(ushort slot) => new PacketWriter(19).U16(slot).U8(0).U32(0).U32(58).U32(0).U32(0).Bytes();

            // 5a) 真实过期 -> SourceExpired
            recorded.Clear();
            var resExpired = await handlers[507].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 507, 10, false, MakeC507(68), []), ctx, CancellationToken.None);
            Check.Equal("Client110FatigueItemRejected", resExpired.Outcome);
            var logExpired = recorded.Single(r => r.Name == "Client110FatigueItemRejected").Detail;
            Check.True(logExpired.Contains("490709073", StringComparison.Ordinal), "Rejected log must include TemplateId");
            Check.True(logExpired.Contains("SourceExpired", StringComparison.Ordinal), "Rejected log must include SubReason=SourceExpired");

            // 5b) 物品锁定 -> SourceLocked
            catalog.Current = defWithCooldown;
            recorded.Clear();
            var resLocked = await handlers[507].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 507, 11, false, MakeC507(69), []), ctx, CancellationToken.None);
            Check.Equal("Client110FatigueItemRejected", resLocked.Outcome);
            var logLocked = recorded.Single(r => r.Name == "Client110FatigueItemRejected").Detail;
            Check.True(logLocked.Contains("SourceLocked", StringComparison.Ordinal), "Rejected log must include SubReason=SourceLocked");

            // 5c) 非法修改模板字段 -> SourceTemplateMismatch
            recorded.Clear();
            var resMismatch = await handlers[507].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 507, 12, false, MakeC507(70), []), ctx, CancellationToken.None);
            Check.Equal("Client110FatigueItemRejected", resMismatch.Outcome);
            var logMismatch = recorded.Single(r => r.Name == "Client110FatigueItemRejected").Detail;
            Check.True(logMismatch.Contains("SourceTemplateMismatch", StringComparison.Ordinal), "Rejected log must include SubReason=SourceTemplateMismatch");
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = priorDisableFixed;
        }
    }

    // ======================== A5.1: C19 登录自动脱武器 ========================

    private static Task LoginAutoUnequipOccupiedSlotFallback()
    {
        var wornWeapon = MakeEquip(106040782u, 3, 12, LocalItemKind.Weapon, 12);
        var bagSlot9Occupant = MakeEquip(100051198u, 0, 9, LocalItemKind.Equipment, 14);
        var account = BuildTownAccount(Guid.NewGuid(), worn: wornWeapon);
        var before = BuildAssets(account, items: [wornWeapon, bagSlot9Occupant]);

        // 1) 与 LIVE 角色 61/58/46 完全一致的请求：0:9(0) count=1 -> 3:12(106040782)，而 0:9 已被占
        var autoUnequip = new LocalAssetMove(1, 0, 9, 0, 1, 3, 12, 106040782u, 0, uint.MaxValue, 0, 0);
        var (next, result) = LocalAssetsRules.PlanContainerMove(account, before, autoUnequip);
        Check.Equal((ushort)10, result.SourceSlot);
        Check.Equal((byte)0, result.SourceList);
        Check.Equal((byte)3, result.DestinationList);
        Check.Equal((ushort)12, result.DestinationSlot);
        var allAfter = LocalItemRules.All(next);
        Check.Equal(bagSlot9Occupant.InstanceId, allAfter.Single(r => r.Location == 0 && r.Slot == 9).InstanceId);
        Check.Equal(wornWeapon.InstanceId, allAfter.Single(r => r.Location == 0 && r.Slot == 10).InstanceId);
        Check.True(allAfter.All(r => !(r.Location == 3 && r.Slot == 12)));
        Check.True(LocalAssetsRules.ConservesMoveQuantities(account, before, next),
            "Auto-unequip fallback must be deterministic under ConservesMoveQuantities");

        // 2) 安全红线：伪造不匹配的 DestinationTemplate 仍严格抛 MoveSnapshotMismatch
        var forgedUnequip = autoUnequip with { DestinationTemplate = 99999999u };
        Check.Throws<InvalidDataException>(() => LocalAssetsRules.PlanContainerMove(account, before, forgedUnequip));

        // 3) 装备栏已满（所有可用装备格全占）无空槽时仍严格拒绝
        var fullItems = new List<LocalItemAsset> { wornWeapon };
        int equipLastSlot = LocalItemRules.BagLastSlot(wornWeapon.Template, before);
        for (ushort s = 9; s <= equipLastSlot; s++)
            fullItems.Add(MakeEquip(100051198u, 0, s, LocalItemKind.Equipment, 14));
        var fullAssets = BuildAssets(account, items: fullItems.ToArray());
        Check.Throws<InvalidDataException>(() => LocalAssetsRules.PlanContainerMove(account, fullAssets, autoUnequip));

        return Task.CompletedTask;
    }

    // ======================== A5.2: C22 卖店安全拦截与诊断日志 ========================

    private sealed class EmptyQuestCatalog : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => null;
        public ImmutableArray<LocalQuestDefinition> All => [];
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
    }

    private static async Task NpcSellRejectedDiagnosticsAndExpiredSafetyAsync()
    {
        long pastSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 3600;
        var dailyTpl = StackTemplate(490709073u, dailyDeletion: true);
        var normalTpl = StackTemplate(490000031u);
        var expiredBottle = MakeStack(dailyTpl, 0, 68, 1, expiresAt: pastSec);
        var lockedItem = MakeStack(normalTpl, 0, 69, 1, locked: true);
        var normalItem = MakeStack(normalTpl, 0, 70, 2);

        var exec = new DynamicSellExecutor();
        await using var runSession = new GameSession(16, exec);
        var finalAccount = BuildTownAccount(runSession.Id);
        var finalAssets = BuildAssets(finalAccount, items: [expiredBottle, lockedItem, normalItem]);
        exec.Account = finalAccount;
        exec.Assets = finalAssets;
        await runSession.SubmitAsync(new SeedCommand(finalAccount, finalAssets));

        var recorded = new List<(string Name, string Detail)>();
        var ctx = new RouteContext(
            runSession,
            (_, _) => ValueTask.CompletedTask,
            (name, detail) => { recorded.Add((name, detail ?? "")); return ValueTask.CompletedTask; })
        { Client110Bridge = true };
        var handlers = Client110QuestsCommerceModule.BuildCommandHandlers(new EmptyQuestCatalog());

        byte[] BuildC22(ushort slot, uint count)
        {
            uint checksum = unchecked((0u + slot + count) * 2u);
            return new PacketWriter(20).U32(100000282u).U32(100000316u).U8(1).U8(0).U16(slot).U32(count).U32(checksum).Bytes();
        }

        // 1) 已过期疲劳药卖店严格拒绝并记录 TemplateId + Expired=true
        recorded.Clear();
        var rExp = await handlers[22].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 22, 1, false, BuildC22(68, 1), []), ctx, CancellationToken.None);
        Check.Equal("Client110CommerceRejected", rExp.Outcome);
        var expDetail = recorded.Single(r => r.Name == "Client110CommerceRejected").Detail;
        Check.True(expDetail.Contains("490709073", StringComparison.Ordinal));
        Check.True(expDetail.Contains("\"Expired\":true", StringComparison.Ordinal));

        // 2) 已锁定物品卖店严格拒绝并记录 Locked=true
        recorded.Clear();
        var rLock = await handlers[22].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 22, 2, false, BuildC22(69, 1), []), ctx, CancellationToken.None);
        Check.Equal("Client110CommerceRejected", rLock.Outcome);
        var lockDetail = recorded.Single(r => r.Name == "Client110CommerceRejected").Detail;
        Check.True(lockDetail.Contains("\"Locked\":true", StringComparison.Ordinal));

        // 3) 正常未锁定未过期物品卖店成功
        recorded.Clear();
        var rOk = await handlers[22].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 22, 3, false, BuildC22(70, 1), []), ctx, CancellationToken.None);
        Check.Equal("Client110CommerceSold", rOk.Outcome);
    }

    private sealed class DynamicSellExecutor : ICommandExecutor
    {
        public LocalAccountSnapshot Account { get; set; } = null!;
        public LocalAssetsSnapshot Assets { get; set; } = null!;

        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.Account, seed.Assets)));
            if (command is LocalSellCommand sale)
            {
                try
                {
                    var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>();
                    foreach (var line in sale.Rows)
                    {
                        var row = LocalItemRules.All(Assets).Single(a => a.Location == line.List && a.Slot == line.Slot);
                        debits.Add(new LocalAssetDebit(row.InstanceId, line.Count, row));
                    }
                    var next = LocalAssetMutations.PlanChange(Account, Assets, debits.ToImmutable(), [], new(Gold: 100));
                    Assets = next;
                    return ValueTask.FromResult(new CommandEffect("LocalCommerce",
                        new LocalCommerceOutcome(LocalCommerceStatus.Sold, Account, next, Apply: true)));
                }
                catch (InvalidDataException ex)
                {
                    return ValueTask.FromResult(new CommandEffect("LocalCommerce",
                        new LocalCommerceOutcome(LocalCommerceStatus.Rejected, Account, Assets, Reason: ex.Message, Error: 4)));
                }
            }
            throw new InvalidOperationException("Unexpected command: " + command.GetType().Name);
        }
    }

    // ======================== A5.3: C2134 个人仓库 / 扩展仓库扣材 ========================

    private sealed class MinimalGrowthCatalog : ILocalClient110GrowthCatalog
    {
        public Dictionary<uint, LocalItemTemplate> Templates { get; } = [];
        public Dictionary<uint, Client110SeonUpgradeRule> SeonUpgrades { get; } = [];
        public ulong Lv75Exp => Client110GrowthCatalog.DefaultLevel105Exp[75];
        public ulong ExpForLevel(int level, bool isSeon110 = false)
            => isSeon110 ? Client110GrowthCatalog.DefaultSeon110Exp[Math.Clamp(level, 1, 40)] : Client110GrowthCatalog.DefaultLevel105Exp[Math.Clamp(level, 1, 80)];
        public int LevelForExp(ulong exp, bool isSeon110 = false) => isSeon110 ? 1 : 80;
        public ulong MaxExp(bool isSeon110 = false) => isSeon110 ? Client110GrowthCatalog.DefaultSeon110Exp[^1] : Client110GrowthCatalog.DefaultLevel105Exp[^1];
        public ImmutableArray<ushort> ValidCustomOptions(uint templateId, ushort wornSlot) => [101, 102, 103, 104];
        public Client110GrowthItemMeta? InspectStackable(uint templateId) => null;
        public LocalItemTemplate? PrepareEquipmentTemplate(uint templateId) => Templates.GetValueOrDefault(templateId);
        public LocalItemTemplate? PrepareStackableTemplate(uint templateId) => Templates.GetValueOrDefault(templateId);
        public bool IsWeaponCloneMaterial(uint templateId) => false;
        public Client110WeaponCloneTarget? ResolveWeaponCloneTarget(byte job, uint src, uint mode, uint req, int seed) => null;
        public Client110SeonUpgradeRule? FindSeonUpgrade(uint sourceTemplateId) => SeonUpgrades.GetValueOrDefault(sourceTemplateId);
        public Client110FusionUpgradeRule? FindFusionUpgrade(uint sourceFusionId) => null;
        public Client110FusionExchangeRule? FindFusionExchange(uint exchangeType) => null;
        public Client110FusionRecipe? FindFusionRecipe(uint donorTemplateId) => null;
        public bool IsFusionSource(uint templateId) => false;
        public Client110CarvingRule? GetCarvingRule() => null;
        public Client110BakalWeaponRules? GetBakalWeaponRules() => null;
        public (byte Option0, byte Option1)? GetBakalWeaponDefaultOptions(uint templateId) => null;
    }

    private static Task SeonUpgradeDebitsPersonalAndExtendedCargo()
    {
        var worn105 = MakeEquip(100051198u, 3, 14, LocalItemKind.Equipment, 14, 105,
            epic110: new LocalEpic110OptionState(OptionExp: 2_808_799UL, Option0: 101, Option1: 102, Option2: 103, Option3: 104));
        var berylTpl = StackTemplate(10327283u, firstSlot: 121, lastSlot: 176, stackLimit: 10000);
        var mistTpl = StackTemplate(10344910u, firstSlot: 121, lastSlot: 176, stackLimit: 10000);

        var catalog = new MinimalGrowthCatalog();
        catalog.Templates[100051204u] = EquipTemplate(100051204u, LocalItemKind.Equipment, 14, 110);
        catalog.SeonUpgrades[100051198u] = new Client110SeonUpgradeRule(100051198u, 100051204u, 2_808_798UL, 200_000,
            [new(10327283u, 300), new(10344910u, 75)]);

        // 1) 稀薄迷雾放在个人仓库 (Location=2)：自动扣除个人仓库材料并产出 N13(list=2) 刷新
        var account = BuildTownAccount(Guid.NewGuid(), worn: worn105);
        var bagBeryl = MakeStack(berylTpl, 0, 121, 500);
        var personalMist = MakeStack(mistTpl, 2, 4, 100);
        var beforePersonal = BuildAssets(account, gold: 500_000, personalCargo: 40, accountCargo: 24, worn105, bagBeryl, personalMist);

        var personalPlan = LocalClient110GrowthRules.Plan(
            account, beforePersonal, new LocalClient110SeonUpgradeCommand(1, 3, 14), catalog, 1_750_000_000, 1);
        Check.Equal(100051204u, LocalItemRules.All(personalPlan.Assets).Single(r => r.Location == 3 && r.Slot == 14).Template.TemplateId);
        Check.Equal(25u, LocalItemRules.All(personalPlan.Assets).Single(r => r.Location == 2 && r.Template.TemplateId == 10344910u).Count);
        byte[]? personalRefresh = Client110AssetsSkillsModule.BuildCargoChangePacket110(beforePersonal, personalPlan.Assets, 2);
        Check.True(personalRefresh is not null && personalRefresh[0] == 2, "Seon upgrade debiting personal cargo must emit N13(list=2)");
        Check.True(Client110AssetsSkillsModule.BuildCargoChangePacket110(beforePersonal, personalPlan.Assets, LocalItemRules.ExtendedPersonalCargoLocation) is null);

        // 2) 稀薄迷雾放在扩展个人仓库 (Location=0x31)：自动扣除并产出 N13(list=0x31) 刷新
        var extMist = MakeStack(mistTpl, LocalItemRules.ExtendedPersonalCargoLocation, 1, 80);
        var beforeExt = BuildAssets(account, gold: 500_000, personalCargo: 40, accountCargo: 24, worn105, bagBeryl, extMist);

        var extPlan = LocalClient110GrowthRules.Plan(
            account, beforeExt, new LocalClient110SeonUpgradeCommand(2, 3, 14), catalog, 1_750_000_000, 1);
        Check.Equal(5u, LocalItemRules.All(extPlan.Assets).Single(r => r.Location == LocalItemRules.ExtendedPersonalCargoLocation && r.Template.TemplateId == 10344910u).Count);
        byte[]? extRefresh = Client110AssetsSkillsModule.BuildCargoChangePacket110(beforeExt, extPlan.Assets, LocalItemRules.ExtendedPersonalCargoLocation);
        Check.True(extRefresh is not null && extRefresh[0] == LocalItemRules.ExtendedPersonalCargoLocation,
            "Seon upgrade debiting extended cargo must emit N13(list=0x31)");

        return Task.CompletedTask;
    }
}
