using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110GoldAndStormDropsTests
{
    private static readonly string Hash = new('A', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN normal dungeons (4x), Storm Castle Normal (20x) and Adventure (25x) scale ground and card gold without affecting level 100 or Storm Lane",
            Client110TieredGoldMultiplierAsync);
        yield return ("110CN Storm Castle Normal/Adventure drop exact PVF-displayed materials and pet artifacts without 105 epics or Dark Eye Batteries",
            StormCastleDropsMatchDisplayAsync);
        yield return ("110CN Storm's Wrath Weekly/Normal drop PVF-displayed reinforcement/refining/growth materials alongside 105 epics and batteries",
            StormWrathDropsMatchDisplayAsync);
        yield return ("110CN Storm Lane drops both Iolite and Time's Guide Stone while preserving legacy 100 Iolite-only compatibility",
            StormLaneGuideStoneCompatibilityAsync);
        yield return ("110CN Grandine stone buildings use group zero, per-building rolls and cap exact duplicate reports", GrandineStonesAsync);
        yield return ("110CN Arbitrator direct mist tickets use 5% normal and 25% full balance rolls", () =>
        {
            Check.Equal(500, Enumerable.Range(0, 10000).Count(i => LocalClient110EpicDropCatalog.AwardsArbitratorMistTicket((ulong)i, false)));
            Check.Equal(2500, Enumerable.Range(0, 10000).Count(i => LocalClient110EpicDropCatalog.AwardsArbitratorMistTicket((ulong)i, true)));
            return Task.CompletedTask;
        });
        yield return ("110CN Arbitrator 100003305 pillar aligns with PVF groups 20300/20301/4/3, N1774 hell grade and excludes legacy fixed armors",
            ArbitratorDropsAndHellGradeSyncAsync);
        yield return ("110CN real PVF verifies Storm Castle/Wrath clear-reward restoration, tiered gold (4x/20x/25x), 39 pet artifacts, Storm Lane Guide Stone and Arbitrator pools/option levels",
            RealPvfEndToEndVerificationAsync);
    }

    private static LocalItemTemplate StackTemplate(uint id, bool gift = false)
        => new(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 999_999u, 0, 1, ushort.MaxValue, Hash) { PvfGiftItem = gift };

    private static LocalItemTemplate EpicTemplate(uint id)
        => new(id, LocalItemKind.Equipment, 9, 64, 13, 1u, 35, 105, ushort.MaxValue, Hash);

    private static LocalSpecialTemplate PetArtifactTemplate(uint id, ushort slot = 27)
        => new(id, LocalSpecialItemKind.PetArtifact, slot, 45, 1, ushort.MaxValue, Hash) { InitialSealed = true };

    private static LocalDungeonState MakeRun(uint dungeonId, byte difficulty, LocalDungeonRoom room, bool disableClear = false)
    {
        var def = new LocalDungeonDefinition(dungeonId, 110, 0, 0, 0, room)
        {
            Difficulty = difficulty,
            BasisLevel = 140,
            Rooms = [room],
            HasClient110DropGroups = true,
            DisableClearReward = disableClear,
            ResourceHash = Hash
        };
        return LocalDungeonState.Empty with
        {
            RunId = Guid.NewGuid(),
            Seed = 20261204u,
            Phase = LocalDungeonPhase.Ready,
            Definition = def,
            Room = room,
            ActorFirst = 402
        };
    }

    private sealed class GrandineCatalog : ILocalDungeonExperienceCatalog, ILocalDungeonDropCatalog
    {
        public string Hash => Client110GoldAndStormDropsTests.Hash;
        public uint Reward(uint monsterLevel, uint playerLevel, uint type, decimal multiplier) => 0;
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run, ushort actor, LocalDungeonMonster monster)
            => [new(42)];
    }

    private static async Task GrandineStonesAsync()
    {
        const string table = "[special passive object item]\n0 -1 1 3341 3000 1 -1 1 10099777 2500\n[/special passive object item]";
        const string map = "[special passive object]\n16145 353 151 0 0 10673 485 121 0 1 `[item]` 0 1 -1 -1 -1 10673 683 120 0 1 `[item]` 0 1 -1 -1 -1 "
            + "49013 20 42 0 1 `[item]` 1 2 -1 -1 -1 10674 20 42 0 1 `[item]` 0 1 -1 -1 -1\n[/special passive object]";
        foreach (uint id in new uint[] { 104, 7136, 7137 })
            Check.Equal((ushort)3000, LocalDungeonCatalog.GrandineStoneRate(id, table, true));
        Check.Equal((ushort)0, LocalDungeonCatalog.GrandineStoneRate(104, table, false));
        Check.Equal((ushort)0, LocalDungeonCatalog.GrandineStoneRate(105, table, true));
        var placements = LocalDungeonCatalog.GrandineStonePlacements(map);
        var room = new LocalDungeonRoom(0, 0, 42002, [])
        {
            GrandineStones = placements,
            PassiveObjectCodes = placements.Select(p => p.Code).ToImmutableArray(),
            GrandineStonePer10000 = LocalDungeonCatalog.GrandineStoneRate(104, table, true)
        };
        Check.True(room.PassiveObjectCodes.SequenceEqual(new uint[] { 10673, 10673, 10674 }));
        Guid owner = Guid.NewGuid();
        var hero = new LocalCharacter(1, 0, "GRANDINE", 0, 110, 1, 0, new(ImmutableDictionary<string,long>.Empty), 38, 0, 0, 0, 0, 1, Hash)
            { Revision = 1, Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Progression = LocalProgressionState.Empty with { Hp = 1000 } } };
        var account = new LocalAccountSnapshot("local", owner, 1, LocalEntryPhase.TownReady, [hero], hero);
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        store.Seed(account, new LocalAssetsSnapshot(owner, 1, 1, 1, []));
        var run = MakeRun(104, 0, room) with
        {
            Owner = owner, Epoch = 1, CharacterId = 1, Seed = 3, RunId = new Guid("66acec9f-9eba-4311-95fe-118ff9ce9190"),
            InitializedRooms = ImmutableHashSet.Create(((byte)0,(byte)0)), NextGroundSlot = 4
        };
        var full = room with { GrandineStonePer10000 = 10000 };
        var second = full with { X = 1 };
        var both = run.Definition! with { Start = full, Rooms = [full, second] };
        var projected = run with { Definition = both, Room = full, NextGroundSlot = LocalGrandineStone.FirstMonsterSlot(both) };
        var wire = Client110DungeonModule.BuildRoomWireRun(projected, true);
        var n29 = Client110DungeonPackets.RoomStateN29(wire);
        Check.Equal(41 + 3 * 21, n29.Length);
        Check.True(n29.AsSpan(37).SequenceEqual(Convert.FromHexString((
            "03" + "00 01000000 0D0D0000 01000000 0000 00 0000 0000 00" +
            "01 02000000 0D0D0000 01000000 0000 00 0000 0000 00" +
            "03 03000000 0D0D0000 01000000 0000 00 0000 0000 00" + "0000FF").Replace(" ", ""))));
        Check.Equal(34, Client110DungeonPackets.RoomStateN29(Client110DungeonModule.BuildRoomWireRun(projected, false)).Length);
        Check.True(Client110DungeonModule.BuildRoomWireRun(projected with { Room = second }, true)
            .PassiveItems.Select(p => p.SceneSlot).SequenceEqual(new ushort[] { 4, 5, 6 }));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.RoomStateN29(wire with
            { PassiveItems = [wire.PassiveItems[0], wire.PassiveItems[0]] }));
        // Neither a normal nor a batched last kill can spend a building roll.
        // Objects can break before or after clearing a non-terminal room.
        foreach (bool batch in new[] { false, true })
        foreach (bool partial in new[] { false, true })
        {
            var loaded = room with
            {
                Monsters = [new(61272, 85, 0, true), new(61634, 85, 0, true)],
                GrandineStonePer10000 = partial ? (ushort)10000 : (ushort)3000
            };
            var state = run with { Room = loaded, Gate = 0, RewardLevel = 110,
                Definition = run.Definition! with { Start = loaded, Rooms = [loaded], BossX = 1 } };
            var memory = new Client110BakalRaidTests.InMemoryBakalMailStore();
            memory.Seed(account, new LocalAssetsSnapshot(owner, 1, 1, 1, []));
            var catalog = new GrandineCatalog();
            var combat = new LocalDungeonCombatExecutor(memory, new LocalGameplayRulesTests.QuestCatalog(),
                new LocalGameplayRulesTests.ProgressionCatalog(110), catalog, new FoundationExecutor(), true, catalog,
                questItems: item => item == 3341 ? StackTemplate(item) : null);
            LocalDungeonSettlementState settlement = LocalDungeonSettlementState.Empty;
            CommandContext Context() => new(owner, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), memory.Account).Add(typeof(LocalAssetsSnapshot), memory.CurrentAssets)
                .Add(typeof(LocalDungeonSettlementState), settlement)
                .Add(typeof(LocalDungeonState), state)));
            LocalDungeonGroundDrop[] AutoStones(ushort character = 1) =>
                Client110AvatarAutoPickupRules.SelectEligibleDrops(state, character, assets: memory.CurrentAssets)
                    .Where(d => d.Reward.Template?.TemplateId == 3341).ToArray();
            static LocalDungeonDeathCommand Death(ushort actor, ushort player, byte tail = 0)
            {
                var data = new byte[74];
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(data, actor);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), player);
                data[^1] = tail;
                return new(actor, player, data.ToImmutableArray());
            }
            async Task<LocalDungeonCombatOutcome> Submit(LocalDungeonDeathCommand command)
            {
                var effect = await combat.ExecuteAsync(command, Context(), default);
                using var write = effect.Prepared ?? throw new InvalidDataException(((LocalDungeonCombatOutcome)effect.Outcome!).Reason);
                var item = (LocalDungeonCombatOutcome)write.Success.Outcome!;
                Check.True(write.Commit() is null);
                state = item.Run;
                return item;
            }
            var pickup = new LocalDungeonPickupExecutor(memory, new FoundationExecutor());
            LocalDungeonPickupCommand Pick(ushort slot)
            {
                var body = new byte[20];
                BinaryPrimitives.WriteUInt32LittleEndian(body, slot);
                return Client110DungeonModule.ResolvePickupCommand110(state, Client110DungeonPackets.ReadGroundPickup(body));
            }
            var early = await pickup.ExecuteAsync(Pick(1), Context(), default);
            Check.Equal(LocalDungeonPickupStatus.Rejected, ((LocalDungeonPickupOutcome)early.Outcome!).Result);
            if (partial) Check.True(!(await Submit(Death(10673, ushort.MaxValue, 1))).QuestItemsChanged);
            ushort first = LocalDungeonNavigation.SceneActorBase(state);
            var one = Death(first, hero.Id);
            var two = Death((ushort)(first + 1), hero.Id);
            LocalDungeonCombatOutcome before, after;
            if (batch)
            {
                var effect = await combat.ExecuteAsync(new LocalDungeonDeathBatchCommand([one, two]), Context(), default);
                using var write = effect.Prepared ?? throw new InvalidDataException(((LocalDungeonDeathBatchOutcome)effect.Outcome!).Items[0].Reason);
                var result = (LocalDungeonDeathBatchOutcome)write.Success.Outcome!;
                Check.Equal(2, result.Items.Length);
                Check.True(write.Commit() is null);
                state = result.Run;
                (before, after) = (result.Items[0], result.Items[1]);
            }
            else
            {
                before = await Submit(one);
                var pending = await combat.ExecuteAsync(two, Context(), default);
                pending.Prepared!.Dispose();
                Check.True(!state.ClearedRooms.Contains((0, 0)));
                after = await Submit(two);
            }
            Check.Equal(42u, before.Drops.Single().Reward.Gold);
            Check.Equal(42u, after.Drops.Single().Reward.Gold);
            Check.True(state.ClearedRooms.Contains((0, 0)));
            var committed = LocalDungeonCombatRules.ReadCommittedDeath(memory.Account, memory.CurrentAssets, state, loaded, (ushort)(first + 1));
            Check.Equal(42u, committed.Drops.Single().Reward.Gold);
            long Stones() => memory.CurrentAssets.Items.Where(i => i.Template.TemplateId == 3341).Sum(i => (long)i.Count);
            Check.Equal(0L, Stones());
            Check.True(before.Drops.Single().SceneSlot >= 4);
            Check.Equal(partial ? 2 : 0, state.GroundDrops.Values.Count(d => d.Reward.Template?.TemplateId == 3341));
            Check.Equal(0, AutoStones().Length);
            if (partial)
            {
                // The second rock can break first. One report allows only one pickup, even within a batch.
                var ordered = new LocalDungeonPickupBatchCommand([Pick(2), Pick(1)]);
                var effect = await pickup.ExecuteAsync(ordered, Context(), default);
                using var write = effect.Prepared ?? throw new InvalidDataException(((LocalDungeonPickupBatchOutcome)effect.Outcome!).Items[0].Reason);
                var rows = (LocalDungeonPickupBatchOutcome)write.Success.Outcome!;
                Check.Equal(LocalDungeonPickupStatus.Accepted, rows.Items[0].Result);
                Check.Equal(LocalDungeonPickupStatus.Rejected, rows.Items[1].Result);
                Check.True(write.Commit() is null);
                state = rows.Run;
                Check.Equal(1L, Stones());
            }
            int count = memory.CurrentAssets.Receipts.Count;
            var replay = await combat.ExecuteAsync(two, Context(), default);
            Check.Equal(LocalDungeonCombatStatus.Replay, ((LocalDungeonCombatOutcome)replay.Outcome!).Result);
            Check.Equal(count, memory.CurrentAssets.Receipts.Count);
            var broken = Death(10673, ushort.MaxValue, 2);
            if (batch)
            {
                // Result UI is already up. No new monster death, unrelated source or exit may open another reward.
                state = state with { DungeonCleared = true, ClearElapsedMilliseconds = 12345 };
                settlement = new(owner, 1, hero.Id, state.RunId, (ushort)(first + 1), true, true, true) { ExitOption = 1 };
                Check.True(settlement.Current(memory.Account, state));
                async Task Rejected(LocalDungeonDeathCommand report)
                {
                    var result = await combat.ExecuteAsync(report, Context(), default);
                    Check.Equal(LocalDungeonCombatStatus.Rejected, ((LocalDungeonCombatOutcome)result.Outcome!).Result);
                    Check.Equal(count, memory.CurrentAssets.Receipts.Count);
                }
                await Rejected(broken);
                settlement = settlement with { ExitOption = null };
                await Rejected(Death(10675, ushort.MaxValue));
                await Rejected(Death(10673, hero.Id, 2));
            }
            var pendingBreak = await combat.ExecuteAsync(broken, Context(), default);
            pendingBreak.Prepared!.Dispose();
            Check.Equal(count, memory.CurrentAssets.Receipts.Count);
            Check.Equal(0, AutoStones().Length);
            var rubble = await Submit(broken);
            Check.True(!rubble.QuestItemsChanged && !rubble.DungeonClearCommitted && rubble.Drops.IsEmpty);
            Check.Equal(batch, state.DungeonCleared);
            if (batch) Check.Equal(12345u, state.ClearElapsedMilliseconds);
            Check.Equal(partial ? 1L : 0L, Stones());
            var duplicate = await combat.ExecuteAsync(broken, Context(), default);
            Check.Equal(LocalDungeonCombatStatus.Replay, ((LocalDungeonCombatOutcome)duplicate.Outcome!).Result);
            Check.Equal(count + 1, memory.CurrentAssets.Receipts.Count);
            Check.Equal(0, AutoStones(2).Length);
            Check.Equal(partial ? 1 : 0, AutoStones().Length);
            var manual = Pick(1);
            Check.Equal(((uint)10673 << 16) | 1u, manual.ObjectKey);
            (await pickup.ExecuteAsync(manual, Context(), default)).Prepared!.Dispose();
            Check.Equal(partial ? 1L : 0L, Stones());
            var accepted = await pickup.ExecuteAsync(manual, Context(), default);
            using var grant = accepted.Prepared ?? throw new InvalidDataException(((LocalDungeonPickupOutcome)accepted.Outcome!).Reason);
            var picked = (LocalDungeonPickupOutcome)grant.Success.Outcome!;
            Check.True(grant.Commit() is null);
            state = picked.Run;
            Check.True(!state.GroundDrops.ContainsKey(manual.ObjectKey));
            var again = await pickup.ExecuteAsync(manual, Context(), default);
            Check.Equal(LocalDungeonPickupStatus.Replay, ((LocalDungeonPickupOutcome)again.Outcome!).Result);
            Check.Equal(partial ? 2L : 1L, Stones());
            Check.True(!state.DeadPassiveObjects.Contains((0, 0, 10674)));
            if (partial)
            {
                var large = Death(10674, ushort.MaxValue, 3);
                var attachment = await Submit(large);
                Check.True(attachment.Drops.IsEmpty && !attachment.QuestItemsChanged);
                Check.Equal(2L, Stones());
                var third = Pick(3);
                Check.Equal(((uint)10674 << 16) | 3u, third.ObjectKey);
                var automatic = Client110AvatarAutoPickupRules.BuildSyntheticPickupCommand(AutoStones().Single());
                Check.Equal(third.ObjectKey, automatic.ObjectKey);
                var single = await pickup.ExecuteAsync(batch ? automatic : third, Context(), default);
                using var delivery = single.Prepared ?? throw new InvalidDataException(((LocalDungeonPickupOutcome)single.Outcome!).Reason);
                state = ((LocalDungeonPickupOutcome)delivery.Success.Outcome!).Run;
                Check.True(delivery.Commit() is null);
                Check.Equal(3L, Stones());
                Check.Equal(0, AutoStones().Length);
                var repeated = await combat.ExecuteAsync(large, Context(), default);
                Check.Equal(LocalDungeonCombatStatus.Replay, ((LocalDungeonCombatOutcome)repeated.Outcome!).Result);
                Check.Equal(3L, Stones());
            }
        }
        // Independent SHA256 low-word draws for this fixture are 2889 and 3665 out of 10000.
        Check.True(!LocalGrandineStone.Won(run, room with { GrandineStonePer10000 = 2889 }, 10673, 0));
        Check.True(LocalGrandineStone.Won(run, room with { GrandineStonePer10000 = 2890 }, 10673, 0));
        Check.True(!LocalGrandineStone.Applies(run with { Definition = run.Definition! with { DisableDrops = true } }, room, 10673));
        Check.True(!LocalGrandineStone.Applies(run with { Definition = run.Definition! with { Id = 105 } }, room, 10673));
        Check.True(!LocalGrandineStone.Applies(run, room with { GrandineStonePer10000 = 0 }, 10674));
        Check.True(!LocalGrandineStone.Applies(run, room, 10675));
        ValueTask<CommandEffect> Report(byte tail, bool validItem = true)
        {
            byte[] body = new byte[74];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body, 10673);
            body[4] = body[5] = 255;
            body[^1] = tail;
            return LocalDungeonPassiveCombat.ExecuteAsync(store, new LocalGameplayRulesTests.QuestCatalog(),
                new LocalDungeonDeathCommand(10673, ushort.MaxValue, body.ToImmutableArray()), store.Account, store.CurrentAssets,
                run, room, default, item => validItem && item == 3341 ? StackTemplate(item) : null);
        }
        Check.Equal(LocalDungeonCombatStatus.Rejected, ((LocalDungeonCombatOutcome)(await Report(1, false)).Outcome!).Result);
        (await Report(1)).Prepared!.Dispose();
        Check.Equal(0, store.CurrentAssets.Receipts.Count);
        foreach (byte tail in new byte[] { 1, 2 })
        {
            var effect = await Report(tail);
            using var prepared = effect.Prepared ?? throw new InvalidDataException(((LocalDungeonCombatOutcome)effect.Outcome!).Reason);
            var outcome = (LocalDungeonCombatOutcome)prepared.Success.Outcome!;
            Check.True(!outcome.QuestItemsChanged && outcome.Drops.IsEmpty);
            Check.True(prepared.Commit() is null);
            run = outcome.Run;
            Check.Equal(LocalDungeonCombatStatus.Replay, ((LocalDungeonCombatOutcome)(await Report(tail)).Outcome!).Result);
        }
        Check.Equal(LocalDungeonCombatStatus.Rejected, ((LocalDungeonCombatOutcome)(await Report(3)).Outcome!).Result);
        Check.Equal(2, store.CurrentAssets.Receipts.Count);
        Check.True(store.CurrentAssets.Items.IsEmpty);
        var drop = run.GroundDrops.Values.Single();
        Check.Equal(3341u, drop.Reward.Template!.TemplateId);
        var winningReceipt = store.CurrentAssets.Receipts[drop.DeathKey];
        var proof = System.Text.Json.JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(winningReceipt.Result)!;
        var tampered = store.CurrentAssets with
        {
            Receipts = store.CurrentAssets.Receipts.SetItem(winningReceipt.Key, winningReceipt with
                { Result = System.Text.Json.JsonSerializer.Serialize(proof with { Drops = [drop with { SceneSlot = 2 }] }) })
        };
        Check.Throws<InvalidDataException>(() => LocalDungeonCombatRules.ReadCommittedPassiveDeath(
            store.Account, tampered, run, room, 10673, winningReceipt.Key));
    }

    private static LocalClient110EpicDropCatalog.StormDropTemplates BuildStormTemplates()
        => new(
            DimensionalStormFragment: StackTemplate(LocalClient110EpicDropCatalog.DimensionalStormFragmentTemplateId, gift: true),
            Beryl: StackTemplate(LocalClient110EpicDropCatalog.BerylTemplateId),
            HarmoniousCrystal: StackTemplate(LocalClient110EpicDropCatalog.HarmoniousCrystalTemplateId),
            GoldenBeryl: StackTemplate(LocalClient110EpicDropCatalog.GoldenBerylTemplateId),
            UntradableGoldenBeryl: StackTemplate(LocalClient110EpicDropCatalog.UntradableGoldenBerylTemplateId),
            CondensedBeryl: StackTemplate(LocalClient110EpicDropCatalog.CondensedBerylTemplateId),
            ShiningHarmoniousCrystal: StackTemplate(LocalClient110EpicDropCatalog.ShiningHarmoniousCrystalTemplateId),
            CondensedMistCore: StackTemplate(LocalClient110EpicDropCatalog.CondensedMistCoreTemplateId),
            FlawlessMistCore: StackTemplate(LocalClient110EpicDropCatalog.FlawlessMistCoreTemplateId),
            StormCastleRareArtifacts: [PetArtifactTemplate(100950226u, 27), PetArtifactTemplate(100960227u, 28)],
            StormCastleUniqueArtifacts: [PetArtifactTemplate(100950236u, 27), PetArtifactTemplate(400970033u, 29)]);

    private static Task Client110TieredGoldMultiplierAsync()
    {
        Check.Equal(4u, LocalClient110GoldRewards.NormalGoldMultiplier);
        Check.Equal(20u, LocalClient110GoldRewards.StormCastleNormalGoldMultiplier);
        Check.Equal(25u, LocalClient110GoldRewards.StormCastleAdventureGoldMultiplier);

        var boss = new LocalDungeonMonster(900001u, 110, 3, true);
        var room = new LocalDungeonRoom(0, 0, 100001u, [boss]);

        (uint Id, uint ExpectedMultiplier)[] boosted =
        [
            (100002950u, 4u), (100002951u, 4u), (100002965u, 4u), (100002969u, 4u), (100002962u, 4u), (400001565u, 4u), // 110 白图
            (100003306u, 4u), (100003311u, 4u),                                                                           // 神界白图
            (400002192u, 20u), (400002193u, 25u),                                                                         // 风暴幽城普通/冒险
            (100003221u, 4u), (100003220u, 4u), (100003294u, 4u), (100003295u, 4u), (100003296u, 4u), (100003297u, 4u)   // 风暴逆鳞
        ];
        uint[] unaffected = [3u, 100000003u, 100000139u, 100002627u, 100003305u, 100003312u];

        foreach (var (id, expected) in boosted)
        {
            Check.True(LocalClient110GoldRewards.Supported(id), $"Expected 110 gold boost for {id}");
            Check.Equal(expected, LocalClient110GoldRewards.MultiplierFor(id));
            Check.True(!LocalStormLaneRules.Supported(id), $"110 gold boost must be disjoint from Storm Lane for {id}");

            var run = MakeRun(id, 0, room);
            var ground = ImmutableArray.Create(new LocalDungeonDropReward(1234u), new LocalDungeonDropReward(0, StackTemplate(10327281u)));
            var scaledGround = LocalClient110GoldRewards.GoldRewards(run, ground);
            Check.Equal(1234u * expected, scaledGround[0].Gold);
            Check.Equal(0u, scaledGround[1].Gold);

            var free = new LocalDungeonCardRewardPlan(LocalDungeonCardRewardCatalog.Policy, Hash, 10_000u, []);
            var scaledFree = LocalClient110GoldRewards.Apply(run, free)!;
            Check.Equal(10_000u * expected, scaledFree.Gold);
            Check.True(scaledFree.ResourceHash != free.ResourceHash);
            LocalDungeonSettlementRules.ValidateFreePlan(scaledFree);

            var paid = new LocalDungeonPaidCardRewardPlan(LocalDungeonCardRewardCatalog.Policy, Hash, 5_000u, 20_000u, []);
            var scaledPaid = LocalClient110GoldRewards.Apply(run, paid)!;
            Check.Equal(20_000u * expected, scaledPaid.Gold);
            LocalDungeonSettlementRules.ValidatePaidPlan(scaledPaid);
        }

        foreach (uint id in unaffected)
        {
            Check.True(!LocalClient110GoldRewards.Supported(id), $"Unexpected 110 gold boost for {id}");
            Check.Equal(1u, LocalClient110GoldRewards.MultiplierFor(id));
            var run = MakeRun(id, 0, room);
            var ground = ImmutableArray.Create(new LocalDungeonDropReward(1234u));
            Check.Equal(1234u, LocalClient110GoldRewards.GoldRewards(run, ground)[0].Gold);
            var free = new LocalDungeonCardRewardPlan(LocalDungeonCardRewardCatalog.Policy, Hash, 10_000u, []);
            Check.Equal(10_000u, LocalClient110GoldRewards.Apply(run, free)!.Gold);
        }

        return Task.CompletedTask;
    }

    private static Task StormCastleDropsMatchDisplayAsync()
    {
        var epic = EpicTemplate(100090001u);
        var battery = StackTemplate(LocalClient110EpicDropCatalog.DarkEyeBatteryTemplateId, gift: true);
        var efficient = StackTemplate(LocalClient110EpicDropCatalog.EfficientDarkEyeBatteryTemplateId, gift: true);
        var mistCore = StackTemplate(LocalClient110EpicDropCatalog.MistCoreTemplateId);
        var catalog = LocalClient110EpicDropCatalog.Parse(
            [epic], [], null, battery, efficient, null, null, null, mistCore, BuildStormTemplates());

        var boss = new LocalDungeonMonster(999901u, 140, 3, true);
        var trash = new LocalDungeonMonster(999902u, 140, 0, true);
        var room = new LocalDungeonRoom(0, 0, 400006949u, [trash, boss]);

        // 1) 普通风暴幽城 (400002192): 仅掉落普通展示材料，不掉 105 史诗/宠物装备/储能器
        var normalAllowed = new HashSet<uint>
        {
            LocalClient110EpicDropCatalog.DimensionalStormFragmentTemplateId,
            LocalClient110EpicDropCatalog.BerylTemplateId,
            LocalClient110EpicDropCatalog.HarmoniousCrystalTemplateId,
            LocalClient110EpicDropCatalog.GoldenBerylTemplateId,
            LocalClient110EpicDropCatalog.UntradableGoldenBerylTemplateId,
            LocalClient110EpicDropCatalog.FlawlessMistCoreTemplateId,
            LocalClient110EpicDropCatalog.MistCoreTemplateId
        };
        var normalSeen = new HashSet<uint>();
        int trashFragmentHits = 0;
        for (uint seed = 0; seed < 80; seed++)
        {
            var run = MakeRun(400002192u, 0, room) with { Seed = seed + 1 };
            var bossDrops = catalog.Roll(run, 403, boss, false);
            Check.True(!bossDrops.IsEmpty);
            foreach (var r in bossDrops)
            {
                LocalDungeonDropRules.ValidateReward(r);
                Check.True(r.Artifact is null, "Normal Storm Castle must not drop pet artifacts");
                Check.True(r.Template is not null && normalAllowed.Contains(r.Template.TemplateId),
                    $"Unexpected normal Storm Castle item {r.Template?.TemplateId}");
                normalSeen.Add(r.Template!.TemplateId);
            }
            var trashDrops = catalog.Roll(run, 402, trash, false);
            foreach (var r in trashDrops)
            {
                LocalDungeonDropRules.ValidateReward(r);
                Check.Equal(LocalClient110EpicDropCatalog.DimensionalStormFragmentTemplateId, r.Template!.TemplateId);
                trashFragmentHits++;
            }
        }
        Check.True(normalAllowed.All(normalSeen.Contains), "Normal Storm Castle must drop all PVF-displayed materials");
        Check.True(trashFragmentHits > 0, "Normal Storm Castle monsters must drop Dimensional Storm Fragments");

        // 2) 冒险风暴幽城 (400002193): 仅掉落冒险展示材料 + 稀有/神器宠物装备，不掉 105 史诗/储能器
        var advAllowedMats = new HashSet<uint>
        {
            LocalClient110EpicDropCatalog.DimensionalStormFragmentTemplateId,
            LocalClient110EpicDropCatalog.CondensedBerylTemplateId,
            LocalClient110EpicDropCatalog.ShiningHarmoniousCrystalTemplateId,
            LocalClient110EpicDropCatalog.GoldenBerylTemplateId,
            LocalClient110EpicDropCatalog.UntradableGoldenBerylTemplateId,
            LocalClient110EpicDropCatalog.CondensedMistCoreTemplateId,
            LocalClient110EpicDropCatalog.MistCoreTemplateId
        };
        var advSeenMats = new HashSet<uint>();
        int rareArtifactHits = 0, uniqueArtifactHits = 0;
        for (uint seed = 0; seed < 120; seed++)
        {
            var run = MakeRun(400002193u, 1, room) with { Seed = seed + 100 };
            var bossDrops = catalog.Roll(run, 403, boss, false);
            foreach (var r in bossDrops)
            {
                LocalDungeonDropRules.ValidateReward(r);
                if (r.Artifact is not null)
                {
                    if (r.Artifact.TemplateId is 100950226u or 100960227u) rareArtifactHits++;
                    else if (r.Artifact.TemplateId is 100950236u or 400970033u) uniqueArtifactHits++;
                    else throw new InvalidOperationException($"Unexpected artifact {r.Artifact.TemplateId}");
                }
                else
                {
                    Check.True(r.Template is not null && advAllowedMats.Contains(r.Template.TemplateId),
                        $"Unexpected adventure Storm Castle item {r.Template?.TemplateId}");
                    advSeenMats.Add(r.Template!.TemplateId);
                }
            }
        }
        Check.True(advAllowedMats.All(advSeenMats.Contains), "Adventure Storm Castle must drop all PVF-displayed materials");
        Check.True(rareArtifactHits > 0, "Adventure Storm Castle must drop rare pet artifacts");
        Check.True(uniqueArtifactHits > 0, "Adventure Storm Castle must drop unique pet artifacts");

        return Task.CompletedTask;
    }

    private static Task StormWrathDropsMatchDisplayAsync()
    {
        var epic = EpicTemplate(100090001u);
        var wrathEpic = EpicTemplate(100090798u); // 赤诚卫士之誓胸甲
        var battery = StackTemplate(LocalClient110EpicDropCatalog.DarkEyeBatteryTemplateId, gift: true);
        var efficient = StackTemplate(LocalClient110EpicDropCatalog.EfficientDarkEyeBatteryTemplateId, gift: true);
        var dungeonEpics = new Dictionary<uint, ImmutableArray<LocalItemTemplate>>
        {
            [100003221u] = [wrathEpic],
            [100003220u] = [wrathEpic],
            [100003294u] = [wrathEpic],
            [100003295u] = [wrathEpic],
            [100003296u] = [wrathEpic],
            [100003297u] = [wrathEpic]
        };
        var catalog = LocalClient110EpicDropCatalog.Parse(
            [epic], [], dungeonEpics, battery, efficient, null, null, null, null, BuildStormTemplates());

        var boss = new LocalDungeonMonster(999903u, 140, 3, true);
        var room = new LocalDungeonRoom(0, 0, 400006001u, [boss]);

        // 每周普通 (100003221): 储能器 + 炉岩核(26..32) + 协调结晶体(26..32)
        var wk0 = catalog.Roll(MakeRun(100003221u, 0, room), 402, boss, false);
        foreach (var r in wk0) LocalDungeonDropRules.ValidateReward(r);
        Check.True(wk0.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.BerylTemplateId).StackCount is >= 26 and <= 32);
        Check.True(wk0.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.HarmoniousCrystalTemplateId).StackCount is >= 26 and <= 32);

        // 每周冒险/勇士 (100003220 / 100003294): 浓缩炉岩核(33..38) + 闪耀的协调结晶体(33..38)
        foreach (uint id in new[] { 100003220u, 100003294u })
        {
            var wk = catalog.Roll(MakeRun(id, 1, room), 402, boss, false);
            foreach (var r in wk) LocalDungeonDropRules.ValidateReward(r);
            Check.True(wk.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.CondensedBerylTemplateId).StackCount is >= 33 and <= 38);
            Check.True(wk.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.ShiningHarmoniousCrystalTemplateId).StackCount is >= 33 and <= 38);
        }

        // 普通模式普通 (100003295): 炉岩核(7..13) + 协调结晶体(7..13) + 金绿柱石(2..3)
        var nm0 = catalog.Roll(MakeRun(100003295u, 0, room, disableClear: true), 402, boss, false);
        foreach (var r in nm0) LocalDungeonDropRules.ValidateReward(r);
        Check.True(nm0.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.BerylTemplateId).StackCount is >= 7 and <= 13);
        Check.True(nm0.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.HarmoniousCrystalTemplateId).StackCount is >= 7 and <= 13);
        Check.True(nm0.Single(r => r.Template?.TemplateId is LocalClient110EpicDropCatalog.GoldenBerylTemplateId or LocalClient110EpicDropCatalog.UntradableGoldenBerylTemplateId).StackCount is >= 2 and <= 3);

        // 普通模式冒险/勇士 (100003296 / 100003297): 炉岩核(5..8) + 浓缩炉岩核(5..10) + 闪耀的协调结晶体(5..10) + 金绿柱石(2..3)
        foreach (uint id in new[] { 100003296u, 100003297u })
        {
            var nm = catalog.Roll(MakeRun(id, 1, room, disableClear: true), 402, boss, false);
            foreach (var r in nm) LocalDungeonDropRules.ValidateReward(r);
            Check.True(nm.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.BerylTemplateId).StackCount is >= 5 and <= 8);
            Check.True(nm.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.CondensedBerylTemplateId).StackCount is >= 5 and <= 10);
            Check.True(nm.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.ShiningHarmoniousCrystalTemplateId).StackCount is >= 5 and <= 10);
            Check.True(nm.Single(r => r.Template?.TemplateId is LocalClient110EpicDropCatalog.GoldenBerylTemplateId or LocalClient110EpicDropCatalog.UntradableGoldenBerylTemplateId).StackCount is >= 2 and <= 3);
        }

        return Task.CompletedTask;
    }

    private static Task StormLaneGuideStoneCompatibilityAsync()
    {
        var iolite = StackTemplate(LocalStormLaneMaterialDropCatalog.Iolite);
        var guideStone = StackTemplate(LocalStormLaneMaterialDropCatalog.GuideStone);
        var boss = new LocalDungeonMonster(109010261u, 135, 3, true);
        var trash = new LocalDungeonMonster(109010262u, 135, 0, true);
        var room = new LocalDungeonRoom(0, 0, 100000218u, [trash, boss]);
        var def = new LocalDungeonDefinition(100000003u, 96, 0, 0, 0, room)
        {
            Rooms = [room],
            Difficulty = 4,
            BasisLevel = 135,
            ResourceHash = Hash
        };
        var run = new LocalDungeonState(Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 182, [def.Id], def)
        {
            RunId = Guid.NewGuid(),
            Room = room,
            ActorFirst = 402
        };

        // 100 级兼容模式（不传 guideStone）：仍仅掉堇青石
        var legacy = LocalStormLaneMaterialDropCatalog.Parse(iolite, [def]);
        var legacyBoss = legacy.Roll(run, 403, boss);
        Check.Equal(1, legacyBoss.Length);
        Check.Equal(LocalStormLaneMaterialDropCatalog.Iolite, legacyBoss[0].Template!.TemplateId);

        // 110CN 模式（传入 guideStone）：领主同时必掉堇青石 + 时间引导石，小怪二者皆可掉落
        var client110 = LocalStormLaneMaterialDropCatalog.Parse(iolite, [def], guideStone);
        var bossDrops = client110.Roll(run, 403, boss);
        Check.Equal(2, bossDrops.Length);
        Check.True(bossDrops.Any(d => d.Template?.TemplateId == LocalStormLaneMaterialDropCatalog.Iolite));
        Check.True(bossDrops.Any(d => d.Template?.TemplateId == LocalStormLaneMaterialDropCatalog.GuideStone));

        int ioliteHits = 0, guideHits = 0;
        for (uint seed = 0; seed < 128; seed++)
        {
            var drops = client110.Roll(run with { Seed = seed + 1 }, 402, trash);
            foreach (var d in drops)
            {
                if (d.Template?.TemplateId == LocalStormLaneMaterialDropCatalog.Iolite) ioliteHits++;
                else if (d.Template?.TemplateId == LocalStormLaneMaterialDropCatalog.GuideStone) guideHits++;
                else throw new InvalidOperationException($"Unexpected Storm Lane item {d.Template?.TemplateId}");
            }
        }
        Check.True(ioliteHits > 30 && guideHits > 30, "Storm Lane ordinary monsters must drop both Iolite and Guide Stone");

        return Task.CompletedTask;
    }

    private static Task RealPvfEndToEndVerificationAsync()
    {
        string? pvf = Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        string? profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if (string.IsNullOrWhiteSpace(pvf) || string.IsNullOrWhiteSpace(profile) || !File.Exists(pvf) || !File.Exists(profile))
            return Task.CompletedTask;

        using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var quests = new LocalQuestCatalog(provider);
        quests.Prepare();
        var dungeons = new LocalDungeonCatalog(provider, quests);
        var items = new LocalPvfItemTemplates(provider);
        var epicCatalog = LocalClient110EpicDropCatalog.Prepare(provider, items);
        var stone = items.Get(3341);
        Check.True(stone is { Kind: LocalItemKind.Stackable, FirstBagSlot: 121, LastBagSlot: 176 }
            && LocalItemRules.ValidTemplate(stone) && !LocalDungeonDropRules.HasLifetime(stone));
        if (Environment.GetEnvironmentVariable("PRIVATE110_PVF") == pvf)
        {
            LocalDungeonDropRules.ValidateReward(new LocalDungeonDropReward(0, stone) { StackCount = 1 });
            var simple = LocalDungeonCatalog.GrandineStonePlacements(provider.ReadText("map/grandine/42003.map", 1024 * 1024));
            bool distinct = simple.Any(s => s.Code == 20151);
            Check.True(simple.SequenceEqual(distinct
                ? new LocalGrandinePlacement[] { new(10673, 0), new(20151, 1), new(20152, 2), new(20153, 3) }
                : new LocalGrandinePlacement[] { new(10673, 0), new(10673, 1), new(10673, 2), new(10673, 3) }));
            var mixed = LocalDungeonCatalog.GrandineStonePlacements(provider.ReadText("map/cataclysm/act9/grandine_station_a/53221_3208_n3.map", 1024 * 1024));
            Check.True(mixed.SequenceEqual(new LocalGrandinePlacement[] { new(10674, 1), new(distinct ? 20157u : 10674u, 2) }));
            foreach (int n in new[] { 1, 2 })
            {
                string script = provider.ReadText($"passiveobject/actionobject/map/powerstation/grandine/magtonium{n}.obj", 8192);
                Check.True(System.Text.RegularExpressions.Regex.IsMatch(script, @"\[reward type\]\s+`\[quest item\]`"));
            }
            var ordinary = dungeons.PreparedDefinitions().First(d => d.Id == 104 && d.QuestConnections.IsEmpty);
            var entry = MakeRun(ordinary.Id, ordinary.Difficulty, ordinary.Start) with { Gate = 19, Definition = ordinary };
            Check.True(LocalDungeonCombatExecutor.CanBatchDeaths(entry), "Grandine ordinary solo combat should batch buffered deaths");
            var whiteLand = dungeons.PreparedDefinitions().First(d => d.Id == 100002950 && d.QuestConnections.IsEmpty);
            Check.True(LocalDungeonCombatExecutor.CanBatchDeaths(entry with { Gate = 324, Definition = whiteLand, Room = whiteLand.Start }));
            var rooms = dungeons.PreparedDefinitions()
                .SelectMany(d => d.Rooms.Where(r => r.GrandineStonePer10000 > 0).Select(r => (d.Id, Room: r))).ToArray();
            Check.True(rooms.Any(row => row.Id == 104));
            Check.True(rooms.Any(row => row.Id == 104 && row.Room.MapId == 42009
                && row.Room.GrandineStones.Any(stone => stone.Code == 10673)));
            Check.True(rooms.All(row => row.Id is 104 or 7136 or 7137 && row.Room.GrandineStonePer10000 == 3000
                && row.Room.PassiveObjectCodes.Any(code => code is 10673 or 10674)
                && (!distinct || row.Room.GrandineStones.Select(s => s.Code).Distinct().Count() == row.Room.GrandineStones.Length)
                && row.Room.PassiveObjectCodes.Where(LocalDungeonCombatRules.IsGrandineStoneCode).Order()
                    .SequenceEqual(row.Room.GrandineStones.Select(stone => stone.Code).Order())));
        }
        var weiyang = new LocalWeiyangDungeonCatalog(provider);
        Check.Equal(18, weiyang.Prepare());
        var jades = weiyang.GetDropResources(18)!.Roles.Single(row => row.Tag == "boss").Groups[0].Entries;
        Check.Equal(135000L, jades.Sum(item => (long)item.Weight));
        Check.Equal(41533L, jades.Where(item => item.ItemId is 400410174 or 400410181).Sum(item => (long)item.Weight));

        Check.Equal(27, epicCatalog.StormCastleRareArtifactCount);
        Check.Equal(12, epicCatalog.StormCastleUniqueArtifactCount);

        var character = new LocalCharacter(1001, 0, "StormVerify", 0, 110, 1700000000, 1,
            new(ImmutableDictionary<string, long>.Empty), 140, 2, 565, 234, 0, 0, Hash)
        {
            Gameplay = new([], new(0, 50, 0, 1, 156, 156, 20261204, 10000, 8000), LocalQuestState.Empty, Initialized: true)
        };

        // 验证风暴幽城普通/冒险与风暴逆鳞每周恢复 DisableClearReward == false，风暴逆鳞普通保持 true
        var castleNm = dungeons.GetForCharacter(340, 400002192u, character, 0, [], 0, 0)!;
        var castleEx = dungeons.GetForCharacter(340, 400002192u, character, 0, [], 1, 0)!;
        var wrathWk = dungeons.GetForCharacter(340, 100003221u, character, 0, [], 0, 0)!;
        var wrathNm = dungeons.GetForCharacter(340, 100003295u, character, 0, [], 0, 0)!;

        Check.Equal(400002192u, castleNm.Id);
        Check.Equal(400002193u, castleEx.Id);
        Check.True(!castleNm.DisableClearReward, "Storm Castle Normal must allow clear reward cards");
        Check.True(!castleEx.DisableClearReward, "Storm Castle Adventure must allow clear reward cards");
        Check.True(!wrathWk.DisableClearReward, "Storm's Wrath Weekly must allow clear reward cards");
        Check.True(wrathNm.DisableClearReward, "Storm's Wrath Normal keeps PVF [disable clear reward]");

        // 验证真实 PVF 下风暴幽城冒险翻牌金币可通过 LocalDungeonCardRewardCatalog + ×25 放大，普通通过 ×20 放大
        var cardCatalog = new LocalDungeonCardRewardCatalog(provider, items);
        cardCatalog.Prepare();
        var castleRun = LocalDungeonState.Empty with
        {
            RunId = Guid.NewGuid(),
            Seed = 42u,
            Phase = LocalDungeonPhase.Ready,
            DungeonCleared = true,
            Definition = castleEx,
            Room = castleEx.Rooms.Single(r => r.X == castleEx.BossX && r.Y == castleEx.BossY),
            Visited = [.. castleEx.Rooms.Select(r => (r.X, r.Y))]
        };
        var baseCard = cardCatalog.Plan(castleRun, 35u, 4);
        var boostedCard = LocalClient110GoldRewards.Apply(castleRun, baseCard)!;
        Check.True(baseCard.Gold > 0 && boostedCard.Gold == baseCard.Gold * LocalClient110GoldRewards.StormCastleAdventureGoldMultiplier);

        var castleNmRun = castleRun with
        {
            Definition = castleNm,
            Room = castleNm.Rooms.Single(r => r.X == castleNm.BossX && r.Y == castleNm.BossY),
            Visited = [.. castleNm.Rooms.Select(r => (r.X, r.Y))]
        };
        var baseNmCard = cardCatalog.Plan(castleNmRun, 35u, 4);
        var boostedNmCard = LocalClient110GoldRewards.Apply(castleNmRun, baseNmCard)!;
        Check.True(baseNmCard.Gold > 0 && boostedNmCard.Gold == baseNmCard.Gold * LocalClient110GoldRewards.StormCastleNormalGoldMultiplier);

        // 验证真实 PVF 下风暴航路同时产出堇青石 + 时间引导石
        var stormLaneRoom = new LocalDungeonRoom(0, 0, 100000218u, [new(109010261u, 135, 3, true)]);
        var stormLaneDef = new LocalDungeonDefinition(100000003u, 96, 0, 0, 0, stormLaneRoom)
        {
            Rooms = [stormLaneRoom],
            Difficulty = 4,
            BasisLevel = 135,
            ResourceHash = Hash
        };
        var stormLaneMaterials = LocalStormLaneMaterialDropCatalog.Prepare(provider, items, [stormLaneDef])!;
        var laneRun = new LocalDungeonState(Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 182, [stormLaneDef.Id], stormLaneDef)
        {
            RunId = Guid.NewGuid(),
            Room = stormLaneRoom,
            ActorFirst = 402
        };
        var laneBossDrops = stormLaneMaterials.Roll(laneRun, 402, stormLaneRoom.Monsters[0]);
        Check.Equal(2, laneBossDrops.Length);
        Check.True(laneBossDrops.Any(d => d.Template?.TemplateId == LocalStormLaneMaterialDropCatalog.Iolite));
        Check.True(laneBossDrops.Any(d => d.Template?.TemplateId == LocalStormLaneMaterialDropCatalog.GuideStone));

        // 验证真实 PVF 下均衡仲裁者 (100003305) GROUP 20300/20301/4/3 池、词条等级 65~75 (普通) / 70~75 (满天平) 与传说 41~70 级
        Check.Equal(55, epicCatalog.ArbitratorCustomEpicCount);
        Check.Equal(134, epicCatalog.ArbitratorWeaponEpicCount);
        Check.Equal(70, epicCatalog.ArbitratorLegendCount);
        Check.Equal(756, epicCatalog.ArbitratorUniqueCount);

        var growth = new Client110GrowthCatalog(provider, items);
        var normalLevels = new HashSet<int>();
        var pityLevels = new HashSet<int>();
        var legendLevels = new HashSet<int>();
        for (int i = 0; i < 600; i++)
        {
            ulong idx = (ulong)i;
            int? nLv = growth.RollDungeonOptionLevel(100003305, 0, isSeon110: false, monsterId: 109016039, rarityCode: 4, arbitratorBalancePity: false, random: bound => (idx * (bound / 600UL + 1UL) + 13UL) % bound);
            int? pLv = growth.RollDungeonOptionLevel(100003305, 0, isSeon110: false, monsterId: 109016039, rarityCode: 4, arbitratorBalancePity: true, random: bound => (idx * (bound / 600UL + 1UL) + 13UL) % bound);
            int? lLv = growth.RollDungeonOptionLevel(100003305, 0, isSeon110: false, monsterId: 109016039, rarityCode: 6, arbitratorBalancePity: false, random: bound => (idx * (bound / 600UL + 1UL) + 7UL) % bound);
            Check.True(nLv is >= 65 and <= 75, $"Normal Arbitrator epic option level out of range: {nLv}");
            Check.True(pLv is >= 70 and <= 75, $"Pity Arbitrator epic option level out of range: {pLv}");
            Check.True(lLv is >= 41 and <= 70, $"Arbitrator legendary option level out of range: {lLv}");
            normalLevels.Add(nLv!.Value);
            pityLevels.Add(pLv!.Value);
            legendLevels.Add(lLv!.Value);
        }
        Check.True(normalLevels.Contains(65) && normalLevels.Contains(74) && normalLevels.Contains(75),
            "Normal Arbitrator epic option levels must span full 65..75 range");
        Check.True(pityLevels.SetEquals([70, 71, 72, 73, 74, 75]),
            "Full-gauge Arbitrator epic option levels must span exact 70..75 range");
        Check.True(legendLevels.Min() >= 41 && legendLevels.Max() <= 70 && legendLevels.Count >= 10,
            "Arbitrator legendary option levels must use PVF group 22 legendary table");

        var arbPillar = new LocalDungeonMonster(LocalDungeonCombatRules.ArbitratorDropDummyCode, 70, 3, true) { HellPhase = 2 };
        var arbRoom = new LocalDungeonRoom(0, 0, 100008765u, [arbPillar]);
        var arbRun = MakeRun(LocalDungeonCombatRules.ArbitratorDungeonId, 0, arbRoom, disableClear: true);
        var realSeen = new HashSet<uint>();
        for (uint s = 1; s <= 120; s++)
        {
            bool pity = s % 15 == 0;
            var drops = epicCatalog.Roll(arbRun with { Seed = s, RunId = Guid.NewGuid() }, 402, arbPillar, false, arbitratorBalancePity: pity);
            Check.True(drops.Length is > 0 and <= LocalDungeonDropRules.MaximumDropsPerDeath);
            var frozen = LocalDungeonDropRules.Freeze(arbRun with { Seed = s, RunId = Guid.NewGuid() }, arbRoom, 402, 1001, drops, growth110: growth, monsterId: (int)arbPillar.Code, arbitratorBalancePity: pity);
            foreach (var g in frozen)
            {
                if (g.Reward.Template is { } tpl)
                {
                    realSeen.Add(tpl.TemplateId);
                    if (g.Reward.Epic110Options is { } opt)
                    {
                        int lv = growth.LevelForExp(opt.OptionExp, isSeon110: tpl.MinimumLevel >= 110);
                        int? rar = growth.InspectEquipmentRarity(tpl.TemplateId);
                        if (rar == 4)
                            Check.True(pity ? lv is >= 70 and <= 75 : lv is >= 65 and <= 75, $"Frozen Arbitrator epic level mismatch: {lv} (pity={pity})");
                        else if (rar == 6)
                            Check.True(lv is >= 41 and <= 70, $"Frozen Arbitrator legend level mismatch: {lv}");
                    }
                }
            }
        }
        Check.True(realSeen.Contains(LocalClient110EpicDropCatalog.DimMistTemplateId));
        Check.True(realSeen.Contains(LocalClient110EpicDropCatalog.MistCoreTemplateId));
        Check.True(realSeen.Contains(LocalClient110EpicDropCatalog.CondensedMistCoreTemplateId));
        Check.True(realSeen.Contains(LocalClient110EpicDropCatalog.GoldenBerylTemplateId));
        Check.True(realSeen.Contains(LocalClient110EpicDropCatalog.WarpedDimensionCubeTemplateId));

        return Task.CompletedTask;
    }

    private static Task ArbitratorDropsAndHellGradeSyncAsync()
    {
        var oldFixedArmor = EpicTemplate(100050001u); // 旧版 105 固定防具（绝不可在均衡仲裁者掉落）
        var arbCustom = EpicTemplate(100061036u);     // 深潜迷航胸甲（GROUP 20300 自定义）
        var arbWeapon = EpicTemplate(104000813u);     // 吞噬本源武器（GROUP 20300 武器池桩）
        var arbLegend = new LocalItemTemplate(100080940u, LocalItemKind.Equipment, 9, 64, 13, 1u, 35, 105, ushort.MaxValue, Hash) { InitialSealed = true, PvfGiftItem = true };
        var arbUnique = new LocalItemTemplate(100070921u, LocalItemKind.Equipment, 9, 64, 13, 1u, 35, 100, ushort.MaxValue, Hash);

        var dimMist = StackTemplate(LocalClient110EpicDropCatalog.DimMistTemplateId, gift: true);
        var mistCore = StackTemplate(LocalClient110EpicDropCatalog.MistCoreTemplateId);
        var condensedMistCore = StackTemplate(LocalClient110EpicDropCatalog.CondensedMistCoreTemplateId, gift: true);
        var goldenBeryl = StackTemplate(LocalClient110EpicDropCatalog.GoldenBerylTemplateId, gift: true);
        var warpedCube = StackTemplate(LocalClient110EpicDropCatalog.WarpedDimensionCubeTemplateId);
        var mutatedCube = StackTemplate(LocalClient110EpicDropCatalog.MutatedDimensionCubeTemplateId);
        var clearCrystal = StackTemplate(LocalClient110EpicDropCatalog.ClearMistCrystal1LockTemplateId);
        var mistCoreBox400 = StackTemplate(LocalClient110EpicDropCatalog.MistCoreBox400TemplateId, gift: true);
        var cardBook = StackTemplate(LocalClient110EpicDropCatalog.WhiteSeaLegendCardBookTemplateId, gift: true);
        var mistTicket = StackTemplate(LocalClient110EpicDropCatalog.MistGearTicketStartId, gift: true);

        var storm = new LocalClient110EpicDropCatalog.StormDropTemplates(
            GoldenBeryl: goldenBeryl,
            CondensedMistCore: condensedMistCore);
        var arb = new LocalClient110EpicDropCatalog.ArbitratorDropTemplates(
            WarpedDimensionCube: warpedCube,
            MutatedDimensionCube: mutatedCube,
            ClearMistCrystal1Lock: clearCrystal,
            MistCoreBox400: mistCoreBox400,
            WhiteSeaLegendCardBook: cardBook,
            CustomEpics: [arbCustom],
            WeaponEpics: [arbWeapon],
            Legends: [arbLegend],
            Uniques: [arbUnique]);

        var catalog = LocalClient110EpicDropCatalog.Parse(
            fixedEpics: [oldFixedArmor],
            customEpics: [arbCustom],
            mistGearTickets: [mistTicket],
            dimMist: dimMist,
            mistCore: mistCore,
            storm: storm,
            arbitrator: arb);

        var pillar = new LocalDungeonMonster(LocalDungeonCombatRules.ArbitratorDropDummyCode, 70, 3, true) { HellPhase = 2 };
        var room = new LocalDungeonRoom(0, 0, 100008765u, [pillar]);
        var baseRun = MakeRun(LocalDungeonCombatRules.ArbitratorDungeonId, 0, room, disableClear: true);

        int rCount = 0, srCount = 0, ssrCount = 0;
        int customDrops = 0, weaponDrops = 0;
        var seenIds = new HashSet<uint>();

        for (uint seed = 1; seed <= 1000; seed++)
        {
            var run = baseRun with { Seed = seed, RunId = Guid.NewGuid() };
            var plan = LocalArbitratorGaugeRules.PlanPillarOutcome(seed, arbitratorPity: false);
            var drops = catalog.Roll(run, 402, pillar, false, arbitratorBalancePity: false);
            Check.True(drops.Length <= LocalDungeonDropRules.MaximumDropsPerDeath);
            foreach (var d in drops)
            {
                LocalDungeonDropRules.ValidateReward(d);
                if (d.Template is { } t)
                {
                    seenIds.Add(t.TemplateId);
                    Check.True(t.TemplateId != oldFixedArmor.TemplateId, "Arbitrator pillar must never drop legacy 105 fixed armor");
                }
            }

            // 稀薄迷雾必掉 6~9
            var dim = drops.Single(d => d.Template?.TemplateId == dimMist.TemplateId);
            Check.True(dim.StackCount is >= 6 and <= 9);

            int epicCount = drops.Count(d => d.Template?.TemplateId == arbCustom.TemplateId || d.Template?.TemplateId == arbWeapon.TemplateId);
            int customCount = drops.Count(d => d.Template?.TemplateId == arbCustom.TemplateId);
            customDrops += customCount;
            weaponDrops += drops.Count(d => d.Template?.TemplateId == arbWeapon.TemplateId);

            // 光效与实际出货 100% 同步
            if (plan.HellGrade == 0)
            {
                rCount++;
                Check.Equal(0, epicCount);
            }
            else if (plan.HellGrade == 3)
            {
                srCount++;
                Check.Equal(1, epicCount);
            }
            else
            {
                Check.Equal((byte)6, plan.HellGrade);
                ssrCount++;
                Check.True(customCount >= 1, "Ordinary SSR must guarantee at least 1 custom epic");
                bool hasHighBonus = drops.Any(d => d.Template?.TemplateId is
                    LocalClient110EpicDropCatalog.ClearMistCrystal1LockTemplateId
                    or LocalClient110EpicDropCatalog.MistCoreBox400TemplateId
                    or LocalClient110EpicDropCatalog.WhiteSeaLegendCardBookTemplateId
                    or LocalClient110EpicDropCatalog.MistGearTicketStartId);
                Check.True(epicCount >= 2 || hasHighBonus, "Ordinary SSR must guarantee either double epic or high-value bonus");
            }
        }

        // 统计分布合理且全套 GROUP 20301/4/3 均可命中
        Check.True(rCount > 180 && srCount > 500 && ssrCount > 100, $"Unexpected R/SR/SSR counts: {rCount}/{srCount}/{ssrCount}");
        Check.True(customDrops > weaponDrops * 3, $"Custom epics must dominate over weapons: custom={customDrops}, weapon={weaponDrops}");
        foreach (uint expectedId in new uint[]
        {
            arbCustom.TemplateId, arbWeapon.TemplateId, arbLegend.TemplateId, arbUnique.TemplateId,
            dimMist.TemplateId, mistCore.TemplateId, condensedMistCore.TemplateId, goldenBeryl.TemplateId,
            warpedCube.TemplateId, mutatedCube.TemplateId, clearCrystal.TemplateId,
            mistCoreBox400.TemplateId, cardBook.TemplateId, mistTicket.TemplateId
        })
        {
            Check.True(seenIds.Contains(expectedId), $"Arbitrator 1000-run sample never hit template {expectedId}");
        }

        // 天平蓄满（>=100）：任何 seed 恒为 SSR(6) 且必保底至少 1 件自定义史诗
        for (uint seed = 1; seed <= 50; seed++)
        {
            Check.Equal((byte)6, LocalArbitratorGaugeRules.HellGrade(seed, arbitratorPity: true));
            var pityDrops = catalog.Roll(baseRun with { Seed = seed, RunId = Guid.NewGuid() }, 402, pillar, false, arbitratorBalancePity: true);
            Check.Equal(arbCustom.TemplateId, pityDrops[^1].Template?.TemplateId);
            Check.True(pityDrops.Length <= LocalDungeonDropRules.MaximumDropsPerDeath);
        }

        return Task.CompletedTask;
    }
}
