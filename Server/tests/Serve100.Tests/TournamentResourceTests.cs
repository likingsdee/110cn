using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class TournamentResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Tournament resources preserve arena, candidate order and fixed rewards",Parse);
    }
    internal static void ActualResources(PvfResourceProvider provider)
    {
        var dungeons=provider.ReadIndex("dungeon",1024*1024);var maps=provider.ReadIndex("map",1024*1024);
        var monsters=provider.ReadIndex("monster",1024*1024);var worlds=provider.ReadIndex("worldmap",1024*1024);
        string world=provider.ReadText(worlds.Entries[16],1024*1024);
        foreach(var (id,map,quest,reward) in new (uint,uint,ushort,uint)[]{(123,95265,5144,3329),(124,95266,5146,3323)})
        {
            Check.True(LocalDungeonCatalog.AdvancementSelectors(world,id).Contains(quest));
            var parsed=LocalDungeonCatalog.ParseTournament(id,map,provider.ReadText(dungeons.Entries[id],1024*1024),
                provider.ReadText(maps.Entries[map],1024*1024),code=>provider.ReadText(monsters.Entries[code],1024*1024));
            Check.Equal(15,parsed.Definition.Enemies.Length);Check.Equal(reward,parsed.Definition.RewardItem);
            Check.Equal((byte)75,parsed.Definition.BasisLevel);Check.Equal(64,parsed.ResourceHash.Length);
        }
    }
    internal static void ActualCatalog(LocalDungeonCatalog catalog,ILocalQuestCatalog quests)
    {
        foreach(var (id,dungeon,arena,reward) in new (ushort,uint,uint,uint)[]{(5144,123,95265,3329),(5146,124,95266,3323)})
        {
            var quest=quests.Get(id)??throw new InvalidDataException("Actual tournament quest is absent: "+id);
            Check.True(quest.UnsupportedReason is null,quest.UnsupportedReason??"Tournament quest must be supported");
            var character=TownRouteCatalogTests.Character(75,quest.Required.SelectMany(group=>group).ToArray()) with {Job=(byte)quest.Job};
            character=character with {Gameplay=character.Gameplay with {Initialized=true,
                Progression=character.Gameplay.Progression with {GrowType=(byte)(quest.Grow|0x10)},
                Quests=character.Gameplay.Quests with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(id,new(quest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
            Check.True(LocalQuestsRules.AcceptanceIssue(character,quest,quests) is null,"Actual tournament qualification: "+id);
            Check.True(catalog.AvailableForCharacter(16,character).Contains(dungeon));
            var definition=catalog.GetForCharacter(16,dungeon,character,id,[id])
                ??throw new InvalidDataException("Actual tournament dungeon is unavailable: "+id);
            var tournament=definition.Tournament??throw new InvalidDataException("Actual tournament metadata is absent: "+id);
            Check.Equal(15,tournament.Enemies.Length);Check.Equal((byte)75,tournament.BasisLevel);
            Check.Equal((byte)75,definition.MinimumLevel);Check.Equal((byte)2,definition.Difficulty);
            Check.Equal(arena,tournament.ArenaMapId);Check.Equal(reward,tournament.RewardItem);
            Check.True(definition.DisableDrops&&definition.DisableExperience&&!definition.UsesOrdinaryRewards);
            Check.True(!definition.DisableClearReward&&definition.QuestConnections.Contains(id));
            var noQuest=character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty}}};
            var wrongStage=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {GrowType=(byte)(quest.Grow|0x20)}}};
            var missingPrerequisite=character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty}}};
            foreach(var denied in new[]{noQuest,wrongStage,missingPrerequisite,character with {Level=74}})
            {
                Check.True(!catalog.AvailableForCharacter(16,denied).Contains(dungeon));
                Check.True(catalog.GetForCharacter(16,dungeon,denied,id,[id]) is null);
            }
        }
    }
    private static Task Parse()
    {
        const string dungeon="[tournament dungeon]\n1\n[minimum required level]\n75\n[basis level]\n75\n[designate dungeon difficulty]\n2\n"
            +"[enter without fatigue]\n1\n[tournament round fatigue]\n0\n[limit party count]\n1\n[disable drop item]\n[disable exp]\n[no fatigue]\n"
            +"[maze info]\n[size]\n1 1\n[start map]\n0 0\n[/start map]\n[boss map]\n0 0\n[/boss map]\n"
            +"[reward item rate]\n3329 100 1\n[/reward item rate]\n[tournament clear reward exp]\n0 0 1 0 2 0 3 0 4 0\n[/tournament clear reward exp]\n";
        string arena="[dungeon]\n123\n[/dungeon]\n[tournament enemies]\n1 `[monster]` "
            +string.Join(" ",Enumerable.Range(1,15).Select(code=>$"{code} 300 `enemy {code}`"))+"\n[/tournament enemies]\n";
        var result=LocalDungeonCatalog.ParseTournament(123,95265,dungeon,arena,_=>"[level]\n70 70\n");
        Check.Equal(3329U,result.Definition.RewardItem);Check.Equal(95265U,result.Definition.ArenaMapId);
        Check.Equal((byte)75,result.Definition.BasisLevel);Check.Equal(15,result.Definition.Enemies.Length);
        Check.Equal(1U,result.Definition.Enemies[0].Code);Check.Equal(15U,result.Definition.Enemies[^1].Code);
        var changed=LocalDungeonCatalog.ParseTournament(123,95265,dungeon,arena,_=>"[level]\n1 45\n");
        Check.True(result.ResourceHash!=changed.ResourceHash);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseTournament(123,95266,dungeon,arena,_=>"[level]\n70 70\n"));
        foreach(string bad in new[]{arena.Replace("2 300","1 300",StringComparison.Ordinal),arena.Replace("[monster]","[ai character]",StringComparison.Ordinal),
            arena.Replace("300","9000",StringComparison.Ordinal),arena.Replace("15 300 `enemy 15`","",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseTournament(123,95265,dungeon,bad,_=>"[level]\n70 70\n"));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseTournament(123,95265,dungeon.Replace("3329 100 1","3329 100 2",StringComparison.Ordinal),arena,_=>"[level]\n70 70\n"));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseTournament(123,95265,dungeon,arena,_=>""));
        return Task.CompletedTask;
    }
}
