using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private const string StormIntroductionQuest="[grade]\n`[episode]`\n[job]\n`[all]`\n[level]\n96 10000\n[type]\n`[clear map]`\n[sub type]\n-1\n[int data]\n100000548\n[/int data]\n[dungeon info]\n100000196 -1\n[/dungeon info]\n[pre required quest]\n12170\n[/pre required quest]\n";
    private const string StormIntroductionDungeon="[minimum required level]\n96\n[basis level]\n135\n[limit party count]\n1\n[maze info]\n[quest connection]\n0 12171 0\n[size]\n3 1\n[greed]\n`BBFFEE`\n[map specification]\n`map` 0 0 100000486 `map` 1 0 100000487 `layered` 1 0 100000488 `boss` 2 0 100000548\n[/map specification]\n[start map]\n0 0\n[/start map]\n[boss map]\n2 0\n[/boss map]\n";
    private static string StormIntroductionMap(uint id)
    {
        uint[] codes=id switch {100000486=>[210,211,211,211,210,210,210,107001260],100000487=>[210,210,210,210,210],
            100000488=>[1088,1088,1088,1088,1088],100000548=>[109010261],_=>throw new InvalidDataException("Unknown Storm story map")};
        return "[monster]\n"+string.Join('\n',codes.Select(code=>$"{code} 1 0 100 200 0 1 1 `[fixed]` `[{(id==100000548?"boss":"normal")}]`"))
            +"\n[/monster]\n"+(id==100000486?"[monster team]\n100 100 100 100 100 100 100 0\n[/monster team]\n":"");
    }
    internal static LocalDungeonDefinition StormIntroductionDefinition()
        =>LocalDungeonCatalog.ParseDefinition(100000196,StormIntroductionDungeon,StormIntroductionMap,_=>true,0,mainline:true)!;
    private static Task StormIntroduction()
    {
        var quests=new Quests();var quest=LocalQuestCatalog.Parse(12171,StormIntroductionQuest);
        quests.Rows[12171]=quest;quests.Rows[12170]=quests.Rows[100] with {Id=12170};
        var ids=new HashSet<uint>();var connections=new HashSet<ushort>();
        LocalMainlineDungeonCatalog.IncludeStormIntroduction(quests,ids,connections);
        Check.True(ids.SetEquals([100000196])&&connections.SetEquals([12171]));
        LocalMainlineDungeonCatalog Parse(string text,Func<uint,string>? map=null)=>LocalMainlineDungeonCatalog.Parse(
            new Dictionary<int,string>{{182,"[dungeon]\n100000196 [in progress] 12171\n[/dungeon]\n"}},ids,connections,quests,
            _=>text,map??StormIntroductionMap,_=>true);
        var catalog=Parse(StormIntroductionDungeon);
        var actor=TownRouteCatalogTests.Character(96,12170) with {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,
            Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12170,1),
                Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(12171,new(quest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        Check.True(catalog.Available(182,actor).SequenceEqual(new uint[]{100000196}),string.Join(';',catalog.Issues.Select(issue=>issue.Reason)));
        var definition=catalog.Get(182,100000196,actor,12171,[12171],0)!;
        var middle=definition.Rooms.Single(room=>room.X==1);Check.True(LocalStormLaneStory.Layer(definition,middle));
        Check.True(catalog.Get(182,100000196,actor,12171,[12171],1) is null);
        Check.Throws<InvalidDataException>(()=>catalog.Get(182,100000196,actor,12171,[]));
        foreach(var denied in new[]{actor with {Level=95},actor with {Gameplay=actor.Gameplay with {Initialized=false}},
            actor with {Gameplay=actor.Gameplay with {Quests=LocalQuestState.Empty}},
            actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=actor.Gameplay.Quests.Cleared.Add(12171,1)}}}})
            Check.True(catalog.Available(182,denied).IsEmpty);
        foreach(string invalid in new[]{StormIntroductionDungeon.Replace("135","136",StringComparison.Ordinal),
            StormIntroductionDungeon.Replace("96","95",StringComparison.Ordinal),StormIntroductionDungeon+"[disable drop item]\n",
            StormIntroductionDungeon.Replace("0 12171 0","0 12171 -1",StringComparison.Ordinal)})
            Check.True(Parse(invalid).Definitions.IsEmpty);
        Check.True(Parse(StormIntroductionDungeon,id=>id==100000488?StormIntroductionMap(id)+"[ai character]\n1\n[/ai character]\n":StormIntroductionMap(id)).Definitions.IsEmpty);
        Check.True(Parse(StormIntroductionDungeon,id=>id==100000488?StormIntroductionMap(id).Replace("1088 1 0","1088 1 1",StringComparison.Ordinal):StormIntroductionMap(id)).Definitions.IsEmpty);
        var owner=Guid.NewGuid();var run=new LocalDungeonState(owner,1,actor.Id,LocalDungeonPhase.Ready,182,[100000196],definition){Room=middle};
        ushort first=LocalDungeonNavigation.ActorBase(run),layer=LocalDungeonNavigation.SceneActorBase(run with {InCinematicLayer=true});
        Check.Equal(first+5,(int)layer);Check.Equal(layer,LocalDungeonNavigation.ActorBase(run with {Room=middle.CinematicLayer}));
        Check.Equal(layer+5,(int)LocalDungeonNavigation.ActorBase(run with {Room=definition.Rooms.Single(room=>room.X==2)}));
        return Task.CompletedTask;
    }
    private static async Task StormIntroductionResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var actor=TownRouteCatalogTests.Character(100,12196);
        actor=actor with {Town=78,Area=0,Gameplay=actor.Gameplay with {Initialized=true}};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
        var catalog=new LocalDungeonCatalog(resources,quests);
        for(ushort id=12168;id<=12172;id++)
        {
            var quest=quests.Get(id)!;
            Check.True(quest is {UnsupportedReason:null,Grade:"episode",MinimumLevel:96},"Storm episode quest must be executable: "+id);
            Check.Equal(id==12171?LocalQuestKind.ClearMap:LocalQuestKind.MeetNpc,quest.Kind);
            Check.True(quest.Required.Length==1&&quest.Required[0].SequenceEqual(new ushort[]{id==12168?(ushort)12196:(ushort)(id-1)}));
            actor=LocalQuestsRules.Accept(actor,assets,quest,quests);
            if(id==12171)
            {
                Check.True(catalog.AvailableForCharacter(182,actor).Contains(100000196),"Accepted Storm quest12171 must grant native gate182 story dungeon100000196");
                var definition=catalog.GetForCharacter(182,100000196,actor,12171,[12171],0)!;
                Check.True(definition is not null,"Storm story maze must prepare");
                Check.Equal((byte)0,definition!.Difficulty);Check.Equal(3,definition.Rooms.Length);
                Check.Equal(100000486U,definition.Start.MapId);Check.True(!definition.DisableDrops);
                var middle=definition.Rooms.Single(room=>room.X==1);
                Check.Equal(100000487U,middle.MapId);Check.Equal(100000488U,middle.CinematicLayer!.MapId);
                Check.Equal(5,middle.CinematicLayer.Monsters.Length);
                Check.Equal(19,LocalDungeonNavigation.Scenes(definition.Rooms).Sum(room=>room.Monsters.Length));
                Check.True(definition.Start.Monsters.Single(monster=>monster.Code==107001260) is {BlocksRoom:false});
                Check.True(LocalDungeonNavigation.Scenes(definition.Rooms).SelectMany(room=>room.Monsters).All(monster=>monster.Level==135));
                Check.True(catalog.GetForCharacter(182,100000196,actor,12171,[12171],1) is null);
                Check.True(!catalog.AvailableForCharacter(181,actor).Contains(100000196));
                foreach(var denied in new[]{actor with {Level=95},actor with {Gameplay=actor.Gameplay with {Initialized=false}},
                    actor with {Gameplay=actor.Gameplay with {Quests=LocalQuestState.Empty}},
                    actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty}}},
                    actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Active=actor.Gameplay.Quests.Active.SetItem(12171,
                        actor.Gameplay.Quests.Active[12171] with {ObjectiveHash="stale"})}}}})
                    Check.True(!catalog.AvailableForCharacter(182,denied).Contains(100000196));
                var boss=definition.Rooms.Single(room=>room.X==2);
                Check.True(boss is {MapId:100000548,Monsters.Length:1}&&boss.Monsters[0] is {Code:109010261,Type:3});
                var run=new LocalDungeonState(assets.Owner,1,actor.Id,LocalDungeonPhase.Ready,182,[100000196],definition)
                    {Room=boss,RunId=Guid.NewGuid(),InitializedRooms=ImmutableHashSet.Create((boss.X,boss.Y))};
                actor=LocalDungeonCombatRules.AdvanceRoom(actor,assets,run,boss,quests);
                Check.Equal(0U,actor.Gameplay.Quests.Active[12171].Remaining[0]);
                var nextEpisode=quests.Get(12172)!;
                Check.Equal("episode",nextEpisode.Grade);Check.Equal((ushort)0,nextEpisode.Parent);
                var wisdomNext=quests.Get(12175)!;
                Check.Equal("episode",wisdomNext.Grade);Check.Equal((ushort)0,wisdomNext.Parent);
                await LocalDungeonSettlementTests.StormIntroductionFlow(definition,quests,catalog);
            }
            actor=LocalQuestsRules.MarkCompleted(actor,quest);
        }
        Check.True(!catalog.AvailableForCharacter(182,actor).Contains(100000196));
        Check.True(catalog.AvailableForCharacter(182,actor).Contains(100000003),"Completing12172 unlocks ordinary Storm Lane");
    }
}
