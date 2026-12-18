using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropResourceTests
{
    private const string UpgradeSource="""
        [drop upgrade rarity]
        `[common]` `[/common]`
        `[uncommon]` `[/uncommon]`
        `[rare]` 0 250 1 200 2 160 3 120 4 80 5 50 6 30 7 20 8 10 9 5 10 1 `[/rare]`
        `[unique]` `[/unique]`
        `[epic]` `[/epic]`
        `[chronicle]` `[/chronicle]`
        `[legendary]` `[/legendary]`
        `[mythology]` `[/mythology]`
        [/drop upgrade rarity]
        [drop bonus of dungeon level increase]
        8 .4 7 .475 6 .55 5 .625 4 .7 3 .775 2 .85 1 .925 0 1 -1 1.075 -2 1.15 -3 1.225
        [/drop bonus of dungeon level increase]
        """;

    private static Task GeneratedUpgradeParameters()
    {
        var p=LocalDungeonEquipmentGenerationParameters.Parse(UpgradeSource,DefinitionHash);
        Check.Equal(8,p.Rarities.Count);Check.Equal(11,p.Rarities[2].Length);
        Check.Equal(926,p.Rarities[2].Sum(row=>row.Weight));Check.Equal(12,p.Rates.Length);
        foreach(var (gap,factor) in new[]{(99,.4f),(8,.4f),(1,.925f),(0,1f),(-1,1.075f),(-3,1.225f),(-99,1.225f)})
            Check.Equal(factor,p.LookupFactor(gap));
        foreach(int rarity in new[]{0,1,3,4,5,6,7})
            Check.Equal((byte)0,p.Roll(rarity,0,_=>throw new Exception("Empty upgrade pool must not draw")));
        Check.Equal((byte)0,p.Roll(2,0,bound=>{Check.Equal(927UL,bound);return 250;}));
        Check.Equal((byte)1,p.Roll(2,0,_=>251));Check.Equal((byte)10,p.Roll(2,0,bound=>bound-1));
        Check.Equal((byte)0,p.Roll(2,99,bound=>{Check.Equal(777UL,bound);return 100;}));
        Check.Equal((byte)1,p.Roll(2,99,_=>101));
        Check.Equal((byte)1,p.Roll(2,-99,bound=>{Check.Equal(983UL,bound);return 307;}));
        var sparse=LocalDungeonEquipmentGenerationParameters.Parse(UpgradeSource.Replace("1 .925 ",""),DefinitionHash);
        Check.Equal(1f,sparse.LookupFactor(1));Check.True(p.Hash!=sparse.Hash);
        var none=LocalDungeonEquipmentGenerationParameters.Parse("",DefinitionHash);
        Check.Equal((byte)0,none.Roll(2,0,_=>throw new Exception("Absent upgrade table must not draw")));
        Check.Equal(p.Hash,LocalDungeonEquipmentGenerationParameters.Parse(UpgradeSource.Replace("\n","\r\n"),DefinitionHash).Hash);
        Check.True(p.Hash!=LocalDungeonEquipmentGenerationParameters.Parse(UpgradeSource,new('B',64)).Hash);
        foreach(string bad in new[]{UpgradeSource.Replace("10 1 `[/rare]`","10 `[/rare]`"),
            UpgradeSource.Replace("10 1 `[/rare]`","32 1 `[/rare]`"),UpgradeSource.Replace("0 250","0 -1"),
            UpgradeSource.Replace("`[/rare]`","`[/unique]`"),UpgradeSource.Replace("`[unique]`","`[rare]`"),
            UpgradeSource.Replace("8 .4 7 .475","8 .4 8 .475"),UpgradeSource.Replace("8 .4","8 NaN"),
            UpgradeSource.Replace("8 .4","8 -1"),UpgradeSource+"\n[drop upgrade rarity]\n`[rare]` `[/rare]`"})
            Check.Throws<InvalidDataException>(()=>LocalDungeonEquipmentGenerationParameters.Parse(bad,DefinitionHash));
        Check.Throws<InvalidDataException>(()=>p.Roll(8,0,_=>0));
        Check.Throws<InvalidDataException>(()=>p.Roll(2,0,bound=>bound));
        return Task.CompletedTask;
    }

    private static Task GeneratedQualityParameters()
    {
        var p=LocalDungeonEquipmentGenerationParameters.Parse(UpgradeSource,DefinitionHash);
        (ulong Roll,uint Seed)[] normal=[(0,0x5aa7),(1000,0x5aa7),(1001,0xfa6),(2000,0xfa6),
            (2001,0x6a23),(3000,0x6a23),(3001,0x5df0),(4000,0x5df0),(4001,0x7270),(5000,0x7270)];
        foreach(var (roll,seed) in normal)
            Check.Equal(seed,p.RollQuality(0,bound=>{Check.Equal(5001UL,bound);return roll;}));
        Check.Equal(0x5aa7U,p.RollQuality(8,bound=>{Check.Equal(4401UL,bound);return 400;}));
        Check.Equal(0xfa6U,p.RollQuality(99,_=>401));
        Check.Equal(0x5aa7U,p.RollQuality(-99,bound=>{Check.Equal(5226UL,bound);return 1225;}));
        Check.Equal(0xfa6U,p.RollQuality(-3,_=>1226));
        var absent=LocalDungeonEquipmentGenerationParameters.Parse("",DefinitionHash);
        Check.Equal(0x5aa7U,absent.RollQuality(999,_=>throw new Exception("Absent gap rates must not consume quality RNG")));
        Check.Throws<InvalidDataException>(()=>p.RollQuality(0,bound=>bound));
        Check.Throws<InvalidDataException>(()=>LocalDungeonEquipmentGenerationParameters.Parse(UpgradeSource.Replace("8 .4","8 3000000"),DefinitionHash));
        return Task.CompletedTask;
    }

    private static Task GeneratedUpgradeEligibility()
    {
        string source=Equipment.Replace("\r\n","\n").Replace("[rarity]\n0","[rarity]\n2");
        Check.True(Candidate(120,source).CanRandomUpgrade);
        Check.True(Candidate(120,source+"\n[separate upgrade impossible]\n").CanRandomUpgrade);
        Check.True(Candidate(120,source+"\n[impossible contents]\n`separate upgrade`\n[/impossible contents]\n").CanRandomUpgrade);
        foreach(string suffix in new[]{"\n[upgrade impossible]\n","\n[impossible contents]\n`upgrade`\n[/impossible contents]\n"})
            Check.True(!Candidate(120,source+suffix).CanRandomUpgrade);
        Check.True(!StackCandidate().CanRandomUpgrade);
        var zero=new LocalDungeonDropReward(0,Candidate(120,source).Template!,123,45);
        Check.True(!JsonSerializer.Serialize(zero).Contains("Reinforcement",StringComparison.Ordinal));
        Check.Equal(zero,JsonSerializer.Deserialize<LocalDungeonDropReward>(JsonSerializer.Serialize(zero))!);
        LocalDungeonDropRules.ValidateReward(zero with {Reinforcement=31});
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(zero with {Reinforcement=32}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(new(10){Reinforcement=1}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(new(0,StackCandidate().Template){Reinforcement=1}));
        return Task.CompletedTask;
    }

    private static Task GeneratedUpgradeSampling()
    {
        string source=Equipment.Replace("\r\n","\n").Replace("[rarity]\n0","[rarity]\n2");
        var candidate=Candidate(120,source);var definition=Definition();
        string ground=NativeGround.Replace("\r\n","\n").Replace("1 5 10000 10000 10000 10000 0","1 5 0 0 10000 0 0")
            .Replace("\n0 1000000 1000000 1000000 1000001 1000002 1000003 1000004\n","\n0 0 1000000 1000000 1000001 1000002 1000003 1000004\n");
        var generation=LocalDungeonEquipmentGenerationParameters.Parse("[drop upgrade rarity]\n`[rare]` 7 1 `[/rare]`\n[/drop upgrade rarity]\n",DefinitionHash);
        var ordinary=LocalDungeonDropCatalog.Parse(Common,ground,[candidate],[definition],equipmentGeneration:generation);
        var inactive=LocalDungeonDropCatalog.Parse(Common,ground,[candidate],[definition]);Check.True(ordinary.Hash!=inactive.Hash);
        var denied=LocalDungeonDropCatalog.Parse(Common,ground,[candidate with {CanRandomUpgrade=false}],[definition],equipmentGeneration:generation);
        Check.True(ordinary.Hash!=denied.Hash);
        var extra=LocalDungeonDropCatalog.Parse(Common,ground,[candidate],[definition],
            secondary:LocalDungeonSecondaryDropSource.Parse([("etc/itemdropinfo_monseter_extra.etc",ground.Replace("[item drop ref table]\n5 0 3","[item drop ref table]\n1 0 0 2 0 0 3 0 0 4 0 0 5 0 3"),DefinitionHash)]),equipmentGeneration:generation);
        for(uint seed=0;seed<16;seed++)
        {
            var run=Run(definition,seed);var monster=definition.Start.Monsters[0];
            var reward=ordinary.Roll(run,402,monster).Single();Check.Equal((byte)7,reward.Reinforcement);
            Check.Equal(0x5aa7U,reward.QualitySeed); // No gap vector: the old quality fallback does not draw.
            LocalDungeonDropRules.ValidateReward(reward);
            Check.Equal(JsonSerializer.Serialize(reward),JsonSerializer.Serialize(ordinary.Roll(run,402,monster).Single()));
            Check.Equal((byte)0,inactive.Roll(run,402,monster).Single().Reinforcement);
            Check.Equal((byte)0,denied.Roll(run,402,monster).Single().Reinforcement);
            Check.Equal((byte)0,extra.Roll(run,402,monster).Single().Reinforcement);
        }
        var withRates=LocalDungeonEquipmentGenerationParameters.Parse(
            "[drop upgrade rarity]\n`[rare]` 7 1 `[/rare]`\n[/drop upgrade rarity]\n[drop bonus of dungeon level increase]\n0 1\n",DefinitionHash);
        var weighted=LocalDungeonDropCatalog.Parse(Common,ground,[candidate],[definition],equipmentGeneration:withRates);
        Check.True(weighted.Hash!=ordinary.Hash);var observed=new HashSet<uint>();
        for(uint seed=0;seed<64;seed++)
        {
            var reward=weighted.Roll(Run(definition,seed),402,definition.Start.Monsters[0]).Single();
            Check.True(new uint[]{0x5aa7,0xfa6,0x6a23,0x5df0,0x7270}.Contains(reward.QualitySeed));
            Check.Equal((byte)7,reward.Reinforcement);observed.Add(reward.QualitySeed);
        }
        Check.Equal(5,observed.Count);
        return Task.CompletedTask;
    }
}
