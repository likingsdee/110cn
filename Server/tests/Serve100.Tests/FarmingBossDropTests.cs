using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class FarmingBossDropTests
{
    private static readonly LocalItemTemplate First=new(100140512,LocalItemKind.Equipment,9,64,14,1,28,100,ushort.MaxValue,new('A',64)){WornSlotIsNative=true};
    private static readonly LocalItemTemplate Second=First with {TemplateId=100140511,ResourceHash=new('B',64)};
    private const string Source="[independent drop]\n0 109010644 0 300 300 300 600 300 1 1 1 1 1 0 0 -1 1\n[list]\n100140512 1 100140511 3\n[/list]\n[/independent drop]";
    private static LocalDungeonDefinition Definition()
    {
        var room=new LocalDungeonRoom(0,0,100,[new(109010644,135,3),new(109010644,135,0),new LocalDungeonMonster(109010644,135,3){Dummy=true}]);
        return new(100000178,100,0,0,0,room){Rooms=[room],ResourceHash=new('C',64),SelectableDifficulties=[2,3]};
    }
    private static LocalDungeonState Run(LocalDungeonDefinition definition,byte difficulty=2)=>new(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,184,
        [definition.Id],definition with {Difficulty=difficulty},123){RunId=Guid.Parse("b7de3abe-f426-43e0-acb6-a9070b72ce64"),Room=definition.Start,ActorFirst=402};
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Farming Boss inline probabilities use exact difficulty boundaries PVF weights and a stable frozen outcome",Boundaries);
        yield return("Farming Boss inline pools reject unsupported counts missing templates malformed tails and changed source identity",Refusals);
        yield return("Farming Boss independent gear appends to ordinary ground rewards without consuming special-card quota",Composition);
    }
    private static Task Boundaries()
    {
        var definition=Definition();var catalog=LocalFarmingBossDropCatalog.Parse(Source,[First,Second],[definition]);
        Check.Equal(2,catalog.TemplateCount);var run=Run(definition);var monster=definition.Start.Monsters[0];
        foreach(var test in new (uint Trigger,uint Choice,byte Difficulty,uint Expected)[]{(0,0,2,First.TemplateId),(299,1,2,Second.TemplateId),
            (300,0,2,0),(599,3,3,Second.TemplateId),(600,0,3,0)})
        {
            var values=new Queue<uint>([test.Trigger,test.Choice,5]);var rows=catalog.Roll(run with {Definition=run.Definition! with {Difficulty=test.Difficulty}},402,monster,_=>values.Dequeue());
            Check.Equal(test.Expected==0?0:1,rows.Length);
            if(!rows.IsEmpty){Check.Equal(test.Expected,rows[0].Template!.TemplateId);Check.Equal(6U,rows[0].QualitySeed);LocalDungeonDropRules.ValidateReward(rows[0]);}
        }
        Check.True(catalog.Roll(run,402,monster).SequenceEqual(catalog.Roll(run,402,monster)));
        Check.True(catalog.Roll(run,403,definition.Start.Monsters[1],_=>throw new InvalidOperationException()).IsEmpty);
        Check.True(catalog.Roll(run,404,definition.Start.Monsters[2],_=>throw new InvalidOperationException()).IsEmpty);
        Check.True(catalog.Roll(run with {Definition=run.Definition! with {Id=100000175}},402,monster).IsEmpty);
        Check.Throws<InvalidDataException>(()=>catalog.Roll(run with {Definition=run.Definition! with {Id=100000176}},402,monster));
        Check.Throws<InvalidDataException>(()=>catalog.Roll(run,402,monster,bound=>bound));
        return Task.CompletedTask;
    }
    private static Task Refusals()
    {
        var definition=Definition();
        foreach(string source in new[]{Source.Replace("1 1 1 1 1 0 0 -1 1","2 1 1 1 1 0 0 -1 1",StringComparison.Ordinal),
            Source.Replace("0 0 -1 1","1 0 -1 1",StringComparison.Ordinal),Source.Replace("300 300 300 600 300","1000001 300 300 600 300",StringComparison.Ordinal),
            Source.Replace("100140511 3","100140512 3",StringComparison.Ordinal),Source+" 9",Source.Replace("[/list]","",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalFarmingBossDropCatalog.Parse(source,[First,Second],[definition]));
        Check.Throws<InvalidDataException>(()=>LocalFarmingBossDropCatalog.Parse(Source,[First],[definition]));
        Check.Throws<InvalidDataException>(()=>LocalFarmingBossDropCatalog.Parse(Source,[First,Second with {MinimumLevel=99}],[definition]));
        var catalog=LocalFarmingBossDropCatalog.Parse(Source,[First,Second],[definition]);var run=Run(definition);
        Check.Throws<InvalidDataException>(()=>catalog.Roll(run with {Definition=run.Definition! with {ResourceHash=new('D',64)}},402,definition.Start.Monsters[0]));
        Check.Throws<InvalidDataException>(()=>catalog.Roll(run,405,definition.Start.Monsters[0]));
        Check.Throws<InvalidDataException>(()=>catalog.Roll(run with {Definition=run.Definition! with {Difficulty=1}},402,definition.Start.Monsters[0]));
        return Task.CompletedTask;
    }
    private static Task Composition()
    {
        var definition=Definition();var bosses=LocalFarmingBossDropCatalog.Parse(Source.Replace("300 300 300 600 300","1000000 1000000 1000000 1000000 1000000",StringComparison.Ordinal),[First,Second],[definition]);
        const string common="[gold drop ref table]\n135 10 0";
        const string ground="[item drop ref table]\n135 35 3\n[basis of rarity dicision]\n1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
        var candidate=new LocalDungeonDropCandidate(First.TemplateId,105,100,0,1,First.ResourceHash,First);
        var ordinary=LocalDungeonDropCatalog.Parse(common,ground,[candidate],[definition]);
        var catalog=LocalDungeonDropCatalog.Parse(common,ground,[candidate],[definition],bosses);
        Check.True(catalog.Hash!=ordinary.Hash);Check.Equal(2,catalog.FarmingBossTemplateCount);
        bool stacked=false;
        for(uint seed=0;seed<32;seed++)
        {
            var run=Run(definition) with {Seed=seed};var rewards=catalog.Roll(run,402,definition.Start.Monsters[0]);
            Check.True(rewards.Any(reward=>reward.Template is not null));Check.True(rewards.Length is 1 or 2);
            Check.True(rewards.SequenceEqual(catalog.Roll(run,402,definition.Start.Monsters[0])));
            if(rewards.Any(reward=>reward.Gold>0)&&rewards.Any(reward=>reward.Template is not null))stacked=true;
        }
        Check.True(stacked,"Independent Boss reward was replaced by an ordinary gold outcome");return Task.CompletedTask;
    }

    public static void ActualResources(PvfResourceProvider provider,LocalPvfItemTemplates items,IEnumerable<LocalDungeonDefinition> definitions)
    {
        var selected=definitions.Where(definition=>definition.Id is 100000178 or 100000179 or 100000180 or 100000181).ToArray();
        Check.Equal(4,selected.Length);
        var catalog=LocalFarmingBossDropCatalog.Prepare(provider,items,selected);Check.Equal(59,catalog.TemplateCount);
        foreach(var definition in selected)
        {
            var room=definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY);
            int index=Enumerable.Range(0,room.Monsters.Length).Single(index=>room.Monsters[index].Type==3&&!room.Monsters[index].Dummy);
            foreach(byte difficulty in definition.SelectableDifficulties)
            {
                var run=Run(definition,difficulty) with {Room=room};ushort actor=(ushort)(LocalDungeonNavigation.ActorBase(run)+index);
                Check.True(catalog.Roll(run,actor,room.Monsters[index],_=>300).IsEmpty);
                for(uint choice=0;choice<5900;choice+=100)
                {
                    var values=new Queue<uint>([299,choice,1]);var reward=catalog.Roll(run,actor,room.Monsters[index],_=>values.Dequeue()).Single();
                    var template=reward.Template!;Check.Equal((byte)100,template.MinimumLevel);LocalDungeonDropRules.ValidateReward(reward);
                    Check.True(LocalItemRules.SupportedNew(new(Guid.Empty,template,1,0,9,new(reward.QualitySeed,reward.Durability),new byte[119].ToImmutableArray(),[])));
                }
            }
        }
    }
}
