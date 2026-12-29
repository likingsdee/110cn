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
        yield return ("110CN private raid rewards prepare against the release PVF", PrivateRaidResources);
        yield return ("110CN raid gold roll: all six brackets, 100 outcomes, independent equal material draws", RaidGoldRoll);
        yield return ("110CN global 50x ground and card gold leaves Storm Lane on its own 50x path",
            Client110GlobalGoldMultiplierAsync);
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
        yield return ("110CN advanced dungeons drop PVF GROUP 3 (Abyss Fragment) and GROUP 4 (Master of Domain) strictly by difficulty tier",
            AdvancedDungeonsGroup3AndGroup4DropsAsync);
        yield return ("110CN classic and Seon normal dungeon bosses drop PVF-displayed growth/reinforcement materials and high-tier cubes",
            Normal110AndSeonMaterialDropsAsync);
        yield return ("110CN real PVF verifies Storm Castle/Wrath clear-reward restoration, global gold (50x), 39 pet artifacts, Storm Lane Guide Stone and Arbitrator pools/option levels",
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
        const string table = "[special passive object item]\n0 -1 1 3341 3500 1 -1 1 10099777 2500\n[/special passive object item]";
        const string map = "[special passive object]\n16145 353 151 0 0 10673 485 121 0 1 `[item]` 0 1 -1 -1 -1 10673 683 120 0 1 `[item]` 0 1 -1 -1 -1 "
            + "49013 20 42 0 1 `[item]` 1 2 -1 -1 -1 10674 20 42 0 1 `[item]` 0 1 -1 -1 -1\n[/special passive object]";
        foreach (uint id in new uint[] { 104, 7136, 7137 })
            Check.Equal((ushort)3500, LocalDungeonCatalog.GrandineStoneRate(id, table, true));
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
                GrandineStonePer10000 = partial ? (ushort)10000 : (ushort)3500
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

    private static Task Client110GlobalGoldMultiplierAsync()
    {
        Check.Equal(50u, LocalClient110GoldRewards.GoldMultiplier);

        var boss = new LocalDungeonMonster(900001u, 110, 3, true);
        var room = new LocalDungeonRoom(0, 0, 100001u, [boss]);

        (uint Id, uint ExpectedMultiplier)[] boosted =
        [
            (3,50), (104,50), (7136,50), (7137,50), (100002950,50), (100002627,50), (100003306,50),
            (400002192,50), (400002193,50), (100003221,50), (100003220,50), (100003312,50)
        ];
        uint[] unaffected = [0u, 100000003u, 100000139u];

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

    private static Task RaidGoldRoll()
    {
        var table = new Client110RaidMaterials(id => StackTemplate(id));
        Verify(6, LocalRaidMode.Normal, 0, 3, 3, 0, false);
        Verify(6, LocalRaidMode.Hard,   0, 5, 4, 1, true);
        Verify(7, LocalRaidMode.Normal, 0, 2, 2, 0, false);
        Verify(7, LocalRaidMode.Normal, 1, 3, 3, 0, false);
        Verify(7, LocalRaidMode.Normal, 2, 4, 4, 0, true);
        Verify(7, LocalRaidMode.Normal, 3, 5, 4, 1, true);
        Check.Throws<InvalidDataException>(() => table.DrawCards(6,LocalRaidMode.Guide,0,_=>0,out _));
        Check.Throws<InvalidDataException>(() => table.DrawCards(7,LocalRaidMode.Hard,0,_=>0,out _));
        return Task.CompletedTask;

        void Verify(byte raid, LocalRaidMode mode, int tier, uint parts, int draws, uint boxes, bool high)
        {
            for (ulong roll=0; roll<100; roll++)
            {
                int calls=0;
                ulong Next(ulong bound)
                {
                    if (calls++ == 0) { Check.Equal(100UL,bound); return roll; }
                    Check.Equal(3UL,bound);
                    return (ulong)((calls-2)%3);
                }
                var result=table.DrawCards(raid,mode,tier,Next,out var gold);
                Check.Equal(draws+1,calls);
                Check.Equal(roll < (high ? 18UL : 10UL),gold);
                if (gold)
                {
                    var expected = roll < (high ? 10UL : 5UL) ? (10344903u,5u)
                        : roll < (high ? 15UL : 8UL) ? (499911253u,6u) : (3341u,100u);
                    Check.Equal(expected,(result[0].TemplateId,result[0].Count));
                    result=result.RemoveAt(0);
                }
                uint Sum(uint id) => result.SingleOrDefault(r=>r.TemplateId==id)?.Count ?? 0;
                Check.Equal(parts,Sum(10344903));
                Check.Equal(boxes,Sum(499911253));
                Check.Equal(draws==4?80u:40u,Sum(10334653));
                Check.Equal(30u,Sum(10338508));
                Check.Equal(draws>=3?38u:0u,Sum(10336285));
                Check.Equal(1+(int)boxes+Math.Min(draws,3),result.Length);
            }
        }
    }

    private static Task PrivateRaidResources()
    {
        var file = Environment.GetEnvironmentVariable("PRIVATE110_PVF");
        var profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if (string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(profile)) return Task.CompletedTask;
        using var provider = new PvfResourceProvider(file, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var resources = new LocalRaidResourceCatalog(provider);
        var stages = new LocalRaidStageCatalog(provider, resources);
        stages.Prepare();
        var gifts = new LocalPvfGiftBoxCatalog(provider);
        var rewards = LocalRaidSourceRewardCatalog.CreateSourceRewardV1(provider, resources, stages, gifts,
            guaranteedGoldCards: true, materialMultiplier: 10);
        rewards.Prepare();
        foreach (byte raid in new byte[]{6,7})
        foreach (var mode in raid==6?new[]{LocalRaidMode.Normal,LocalRaidMode.Hard,LocalRaidMode.Guide}:new[]{LocalRaidMode.Normal,LocalRaidMode.Guide})
        {
            var source = rewards.Get(raid,mode);
            Check.True(source.UnavailableReason is null,source.UnavailableReason ?? "source");
            if (mode == LocalRaidMode.Guide)
            {
                var materials110 = source.Materials;
                if (rewards.Get(raid).Materials!.FusionRewards)
                {
                    Check.True(materials110?.FusionRewards == true);
                    var guideMember = new LocalRaidRewardMember("test",1,0,110,1);
                    uint ordinary = raid == 6 ? 10316031u : 490021192u;
                    uint account = raid == 6 ? 10316032u : 490021193u;
                    Check.Equal(2, source.Phases.Length);
                    foreach (var stage in source.Phases)
                    {
                        var pool = stage.Pools.Single(p => p.Rows[0].Channel == "squad_item");
                        foreach (var row in pool.Rows)
                        foreach (uint roll in new uint[]{0,1,2})
                        {
                            var def = rewards.GetBooster(row.BoosterId);
                            ulong Next(ulong n) => roll % n;
                            var original = LocalGiftBoxRules.DrawRaidRewards(guideMember,def,NpcPurchaseTests.Now,Next);
                            var guide = materials110!.DrawMaterials(raid,mode,stage.StageIndex,0,guideMember,def,NpcPurchaseTests.Now,Next);
                            Check.Equal(1u,guide.Single(x=>x.TemplateId==ordinary).Count);
                            Check.Equal(stage.StageIndex==0?0u:1u+roll,guide.SingleOrDefault(x=>x.TemplateId==account)?.Count??0u);
                            bool Other(LocalGiftBoxReward x) => x.TemplateId!=ordinary&&x.TemplateId!=account;
                            Check.True(guide.Where(Other).SequenceEqual(original.Where(Other)));
                        }
                        foreach (var other in stage.Pools.Where(p=>p!=pool).SelectMany(p=>p.Rows))
                            Check.True(rewards.GetBooster(other.BoosterId).RandomPools.SelectMany(x=>x.Entries)
                                .All(e=>e.Reward.TemplateId!=ordinary&&e.Reward.TemplateId!=account
                                    &&e.Reward.TemplateId is not (10344903 or 499911253 or 3341 or 10334653 or 10338508 or 10336285)));
                    }
                }
                else Check.True(materials110 is null);
                continue;
            }
            Check.True(source.Materials is not null);
            var materials = source.Materials!;
            var member = new LocalRaidRewardMember("test",1,0,110,1);
            foreach (var phase in source.Phases)
            foreach (var pool in phase.Pools.Where(p=>p.Rows[0].Channel=="squad_item"))
            foreach (var row in pool.Rows)
            {
                var definition = rewards.GetBooster(row.BoosterId);
                foreach (bool high in new[]{false,true})
                {
                    var original = materials.DrawMaterials(raid,mode,0,0,member,definition,NpcPurchaseTests.Now,n=>high?n-1:0);
                    foreach (int chaos in raid==6 ? new[]{0} : new[]{0,1,2,3})
                    {
                        var drawn = materials.DrawMaterials(raid,mode,phase.StageIndex,chaos,member,definition,NpcPurchaseTests.Now,n=>high?n-1:0);
                        bool crystal = !materials.FusionRewards && mode==LocalRaidMode.Hard && phase.StageIndex==1;
                        Check.Equal(crystal?3:2,drawn.Length);
                        Check.True(drawn.All(i=>i.Template is { Kind: LocalItemKind.Stackable } && i.Count>0));
                        uint id=raid==6?10316031u:490021192u;
                        uint bound=raid==6?10316032u:490021193u;
                        uint extra = !materials.FusionRewards || phase.StageIndex==0 ? 0u :
                            raid==6 ? (mode==LocalRaidMode.Hard?15u:5u) : (uint)chaos*4;
                        Check.Equal(original.Single(i=>i.TemplateId==id).Count+extra,drawn.Single(i=>i.TemplateId==id).Count);
                        Check.Equal(original.Single(i=>i.TemplateId==bound).Count,drawn.Single(i=>i.TemplateId==bound).Count);
                        if(crystal)Check.True(drawn.Any(i=>i.TemplateId==490018223 && i.Count is >=40 and <=60));
                    }
                }
            }
            Check.Throws<InvalidDataException>(() => materials.DrawCards(raid,LocalRaidMode.Guide,0,_=>0,out _));
            if (materials.FusionRewards)
            {
                var full=materials.DrawCards(raid,mode,3,n=>n==100?0UL:2UL,out bool gold);
                Check.True(gold&&full[0].TemplateId==10344903&&full[0].Count==5);
                Check.True(full.All(r=>r.Template is { Kind:LocalItemKind.Stackable } && r.TemplateId is not (10342929 or 10342931)));
                Check.Equal(raid==6 && mode==LocalRaidMode.Normal ? 114u:152u,full.Single(i=>i.TemplateId==10336285).Count);
            }
            else
            {
                var card=materials.DrawCards(raid,mode,3,_=>99,out _).Single();
                Check.Equal(raid==6?10342929u:10344903u,card.TemplateId);
            }
        }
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
            Check.True(rooms.All(row => row.Id is 104 or 7136 or 7137 && row.Room.GrandineStonePer10000 == 3500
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
        Check.True(baseCard.Gold > 0 && boostedCard.Gold == baseCard.Gold * LocalClient110GoldRewards.GoldMultiplier);

        var castleNmRun = castleRun with
        {
            Definition = castleNm,
            Room = castleNm.Rooms.Single(r => r.X == castleNm.BossX && r.Y == castleNm.BossY),
            Visited = [.. castleNm.Rooms.Select(r => (r.X, r.Y))]
        };
        var baseNmCard = cardCatalog.Plan(castleNmRun, 35u, 4);
        var boostedNmCard = LocalClient110GoldRewards.Apply(castleNmRun, baseNmCard)!;
        Check.True(baseNmCard.Gold > 0 && boostedNmCard.Gold == baseNmCard.Gold * LocalClient110GoldRewards.GoldMultiplier);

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

        // 验证真实 PVF 的 [difficulty dropitem group list] 多组解析与高级本 GROUP 3/4 掉落
        var definitions = dungeons.PreparedDefinitions();
        var noblesseSemi = definitions.First(d => d.Id == 100003315u && d.QuestConnections.IsEmpty);
        Check.True(noblesseSemi.DifficultyDropGroupIds.Length >= 3, "Noblesse Semi must expose at least 3 difficulty drop group slots");
        Check.True(!noblesseSemi.DifficultyDropGroupIds[0].Contains(3) && !noblesseSemi.DifficultyDropGroupIds[0].Contains(4),
            "Noblesse Semi Normal (d0) must not contain PVF GROUP 3 or GROUP 4");
        Check.True(noblesseSemi.DifficultyDropGroupIds[1].Contains(3) && noblesseSemi.DifficultyDropGroupIds[1].Contains(4),
            "Noblesse Semi Adventure (d1) must contain PVF GROUP 3 and GROUP 4");
        Check.True(noblesseSemi.DifficultyDropGroupIds[2].Contains(3) && noblesseSemi.DifficultyDropGroupIds[2].Contains(4),
            "Noblesse Semi Hero (d2) must contain PVF GROUP 3 and GROUP 4");

        var solidaris = definitions.First(d => d.Id == 100003318u && d.QuestConnections.IsEmpty);
        Check.True(solidaris.DifficultyDropGroupIds.Length >= 3);
        for (int slot = 0; slot < 3; slot++)
        {
            Check.True(solidaris.DifficultyDropGroupIds[slot].Contains(3) && solidaris.DifficultyDropGroupIds[slot].Contains(4),
                $"Solidaris difficulty slot {slot} must contain PVF GROUP 3 and GROUP 4");
        }

        var lv100Dungeon = definitions.First(d => d.Id == 100002975u && d.QuestConnections.IsEmpty);
        Check.True(lv100Dungeon.DifficultyDropGroupIds.Length >= 2);
        foreach (int expectedGroup in new[] { 9001, 10000, 10002, 8001 })
            Check.True(lv100Dungeon.DifficultyDropGroupIds[1].Contains(expectedGroup),
                $"Lv100 dungeon 100002975 d1 must preserve all multi-group IDs (missing {expectedGroup})");

        var queenBoss = new LocalDungeonMonster(109015855u, 140, 3, true);
        var noblesseRoom = new LocalDungeonRoom(0, 0, 100008001u, [queenBoss]);
        var semiD0Run = MakeRun(noblesseSemi.Id, 0, noblesseRoom) with { Definition = noblesseSemi with { Difficulty = 0 } };
        var semiD1Run = MakeRun(noblesseSemi.Id, 1, noblesseRoom) with { Definition = noblesseSemi with { Difficulty = 1 } };
        int realSemiD0G34 = 0, realSemiD1G3 = 0, realSemiD1G4 = 0;
        for (uint s = 1; s <= 160; s++)
        {
            foreach (var r in epicCatalog.Roll(semiD0Run with { Seed = s, RunId = Guid.NewGuid() }, 402, queenBoss, false))
            {
                if (r.Template is { Kind: LocalItemKind.Equipment } t && (t.MinimumLevel == 100 || (t.MinimumLevel == 105 && growth.InspectEquipmentRarity(t.TemplateId) == 6)))
                    realSemiD0G34++;
            }
            foreach (var r in epicCatalog.Roll(semiD1Run with { Seed = s, RunId = Guid.NewGuid() }, 402, queenBoss, false))
            {
                if (r.Template is { Kind: LocalItemKind.Equipment } t)
                {
                    if (t.MinimumLevel == 100 && growth.InspectEquipmentRarity(t.TemplateId) == 3) realSemiD1G3++;
                    else if (t.MinimumLevel == 105 && growth.InspectEquipmentRarity(t.TemplateId) == 6) realSemiD1G4++;
                }
            }
        }
        Check.Equal(0, realSemiD0G34);
        Check.True(realSemiD1G3 > 0, "Real PVF Noblesse Semi Adventure boss must drop GROUP 3 (Abyss Fragment)");
        Check.True(realSemiD1G4 > 0, "Real PVF Noblesse Semi Adventure boss must drop GROUP 4 (Master of Domain)");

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

    private static Task AdvancedDungeonsGroup3AndGroup4DropsAsync()
    {
        var fixedEpic = EpicTemplate(100050001u);
        var customEpic = EpicTemplate(100061036u);
        var group3Unique = new LocalItemTemplate(100070921u, LocalItemKind.Equipment, 9, 64, 13, 1u, 35, 100, ushort.MaxValue, Hash);
        var group4Legend = new LocalItemTemplate(100080940u, LocalItemKind.Equipment, 9, 64, 13, 1u, 35, 105, ushort.MaxValue, Hash) { InitialSealed = true, PvfGiftItem = true };

        var catalog = LocalClient110EpicDropCatalog.Parse(
            fixedEpics: [fixedEpic],
            customEpics: [customEpic],
            arbitrator: new LocalClient110EpicDropCatalog.ArbitratorDropTemplates(
                Legends: [group4Legend],
                Uniques: [group3Unique]));

        static (int g3, int g4) Sample(LocalClient110EpicDropCatalog cat, uint dungeonId, byte diff, LocalDungeonMonster monster, int runs = 250)
        {
            var room = new LocalDungeonRoom(0, 0, 100008001u, [monster]);
            var baseRun = MakeRun(dungeonId, diff, room);
            int g3 = 0, g4 = 0;
            for (uint seed = 1; seed <= runs; seed++)
            {
                var drops = cat.Roll(baseRun with { Seed = seed, RunId = Guid.NewGuid() }, 402, monster, false);
                Check.True(drops.Length <= LocalDungeonDropRules.MaximumDropsPerDeath);
                foreach (var d in drops)
                {
                    LocalDungeonDropRules.ValidateReward(d);
                    if (d.Template?.TemplateId == 100070921u) g3++;
                    else if (d.Template?.TemplateId == 100080940u) g4++;
                }
            }
            return (g3, g4);
        }

        var boss = new LocalDungeonMonster(109015855u, 140, 3, true);
        var midLord = new LocalDungeonMonster(109015863u, 140, 2, true);

        // 贵族机要：暮色 / 贵族机要 / 毁坏的寂静城：普通(d0)不出 GROUP 3/4，冒险(d1)/勇士(d2)产出
        foreach (uint advId in new[] { 100003315u, 400001978u, 100002627u })
        {
            var d0 = Sample(catalog, advId, 0, boss);
            Check.Equal(0, d0.g3);
            Check.Equal(0, d0.g4);

            var d1 = Sample(catalog, advId, 1, boss);
            Check.True(d1.g3 > 5 && d1.g4 > 5, $"Advanced dungeon {advId} d1 boss must drop GROUP 3 & GROUP 4");

            var d2 = Sample(catalog, advId, 2, boss);
            Check.True(d2.g3 > 10 && d2.g4 > 10, $"Advanced dungeon {advId} d2 boss must drop GROUP 3 & GROUP 4");
        }

        // 贵族机要：暮色 4 个中途领主在 d0 不出 GROUP 3/4，在 d1/d2 可出
        var semiMidD0 = Sample(catalog, 100003315u, 0, midLord);
        Check.Equal(0, semiMidD0.g3);
        Check.Equal(0, semiMidD0.g4);
        var semiMidD2 = Sample(catalog, 100003315u, 2, midLord, runs: 400);
        Check.True(semiMidD2.g3 > 3 && semiMidD2.g4 > 5, "Noblesse Semi d2 mid-lord must drop GROUP 3 & GROUP 4");

        // 机械七战神 / 白云溪谷 / 索利达里斯：普通(d0)起即支持 GROUP 3/4
        foreach (uint allTierId in new[] { 400001392u, 100003312u, 100003318u })
        {
            var d0 = Sample(catalog, allTierId, 0, boss);
            Check.True(d0.g3 > 3 && d0.g4 > 5, $"Advanced dungeon {allTierId} d0 boss must drop GROUP 3 & GROUP 4");
        }

        return Task.CompletedTask;
    }

    private static Task Normal110AndSeonMaterialDropsAsync()
    {
        var fixedEpic = EpicTemplate(100050001u);
        var customEpic = EpicTemplate(100061036u);
        var beryl = StackTemplate(LocalClient110EpicDropCatalog.BerylTemplateId);
        var harmonious = StackTemplate(LocalClient110EpicDropCatalog.HarmoniousCrystalTemplateId);
        var goldenBeryl = StackTemplate(LocalClient110EpicDropCatalog.GoldenBerylTemplateId, gift: true);
        var darkEye = StackTemplate(LocalClient110EpicDropCatalog.DarkEyeBatteryTemplateId);
        var dimMist = StackTemplate(LocalClient110EpicDropCatalog.DimMistTemplateId, gift: true);
        var mistCore = StackTemplate(LocalClient110EpicDropCatalog.MistCoreTemplateId);
        var warpedCube = StackTemplate(LocalClient110EpicDropCatalog.WarpedDimensionCubeTemplateId);

        var catalog = LocalClient110EpicDropCatalog.Parse(
            fixedEpics: [fixedEpic],
            customEpics: [customEpic],
            darkEyeBattery: darkEye,
            dimMist: dimMist,
            mistCore: mistCore,
            storm: new LocalClient110EpicDropCatalog.StormDropTemplates(
                Beryl: beryl,
                HarmoniousCrystal: harmonious,
                GoldenBeryl: goldenBeryl),
            arbitrator: new LocalClient110EpicDropCatalog.ArbitratorDropTemplates(
                WarpedDimensionCube: warpedCube));

        var boss = new LocalDungeonMonster(109015900u, 140, 3, true);
        var room = new LocalDungeonRoom(0, 0, 100008001u, [boss]);

        // 110 经典普通图（白色大地 100002950）：Boss 必掉炉岩核 + 协调结晶体 + 金绿柱石（+ 储能器）
        var classicDrops = catalog.Roll(MakeRun(100002950u, 1, room), 402, boss, false);
        foreach (var d in classicDrops) LocalDungeonDropRules.ValidateReward(d);
        Check.True(classicDrops.Single(d => d.Template?.TemplateId == beryl.TemplateId).StackCount is >= 4 and <= 6);
        Check.True(classicDrops.Single(d => d.Template?.TemplateId == harmonious.TemplateId).StackCount is >= 3 and <= 5);
        Check.True(classicDrops.Single(d => d.Template?.TemplateId == goldenBeryl.TemplateId).StackCount is >= 2 and <= 3);

        // 110 仙界普通图（白云灯塔 100003306）：Boss 必掉稀薄迷雾 + 迷雾核 + 炉岩核 + 协调结晶体 + 金绿柱石
        int seonD0Cube = 0, seonD4Cube = 0;
        for (uint seed = 1; seed <= 120; seed++)
        {
            var d0 = catalog.Roll(MakeRun(100003306u, 0, room) with { Seed = seed, RunId = Guid.NewGuid() }, 402, boss, false);
            Check.True(d0.Any(r => r.Template?.TemplateId == dimMist.TemplateId));
            Check.True(d0.Any(r => r.Template?.TemplateId == mistCore.TemplateId));
            Check.True(d0.Any(r => r.Template?.TemplateId == beryl.TemplateId));
            Check.True(d0.Any(r => r.Template?.TemplateId == harmonious.TemplateId));
            Check.True(d0.Any(r => r.Template?.TemplateId == goldenBeryl.TemplateId));
            if (d0.Any(r => r.Template?.TemplateId == warpedCube.TemplateId)) seonD0Cube++;

            var d4 = catalog.Roll(MakeRun(100003306u, 4, room) with { Seed = seed, RunId = Guid.NewGuid() }, 402, boss, false);
            if (d4.Any(r => r.Template?.TemplateId == warpedCube.TemplateId)) seonD4Cube++;
        }
        Check.Equal(0, seonD0Cube);
        Check.True(seonD4Cube > 3, "Seon Slayer (d4) normal dungeon boss must roll Warped Dimension Cube");

        return Task.CompletedTask;
    }
}
