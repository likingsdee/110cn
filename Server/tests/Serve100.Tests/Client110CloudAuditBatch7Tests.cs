using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110CloudAuditBatch7Tests
{
    private static readonly string SampleHash = new('B', 64);
    private const string Client110PvfPath = @"C:\Games\110CN\110CN\Script.pvf";
    private const string Client110ProfilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";

    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        if(Environment.GetEnvironmentVariable("S9A1_SERIA_PVF_DIR") is {Length:>0} dir)
            yield return ("110CN Seria candidate pet boxes, beads and avatar drill",()=>SeriaCandidate(dir));
        yield return ("P0-1A C160 110CN DrawUpgrade allows non-PvfGiftItem ordinary equipment while 100-cap stays strict", GiftUpgrade110OrdinaryEquipment);
        yield return ("P0-1B C160 110CN SetDisjointInstanceType allows nested stackable boxes while 100-cap stays strict", GiftRestriction110NestedStackable);
        yield return ("P0-1C C160 19B/24B low-ID avatar ability=0 frame preserves exact selection candidate without mis-trim", GiftSelection19BLowIdAbilityZero);
        yield return ("P0-2 C64 death countdown allows any 110CN revival coin SKU (e.g. 100003) while 100-cap stays 100004-only", DeathCountdownAnyRevivalCoinSku);
        yield return ("P1-3 C1421 BUFF registration supports personal cargo list=2 across domain and N1360 packet", BuffRegistrationPersonalCargoList2);
        yield return ("P1-4 C897 HP/MP recovery allows cleared dungeon on 110CN while 100-cap stays strict", HpMpRecoveryClearedAndLateExit);
        yield return ("P2-5 C43 110CN stale low-16bit SceneSlot pickup detected cleanly without missing-death-receipt error", StaleSceneSlotPickupSilentReject);
        yield return ("Real 110CN Script.pvf integration: 100003 coin SKU, 490026345 +10/+5 weapon box, 490033822 -> 490033928 one-shot chain", RealClient110PvfIntegration);
    }

    private static LocalAccountSnapshot CreateAccount(LocalEntryPhase phase = LocalEntryPhase.TownReady, byte level = 110, LocalAccountPremium? premium = null)
    {
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261207, 10000, 8000);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(12, 10, 0)],
            Progression: progression,
            Quests: new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        var character = new LocalCharacter(
            Id: 49, StorageSlot: 0, Name: "Batch7Hero", Job: 0, Level: level,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: 39, Area: 0, X: 200, Y: 200, Direction: 0, State: 0,
            StoredResourceHash: SampleHash)
        { Gameplay = profile };
        return new LocalAccountSnapshot("cloud:77", Guid.NewGuid(), 1, phase, [character], character)
        {
            AssetRevision = 1,
            Cera = 100000,
            Premium = premium ?? LocalAccountPremium.Empty
        };
    }

    private static LocalAssetsSnapshot MakeAssets(LocalAccountSnapshot account, ImmutableArray<LocalItemAsset> items, long cera = 100000, long coin = 0, ushort personalCargo = 152)
        => new(account.OwnerGuid, account.Epoch, account.Selected!.Id, 1, [])
        {
            Items = items,
            Cera = cera,
            Coin = coin,
            Premium = account.Premium,
            BagExpansion = 24,
            PersonalCargoCapacity = personalCargo,
            AccountRevision = 1
        };

    private static CommandContext MakeContext(LocalAccountSnapshot account, LocalAssetsSnapshot assets, LocalDungeonState? run = null)
    {
        var states = ImmutableDictionary<Type, IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot), account)
            .Add(typeof(LocalAssetsSnapshot), assets);
        if (run is not null)
            states = states.Add(typeof(LocalDungeonState), run);
        return new CommandContext(account.OwnerGuid, new(true, 0, null, states));
    }

    private static LocalItemTemplate StackableTemplate(uint id, ushort first = 65, ushort last = 120)
        => new(id, LocalItemKind.Stackable, first, last, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, SampleHash)
        {
            PvfGiftItem = true
        };

    private static LocalItemTemplate WeaponTemplate(uint id, bool pvfGiftItem)
        => new(id, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 1, ushort.MaxValue, SampleHash)
        {
            PvfGiftItem = pvfGiftItem,
            WornSlotIsNative = true
        };

    private static LocalItemTemplate ArmorTemplate(uint id, ushort wornSlot)
        => new(id, LocalItemKind.Equipment, 9, 64, wornSlot, 1, 35, 1, ushort.MaxValue, SampleHash)
        {
            WornSlotIsNative = true
        };

    private static LocalItemAsset MakeAsset(LocalItemTemplate template, byte location, ushort slot, uint count = 1)
        => new(Guid.NewGuid(), template, count, location, slot,
            new LocalItemAttributes(template.Kind == LocalItemKind.Stackable ? 0u : 12345u, template.MaximumDurability),
            ImmutableArray.CreateRange(new byte[119]), []);

    private static Task GiftUpgrade110OrdinaryEquipment()
    {
        var now = new DateTimeOffset(2026, 12, 7, 1, 0, 0, TimeSpan.Zero);
        var account = CreateAccount();
        var boxTpl = StackableTemplate(490026345u);
        var weaponTpl = WeaponTemplate(101011203u, pvfGiftItem: false);
        var boxAsset = MakeAsset(boxTpl, 0, 65, 1);
        var before = MakeAssets(account, [boxAsset]);

        var reward = new LocalGiftBoxReward(weaponTpl.TemplateId, 1, weaponTpl)
        {
            Upgrades = [new LocalGiftUpgrade(10, 100)],
            Forge = 5
        };
        var def110 = new LocalGiftBoxDefinition(boxTpl, 1, [new LocalGiftBoxCategory([reward], [])])
        {
            SetDisjointInstanceType = true,
            SetEpicExchangeInstanceType = true,
            Client110Verified = true
        };

        var plan = LocalGiftBoxRules.Plan(account, before, 65, [new LocalGiftBoxSelection(weaponTpl.TemplateId, 0)], def110, now);
        var granted = LocalItemRules.All(plan.Assets).Single(i => i.Template.TemplateId == weaponTpl.TemplateId);
        Check.Equal((byte)10, granted.Attributes.Reinforcement);
        Check.Equal((byte)5, granted.Attributes.Forge);
        Check.True(granted.Attributes.DisjointRestricted);
        Check.True(granted.Attributes.EpicExchangeInstance);

        var def100 = def110 with { Client110Verified = false };
        Check.Throws<InvalidDataException>(() =>
            LocalGiftBoxRules.Plan(account, before, 65, [new LocalGiftBoxSelection(weaponTpl.TemplateId, 0)], def100, now));
        return Task.CompletedTask;
    }

    private static Task GiftRestriction110NestedStackable()
    {
        var now = new DateTimeOffset(2026, 12, 7, 1, 0, 0, TimeSpan.Zero);
        var account = CreateAccount();
        var outerBoxTpl = StackableTemplate(490033822u);
        var innerBoxTpl = StackableTemplate(490033928u);
        var boxAsset = MakeAsset(outerBoxTpl, 0, 65, 1);
        var before = MakeAssets(account, [boxAsset]);

        var reward = new LocalGiftBoxReward(innerBoxTpl.TemplateId, 1, innerBoxTpl);
        var def110 = new LocalGiftBoxDefinition(outerBoxTpl, 1, [new LocalGiftBoxCategory([reward], []) { Index = 0, SubIndex = 3 }])
        {
            SetDisjointInstanceType = true,
            Client110Verified = true
        };

        var plan = LocalGiftBoxRules.Plan(account, before, 65, [new LocalGiftBoxSelection(innerBoxTpl.TemplateId, 0)], def110, now, categoryIndex: 0, categorySubIndex: 3);
        Check.True(plan.Assets.Items.Any(i => i.Template.TemplateId == innerBoxTpl.TemplateId && i.Count == 1));

        var def100 = def110 with { Client110Verified = false };
        Check.Throws<InvalidDataException>(() =>
            LocalGiftBoxRules.Plan(account, before, 65, [new LocalGiftBoxSelection(innerBoxTpl.TemplateId, 0)], def100, now, categoryIndex: 0, categorySubIndex: 3));
        return Task.CompletedTask;
    }

    private static Task GiftSelection19BLowIdAbilityZero()
    {
        foreach (var (hex, expectedSlot, expectedAvatarId) in new[]
        {
            ("550001000000000069A600000169A600000000", (ushort)85, 42601u),
            ("030001000000000042A100000142A100000000", (ushort)3, 41282u)
        })
        {
            byte[] trimmed19 = Convert.FromHexString(hex);
            byte[] padded24 = [..trimmed19, 0, 0, 0, 0, 0];

            Check.Equal(19, Client110MallGiftPackets.TryGiftBoxUseLength(trimmed19, 8));
            Check.Equal(19, Client110MallGiftPackets.TryGiftBoxUseLength(padded24, 8));

            foreach (var payload in new[] { trimmed19, padded24 })
            {
                var req = Client110MallGiftPackets.ReadGiftBoxUse110(payload);
                Check.Equal(expectedSlot, req.Slot);
                Check.Equal(1u, req.OpenCount);
                Check.True(!req.Random);

                var cmd = new LocalCashPackageOpenCommand(1, req.Slot)
                {
                    RequestOpcode = 160,
                    Category = req.Category,
                    Subcategory = req.Subcategory,
                    Candidates = req.Candidates.Select(c => new LocalGiftBoxRequestChoices(
                        c.Items.Select(id => new LocalGiftBoxSelection(id, 0)).ToImmutableArray(),
                        c.Attributes.Select(a => new LocalGiftBoxAttributeSelection(a.TemplateId, a.Ability)).ToImmutableArray())
                    {
                        Runes = c.Runes.Select(r => new Serve100.Game.LocalGiftBoxRuneSelection(r.TemplateId, r.First, r.Second, r.Third)).ToImmutableArray()
                    }).ToImmutableArray()
                };

                var resolved = LocalGiftBoxRules.ResolveChoices(cmd, expected: 1);
                Check.Equal(1, resolved.Items.Length);
                Check.Equal(expectedAvatarId, resolved.Items[0].TemplateId);
                Check.Equal(1, resolved.Attributes.Length);
                Check.Equal(expectedAvatarId, resolved.Attributes[0].TemplateId);
                Check.Equal((byte)0, resolved.Attributes[0].Ability);
            }
        }
        return Task.CompletedTask;
    }

    private static async Task DeathCountdownAnyRevivalCoinSku()
    {
        var now = new DateTimeOffset(2026, 12, 7, 1, 0, 0, TimeSpan.Zero);
        var account = CreateAccount(LocalEntryPhase.TownReady);
        var deadChar = account.Selected! with
        {
            Gameplay = account.Selected.Gameplay with
            {
                Progression = account.Selected.Gameplay.Progression with { Hp = 0 }
            }
        };
        account = account with { Selected = deadChar, Characters = [deadChar] };
        var assets = MakeAssets(account, [], cera: 100000, coin: 0);

        var room = new LocalDungeonRoom(0, 0, 100008720u, [new(1, 5, 0)]);
        var def = new LocalDungeonDefinition(100003295u, 1, 0, 0, 0, room);
        var run = new LocalDungeonState(
            account.OwnerGuid, account.Epoch, deadChar.Id, LocalDungeonPhase.Ready,
            350, [100003295u], def, 12345)
        {
            RunId = Guid.NewGuid(),
            Room = room,
            InitializedRooms = ImmutableHashSet.Create((room.X, room.Y)),
            Death = new LocalPlayerDeath(200, 200, 1, Stopwatch.GetTimestamp(), "{}"),
            DeathCycle = 1
        };

        var store = new MemoryAssetsStore(assets);
        var catalog = new DeathCoinTestCatalog();
        var executor = new LocalCommerceExecutor(store, catalog, new EmptyTemplatesCatalog(), new TerminalExecutor(), clock: () => now);
        var ctx = MakeContext(account, assets, run);

        // 100-cap default rejects 100003
        var cmd100 = new LocalCashBuyCommand(1, 100003u);
        var eff100 = await executor.ExecuteAsync(cmd100, ctx, default);
        var out100 = (LocalCommerceOutcome)eff100.Outcome!;
        Check.Equal(LocalCommerceStatus.Rejected, out100.Result);
        Check.Equal("Death purchase requires the single countdown revival coin", out100.Reason);

        // 110CN allows 100003 (100 revival coins)
        var cmd110 = new LocalCashBuyCommand(2, 100003u) { AllowAnyDeathRevivalCoinSku = true };
        var eff110 = await executor.ExecuteAsync(cmd110, ctx, default);
        Check.True(eff110.Prepared is not null, "110CN death coin 100003 should prepare");
        var success = (LocalCommerceOutcome)eff110.Prepared!.Success.Outcome!;
        Check.Equal(LocalCommerceStatus.CashBought, success.Result);
        Check.Equal(100L, success.Assets!.Coin);
        Check.Equal(100000L - 7280L, success.Assets.Cera);
        eff110.Prepared.Dispose();

        // 110CN still rejects non-coin commodity during death countdown
        var cmdNonCoin = new LocalCashBuyCommand(3, 999999u) { AllowAnyDeathRevivalCoinSku = true };
        var effNonCoin = await executor.ExecuteAsync(cmdNonCoin, ctx, default);
        var outNonCoin = (LocalCommerceOutcome)effNonCoin.Outcome!;
        Check.Equal(LocalCommerceStatus.Rejected, outNonCoin.Result);
        Check.Equal("Countdown product is not a single revival coin", outNonCoin.Reason);

        // Rejected C160 surfaces OpenedBoxTemplate in LocalCommerceOutcome
        var townAcc = CreateAccount(LocalEntryPhase.TownReady);
        var boxTpl = StackableTemplate(490033822u);
        var townAssets = MakeAssets(townAcc, [MakeAsset(boxTpl, 0, 65, 1)]);
        var townStore = new MemoryAssetsStore(townAssets);
        var townExec = new LocalCommerceExecutor(townStore, catalog, new EmptyTemplatesCatalog(), new TerminalExecutor(), clock: () => now);
        var townCtx = MakeContext(townAcc, townAssets);
        var badBox = await townExec.ExecuteAsync(new LocalCashPackageOpenCommand(9, 65) { RequestOpcode = 160 }, townCtx, default);
        var badBoxOutcome = (LocalCommerceOutcome)badBox.Outcome!;
        Check.Equal(LocalCommerceStatus.Rejected, badBoxOutcome.Result);
        Check.Equal(490033822u, badBoxOutcome.OpenedBoxTemplate);
    }

    private static Task BuffRegistrationPersonalCargoList2()
    {
        var account = CreateAccount();
        var ringTpl = ArmorTemplate(100190001u, wornSlot: 19);
        var cargoRing = MakeAsset(ringTpl, location: 2, slot: 95, count: 1);
        var assets = MakeAssets(account, [cargoRing]);

        var nextChar = LocalBuffRegistrationRules.Plan(
            account, assets, new LocalBuffRegistrationCommand(12, 19, 2, 95), new LocalGameplayRulesTests.SkillsCatalog(), now: 1700000000);
        Check.Equal((ushort)12, nextChar.Gameplay.BuffRegistration!.Skill);
        Check.Equal(cargoRing.InstanceId, nextChar.Gameplay.BuffRegistration.Items[19]);

        var slots = LocalBuffRegistrationRules.Slots(nextChar, assets, now: 1700000000);
        Check.Equal(1, slots.Length);
        Check.Equal((byte)19, slots[0].Part);
        Check.Equal((byte)2, slots[0].List);
        Check.Equal((ushort)95, slots[0].Slot);

        byte[] n1360 = LocalBuffRegistrationPackets.Equipment(
            [new LocalBuffRegistrationWireSlot(19, 2, 95)],
            LocalBuffRegistrationPackets.Client110NoList);
        Check.Equal(191, n1360.Length);
        Check.Bytes([1, 19, 2, 95, 0], n1360[(1 + 19 * 5)..(1 + 20 * 5)]);
        Check.Bytes([0, 12, 50, 255, 255], n1360[(1 + 12 * 5)..(1 + 13 * 5)]);
        return Task.CompletedTask;
    }

    private static Task HpMpRecoveryClearedAndLateExit()
    {
        var now = new DateTimeOffset(2026, 12, 7, 1, 0, 0, TimeSpan.Zero);
        var offer = new LocalPremiumOffer(LocalHpMpRecoveryService.PurchaseType, LocalPremiumRules.Duration, LocalHpMpRecoveryService.SourceHash);
        var premium = LocalHpMpRecoveryService.Extend(LocalAccountPremium.Empty, offer, now);
        var account = CreateAccount(LocalEntryPhase.TownReady, premium: premium);
        var assets = MakeAssets(account, []);
        var room = new LocalDungeonRoom(0, 0, 100008720u, [new(1, 5, 0)]);
        var def = new LocalDungeonDefinition(100003305u, 1, 0, 0, 0, room);
        var clearedRun = new LocalDungeonState(
            account.OwnerGuid, account.Epoch, account.Selected!.Id, LocalDungeonPhase.Ready,
            350, [100003305u], def, 12345)
        {
            RunId = Guid.NewGuid(),
            Room = room,
            InitializedRooms = ImmutableHashSet.Create((room.X, room.Y)),
            DungeonCleared = true
        };

        // 100-cap strict default still throws on cleared run
        Check.Throws<InvalidDataException>(() =>
            LocalHpMpRecoveryRules.Plan(account, assets, clearedRun, now));

        // 110CN AllowCleared succeeds and passes ValidatePlan
        var plan = LocalHpMpRecoveryRules.Plan(account, assets, clearedRun, now, allowCleared: true);
        Check.True(plan.AllowCleared);
        LocalHpMpRecoveryRules.ValidatePlan(account, assets, plan);
        Check.Equal(10000u, plan.Character.Gameplay.Progression.Hp);
        Check.Equal(8000u, plan.Character.Gameplay.Progression.Mp);
        return Task.CompletedTask;
    }

    private static Task StaleSceneSlotPickupSilentReject()
    {
        var account = CreateAccount(LocalEntryPhase.TownReady);
        var room = new LocalDungeonRoom(1, 0, 100008716u, [new(1, 5, 0)]);
        var def = new LocalDungeonDefinition(100003295u, 1, 0, 1, 0, room);
        var activeDrop = new LocalDungeonGroundDrop(
            ObjectKey: (5u << 16) | 1u, RoomX: 1, RoomY: 0, MonsterActor: 5, OwnerActorKey: 1,
            DeathKey: "death:5",
            Reward: new LocalDungeonDropReward(Gold: 500))
        {
            SceneSlot = 1
        };
        var run = new LocalDungeonState(
            account.OwnerGuid, account.Epoch, account.Selected!.Id, LocalDungeonPhase.Ready,
            350, [100003295u], def, 125963621)
        {
            RunId = Guid.NewGuid(),
            Room = room,
            InitializedRooms = ImmutableHashSet.Create((room.X, room.Y)),
            GroundDrops = ImmutableDictionary<uint, LocalDungeonGroundDrop>.Empty.Add(activeDrop.ObjectKey, activeDrop)
        };

        var body = ImmutableArray.CreateRange(new byte[20]);
        var staleDto = new LocalDungeonPickupRequest(2u, 0, 0, 0, 0, 0, 0, 0, 0, body);
        Check.True(Client110DungeonModule.IsStaleClient110SceneSlot(run, staleDto));

        var liveDto = new LocalDungeonPickupRequest(1u, 0, 0, 0, 0, 0, 0, 0, 0, body);
        Check.True(!Client110DungeonModule.IsStaleClient110SceneSlot(run, liveDto));

        var rawDto = new LocalDungeonPickupRequest((5u << 16) | 2u, 0, 0, 0, 0, 0, 0, 0, 0, body);
        Check.True(!Client110DungeonModule.IsStaleClient110SceneSlot(run, rawDto));
        return Task.CompletedTask;
    }

    private static Task SeriaCandidate(string dir)
    {
        using var provider=new PvfResourceProvider(Path.Combine(dir,"Script.pvf"),
            clientProfilePath:Path.Combine(dir,"Client110Profile.json"),budgetPolicy:ResourceBudgetPolicy.Client110);
        var texts=new CommerceResourceTexts(provider);
        var catalog=new LocalCommerceCatalog(provider);
        catalog.Prepare();
        var account=CreateAccount();
        int boxed=0, direct=0;
        for(uint sku=960000;sku<=960690;sku++)
        {
            var box=catalog.ResolveCash(account.Selected!,sku);
            if(sku is not (960163 or >=960572 and <=960613))
            {
                Check.True(box.PetTemplate!=null && box.Count==1 && box.Cera is 980 or 2980, $"Missing pet {sku}");
                direct++;
                continue;
            }
            boxed++;
            Check.True(box.PetTemplate==null && box.Count==1 && box.Cera==980 && box.TemplateId==499950000+sku-960000);
            var definition=catalog.FindGiftBox(box.TemplateId)!;
            var assets=MakeAssets(account,[MakeAsset(definition.Template,0,65,1)]);
            var pet=definition.Categories.Single().Rewards.Single();
            Check.Equal(sku==960163 ? 400990856u : 100330665u-(sku-960572u),pet.TemplateId);
            var opened=LocalGiftBoxRules.Plan(account,assets,65,[new LocalGiftBoxSelection(pet.TemplateId,0)],definition,DateTimeOffset.UtcNow);
            Check.True(opened.Rewards is [{ SpecialProduct.Template.Kind:LocalSpecialItemKind.Pet,Count:1 }]);
        }
        Check.Equal(43,boxed);
        Check.Equal(648,direct);
        var npc=new LocalPvfNpcShopCatalog(texts);
        var script=texts.Text("itemshop/(r)equipmentshop7.shp");
        var products=LocalPvfNpcShopCatalog.ParseProducts(script,0).ToHashSet();
        foreach(long id in Enumerable.Range(499951000,13).Append(7421))
        {
            Check.True(products.Contains(id),$"Missing Seria product {id}");
            Check.True(npc.ReadProduct(id) is { UnitPrice:1,Equipment:false });
            var offer=catalog.ResolveNpc(account.Selected!,2,15,(uint)id);
            Check.True(offer.UnitPrice==1 && offer.Materials.IsEmpty && offer.Purchase==null,$"Unexpected purchase rule {id}");
        }
        var drill=new LocalAvatarDrillCatalog(provider);
        drill.Prepare(0,[]);
        Check.True(drill.GetDrill(7421)!=null);
        if (products.Contains(LocalAvatarDrillRules.ArtifactTicketId))
        {
            var ticket=catalog.ResolveNpc(account.Selected!,2,15,LocalAvatarDrillRules.ArtifactTicketId);
            Check.True(ticket.UnitPrice==1 && ticket.Materials.IsEmpty && ticket.Purchase==null);
            var legacyBoxes=Enumerable.Range(10332757,11).Select(id=>(uint)id).Append(10332910u).ToArray();
            catalog.PrepareGiftBoxes([490029275,..legacyBoxes]);
            var clone=catalog.FindGiftBox(490029275)!;
            var rewards=clone.Categories.SelectMany(c=>c.Rewards).ToArray();
            Check.Equal(136,rewards.Length);
            drill.PrepareArtifactTicket(rewards.Select(r=>r.TemplateId));
            var source=drill.GetDrill(LocalAvatarDrillRules.ArtifactTicketId)!.Source;
            var bought=new LocalPvfItemTemplates(provider).Get(LocalAvatarDrillRules.ArtifactTicketId);
            Check.True(bought!=null && LocalItemRules.SameBoxSourceTemplate(bought,source),"NPC ticket must match C44 source");
            Check.True(LocalItemRules.OrdinaryNew(MakeAsset(bought!,0,65,1)));
            foreach(var reward in rewards)
            {
                var target=drill.GetTarget(reward.TemplateId)!;
                Check.True(target is {Grade:4,Template.InitialAvatarSocketCount:2 or 3},$"Missing grade 4 layout {reward.TemplateId}");
                Check.Equal(target.Template.ResourceHash,reward.SpecialProduct!.Template.ResourceHash);
                Check.Bytes(LocalSpecialAssetsRules.InitialAvatarSockets(target.Template).ToArray(),
                    LocalSpecialAssetsRules.InitialAvatarSockets(reward.SpecialProduct.Template).ToArray());
            }
            var checkedLegacy=new HashSet<uint>();
            foreach(uint box in legacyBoxes)
            {
                var definition=catalog.FindGiftBox(box)!;
                Check.True(definition.SetDisjointInstanceType);
                foreach(var reward in definition.Categories.SelectMany(c=>c.Rewards))
                {
                    var row=MakeAsset(reward.Template!,0,9,1);
                    row=row with {Attributes=row.Attributes with {DisjointRestricted=true}};
                    var rarity=catalog.InspectSalvage(reward.TemplateId)?.Rarity;
                    bool Eligible(LocalItemAsset item)=>LocalSalvageSelection.Eligible(account.Selected!,item,rarity);
                    Check.True(Eligible(row),$"{reward.TemplateId} slot {row.Template.WornSlot} {LocalSalvageSelection.ProtectionReason(account.Selected!,row,rarity)}");
                    Check.True(!LocalSalvageSelection.Eligible(account.Selected!,row));
                    Check.True(!LocalSalvageSelection.Eligible(account.Selected!,row,3));
                    Check.True(Eligible(row with {Template=row.Template with {MinimumLevel=100}}));
                    Check.True(!Eligible(row with {Template=row.Template with {MinimumLevel=105}}));
                    Check.True(!Eligible(row with {Attributes=row.Attributes with {Locked=true}}));
                    Check.True(!Eligible(row with {Attributes=row.Attributes with {Forge=1}}));
                    Check.True(!Eligible(row with {Attributes=row.Attributes with {BanTransportStone=true}}));
                    Check.True(!Eligible(row with {Attributes=row.Attributes with {EpicExchangeInstance=true}}));
                    Check.True(catalog.NpcDisassemblyRewards(reward.TemplateId).Count>0);
                    checkedLegacy.Add(reward.TemplateId);
                }
            }
            Check.Equal(109+74,checkedLegacy.Count);
            // These two legacy weapons also carry an explicit PVF impossible-contents rule.
            Check.True(catalog.InspectSalvage(401010064)==null);
            Check.True(catalog.InspectSalvage(401000070)==null);
        }
        var levels=new LocalGuildGrowthCatalog(provider).Definition.LevelExperience;
        Check.True(levels.Select(l=>(l.Level,(ulong)l.Experience)).SequenceEqual(Client110GuildRules.LevelExperienceTable.Select(l=>(l.Level,l.Exp))));
        var routes=new LocalTownRoutes(provider){RelaxedClient110QuestGates=true};
        routes.Prepare();
        // 验证实际路线，活动阶段的提示不等同于禁止通行。
        var member=account.Selected! with { Level=110,Town=38,Area=0,
            Gameplay=account.Selected!.Gameplay with {Guild=new LocalGuildMembership(1,"测试",1,1)} };
        var outside=new LocalTownPoint(38,0,1510,156,1);
        var hall=new LocalTownPoint(8,0,640,450,1);
        var yard=new LocalTownPoint(8,1,760,106,1);
        Check.True(routes.AllowsTransition(member,outside,hall),"Guild entrance 38/0 -> 8/0");
        Check.True(routes.AllowsTransition(member with {Town=8},hall,yard),"Guild hall 8/0 -> 8/1");
        Check.True(routes.AllowsTransition(member with {Town=8,Area=1},yard,outside),"Guild exit 8/1 -> 38/0");
        return Task.CompletedTask;
    }

    private static Task RealClient110PvfIntegration()
    {
        if (!File.Exists(Client110PvfPath) || !File.Exists(Client110ProfilePath))
            return Task.CompletedTask;

        bool priorDisableFixed = LocalFixedExpirationPolicy.DisableFixedExpirations;
        LocalFixedExpirationPolicy.DisableFixedExpirations = true;
        try
        {
            using var provider = new PvfResourceProvider(Client110PvfPath, clientProfilePath: Client110ProfilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var texts = new CommerceResourceTexts(provider);
            var cashShop = new LocalPvfCashShopCatalog(texts);
            var coins = cashShop.Coins().ToDictionary(c => c.Commodity);
            Check.True(coins.TryGetValue(100003u, out var coin100) && coin100.RevivalCoins && coin100.Count == 100 && coin100.Cera == 7280);
            Check.True(coins.TryGetValue(100004u, out var coin1) && coin1.RevivalCoins && coin1.Count == 1 && coin1.Cera == 100);

            var giftCatalog = new LocalPvfGiftBoxCatalog(texts);
            giftCatalog.Prepare([490026345u, 490033822u, 490033928u]);
            var now = new DateTimeOffset(2026, 12, 7, 1, 0, 0, TimeSpan.Zero);
            var account = CreateAccount();

            // 1) 490026345: 105级本源武器自选礼盒 (+10强化 +5锻造)
            var weaponBoxDef = giftCatalog.Get(490026345u);
            Check.True(weaponBoxDef is not null && weaponBoxDef.Client110Verified, "490026345 should resolve with Client110Verified=true");
            var weaponBefore = MakeAssets(account, [MakeAsset(weaponBoxDef!.Template, 0, 65, 1)]);
            var weaponPlan = LocalGiftBoxRules.Plan(account, weaponBefore, 65, [new LocalGiftBoxSelection(101011203u, 0)], weaponBoxDef, now);
            var katana = LocalItemRules.All(weaponPlan.Assets).Single(i => i.Template.TemplateId == 101011203u);
            Check.Equal((byte)10, katana.Attributes.Reinforcement);
            Check.Equal((byte)5, katana.Attributes.Forge);

            // 2) 490033822: 出血流派优享装备礼盒 (11部位) -> 490033928 (阿修罗) -> OneShotEquipmentBox 11件套
            var bleedOuterDef = giftCatalog.Get(490033822u);
            Check.True(bleedOuterDef is not null && bleedOuterDef.Client110Verified && bleedOuterDef.SetDisjointInstanceType, "490033822 should resolve");
            var bleedBefore = MakeAssets(account, [MakeAsset(bleedOuterDef!.Template, 0, 65, 1)]);
            var bleedOuterPlan = LocalGiftBoxRules.Plan(account, bleedBefore, 65, [new LocalGiftBoxSelection(490033928u, 0)], bleedOuterDef, now, categoryIndex: 0, categorySubIndex: 3);
            var committedOuterAssets = bleedOuterPlan.Assets with
            {
                Items = bleedOuterPlan.Assets.Items.Select(i => i.InstanceId == Guid.Empty ? i with { InstanceId = Guid.NewGuid() } : i).ToImmutableArray()
            };
            var bleedInnerAsset = committedOuterAssets.Items.Single(i => i.Template.TemplateId == 490033928u);

            var bleedInnerDef = giftCatalog.Get(490033928u);
            Check.True(bleedInnerDef is not null && bleedInnerDef.OneShotEquipmentBox, "490033928 should resolve as OneShotEquipmentBox");
            var bleedInnerPlan = LocalGiftBoxRules.Plan(account, committedOuterAssets, bleedInnerAsset.Slot, [], bleedInnerDef!, now);
            Check.Equal(11, bleedInnerPlan.Rewards.Length);
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = priorDisableFixed;
        }
        return Task.CompletedTask;
    }

    private sealed class EmptyTemplatesCatalog : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint templateId) => null;
    }

    private sealed class DeathCoinTestCatalog : ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new InvalidDataException("unused");
        public LocalNpcOffer ResolveDungeonNpc(LocalCharacter character, LocalDungeonDefinition dungeon, LocalDungeonRoom room, uint npc, uint shop, uint template) => throw new InvalidDataException("unused");
        public LocalNpcOffer ResolveSummonedDelilah(LocalCharacter character, LocalDungeonDefinition dungeon, LocalDungeonRoom room, uint template) => throw new InvalidDataException("unused");
        public void RequireNpc(LocalCharacter character, uint npc) { }
        public void RequireSale(LocalCharacter character, uint npc, uint shop) { }
        public void RequireDisassembly(LocalCharacter character, uint npc) { }
        public uint SalePrice(uint templateId) => 0;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint templateId, Random? random = null) => ImmutableDictionary<uint, uint>.Empty;
        public IReadOnlyDictionary<uint, uint> NpcDisassemblyRewards(uint templateId) => ImmutableDictionary<uint, uint>.Empty;
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => commodity switch
        {
            100003u => new LocalCashOffer(100003u, 1u, 100u, 7280u) { RevivalCoins = true },
            100004u => new LocalCashOffer(100004u, 1u, 1u, 100u) { RevivalCoins = true },
            999999u => new LocalCashOffer(999999u, 2600001u, 1u, 500u),
            _ => throw new InvalidDataException("unknown sku")
        };
        public LocalCashPackageOffer ResolvePackage(uint template) => throw new InvalidDataException("unused");
        public LocalAccountCargoDefinition? AccountCargo => null;
    }

    private sealed class TerminalExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => throw new InvalidOperationException("Unexpected fallthrough");
    }

    private sealed class MemoryAssetsStore(LocalAssetsSnapshot initialAssets) : ILocalAssetsStore
    {
        private LocalAssetsSnapshot _assets = initialAssets;
        private sealed class FakeWrite(MemoryAssetsStore owner, LocalAccountSnapshot acc, LocalAssetsSnapshot next) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => acc;
            public LocalAssetsSnapshot ProposedAssets => next;
            public void Commit() { owner._assets = next; }
            public void Dispose() { }
        }

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot acc, CancellationToken token)
            => Task.FromResult(_assets with { Owner = acc.OwnerGuid, Epoch = acc.Epoch, CharacterId = acc.Selected!.Id, Revision = acc.Selected.Revision });
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot acc, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => PrepareGameplayChangeAsync(acc, before, acc.Selected!, next, token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot acc, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
        {
            var nextAssets = next with { Revision = before.Revision + 1, AccountRevision = before.AccountRevision + 1 };
            var nextAcc = LocalAssetsRules.ProposedGameplayAccount(acc, before, nextCharacter, nextAssets);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new FakeWrite(this, nextAcc, nextAssets));
        }
    }
}
