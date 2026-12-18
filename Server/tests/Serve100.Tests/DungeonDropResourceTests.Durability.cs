using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class DungeonDropResourceTests
{
    private static Task InitialDurabilityParameters()
    {
        LocalDungeonEquipmentGenerationParameters Parse(string value)=>
            LocalDungeonEquipmentGenerationParameters.Parse("[damaged equipment ratio]\n"+value,DefinitionHash);
        var half=Parse("50");Check.Equal((byte?)50,half.DamagedEquipmentRatio);
        Check.Equal(64,half.InitialDurabilityHash.Length);Check.True(half.InitialDurabilityHash.All(Uri.IsHexDigit));
        Check.True(half.Hash!=half.InitialDurabilityHash);
        Check.Equal((ushort)45,half.RollInitialDurability(45,b=>{Check.Equal(100UL,b);return 0;}));
        Check.Equal((ushort)34,half.RollInitialDurability(45,_=>50));
        Check.Equal((ushort)23,half.RollInitialDurability(45,_=>99));
        var zero=Parse("0");Check.Equal((ushort)22,zero.RollInitialDurability(45,_=>50));
        Check.Equal((ushort)0,zero.RollInitialDurability(1,_=>99));
        Check.Equal((ushort)30,Parse("33").RollInitialDurability(45,_=>50));
        Check.Equal((ushort)655,zero.RollInitialDurability(ushort.MaxValue,_=>99));
        foreach(var p in new[]{Parse("100"),LocalDungeonEquipmentGenerationParameters.Parse("",DefinitionHash)})
        {
            Check.Equal((ushort)45,p.RollInitialDurability(45,_=>throw new Exception("Fixed full durability must not borrow another sampler's RNG")));
            Check.Equal((ushort)0,p.RollInitialDurability(0,_=>throw new Exception("Zero maximum must not draw")));
        }
        Check.True(half.Hash!=Parse("100").Hash&&half.Hash!=Parse("0").Hash);
        Check.Equal(half.Hash,Parse("50\r\n").Hash);
        Check.Throws<InvalidDataException>(()=>half.RollInitialDurability(45,b=>b));
        foreach(string value in new[]{"","101","-1","50 50","NaN","50\n[damaged equipment ratio]\n50"})
            Check.Throws<InvalidDataException>(()=>Parse(value));
        return Task.CompletedTask;
    }
    internal static LocalDungeonDropCatalog IndependentGenerationCatalog(LocalDungeonDefinition definition,LocalItemTemplate template,
        LocalDungeonEquipmentGenerationParameters generation,byte count=1,bool externalList=false)
    {
        string independent=$"[independent drop]\n0 {definition.Start.Monsters[0].Code} 0 1000000 1000000 1000000 1000000 1000000 {count} {count} {count} {count} {count} 0 0 -1 1\n[list]\n{template.TemplateId} 1\n[/list]\n[/independent drop]";
        IReadOnlyDictionary<uint,(string Text,string Hash)>? lists=null;
        if(externalList)
        {
            independent=$"[independent drop]\n0 {definition.Start.Monsters[0].Code} 0 100000000 100000000 100000000 100000000 100000000 {count} {count} {count} {count} {count} 0 0 -1 2\n[list]\n7\n[/list]\n[/independent drop]";
            lists=new Dictionary<uint,(string,string)>{[7]=($"[list]\n{template.TemplateId} 1\n[/list]",DefinitionHash)};
        }
        var candidate=new LocalDungeonDropCandidate(template.TemplateId,definition.Start.Monsters[0].Level,
            template.MinimumLevel,0,1,template.ResourceHash,template);
        return LocalDungeonDropCatalog.Parse(Common,NativeGround.Replace("10000 10000 10000 10000 0","0 0 0 0 0"),[candidate],[definition],
            independentDrops:LocalIndependentDropCatalog.Parse(independent,[template],lists),equipmentGeneration:generation);
    }
    private static Task IndependentInitialDurability()
    {
        var definition=Definition();var template=Candidate(120).Template!;
        var catalog=IndependentGenerationCatalog(definition,template,
            LocalDungeonEquipmentGenerationParameters.Parse("[damaged equipment ratio]\n0",DefinitionHash),3);
        bool damaged=false;
        for(uint seed=0;seed<16;seed++)
        {
            var run=Run(definition,seed);var rewards=catalog.Roll(run,402,definition.Start.Monsters[0]);
            Check.Equal(3,rewards.Length);
            foreach(var reward in rewards)
            {Check.True(reward.Durability<=45);LocalDungeonDropRules.ValidateReward(reward);damaged|=reward.Durability<45;}
            Check.Equal(JsonSerializer.Serialize(rewards),JsonSerializer.Serialize(catalog.Roll(run,402,definition.Start.Monsters[0])));
        }
        Check.True(damaged,"The production aggregator must pass frozen generation parameters to independent drops");
        return Task.CompletedTask;
    }

    private static Task InitialDurabilitySampling()
    {
        string source=Equipment.Replace("\r\n","\n").Replace("[rarity]\n0","[rarity]\n2");
        var candidate=Candidate(120,source);var room=Definition().Start with {PassiveObjectCodes=[13099]};
        var definition=Definition() with {Start=room,Rooms=[room]};
        var generation=LocalDungeonEquipmentGenerationParameters.Parse("[damaged equipment ratio]\n50",DefinitionHash);
        string ground=NativeGround.Replace("\r\n","\n").Replace("1 5 10000 10000 10000 10000 0","1 5 0 0 10000 0 0")
            .Replace("\n0 1000000 1000000 1000000 1000001 1000002 1000003 1000004\n","\n0 0 1000000 1000000 1000001 1000002 1000003 1000004\n");
        var main=LocalDungeonDropCatalog.Parse(Common,ground,[candidate],[definition],equipmentGeneration:generation);
        var objects=ObjectGenerationCatalog(definition,[candidate],generation,extra:true);
        var untouched=ObjectGenerationCatalog(definition,[candidate],LocalDungeonEquipmentGenerationParameters.Parse("",DefinitionHash));
        var mainDurability=new HashSet<ushort>();var objectDurability=new HashSet<ushort>();var extraDurability=new HashSet<ushort>();
        for(uint seed=0;seed<128;seed++)
        {
            var run=Run(definition,seed) with {RewardLevel=5};
            var ordinary=main.Roll(run,402,room.Monsters[0]).Single();
            var obj=objects.RollObject(run,room,13099).Single();
            foreach(var reward in new[]{ordinary,obj})
            {Check.True(reward.Durability is >=23 and <=45);LocalDungeonDropRules.ValidateReward(reward);}
            mainDurability.Add(ordinary.Durability);objectDurability.Add(obj.Durability);
            Check.Equal(JsonSerializer.Serialize(ordinary),JsonSerializer.Serialize(main.Roll(run,402,room.Monsters[0]).Single()));
            Check.Equal(JsonSerializer.Serialize(obj),JsonSerializer.Serialize(objects.RollObject(run,room,13099).Single()));
            var extra=objects.Roll(run,402,room.Monsters[0]).Single();
            Check.True(extra.Durability is >=23 and <=45);Check.Equal((byte)0,extra.Reinforcement);
            LocalDungeonDropRules.ValidateReward(extra);extraDurability.Add(extra.Durability);
            Check.Equal(JsonSerializer.Serialize(extra),JsonSerializer.Serialize(objects.Roll(run,402,room.Monsters[0]).Single()));
            Check.Equal((ushort)45,untouched.RollObject(run,room,13099).Single().Durability);
        }
        Check.True(mainDurability.Count>2&&objectDurability.Count>2&&extraDurability.Count>2);
        Check.True(mainDurability.Any(d=>d<45)&&objectDurability.Any(d=>d<45)&&extraDurability.Any(d=>d<45));
        return Task.CompletedTask;
    }
}
