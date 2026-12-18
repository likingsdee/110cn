using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class BugfixRegressionTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Pet evolution catalog parses both item-change and change-creature stones", PetEvolutionCatalogContract);
        yield return ("Pet evolution rules evolve both bag and worn pets and reject invalid targets", PetEvolutionRulesContract);
        yield return ("Quest catalog accepts mission gold reward, meet-npc subtype 1, selectable rewards, and 3-arg clear condition", QuestCatalogContract);
        yield return ("Enchantress broom qualification, title unseal on equip, weapon clone avatar, and epic converter", Batch2To5Contract);
        yield return ("Artifact core preserves quality seed and absolute lifetime", ArtifactCoreContract);
        yield return ("Epic converter reads keyed native output weights and complete source expiry", EpicConverterResourceContract);
        yield return ("Title count-one equip unseals through atomic save and native unequip", TitleCountedEquipContract);
    }

    private static Task PetEvolutionCatalogContract()
    {
        string hash = new('B', 64);
        string itemChange = """
            [name]
            `九霄骑士宠物进化石`
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[waste]` 0
            [action type]
            `[item change]`
            [/action type]
            [transformation input]
            1 400990573
            [/transformation input]
            [transformation output]
            1 400990575 1000
            [/transformation output]
            [transformation input]
            2 400990574
            [/transformation input]
            [transformation output]
            2 400990576 1000
            [/transformation output]
            """;
        var def1 = LocalPetEvolutionCatalog.ParseSource(490708637, itemChange, hash);
        Check.True(def1.ResetLevel);
        Check.Equal(400990575u, def1.Replacements[400990573]);
        Check.Equal(400990576u, def1.Replacements[400990574]);

        string changeCreature = """
            [name]
            `九霄骑士宠物进化石[日]`
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[etc]` 0
            [action type]
            `[change creature]`
            [/action type]
            [action type]
            `[change creature]` -1 -1 2 0
            [/action type]
            [stackable action limit indexes]
            400990573 400990574
            [/stackable action limit indexes]
            [stackable action result limit indexes]
            0 400990575 25000
            [/stackable action result limit indexes]
            """;
        var def2 = LocalPetEvolutionCatalog.ParseSource(490708782, changeCreature, hash);
        Check.True(!def2.ResetLevel);
        Check.Equal(400990575u, def2.Replacements[400990573]);
        Check.Equal(400990575u, def2.Replacements[400990574]);
        return Task.CompletedTask;
    }

    private sealed class StubPetEvolutionCatalog(LocalPetEvolutionDefinition def, Dictionary<uint, LocalPetEvolutionTarget> targets) : ILocalPetEvolutionCatalog
    {
        public LocalPetEvolutionDefinition? GetEvolution(uint id) => id == def.Source.TemplateId ? def : null;
        public LocalPetEvolutionTarget? GetTarget(uint id) => targets.GetValueOrDefault(id);
    }

    private static async Task PetEvolutionRulesContract()
    {
        var f = await QuestCinematicTests.Fixture.Create("pet-evolution");
        string hash = new('C', 64);
        string stoneText = """
            [name]
            `九霄骑士宠物进化石`
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[waste]` 0
            [action type]
            `[item change]`
            [/action type]
            [transformation input]
            1 400990573
            [/transformation input]
            [transformation output]
            1 400990575 1000
            [/transformation output]
            """;
        var def = LocalPetEvolutionCatalog.ParseSource(490708637, stoneText, hash);
        var inputPet = SpecialAssetsTests.Template(LocalSpecialItemKind.Pet, id: 400990573) with { ResourceHash = hash };
        var outputPet = SpecialAssetsTests.Template(LocalSpecialItemKind.Pet, id: 400990575) with { ResourceHash = hash };
        var catalog = new StubPetEvolutionCatalog(def, new()
        {
            [400990573] = new(inputPet, "日光守卫者克利"),
            [400990575] = new(outputPet, "九霄守卫者克利")
        });

        var character = f.Account.Selected!;
        var profile = LocalSpecialAssetsRules.PlanGrant(character.Gameplay, [LocalGiftSpecialRewards.Pet(inputPet, DateTimeOffset.UtcNow, "日光守卫者克利")]);
        await f.Save(character with { Gameplay = profile });
        character = f.Account.Selected!;
        var wornPet = character.Gameplay.SpecialAssets.Items.Single() with { Location = 3, Slot = 26 };
        await f.Save(character with { Gameplay = character.Gameplay with { SpecialAssets = character.Gameplay.SpecialAssets with { Items = [wornPet] } } });

        var nextAssets = LocalAssetsRules.PlanGrant(f.Account, f.Assets, new LocalAssetGrant(def.Source, 1, new(0, 0)));
        using (var write = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!, nextAssets, default))
        {
            write.Commit();
            f.Account = write.ProposedAccount;
            f.Assets = write.ProposedAssets;
        }
        ushort stoneSlot = f.Assets.Items.Single(x => x.Template.TemplateId == 490708637).Slot;

        var plan = LocalPetEvolutionRules.Plan(f.Account, f.Assets, new(1, stoneSlot, 0, 0, 0, 3, 26), catalog, 1_700_000_000);
        Check.Equal(0, plan.Assets.Items.Count(x => x.Template.TemplateId == 490708637));
        var evolved = plan.Character.Gameplay.SpecialAssets.Items.Single();
        Check.Equal(400990575u, evolved.Template.TemplateId);
        Check.Equal("九霄守卫者克利", evolved.Pet!.Name);
        Check.Equal((byte)1, evolved.Pet.Level);
        Check.Equal(0u, evolved.Pet.Exp);
        Check.Equal(wornPet.Pet!.NativeSerial, evolved.Pet.NativeSerial);

        // Fallback argument0=0, argument1=0 should still locate worn pet at (3, 26).
        var planFallback = LocalPetEvolutionRules.Plan(f.Account, f.Assets, new(2, stoneSlot, 0, 0, 0, 0, 0), catalog, 1_700_000_000);
        Check.Equal(400990575u, planFallback.Character.Gameplay.SpecialAssets.Items.Single().Template.TemplateId);

        // Wrong target slot rejects.
        Check.Throws<InvalidDataException>(() => LocalPetEvolutionRules.Plan(f.Account, f.Assets, new(3, stoneSlot, 0, 0, 0, 7, 5), catalog, 1_700_000_000));

        // Verify plan validation passes cleanly.
        LocalPetEvolutionRules.ValidatePlan(f.Account, f.Assets, plan);
    }

    private sealed class SingleQuestCatalog(LocalQuestDefinition quest) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => id == quest.Id ? quest : null;
        public ImmutableArray<LocalQuestDefinition> All => [quest];
        public LocalQuestTicketPolicy TicketPolicy => LocalQuestTicketPolicy.Empty;
        public LocalQuestTicketQuestDefinition? GetTicketQuest(ushort id) => null;
        public ImmutableArray<LocalQuestTicketQuestDefinition> TicketQuests => [];
        public uint ExperienceReward(LocalQuestDefinition q, byte level) => 0;
    }

    private static async Task QuestCatalogContract()
    {
        string q8925 = """
            [grade]
            `[mission]`
            [npc index]
            8001
            [complete npc index]
            -1
            [exposed by npc]
            1
            [job]
            `[all]`
            [grow type]
            -1
            [sub type]
            -1
            [level]
            95 10000
            [pre required quest]
            6211
            [/pre required quest]
            [type]
            `[meet npc]`
            [int data]
            8001
            [/int data]
            [reward type]
            `[item]`
            [reward int data]
            0 100
            [/reward int data]
            """;
        var parsed8925 = LocalQuestCatalog.Parse(8925, q8925);
        Check.Equal(LocalQuestKind.MeetNpc, parsed8925.Kind);
        Check.Equal(100u, parsed8925.GoldAward);

        string meetSub1 = """
            [grade]
            `[side]`
            [sub type]
            1
            [type]
            `[meet npc]`
            [int data]
            45
            [/int data]
            [reward type]
            `[item]`
            [reward int data]
            0 0
            [/reward int data]
            """;
        Check.Equal(LocalQuestKind.MeetNpc, LocalQuestCatalog.Parse(2002, meetSub1).Kind);

        string clearCond3 = """
            [grade]
            `[mission]`
            [sub type]
            6
            [type]
            `[condition under clear]`
            [int data]
            7322 -1 3
            [/int data]
            [reward type]
            `[item]`
            [reward int data]
            0 0
            [/reward int data]
            """;
        var parsedCond = LocalQuestCatalog.Parse(8683, clearCond3);
        Check.Equal(LocalQuestKind.ClearCondition, parsedCond.Kind);

        var f = await QuestCinematicTests.Fixture.Create("quest-cond");
        var accepted = LocalQuestsRules.Accept(f.Account.Selected!, f.Assets, parsedCond, new SingleQuestCatalog(parsedCond));
        Check.Equal(3u, accepted.Gameplay.Quests.Active[8683].Remaining[0]);

        string selectable = """
            [grade]
            `[mission]`
            [sub type]
            -1
            [type]
            `[meet npc]`
            [int data]
            8001
            [/int data]
            [reward type]
            `[item]`
            [reward int data]
            0 0
            [/reward int data]
            [reward selection int data]
            3037 1 3038 2
            [/reward selection int data]
            """;
        var parsedSel = LocalQuestCatalog.Parse(9001, selectable);
        Check.Equal(2, parsedSel.SelectionRewardRows.Length);
    }

    private sealed class StubConverterCatalog(LocalPetEvolutionDefinition def, Dictionary<uint, LocalItemTemplate> eqs) : ILocalPetEvolutionCatalog
    {
        public LocalPetEvolutionDefinition? GetEvolution(uint id) => id == def.Source.TemplateId ? def : null;
        public LocalPetEvolutionTarget? GetTarget(uint id) => null;
        public LocalItemTemplate? GetEquipmentTemplate(uint id) => eqs.GetValueOrDefault(id);
    }

    private static async Task Batch2To5Contract()
    {
        string hash = new('D', 64);
        // 1. Enchantress (job=3, skill=364) can equip broomstick requiring skill=91.
        var broomQual = new LocalWeaponQualification(true, [new(3, 91), new(8, 91), new(10, 91)]);
        Check.True(broomQual.Allows(3, [new(364, 1, 0)]));
        Check.True(!broomQual.Allows(3, [new(1, 1, 0)]));

        // 3. Weapon clone avatar parses slot 10 and IsClone=true.
        string weaponCloneText = """
            [name]
            `梦幻克隆装扮武器`
            [equipment type]
            `[weapon avatar]` 0
            [item category]
            `clear avatar`
            [/item category]
            """;
        var weaponClone = LocalAvatarCloneCatalog.Parse(401500184, weaponCloneText, hash);
        Check.Equal((ushort)10, weaponClone.Slot);
        Check.True(weaponClone.IsClone);

        // 4. Sealed title unseals on equip (Binding 1 -> 0) and stays unsealed on unequip.
        var f = await QuestCinematicTests.Fixture.Create("title-unseal");
        var titleTemplate = new LocalItemTemplate(10001, LocalItemKind.Equipment, 9, 64, 13, 1, 10, 1, ushort.MaxValue, hash)
        {
            WornSlotIsNative = true,
            PvfGiftItem = true,
            InitialSealed = true
        };
        string convText = """
            [name]
            `Lv100史诗装备随机转换器 (武器除外)`
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[waste]` 0
            [action type]
            `[item change]`
            [/action type]
            [transformation input]
            1 10001 10002
            [/transformation input]
            [transformation output]
            1 10001 500 10002 500
            [/transformation output]
            """;
        var convDef = LocalPetEvolutionCatalog.ParseSource(490708136, convText, hash);
        Check.True(convDef.IsEquipmentConverter);
        var rawTitle = new byte[119];
        rawTitle[13] = 1;
        var granted = LocalAssetMutations.PlanChange(f.Account, f.Assets, [],
            [new(titleTemplate, 1, new(123456, 10, Binding: 1), rawTitle.ToImmutableArray()),
             new(convDef.Source, 1, new(0, 0))], new());
        using (var w = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!, granted, default))
        {
            w.Commit();
            f.Account = w.ProposedAccount;
            f.Assets = w.ProposedAssets;
        }
        var bagTitle = f.Assets.Items.Single(x => x.Template.TemplateId == 10001);
        Check.Equal((byte)1, bagTitle.Attributes.Binding);
        var equipMove = LocalAssetsRules.PlanContainerMove(f.Account, f.Assets,
            new(1, 0, bagTitle.Slot, 10001, 0, 3, 13, 0, 0, uint.MaxValue, 0, 0));
        var wornTitle = equipMove.Next.Worn.Single(x => x.Slot == 13);
        Check.Equal((byte)0, wornTitle.Attributes.Binding);
        Check.Equal((byte)0, wornTitle.Raw119[13]);
        var equipAccount = LocalAssetsRules.ProposedGameplayAccount(f.Account, f.Assets, f.Account.Selected!, equipMove.Next);
        var unequipMove = LocalAssetsRules.PlanContainerMove(equipAccount, equipMove.Next,
            new(2, 3, 13, 10001, 0, 0, bagTitle.Slot, 0, 0, uint.MaxValue, 0, 0));
        var unequipAccount = LocalAssetsRules.ProposedGameplayAccount(equipAccount, equipMove.Next, equipAccount.Selected!, unequipMove.Next);
        var unequippedTitle = unequipMove.Next.Items.Single(x => x.Template.TemplateId == 10001);
        Check.Equal((byte)0, unequippedTitle.Attributes.Binding);
        Check.Equal((byte)0, unequippedTitle.Raw119[13]);

        // 5. Lv100 Epic Equipment Converter parses and converts equipment in bag.
        var outEquipTemplate = new LocalItemTemplate(10002, LocalItemKind.Equipment, 9, 64, 14, 1, 45, 100, ushort.MaxValue, hash) { WornSlotIsNative = true };
        var convRow = unequipMove.Next.Items.Single(x => x.Template.TemplateId == 490708136);
        var convPlan = LocalPetEvolutionRules.Plan(unequipAccount, unequipMove.Next,
            new(3, convRow.Slot, 0, 0, 0, 0, unequippedTitle.Slot),
            new StubConverterCatalog(convDef, new() { [10002] = outEquipTemplate }), 1_700_000_000);
        Check.Equal(1, convPlan.Assets.Items.Count(x => x.Template.TemplateId == 10002));
        Check.Equal(0, convPlan.Assets.Items.Count(x => x.Template.TemplateId == 490708136));
        LocalPetEvolutionRules.ValidatePlan(unequipAccount, unequipMove.Next, convPlan);
        // Soul-box equipment shares the epic template IDs but its instance
        // restrictions exclude it from this random-converter family.
        foreach(var attributes in new[]{unequippedTitle.Attributes with {DisjointRestricted=true},
            unequippedTitle.Attributes with {BanTransportStone=true},unequippedTitle.Attributes with {EpicExchangeInstance=true}})
        {
            var restricted=LocalItemRules.WithItems(unequipMove.Next,LocalItemRules.All(unequipMove.Next)
                .Select(row=>row.InstanceId==unequippedTitle.InstanceId?row with {Attributes=attributes}:row));
            Check.True(LocalPetEvolutionRules.FindEquipmentTarget(restricted,convDef,
                new(3,convRow.Slot,0,0,0,0,unequippedTitle.Slot)) is null);
        }
        // A stale or invalid selection must not consume another eligible item from the bag.
        foreach(uint slot in new uint[]{64,uint.MaxValue})
            Check.Throws<InvalidDataException>(()=>LocalPetEvolutionRules.Plan(unequipAccount,unequipMove.Next,
                new(4,convRow.Slot,0,0,0,0,slot),
                new StubConverterCatalog(convDef,new(){[10002]=outEquipTemplate}),1_700_000_000));
        var quickSlot=LocalItemRules.WithItems(unequipMove.Next,LocalItemRules.All(unequipMove.Next)
            .Select(x=>x.InstanceId==unequippedTitle.InstanceId?x with {Slot=3}:x));
        Check.True(LocalPetEvolutionRules.FindEquipmentTarget(quickSlot,convDef,new(5,convRow.Slot,0,0,0,3,14)) is null);
        Check.Equal(unequippedTitle.InstanceId,LocalPetEvolutionRules.FindEquipmentTarget(quickSlot,convDef,new(5,convRow.Slot,0,0,0,3,0))!.InstanceId);
    }

    private static Task EpicConverterResourceContract()
    {
        const string text="""
            [name]
            `Lv100史诗装备随机转换器 (武器除外)`
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [stackable type]
            `[waste]` 0
            [action type]
            `[item change]`
            [/action type]
            [transformation input]
            1 100140504 100170667 100220667
            [/transformation input]
            [transformation output]
            1 100170667 806 100220667 810
            [/transformation output]
            [expiration date]
            `2030-01-13 06:00:00`
            """;
        string hash=new('D',64);
        var definition=LocalPetEvolutionCatalog.ParseSource(490709468,text,hash);
        Check.True(definition.IsEquipmentConverter);
        Check.Equal(3,definition.EquipmentInputs.Count);
        Check.Equal(2,definition.EquipmentOutputs.Length);
        Check.Equal((100170667u,806u),definition.EquipmentOutputs[0]);
        Check.Equal((100220667u,810u),definition.EquipmentOutputs[1]);
        Check.True(definition.Replacements.IsEmpty);
        Check.True(definition.Source.PvfGiftItem&&definition.Source.ResourceExpiration is >0);
        var monthly=LocalPetEvolutionCatalog.ParseSource(490708136,
            text.Replace("[expiration date]\n`2030-01-13 06:00:00`","[fatiguetime monthly delete]",StringComparison.Ordinal),hash);
        Check.True(monthly.Source.FatigueTimeMonthlyDeletion);
        foreach(string malformed in new[]{
            text.Replace("1 100170667 806","2 100170667 806",StringComparison.Ordinal),
            text.Replace("1 100170667 806","100170667 806",StringComparison.Ordinal),
            text.Replace("100220667 810","100170667 810",StringComparison.Ordinal),
            text.Replace("100220667 810","100220667 0",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalPetEvolutionCatalog.ParseSource(490709468,malformed,hash));
        return Task.CompletedTask;
    }

    private static Task ArtifactCoreContract()
    {
        // Core+6 is the artifact quality seed; the independent absolute lifetime remains at core56.
        var raw=new byte[153];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(56),1900000000);
        var view=new Serve100.Protocol.LocalSpecialItemView(160,400950001,7654321,10,raw);
        var core=Serve100.Protocol.LocalSpecialAssetsPackets.Core(view);
        Check.Equal(7654321u,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(6,4)));
        Check.Equal(1900000000u,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(56,4)));
        return Task.CompletedTask;
    }
    private static Task TitleCountedEquipContract()=>TitleCountedEquip(false);
    internal static Task TitleCountedEquipMySql()=>TitleCountedEquip(true);
    private static async Task TitleCountedEquip(bool mysql)
    {
        await using var f=mysql?await QuestCinematicTests.Fixture.CreateMySql()
            :await QuestCinematicTests.Fixture.Create("title-counted-unseal");
        var template=new LocalItemTemplate(10001,LocalItemKind.Equipment,9,64,13,1,10,1,ushort.MaxValue,new string('D',64))
            {WornSlotIsNative=true,PvfGiftItem=true,InitialSealed=true};
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow,123456)],new());
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var title=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==10001);
        Check.Equal((byte)1,title.Attributes.Binding);
        var equip=LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,
            new(1,0,title.Slot,10001,1,3,13,0,0,uint.MaxValue,0,0));
        Check.Equal((byte)0,equip.Next.Worn.Single(row=>row.Slot==13).Attributes.Binding);
        Check.Equal((byte)0,equip.Next.Worn.Single(row=>row.Slot==13).Raw119[13]);
        Check.True(!LocalItemRules.SameQuantities(f.Assets,equip.Next));
        Check.True(LocalAssetsRules.ConservesMoveQuantities(f.Account,f.Assets,equip.Next));
        var forged=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.InstanceId==title.InstanceId
            ?row with {Attributes=row.Attributes with {Binding=0},Raw119=row.Raw119.SetItem(13,0)}:row));
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var denied=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,forged,default);});
        var changed=LocalItemRules.WithItems(equip.Next,LocalItemRules.All(equip.Next).Select(row=>row.InstanceId==title.InstanceId
            ?row with {Attributes=row.Attributes with {QualitySeed=654321}}:row));
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var denied=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,changed,default);});
        using(var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,equip.Next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        // Native unequip reverses the occupied side: empty bag slot first.
        var unequip=LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,
            new(2,0,title.Slot,0,1,3,13,10001,0,uint.MaxValue,0,0));
        using(var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,unequip.Next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.Reconnect(Guid.NewGuid());
        var saved=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==10001);
        Check.Equal(title.InstanceId,saved.InstanceId);
        Check.Equal((byte)0,saved.Attributes.Binding);
        Check.Equal((byte)0,saved.Raw119[13]);
    }

    internal static async Task ActualEpicConverters()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalPetEvolutionCatalog(provider);
        foreach(uint sourceId in new uint[]{490708136,490709149,490709468})
        {
            Check.True(catalog.IsCandidate(sourceId));
            var definition=catalog.GetEvolution(sourceId)!;
            Check.True(definition.IsEquipmentConverter&&definition.Replacements.IsEmpty);
            Check.True(definition.EquipmentInputs.Contains(100140504));
            Check.True(definition.EquipmentOutputs.Any(row=>row.TemplateId==100170667&&row.Weight==806));
            Check.True(definition.EquipmentOutputs.All(row=>row.TemplateId>1&&row.Weight>0));
            Check.True(sourceId==490708136?definition.Source.FatigueTimeMonthlyDeletion:definition.Source.ResourceExpiration is >0);
            foreach(var output in definition.EquipmentOutputs)
                Check.True(catalog.GetEquipmentTemplate(output.TemplateId) is {Kind:LocalItemKind.Equipment});
            await using var f=await QuestCinematicTests.Fixture.Create("actual-epic-converter-"+sourceId);
            var template=catalog.GetEquipmentTemplate(100140504)!;
            var now=DateTimeOffset.UtcNow;
            var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
                [LocalGiftBoxRules.Grant(template,1,now,123456),LocalGiftBoxRules.Grant(definition.Source,2,now)],new());
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var target=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==100140504);
            var source=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==sourceId);
            var request=new LocalPetEvolutionCommand(1,source.Slot,0,0,0,0,target.Slot);
            var plan=LocalPetEvolutionRules.Plan(f.Account,f.Assets,request,catalog,now.ToUnixTimeSeconds());
            LocalPetEvolutionRules.ValidatePlan(f.Account,f.Assets,plan);
            Check.Equal(1u,LocalItemRules.All(plan.Assets).Single(row=>row.Template.TemplateId==sourceId).Count);
            Check.True(!LocalItemRules.All(plan.Assets).Any(row=>row.InstanceId==target.InstanceId));
            using(var rollback=await f.AssetsStore.PreparePetEvolutionAsync(f.Account,f.Assets,plan,default)){}
            var reread=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
            Check.True(LocalItemRules.SameAssets(f.Assets,reread));
            using(var write=await f.AssetsStore.PreparePetEvolutionAsync(f.Account,f.Assets,plan,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            reread=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
            Check.True(LocalItemRules.SameAssets(f.Assets,reread));
            Check.Equal(1u,LocalItemRules.All(reread).Single(row=>row.Template.TemplateId==sourceId).Count);
            Check.True(!LocalItemRules.All(reread).Any(row=>row.Template.TemplateId==100140504));
        }
    }
}
