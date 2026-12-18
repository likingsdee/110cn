using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class WatcherResourceTests
{
    private static LocalWatcherTickets Tickets=>new(27,new(10312874,new('A',64),false),[],new('B',64));
    private const string Dungeon="""
        [minimum required level]
        100
        [basis level]
        135
        [hell party required item count add]
        -2 27
        [dungeon type]
        `guidance of wisdom`
        [designate dungeon difficulty]
        0
        [minimum enter fatigue]
        1
        [difficulty level]
        1 0 0 0 0
        [use fatigue only start dungeon]
        8
        [/use fatigue only start dungeon]
        [reward card]
        0
        [result board]
        0
        [disable clear reward]
        """;
    private const string Parameters="""
        [watcher gauge required]
        100000
        [watcher gauge max]
        300000
        [quest index]
        12483
        [town index]
        78
        [watcher gauge earning value]
        109013264 1800
        109013270 600
        109013255 210
        109013254 210
        109013263 12000
        109013273 1200
        109013256 500
        109013257 500
        [/watcher gauge earning value]
        [break in monster prob basic dungeon]
        109013261 150000
        109013271 5500
        [/break in monster prob basic dungeon]
        [break in monster create info]
        109013261 0 135 400 300 0
        109013271 0 135 600 300 0
        109013266 0 135 600 300 0
        109013265 0 135 600 300 0
        109013267 0 135 600 300 0
        109013268 0 135 650 300 0
        109013269 0 135 650 300 0
        [/break in monster create info]
        """;
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Watcher source freezes ETC gauge pairs and native intruder kind and weights",Resources);
        yield return("Watcher resource preparation rejects changed admission and incomplete native rows",Malformed);
        yield return("Watcher local weighted maze sampler retains all original source boundaries",Mazes);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Watcher four mazes and story destination keep separate admission and source identities",Actual);}
    private static LocalWatcherResources Parse(string dungeon=Dungeon,string parameters=Parameters)
        =>LocalDungeonCatalog.ParseWatcherResources(dungeon,parameters,Tickets,new('C',64),_=>true);
    private static Task Resources()
    {
        var value=Parse();Check.Equal(100000,value.RequiredGauge);Check.Equal(300000,value.MaximumGauge);
        Check.Equal(Tickets,value.Tickets);Check.Equal(8,value.GaugeAwards.Count);Check.Equal(12000,value.GaugeAwards[109013263]);
        Check.True(value.Intruders.SequenceEqual(new LocalWatcherIntruder[]{new(109013261,0,150000),new(109013271,0,5500)}));
        Check.Equal(new string('C',64),value.Hash);return Task.CompletedTask;
    }
    private static Task Malformed()
    {
        foreach(string invalid in new[]{Dungeon.Replace("-2 27","-2 18"),Dungeon.Replace("135","134"),
            Dungeon.Replace("100","99"),
            Dungeon.Replace("1 0 0 0 0","1 1 0 0 0"),Dungeon.Replace("[reward card]","[reward card]\n1\n[old reward card]"),
            Dungeon.Replace("8","7"),
            Dungeon.Replace("[disable clear reward]","")})
            Check.Throws<InvalidDataException>(()=>Parse(invalid));
        foreach(string invalid in new[]{Parameters.Replace("100000","99999"),Parameters.Replace("109013257 500","109013256 500"),
            Parameters.Replace("109013269 0 135 650 300 0","109013269 0 135 650 300"),
            Parameters.Replace("109013261 0 135","109013261 1 135"),Parameters.Replace("109013269 0 135","109013269 0 134"),
            Parameters.Replace("109013271 5500","109013271 0")})
            Check.Throws<InvalidDataException>(()=>Parse(parameters:invalid));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseWatcherResources(Dungeon,Parameters,Tickets,new('C',64),id=>id!=109013269));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseWatcherResources(Dungeon,Parameters,Tickets with {Count=18},new('C',64),_=>true));
        return Task.CompletedTask;
    }
    private static Task Mazes()
    {
        foreach(var (draw,expected) in new (uint,byte)[]{(0,0),(303703,0),(303704,1),(607407,1),(607408,2),(911110,2),(911111,3),(999999,3)})
            Check.Equal(expected,LocalDungeonCatalog.WatcherMaze(draw));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.WatcherMaze(1000000));return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();var catalog=new LocalDungeonCatalog(resources,quests);
        var normal=catalog.PreparedDefinitions().Where(d=>d.Id==100002511).OrderBy(d=>d.MazeIndex).ToArray();
        Check.Equal(4,normal.Length);Check.True(normal.Select(d=>d.MazeIndex).SequenceEqual(new byte[]{0,1,2,3}));
        Check.True(normal.Select(d=>d.Rooms.Length).SequenceEqual(new[]{2,2,2,4}));
        foreach(var dungeon in normal)
        {
            Check.True(dungeon.Watcher is not null);var source=dungeon.Watcher!;
            Check.Equal(100000,source.RequiredGauge);Check.Equal(300000,source.MaximumGauge);Check.Equal(8,source.GaugeAwards.Count);
            Check.Equal(27u,source.Tickets.Count);Check.Equal(12,source.Tickets.Passes.Length);Check.Equal(8,(int)dungeon.EntryFatigueCost);
            Check.Equal((ushort)0,dungeon.RoomFatigueCost);Check.Equal((uint)0,dungeon.ResourceVariant);Check.True(dungeon.DisableClearReward&&dungeon.HellDungeon);
            Check.True(dungeon.SelectableDifficulties.SequenceEqual(new byte[]{0}));
            Check.True(source.Intruders.SequenceEqual(new LocalWatcherIntruder[]{new(109013261,0,150000),new(109013271,0,5500)}));
            Check.True(source.Hash.Length==64&&source.Hash.All(Uri.IsHexDigit));
            var dummy=dungeon.Rooms.SelectMany(room=>room.Monsters).Single(m=>m.Code==109013272);Check.True(dummy.Dummy&&dummy.BlocksRoom);
        }
        var unlocked=TownRouteCatalogTests.Character(100,12483);unlocked=unlocked with {Gameplay=unlocked.Gameplay with {Initialized=true}};
        Check.Equal(catalog.GetForCharacter(182,100002511,unlocked,0,[],0,123)!.ResourceHash,
            catalog.GetForCharacter(182,100002511,unlocked,0,[],0,123)!.ResourceHash);
        Check.True(catalog.GetForCharacter(182,100002511,unlocked,0,[],0,0,1) is null);
        Check.True(catalog.AvailableForCharacter(182,unlocked).Contains(100002512),"Terminal Guide must be selectable after12483");
        Check.True(catalog.GetForCharacter(182,100002512,unlocked,0,[],0) is not null);
        var terminal=catalog.PreparedDefinitions().Where(d=>d.Id==100002512).OrderBy(d=>d.MazeIndex).ToArray();
        Check.Equal(8,terminal.Length);
        Check.True(terminal.Select(d=>d.MazeIndex).SequenceEqual(Enumerable.Range(0,8).Select(i=>(byte)i)));
        Check.True(terminal.All(d=>d.Rooms.Length==11&&d.EntryFatigueCost==8&&d.RoomFatigueCost==0&&d.DisableClearReward));
        Check.True(terminal.All(d=>d.Rooms.SelectMany(r=>r.Monsters).Count(m=>m.Code==109013275&&m.Dummy&&m.BlocksRoom)==1));
        var quest=quests.Get(12483)!;Check.True(quest is {Kind:LocalQuestKind.ClearCondition,UnsupportedReason:null});
        var actor=TownRouteCatalogTests.Character(100,12196);actor=actor with {Gameplay=actor.Gameplay with {Initialized=true,
            Quests=actor.Gameplay.Quests with {Active=actor.Gameplay.Quests.Active.Add(12483,new(quest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        ImmutableArray<ushort> Eligible(LocalCharacter c)=>c.Gameplay.Quests.Active.Keys.Where(id=>catalog.IsQuestDestination(182,100002576,quests.Get(id)!)).ToImmutableArray();
        Check.True(Eligible(actor).SequenceEqual(new ushort[]{12483}));Check.True(catalog.AvailableForCharacter(182,actor).Contains(100002576));
        var story=catalog.GetForCharacter(182,100002576,actor,12483,Eligible(actor),0);
        Check.True(story is not null);Check.True(story!.Watcher is null);Check.Equal(0u,story.EntryTicketCount);Check.Equal((byte)100,story.BasisLevel);
        Check.Equal(2,story.Rooms.Length);Check.True(story.Rooms.Select(room=>room.MapId).Order().SequenceEqual(new uint[]{100003453,100003512}));
        Check.True(!story.Rooms.SelectMany(room=>room.Monsters).Any(monster=>monster.Code==109013272));
        Check.True(story.Rooms.Single(room=>room.MapId==100003512).Monsters.Single(monster=>monster.Code==109013276)
            is {Type:3,Dummy:false,BlocksRoom:true});
        Check.True(!story.DisableClearReward);
        Check.True(!catalog.IsQuestDestination(182,100002511,quest));Check.True(catalog.GetForCharacter(182,100002576,actor,0,[],0) is null);
        foreach(var denied in new[]{actor with {Level=99},actor with {Gameplay=actor.Gameplay with {Initialized=false}},
            actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty}}},
            actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty}}},
            actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=actor.Gameplay.Quests.Cleared.Add(12483,2)}}},
            actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Active=actor.Gameplay.Quests.Active.SetItem(12483,new("wrong",[1],ImmutableHashSet<string>.Empty))}}}})
        {
            Check.True(!catalog.AvailableForCharacter(182,denied).Contains(100002576));
            Check.True(catalog.GetForCharacter(182,100002576,denied,12483,Eligible(denied),0) is null);
        }
        Check.True(catalog.GetForCharacter(2,100002576,actor,12483,Eligible(actor),0) is null);
        Check.True(catalog.GetForCharacter(182,100002576,actor,12483,Eligible(actor),1) is null);
        return Task.CompletedTask;
    }
}
