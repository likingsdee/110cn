using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class SkyQuestDungeonResourceTests
{
    internal static ILocalQuestCatalog GolemQuests()
    {
        var quests=(Quests)PuppetQuests();
        foreach(var (id,map,previous) in new (ushort,uint,ushort)[]{(3170,57918,3169),(3171,57926,3170)})
            quests.Definitions[id]=Objective(id,map,previous) with {MinimumLevel=20,DestinationDungeons=[13]};
        return quests;
    }
    internal static LocalQuestState GolemState(ILocalQuestCatalog quests,ushort id=3170)=>PuppetState(quests,id) with
    {
        Cleared=(id==3171?new ushort[]{3167,3168,3169,3170}:new ushort[]{3167,3168,3169}).ToImmutableDictionary(q=>q,_=>(byte)1)
    };
    private static LocalCharacter GolemCharacter(ILocalQuestCatalog quests,ushort id=3170)=>PuppetCharacter(quests,0) with
        {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=GolemState(quests,id)}};
    private static string GolemDungeon=>"[minimum required level]\n20\n[basis level]\n22\n"
        +PuppetMaze(0,[(0,4,58614),(1,4,58615),(1,3,58616),(2,3,58617),(1,2,58618),(2,2,58619),(2,1,58620),(1,1,58621),(2,0,58630)],5)
        +"[maze info]\nunsupported legacy maze\n"
        +PuppetMaze(3170,[(3,1,57912),(2,1,57913),(1,1,57914),(0,1,57915),(0,0,57916),(1,0,57917),(2,0,57918)])
        +PuppetMaze(3171,[(2,2,57919),(3,2,57920),(3,1,57921),(2,1,57922),(3,0,57923),(2,0,57924),(1,0,57925),(0,0,57926)]);
    private static string GolemRoom(uint map)=>Room+(map is 57912 or 57918?"[ai character]\n2012 865 222 0 `[character]` `[normal]` 0 0\n[/ai character]\n":
        map==57926?"[ai character]\n6114 1238 314 0 `[character]` `[normal]` 0 0 2012 1861 299 0 `[character]` `[normal]` 0 0\n[/ai character]\n":"");
    internal static LocalDungeonCatalog GolemCatalog(ILocalQuestCatalog quests)=>LocalDungeonCatalog.ParsePassResources(13,World,GolemDungeon,GolemRoom,code=>code==51,quests);
    private static Task GolemResources()
    {
        var quests=GolemQuests();var catalog=GolemCatalog(quests);var c=GolemCharacter(quests);
        Check.True(catalog.Available(185,100).IsEmpty&&catalog.Get(185,13,100) is null);
        foreach(var id in new ushort[]{0,3170,3171})
        {
            c=GolemCharacter(quests,id);Check.True(catalog.AvailableForCharacter(185,c).SequenceEqual(new uint[]{13}));
            var d=catalog.GetForCharacter(185,13,c,id,id==0?[]:[id])!;
            Check.Equal(id==0?(byte)0:id==3170?(byte)2:(byte)3,d.MazeIndex);
            if(id!=0)Check.Equal(d,catalog.GetForCharacter(185,13,c,0,[id]));
        }
        foreach(var denied in new[]{c with {Level=19},c with {Gameplay=c.Gameplay with {Initialized=false}},
            c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Remove(3167)}}}})
        {Check.True(catalog.AvailableForCharacter(185,denied).IsEmpty);Check.True(catalog.GetForCharacter(185,13,denied,3171,[3171]) is null);}
        Check.Throws<InvalidDataException>(()=>catalog.GetForCharacter(185,13,c,3171,[]));
        var missing=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Remove(3170)}}};
        Check.True(catalog.GetForCharacter(185,13,missing,0,[3171]) is {MazeIndex:0});
        var changed=(Quests)quests;changed.Definitions[3171]=changed.Definitions[3171] with {Hash=new string('D',64)};
        Check.True(catalog.GetForCharacter(185,13,c,0,[3171]) is {MazeIndex:0});
        var boss=catalog.PreparedDefinitions().Single(d=>d.MazeIndex==3).Rooms.Single(r=>r.MapId==57926);
        Check.True(boss.Companions.SequenceEqual(new LocalDungeonCompanion[]{new(6114,22,5,0),new(2012,22,5,1)}));
        Check.Equal(3,catalog.PreparedDefinitions().Length);
        return Task.CompletedTask;
    }
    private static Task GolemResourceFailures()
    {
        var quests=GolemQuests();
        foreach(string world in new[]{World.Replace("13 3167","13 [in progress] 3167",StringComparison.Ordinal),World.Replace("13 3167","13 -1",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParsePassResources(13,world,GolemDungeon,GolemRoom,_=>true,quests));
        foreach(string dungeon in new[]{GolemDungeon.Replace("58630","58622",StringComparison.Ordinal),GolemDungeon.Replace("57918","57927",StringComparison.Ordinal),GolemDungeon.Replace("0 3170 -1","0 3170 2",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParsePassResources(13,World,dungeon,GolemRoom,_=>true,quests));
        foreach(string bad in new[]{Room,GolemRoom(57926).Replace("6114","2012",StringComparison.Ordinal),GolemRoom(57926).Replace("[/ai character]","[quest condition]\n3171\n[/quest condition]\n[/ai character]",StringComparison.Ordinal),GolemRoom(57926).Replace("0 0 2012","1 0 2012",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParsePassResources(13,World,GolemDungeon,map=>map==57926?bad:GolemRoom(map),_=>true,quests));
        return Task.CompletedTask;
    }
    private static void GolemActualResources(LocalDungeonCatalog catalog,ILocalQuestCatalog quests)
    {
        Check.Equal(3,catalog.PreparedDefinitions().Count(d=>d.Id==13));
        foreach(var (id,maze,start,boss,count) in new (ushort,byte,uint,uint,int)[]{(0,0,58614,58630,9),(3170,2,57912,57918,7),(3171,3,57919,57926,8)})
        {
            var c=GolemCharacter(quests,id);var d=catalog.GetForCharacter(185,13,c,id,id==0?[]:[id])!;
            Check.True(catalog.AvailableForCharacter(185,c).SequenceEqual(new uint[]{12,13}));
            Check.Equal(maze,d.MazeIndex);Check.Equal(start,d.Start.MapId);Check.Equal(count,d.Rooms.Length);
            var end=d.Rooms.Single(r=>r.X==d.BossX&&r.Y==d.BossY);Check.Equal(boss,end.MapId);
            Check.Equal(id==3171?3:1,end.Monsters.Count(m=>m.Type==3));
            if(id==3171)
            {
                // The matched map57926 has two combat bosses and a third
                // 63821 [dummy] [boss] row; dummy is independent of category.
                Check.True(end.Monsters.Where(m=>m.Type==3&&!m.Dummy).Select(m=>m.Code).SequenceEqual(new uint[]{50094,59521}));
                Check.True(end.Monsters.Single(m=>m.Dummy) is {Code:63821,Type:3});
            }
            Check.True(d.Rooms.SelectMany(r=>r.Monsters).Select(m=>m.Level).Distinct().SequenceEqual(new byte[]{22}));
            if(id==3170){Check.True(d.Start.Companions.SequenceEqual(new LocalDungeonCompanion[]{new(2012,22,5,0)}));Check.True(end.Companions.SequenceEqual(d.Start.Companions));}
            if(id==3171)Check.True(end.Companions.SequenceEqual(new LocalDungeonCompanion[]{new(6114,22,5,0),new(2012,22,5,1)}));
            AssertReachable(d);
        }
    }
}
