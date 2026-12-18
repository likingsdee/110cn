using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class DungeonAdvancementTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Advancement selectors preserve exact in-progress conditions and native difficulty byte",Selectors);
        yield return("First-awakening APC boss keeps script row category8 separate from combat boss classification",ApcProjection);
        yield return("Delayed entry cinematic requires a single bounded self trigger",DelayedEntryCinematic);
        yield return("First-awakening character entry cinematic accepts only its exact map trigger",EntryCinematic);
    }
    private static Task DelayedEntryCinematic()
    {
        const string trigger="[LIMIT] 1 [DELAY DO BEHAVIOR] [ME] 0 100";
        Check.Equal((int?)0,LocalDungeonCinematicBindings.DelayedEntryBehavior(trigger));
        foreach(string invalid in new[]{trigger.Replace("[LIMIT] 1","[LIMIT] 2"),trigger.Replace("100","101"),
            trigger.Replace("[ME]","[CHECKUP OBJECT]"),trigger.Replace("0 100","-1 100"),
            trigger.Replace("0 100","2147483648 100"),trigger+" [ON START MAP]",trigger+trigger})
            Check.True(LocalDungeonCinematicBindings.DelayedEntryBehavior(invalid) is null);
        return Task.CompletedTask;
    }
    private static Task EntryCinematic()
    {
        const string trigger="[ON START MAP]\n[LIMIT]\n1\n[WHICH]\n[CHARACTER]\n[DO BEHAVIOR]\n[CHECKUP OBJECT]\n0\n";
        Check.Equal((int?)0,LocalDungeonCinematicBindings.FirstAwakeningEntryBehavior(57791,trigger));
        Check.Equal((int?)0,LocalDungeonCinematicBindings.FirstAwakeningEntryBehavior(57792,trigger));
        foreach(string invalid in new[]{trigger.Replace("[CHARACTER]","[MONSTER]",StringComparison.Ordinal),
            trigger.Replace("[CHECKUP OBJECT]","[ME]",StringComparison.Ordinal),trigger.Replace("\n1\n","\n2\n",StringComparison.Ordinal),
            trigger+"[DO BEHAVIOR]\n[ME]\n1",trigger.Replace("\n0\n","\n2147483648\n",StringComparison.Ordinal)})
            Check.True(LocalDungeonCinematicBindings.FirstAwakeningEntryBehavior(57791,invalid) is null);
        Check.True(LocalDungeonCinematicBindings.FirstAwakeningEntryBehavior(57793,trigger) is null);
        return Task.CompletedTask;
    }
    private static Task ApcProjection()
    {
        const string map="[ai character]\n1521 -95 -277 0 `[character]` `[normal]` 0 0 2005 534 191 0 `[monster]` `[boss]` 0 0\n[/ai character]\n";
        var room=new LocalDungeonRoom(0,0,53546,[new(1,50,0)]);
        var projected=LocalDungeonCatalog.FirstAwakeningActors(room,map,50);
        var hostile=projected.Monsters[1];Check.Equal(2005U,hostile.Code);Check.Equal((byte)3,hostile.Type);Check.Equal((byte?)1,hostile.AiScriptIndex);
        Check.True(hostile.BlocksRoom);Check.Equal(new LocalDungeonCompanion(1521,50,5,0),projected.Companions.Single());
        foreach(string bad in new[]{map.Replace("2005","1521",StringComparison.Ordinal),map.Replace("[boss]","[normal]",StringComparison.Ordinal),map.Replace("0 0\n[/ai","0 1\n[/ai",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.FirstAwakeningActors(room,bad,50));
        var wire=new LocalDungeonWireRun(7123,0,0,0,0,0,53546,1,[new(2005,50,3){AiScriptIndex=1}]);
        byte[] packet=LocalDungeonPackets.Start(wire);
        // NOTI29: entry starts at19, script row at+2, category at+13.
        Check.Bytes(new byte[]{1,0,0,0},packet[21..25]);Check.Equal((byte)8,packet[32]);
        Check.Equal((byte)5,LocalDungeonPackets.Start(wire with {Monsters=[new(25437,100,0){AiScriptIndex=2}]} )[32]);
        return Task.CompletedTask;
    }
    private static Task Selectors()
    {
        const string maze="[quest connection]\n0 7103 -1\n[map specification]\n`map` 0 0 53546\n[/map specification]\n";
        Check.True(LocalDungeonCatalog.DistinctAdvancementMazes([maze,maze,maze.Replace("7103","7102",StringComparison.Ordinal)])
            .SequenceEqual(new[]{0,2}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.DistinctAdvancementMazes([maze,maze.Replace("53546","53545",StringComparison.Ordinal)]).ToArray());
        const string world="[dungeon]\n5100 [in progress] 4929 5100 [is clear quest] 5146 7123 -1\n[/dungeon]\n[extra map]\n[dungeon]\n5100 [in progress] 999\n[/dungeon]\n";
        Check.True(LocalDungeonCatalog.AdvancementSelectors(world,5100).SetEquals(new ushort[]{4929}));
        foreach(string bad in new[]{world.Replace("4929","0",StringComparison.Ordinal),world.Replace("[in progress]","[unknown]",StringComparison.Ordinal),
            "[dungeon]\n5100 [in progress] 4929 5100 [in progress] 4929\n[/dungeon]\n",
            "[dungeon]\n5100 [in progress]\n[/dungeon]\n","[dungeon]\n5100 -1 trailing\n[/dungeon]\n",
            "[dungeon]\n5100 -1\n", "[dungeon]\n5100 -1\n[/dungeon]\n[dungeon]\n5100 -1\n[/dungeon]\n"})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.AdvancementSelectors(bad,5100));
        var wire=new LocalDungeonWireRun(5100,0,2,1,0,1,95261,123,[]){Difficulty=2};
        byte[] info=LocalDungeonPackets.Info(wire);
        Check.Equal(36,info.Length);Check.Bytes(new byte[]{0xEC,0x13,0,0,2,0,0,0,2,1},info[..10]);
        return Task.CompletedTask;
    }
    internal static void ActualResources(PvfResourceProvider provider)
    {
        var quests=new LocalQuestCatalog(provider);
        quests.Prepare();
        var catalog=new LocalDungeonCatalog(provider,quests);
        TournamentResourceTests.ActualCatalog(catalog,quests);
        foreach(var (id,gate,dungeon,stage,rooms) in new (ushort,int,uint,byte,int)[]{(3358,7,7123,1,6),(4929,17,5100,2,4)})
        {
            var quest=quests.Get(id)!;Check.True(quest.UnsupportedReason is null,quest.UnsupportedReason??"Actual advancement quest must be supported");
            var character=TownRouteCatalogTests.Character(100,quest.Required.SelectMany(g=>g).ToArray()) with {Job=(byte)quest.Job};
            character=character with {Gameplay=character.Gameplay with {Initialized=true,
                Progression=character.Gameplay.Progression with {GrowType=(byte)(quest.Grow|((stage-1)<<4))},
                Quests=character.Gameplay.Quests with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(id,new(quest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
            Check.True(catalog.AvailableForCharacter(gate,character).Contains(dungeon));
            Check.True(catalog.Available(gate,100).IsEmpty);
            var definition=catalog.GetForCharacter(gate,dungeon,character,id,[id])
                ??throw new InvalidDataException("Actual advancement maze was not selected");
            Check.Equal(rooms,definition.Rooms.Length);
            Check.True(!definition.UsesOrdinaryRewards);Check.Equal(stage==2?(byte)2:(byte)0,definition.Difficulty);
            Check.True(catalog.IsQuestDestination(gate,dungeon,quest));
            if(stage==2)Check.True(definition.DisableDrops&&definition.DisableClearReward&&definition.DisableExperience);
            Check.True(!catalog.AvailableForCharacter(gate,character with {Level=1}).Contains(dungeon));
            var changed=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {GrowType=(byte)(quest.Grow|(stage<<4))}}};
            Check.True(!catalog.AvailableForCharacter(gate,changed).Contains(dungeon),"Wrong awakening stage must not expose target dungeon: "+dungeon);
            var stale=character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with {Active=character.Gameplay.Quests.Active.SetItem(id,new(new('F',64),[1],ImmutableHashSet<string>.Empty))}}};
            Check.True(catalog.GetForCharacter(gate,dungeon,stale,id,[id]) is null);
        }
        foreach(var (id,dungeon,maze,count) in new (ushort,uint,byte,int)[]{(12155,291100433,0,10),(12156,291100434,0,11),
            (12157,291100434,1,13),(12158,100000006,0,11),(12159,100000006,1,9),(12163,291100434,2,11),
            (12164,100000006,2,12),(12165,100000006,3,11),(12166,100000156,0,8),(12301,100000325,0,1),(6422,100000194,0,2)})
        {
            var quest=quests.Get(id)!;Check.True(quest.UnsupportedReason is null,quest.UnsupportedReason??"Actual advancement prerequisite must parse");
            var character=TownRouteCatalogTests.Character(100,quest.Required.SelectMany(group=>group).ToArray());
            character=character with {Gameplay=character.Gameplay with {Initialized=true,Progression=character.Gameplay.Progression with {GrowType=0x21},
                Quests=character.Gameplay.Quests with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(id,new(quest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
            int gate=id==6422?186:185;
            Check.True(LocalQuestsRules.AcceptanceIssue(character,quest,quests) is null,
                "Actual advancement prerequisite eligibility: "+id+" "+LocalQuestsRules.AcceptanceIssue(character,quest,quests));
            var definition=catalog.GetForCharacter(gate,dungeon,character,id,[id])??throw new InvalidDataException("Actual advancement prerequisite maze missing: "+id);
            Check.Equal(maze,definition.MazeIndex);Check.Equal(count,definition.Rooms.Length);Check.True(!definition.UsesOrdinaryRewards);
            Check.True(definition.Rooms.Any(room=>room.MapId==quest.Data[0]||room.MapAliases.Contains((uint)quest.Data[0])));
            var missing=character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty}}};
            Check.True(catalog.GetForCharacter(gate,dungeon,missing,id,[id]) is null);
            if(id==6422)Check.Equal(3,definition.Rooms.Sum(room=>room.Monsters.Count(actor=>actor.AiScriptIndex is not null)));
            if(id==12301)Check.True(definition.Start.Monsters[0] is {Dummy:true,Type:3});
        }
    }
}
