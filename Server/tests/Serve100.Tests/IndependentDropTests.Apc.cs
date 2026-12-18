using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class IndependentDropTests
{
    private static Task ApcIndependentSampling()
    {
        string Direct(byte owner,uint item,string chance="1000000",int attempts=1,int cap=1)
            =>$"{owner} 700 {item} {chance} {chance} {chance} {chance} {chance} {attempts} 9 8 7 {cap} 0 0 -1 0\n";
        var catalog=LocalIndependentDropCatalog.Parse(Wrap(Direct(0,6001)+Direct(1,6002,"500000",7,3)),[Material(6001),Material(6002)]);
        Check.Equal(1,catalog.MonsterRecordCount);Check.Equal(1,catalog.ApcRecordCount);
        Check.True(catalog.HasSupportedEntries(700)&&catalog.HasSupportedEntries(700,true));
        var ordinary=RunAt(100);
        var apc=ordinary.Room!.Monsters[0] with {AiScriptIndex=31};
        var room=ordinary.Room with {Monsters=[apc]};
        var run=ordinary with {Room=room,Definition=ordinary.Definition! with {Start=room,Rooms=[room]}};
        var amounts=new HashSet<uint>();
        for(uint seed=0;seed<64;seed++)
        {
            var current=run with {Seed=seed};
            uint expected=Math.Min(3U,(uint)Enumerable.Range(0,7).Count(i=>Choice(current,catalog.Hash,(uint)i,1_000_000)<500000));
            var rewards=catalog.Roll(current,402,apc);amounts.Add(expected);
            Check.Equal(expected==0?0:1,rewards.Length);
            if(expected!=0){Check.Equal(6002U,rewards[0].Template!.TemplateId);Check.Equal(expected,rewards[0].StackCount);}
            Check.Equal(6001U,catalog.Roll(ordinary with {Seed=seed},402,ordinary.Room.Monsters[0]).Single().Template!.TemplateId);
            var changed=apc with {AiScriptIndex=0};var changedRoom=room with {Monsters=[changed]};
            Check.True(JsonSerializer.Serialize(rewards)==JsonSerializer.Serialize(catalog.Roll(current with {Room=changedRoom},402,changed)),
                "The map row index does not replace the AIC template ID or alter its independent draw identity");
        }
        Check.True(amounts.Count>1);
        foreach(var invalid in new[]{apc with {AiScriptIndex=64},apc with {Dummy=true},apc with {BlocksRoom=false},
            apc with {HellPhase=3},apc with {Type=2}})
        {
            var badRoom=room with {Monsters=[invalid]};
            Check.True(catalog.Roll(run with {Room=badRoom},402,invalid).IsEmpty);
        }
        Check.True(catalog.Roll(run with {PartyMemberCount=2},402,apc).IsEmpty);
        Check.True(catalog.Roll(run with {Definition=run.Definition! with {DisableDrops=true}},402,apc).IsEmpty);
        Check.True(catalog.Roll(run with {Definition=run.Definition! with {TowerOfGrief=true}},402,apc).IsEmpty);
        Check.True(LocalIndependentDropCatalog.Parse(Wrap(Direct(0,6001)),[Material(6001)]).Roll(run,402,apc).IsEmpty,
            "An APC cannot fall back to a same-numbered MON record");
        Check.True(LocalIndependentDropCatalog.Parse(Wrap(Direct(1,6002)),[Material(6002)]).Roll(ordinary,402,ordinary.Room.Monsters[0]).IsEmpty);
        Check.Throws<InvalidDataException>(()=>catalog.Roll(run,403,apc));
        return Task.CompletedTask;
    }

    private static void ActualApcIndependent(LocalIndependentDropCatalog catalog)
    {
        Check.True(catalog.HasSupportedEntries(10409,true));
        var monster=new LocalDungeonMonster(10409,70,0){AiScriptIndex=1};
        var room=new LocalDungeonRoom(0,0,21314,[monster]);
        var definition=Definition(89) with {Start=room,Rooms=[room]};
        var obtained=new HashSet<uint>();
        for(uint seed=0;seed<4096;seed++)
        {
            var run=Run(definition) with {Seed=seed};
            var rewards=catalog.Roll(run,402,monster);
            bool expected=Choice(run,catalog.Hash,0,1_000_000)<300000;
            Check.Equal(expected,rewards.Any(row=>row.Template?.TemplateId==3229));
            foreach(var reward in rewards)
            {
                uint id=reward.Template!.TemplateId;obtained.Add(id);
                Check.True(id==3229||id is >=10149045 and <=10149062);
                Check.True(id!=2749469&&id!=3309,"Event life fragments stay deferred and the normal zero chance stays zero");
                LocalDungeonDropRules.ValidateReward(reward);
            }
        }
        Check.True(obtained.Contains(3229)&&obtained.Any(id=>id>=10149045),"Actual AIC material and storybook pools must both remain obtainable");
        for(uint seed=0;seed<128;seed++)
        {
            var run=Run(definition with {Difficulty=1}) with {Seed=seed};
            var rewards=catalog.Roll(run,402,monster);
            Check.Equal(Choice(run,catalog.Hash,0,1_000_000)<400000,rewards.Any(row=>row.Template?.TemplateId==3229));
            Check.Equal(Choice(run,catalog.Hash,1,1_000_000)<700000,rewards.Any(row=>row.Template?.TemplateId==3309));
            Check.True(rewards.All(row=>row.Template?.TemplateId!=2749469));
        }
        Console.WriteLine($"Actual APC independent: MON={catalog.MonsterRecordCount}, AIC={catalog.ApcRecordCount}, AIC10409 outputs={string.Join(',',obtained.Order())}");
    }
}

internal static partial class MainlineDungeonResourceTests
{
    private static void ActualApcSources(LocalDungeonDropCatalog drops,ImmutableArray<LocalDungeonDefinition> definitions)
    {
        var sources=definitions.SelectMany(d=>d.Rooms.SelectMany(room=>room.Monsters
            .Where(m=>m.AiScriptIndex is not null&&drops.SupportsApcIndependent(
                new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,184,[d.Id],d){Room=room},m))
            .Select(m=>(Definition:d,Room:room,Monster:m)))).ToArray();
        Check.Equal(3,sources.Length);
        Check.True(sources.All(row=>row.Definition.Id==89&&row.Monster.Code==10409));
        Check.True(sources.Any(row=>row.Monster.Type==3)&&sources.Any(row=>row.Monster.Type==0));
        foreach(var row in sources)
        {
            var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,184,[89],row.Definition)
                {RunId=Guid.NewGuid(),Room=row.Room,ActorFirst=402};
            ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+row.Room.Monsters.IndexOf(row.Monster)));
            for(uint seed=0;seed<16;seed++)foreach(var reward in drops.Roll(run with {Seed=seed},actor,row.Monster))
                Check.True(reward.Gold==0&&reward.Template is not null&&reward.Template.TemplateId!=2749469);
        }
    }
}
