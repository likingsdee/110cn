using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static Task ActualMemoryLandRouteRules()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var dungeons=resources.ReadIndex("dungeon",1<<20).Entries;
        var maps=resources.ReadIndex("map",1<<20).Entries;
        var monsters=resources.ReadIndex("monster",1<<20).Entries;
        var aics=resources.ReadIndex("aicharacter",1<<20).Entries;
        var definition=LocalDungeonCatalog.ParseDefinition(100000177,resources.ReadText(dungeons[100000177],1<<20),
            id=>resources.ReadText(maps[id],1<<20),id=>monsters.ContainsKey(id),null,false,id=>aics.ContainsKey(id),
            new LocalMonsterObjectTypes(resources,monsters).Lookup)!;
        uint[] named=[107002218,107002220,107002222];uint[] bosses=[107002219,107002221,107002223];
        var sources=named.Select(code=>definition.Rooms.Single(room=>room.Monsters.Any(monster=>monster.Code==code))).ToArray();
        var bossRoom=definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY);
        Check.Equal(11,definition.Rooms.Length);
        Check.Equal(56,definition.Rooms.Sum(room=>room.Monsters.Length));
        Check.True(bosses.All(code=>bossRoom.Monsters.Count(monster=>monster.Code==code)==1));
        var initial=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,184,[definition.Id],definition)
            {ActorFirst=402,Room=definition.Start};
        var slots=named.Select((code,index)=>Enumerable.Range(0,sources[index].Monsters.Length).Single(slot=>sources[index].Monsters[slot].Code==code)).ToArray();
        var actors=sources.Select((room,index)=>checked((ushort)(LocalDungeonNavigation.ActorBase(initial with {Room=room})+slots[index]))).ToArray();
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.PrepareMemoryLandBossRoom(initial,bossRoom));
        for(int first=0;first<3;first++)
        for(int second=0;second<3;second++)
        {
            if(first==second)continue;
            var one=initial with {DeadActors=[actors[first]]};
            Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.PrepareMemoryLandBossRoom(one,bossRoom));
            var two=one with {DeadActors=one.DeadActors.Add(actors[second])};
            int remaining=3-first-second;var source=sources[remaining];
            var projected=LocalDungeonNavigation.PrepareMemoryLandBossRoom(two,source);
            Check.Equal(source.Monsters.Length,projected.Monsters.Length);
            for(int index=0;index<source.Monsters.Length;index++)
                if(index==slots[remaining])Check.True(projected.Monsters[index] is {Code:0,Dummy:true,BlocksRoom:false});
                else Check.Equal(source.Monsters[index],projected.Monsters[index]);
            Check.Equal(named[remaining],source.Monsters[slots[remaining]].Code);
            Check.Equal(LocalDungeonNavigation.ActorBase(two with {Room=source}),LocalDungeonNavigation.ActorBase(two with {Room=projected}));
            Check.True(projected.Monsters.SequenceEqual(LocalDungeonNavigation.PrepareMemoryLandBossRoom(two,source).Monsters));
            var final=LocalDungeonNavigation.PrepareMemoryLandBossRoom(two,bossRoom);
            Check.Equal(bossRoom.Monsters.Length,final.Monsters.Length);
            Check.Equal(1,final.Monsters.Count(monster=>bosses.Contains(monster.Code)));
            Check.True(final.Monsters.Any(monster=>monster.Code==bosses[remaining]&&monster.Type==3&&!monster.Dummy));
            Check.Equal(LocalDungeonNavigation.ActorBase(two with {Room=bossRoom}),LocalDungeonNavigation.ActorBase(two with {Room=final}));
            for(int index=0;index<bossRoom.Monsters.Length;index++)
                if(!bosses.Contains(bossRoom.Monsters[index].Code))Check.Equal(bossRoom.Monsters[index],final.Monsters[index]);
        }
        return Task.CompletedTask;
    }
}
