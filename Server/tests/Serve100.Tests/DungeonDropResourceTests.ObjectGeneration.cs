using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class DungeonDropResourceTests
{
    // Shared synthetic resource fixture: explicit certain equipment channel,
    // rare-only profile and complete object windows; no actual PVF is edited.
    internal static LocalDungeonDropCatalog ObjectGenerationCatalog(LocalDungeonDefinition definition,
        IEnumerable<LocalDungeonDropCandidate> candidates,LocalDungeonEquipmentGenerationParameters? generation,bool extra=false)
    {
        string rows=NativeGround.Replace("\r\n","\n")
            .Replace("1 5 10000 10000 10000 10000 0","1 5 0 0 10000 0 0")
            .Replace("\n0 1000000 1000000 1000000 1000001 1000002 1000003 1000004\n",
                "\n0 0 1000000 1000000 1000001 1000002 1000003 1000004\n")
            .Replace("[item drop ref table]\n5 0 3","[item drop ref table]\n1 0 8 2 0 8 3 0 8 4 0 8 5 0 8");
        var sources=new List<(string,string,string)>{("etc/itemdropinfo_object.etc",rows,DefinitionHash)};
        if(extra)sources.Add(("etc/itemdropinfo_monseter_extra.etc",rows,DefinitionHash));
        return LocalDungeonDropCatalog.Parse("[gold drop ref table]\n1 31 0 2 31 0 3 31 0 4 31 0 5 44 13",rows.Replace("1 5 0 0 10000 0 0","1 5 0 0 0 0 0"),candidates,[definition],
            secondary:LocalDungeonSecondaryDropSource.Parse(sources),equipmentGeneration:generation);
    }
    private static Task ObjectEquipmentGeneration()
    {
        string text=Equipment.Replace("\r\n","\n").Replace("[rarity]\n0","[rarity]\n2");var candidate=Candidate(120,text);
        var room=Definition().Start with {PassiveObjectCodes=[13099]};var definition=Definition() with {Start=room,Rooms=[room]};
        var generation=LocalDungeonEquipmentGenerationParameters.Parse(
            "[drop upgrade rarity]\n`[rare]` 7 1 `[/rare]`\n[/drop upgrade rarity]\n[drop bonus of dungeon level increase]\n0 1\n",DefinitionHash);
        var catalog=ObjectGenerationCatalog(definition,[candidate],generation,extra:true);
        var unsupported=ObjectGenerationCatalog(definition,[candidate,candidate with {Id=121,Template=null,CreationWeight=3}],generation);
        var disabled=ObjectGenerationCatalog(definition,[candidate with {CanRandomUpgrade=false}],generation);
        var noGeneration=ObjectGenerationCatalog(definition,[candidate],null);
        Check.True(catalog.Hash!=noGeneration.Hash);var qualities=new HashSet<uint>();bool hit=false,miss=false;
        for(uint seed=0;seed<64;seed++)
        {
            var run=Run(definition,seed) with {RewardLevel=5};var reward=catalog.RollObject(run,room,13099).Single();
            Check.Equal((byte)7,reward.Reinforcement);LocalDungeonDropRules.ValidateReward(reward);qualities.Add(reward.QualitySeed);
            Check.True(new uint[]{0x5aa7,0xfa6,0x6a23,0x5df0,0x7270}.Contains(reward.QualitySeed));
            Check.Equal(JsonSerializer.Serialize(reward),JsonSerializer.Serialize(catalog.RollObject(run,room,13099).Single()));
            Check.Equal((byte)0,catalog.Roll(run,402,room.Monsters[0]).Single().Reinforcement); // Extra has a different old caller.
            Check.Equal((byte)0,disabled.RollObject(run,room,13099).Single().Reinforcement);
            Check.Equal((byte)0,noGeneration.RollObject(run,room,13099).Single().Reinforcement);
            var sampled=unsupported.RollObject(run,room,13099);
            if(sampled.IsEmpty)miss=true;else{hit=true;Check.Equal((byte)7,sampled.Single().Reinforcement);}
        }
        Check.Equal(5,qualities.Count);Check.True(hit&&miss,"Unsupported object weights must remain empty selections without rerolls");
        return Task.CompletedTask;
    }
}
