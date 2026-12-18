using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// 110CN 弓箭手（Job = 16）全系统回归验证：
/// 1. 协议层 LocalEntryPackets.Validate / ActorDisplayAdd / ActorDisplayRemove 放行 Job=16，不抛 ProtocolException；
/// 2. GM 在线发特殊道具（宠物/装扮）推送完整 188B PetBag188 + N105 + N103 与 AvatarBag188；
/// 3. 武器精通 LocalWeaponQualification 放行 Job=16；
/// 4. 护石/符文解析 [archer] 与验证不再出现 (ushort)(1 &lt;&lt; 16) == 0 截断，且持有护石/装扮/宠物时可正常脱装扮与穿脱宠物。
/// </summary>
public static class Client110ArcherRegressionTests
{
    private static readonly string SampleHash = new('A', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Archer (Job=16) entry/actor-display wire validation and online GM special pet/avatar push",
            ArcherWireAndOnlineSpecialPush);
        yield return ("110CN Archer (Job=16) weapon qualification, rune/talisman parsing, avatar unequip and pet equip",
            ArcherWeaponRunesAvatarUnequipAndPetMove);
        yield return ("110CN Mode1 61B header writes MasteryLevel/+0x02 and MasteryExperience/+0x06 and respects Lv.110 cap",
            Client110Mode1MasteryHeaderAndLevel110Presentation);
    }

    private static LocalCharacter CreateArcher(LocalSpecialAssetsState? special = null)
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
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261125, 10000, 8000);
        var gameplay = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(35, 1, 1)],
            Progression: progression,
            Quests: LocalQuestState.Empty,
            Initialized: true)
        {
            SpecialAssets = special ?? LocalSpecialAssetsState.Empty
        };
        return new LocalCharacter(
            Id: 1016, StorageSlot: 0, Name: "ArcherTest", Job: 16, Level: 110,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: 38, Area: 1, X: 562, Y: 234, Direction: 0, State: 0,
            StoredResourceHash: SampleHash)
        {
            Gameplay = gameplay
        };
    }

    private static Task ArcherWireAndOnlineSpecialPush()
    {
        var avatarTemplate = new LocalSpecialTemplate(417500001u, LocalSpecialItemKind.Avatar, 3, 45, 1, ushort.MaxValue, SampleHash);
        var petTemplate = new LocalSpecialTemplate(630001u, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, SampleHash);
        var avatarRow = new LocalSpecialAsset(
            Guid.NewGuid(), avatarTemplate, 1, 0,
            new LocalItemAttributes(1, 45),
            new byte[153].ToImmutableArray(),
            Avatar: new LocalAvatarDetail(Guid.NewGuid(), ImmutableArray<byte>.Empty, ImmutableArray<byte>.Empty, 0));
        var petRow = new LocalSpecialAsset(
            Guid.NewGuid(), petTemplate, 7, 0,
            new LocalItemAttributes(1, 0),
            new byte[153].ToImmutableArray(),
            Pet: new LocalPetDetail(Guid.NewGuid(), 1001u, "", 1, 0, 100, 0, 0, 0, 0, 0));

        var archer = CreateArcher(new LocalSpecialAssetsState([avatarRow, petRow], TownDisplay: false));
        var view = LocalEntryModule.View(archer);

        // 1) 同屏可见性 110CN 重载必须放行 Job=16，同时保持 100 级原生入口严格拒绝
        Check.Throws<ProtocolException>(() => LocalEntryPackets.ActorDisplayAdd(view, nativePartyNotices: false));
        byte[] addBytes = LocalEntryPackets.ActorDisplayAdd(view, nativePartyNotices: false, allowClient110: true);
        byte[] removeBytes = LocalEntryPackets.ActorDisplayRemove(view, nativePartyNotices: false, allowClient110: true);
        Check.True(addBytes.Length > 0 && removeBytes.Length > 0, "ActorDisplayAdd/Remove must accept Archer (Job=16) when allowClient110=true");

        // 2) GM 在线发放宠物/装扮必须推送对应 110CN 188B 容器（不再只推护石 list=46）
        var assets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, archer.Id, archer.Revision, []);
        var petFrames = LocalGmOperatorService.BuildOnlineSpecialPushFrames(archer, assets, LocalSpecialItemKind.Pet, client110Bridge: true);
        var decodedPet = petFrames.Select(f => PacketCodec.Decode(f, TransportKind.Game, PacketDirection.ServerToClient)).ToArray();
        Check.True(decodedPet.Any(p => p.Opcode == 13 && p.Body[0] == 7), "GM online pet push must emit N13 list=7 PetBag188");
        Check.True(decodedPet.Any(p => p.Opcode == Client110MallGiftPackets.CreaturesNoticeOpcode), "GM online pet push must emit N105 Creatures");
        Check.True(decodedPet.Any(p => p.Opcode == Client110MallGiftPackets.PetSatietyNoticeOpcode), "GM online pet push must emit N103 Satiety");

        var avatarFrames = LocalGmOperatorService.BuildOnlineSpecialPushFrames(archer, assets, LocalSpecialItemKind.Avatar, client110Bridge: true);
        var decodedAv = avatarFrames.Select(f => PacketCodec.Decode(f, TransportKind.Game, PacketDirection.ServerToClient)).ToArray();
        Check.True(decodedAv.Any(p => p.Opcode == 13 && p.Body[0] == 1), "GM online avatar push must emit N13 list=1 AvatarBag188");

        return Task.CompletedTask;
    }

    private static Task ArcherWeaponRunesAvatarUnequipAndPetMove()
    {
        // 1) 弓箭手武器精通校验放行 Job=16
        var qual = new LocalWeaponQualification(true, [new LocalWeaponJobSkill(16, 35)]);
        Check.True(qual.Valid, "LocalWeaponQualification must validate Job=16");
        Check.True(qual.Allows(16, [new LocalLearnedSkill(35, 1, 1)]), "LocalWeaponQualification must allow Archer (Job=16)");

        // 2) 弓箭手护石与符文 PVF 解析产出 UsableJobs=0xFFFF 并通过 SpecialAssets 校验
        const string talismanScript =
            "[equipment type]\n`[talisman]` 16\n"
            + "[attach type]\n`[trade]`\n"
            + "[usable job]\n`[archer]`\n[/usable job]\n"
            + "[useable growtype]\n1\n[/useable growtype]\n"
            + "[rarity]\n3\n"
            + "[rune skillIndex]\n120\n"
            + "[minimum level]\n100\n"
            + "[talisman group]\n`exile`\n";
        var talismanProd = LocalRuneGiftCatalog.ParseProduct(900001u, talismanScript, SampleHash);
        Check.Equal(ushort.MaxValue, talismanProd.Template.UsableJobs);
        Check.True(LocalRuneAssetsRules.ValidTemplate(talismanProd.Template), "Archer talisman template must be valid");

        const string runeScript =
            "[stackable type]\n`[rune]` 0\n"
            + "[attach type]\n`[trade]`\n"
            + "[usable job]\n`[archer]`\n[/usable job]\n"
            + "[usable first growtype]\n1\n[/usable first growtype]\n"
            + "[rarity]\n3\n"
            + "[rune skillIndex]\n120\n"
            + "[minimum level]\n100\n"
            + "[rune option]\n`terracotta` 3\n"
            + "[equipment parameter]\n"
            + "[skill data up]\n`[archer]` 120 `[all]` `[skill attack data]` 0 `%` 5\n[/skill data up]\n"
            + "[/equipment parameter]\n";
        var runeProd = LocalRuneStoneResources.ParseProduct(900002u, runeScript, SampleHash);
        Check.Equal(ushort.MaxValue, runeProd.Template.UsableJobs);
        Check.True(LocalRuneStoneRules.ValidTemplate(runeProd.Template), "Archer rune stone template must be valid");

        // 3) 同时持有护石、符文、已穿戴装扮、背包宠物时：脱掉装扮(list=3->1)与穿戴宠物(list=7->3)全部成功
        byte[] talismanCore = new byte[153];
        talismanCore[114] = 1;
        talismanCore[115] = 2;
        talismanCore[116] = 3;
        var talismanRow = new LocalSpecialAsset(
            Guid.NewGuid(), talismanProd.Template, 46, 0,
            new LocalItemAttributes(1, 0), talismanCore.ToImmutableArray())
        {
            Rune = new LocalRuneDetail(Guid.NewGuid()) { First = 1, Second = 2, Third = 3 }
        };
        var runeRow = new LocalSpecialAsset(
            Guid.NewGuid(), runeProd.Template, 46, 80,
            new LocalItemAttributes(1, 0), new byte[153].ToImmutableArray())
        {
            RuneStone = new LocalRuneStoneDetail(Guid.NewGuid())
        };
        var wornAvatarTemplate = new LocalSpecialTemplate(417500002u, LocalSpecialItemKind.Avatar, 3, 45, 1, ushort.MaxValue, SampleHash);
        var wornAvatarRow = new LocalSpecialAsset(
            Guid.NewGuid(), wornAvatarTemplate, 3, 3,
            new LocalItemAttributes(1, 45), new byte[153].ToImmutableArray(),
            Avatar: new LocalAvatarDetail(Guid.NewGuid(), ImmutableArray<byte>.Empty, ImmutableArray<byte>.Empty, 0));
        var petTemplate = new LocalSpecialTemplate(630002u, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, SampleHash);
        var bagPetRow = new LocalSpecialAsset(
            Guid.NewGuid(), petTemplate, 7, 0,
            new LocalItemAttributes(1, 0), new byte[153].ToImmutableArray(),
            Pet: new LocalPetDetail(Guid.NewGuid(), 1002u, "", 1, 0, 100, 0, 0, 0, 0, 0));

        var archer = CreateArcher(new LocalSpecialAssetsState([talismanRow, runeRow, wornAvatarRow, bagPetRow], TownDisplay: false));
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [archer], archer);

        // 脱掉装扮 (list=3 slot=3 -> list=1 auto slot 0xFFFF)
        var unequipMove = new LocalAssetMove(1, 3, 3, wornAvatarTemplate.TemplateId, 1, 1, ushort.MaxValue, 0, 0, uint.MaxValue, 0, 0);
        var (afterUnequip, unequipResult) = LocalSpecialMoveRules.Plan(account, archer.Gameplay, unequipMove);
        Check.Equal((ushort)0, unequipResult.DestinationSlot);
        Check.True(afterUnequip.SpecialAssets.Items.Any(r => r.Location == 1 && r.Slot == 0 && r.Template.TemplateId == wornAvatarTemplate.TemplateId),
            "Archer avatar unequip must move worn avatar into bag slot 0");

        // 穿戴宠物 (list=7 slot=0 -> list=3 slot=26)
        var equipPetMove = new LocalAssetMove(2, 7, 0, petTemplate.TemplateId, 1, 3, 26, 0, 0, uint.MaxValue, 0, 0);
        var (afterPet, _) = LocalSpecialMoveRules.Plan(account, afterUnequip, equipPetMove);
        Check.True(afterPet.SpecialAssets.Items.Any(r => r.Location == 3 && r.Slot == 26 && r.Template.TemplateId == petTemplate.TemplateId),
            "Archer pet equip must succeed while holding Archer talisman and rune");

        return Task.CompletedTask;
    }

    private static Task Client110Mode1MasteryHeaderAndLevel110Presentation()
    {
        var policy110 = new LocalExperiencePresentationPolicy(1_000_000UL, [50_000UL, 100_000UL], maximumLevel: 110);
        // 105 级即便经验高于阈值（防御性测试），未到 110 级不触发熟练度
        var lv105 = policy110.Project(105, 1_120_000UL);
        Check.Equal(0u, lv105.MasteryLevel);
        Check.Equal(0UL, lv105.MasteryExperience);

        // 110 级累计 1,120,000 -> 超过满级经验 120,000 -> 跨越第 1 级 (50,000)，熟练度 1 级余 70,000
        var lv110 = policy110.Project(110, 1_120_000UL);
        Check.Equal(1_000_000UL, lv110.Experience);
        Check.Equal(1u, lv110.MasteryLevel);
        Check.Equal(70_000UL, lv110.MasteryExperience);

        var archer = CreateArcher();
        archer = archer with
        {
            Gameplay = archer.Gameplay with
            {
                Progression = archer.Gameplay.Progression with
                {
                    Experience = 1_120_000UL,
                    ExperiencePresentation = policy110
                }
            }
        };

        // 校验 CrossedMasteryLevel：获得 10,000 未跨级，获得 80,000 跨级 (0 -> 1)
        Check.True(!LocalEntryModule.CrossedMasteryLevel(archer, 10_000UL), "Award within same mastery level must not emit N37");
        Check.True(LocalEntryModule.CrossedMasteryLevel(archer, 80_000UL), "Award crossing mastery threshold must emit N37");

        // 校验 110CN Mode1 61B 头部偏移 +0x02 (MasteryLevel) / +0x06 (MasteryExperience) / +0x15 (Fame)
        var view = LocalEntryModule.View(archer) with { Fame = 42000u };
        byte[] mode1 = Client110EntryPackets.Mode1(view);
        uint wiredMasteryLevel = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(
            mode1.AsSpan(5 + Client110EntryPackets.Mode1MasteryLevelOffset, 4));
        ulong wiredMasteryExp = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(
            mode1.AsSpan(5 + Client110EntryPackets.Mode1MasteryExperienceOffset, 8));
        uint wiredFame = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(
            mode1.AsSpan(5 + Client110EntryPackets.Mode1FameOffset, 4));
        Check.Equal(1u, wiredMasteryLevel);
        Check.Equal(70_000UL, wiredMasteryExp);
        Check.Equal(42000u, wiredFame);

        return Task.CompletedTask;
    }
}
