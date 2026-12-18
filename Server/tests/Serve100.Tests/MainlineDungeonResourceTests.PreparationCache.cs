using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static Task PreparationCache()
    {
        string quest=LocalGameplayRulesTests.MeetNpc.Replace("normal","epic",StringComparison.Ordinal)
            .Replace("meet npc","clear map",StringComparison.Ordinal).Replace("100\n[/int data]","201\n[/int data]",StringComparison.Ordinal)
            +"[dungeon info]\n14 -1 15 -1\n[/dungeon info]\n[pre required quest]\n100\n[/pre required quest]\n";
        string table="[difficulty]\n`10` 100\n[/difficulty]\n[exp reward table]\n100 -1\n200 -1\n[/exp reward table]\n";
        foreach(string name in new[]{"green","grey","epic green","epic grey"})table+=$"[{name} level penalty]\n10 20 50\n";
        table+="[gold reward table]\n"+string.Join(' ',Enumerable.Repeat(100,200))+"\n";
        string source=ResourceCacheTests.Write("mainline-dungeon-preparation",
            Entry("list/quest.lst","100 `n_quest/first.qst`\n101 `n_quest/branch.qst`\n"),
            Entry("n_quest/first.qst",LocalGameplayRulesTests.MeetNpc),Entry("n_quest/branch.qst",quest),Entry("n_quest/questparameter.etc",table),
            Entry("list/worldmap.lst","20 `worldmap/main.wmp`\n"),Entry("worldmap/main.wmp",World),
            Entry("list/dungeon.lst","14 `dungeon/main.dgn`\n15 `dungeon/blocked.dgn`\n"),
            Entry("dungeon/main.dgn",Dungeon),Entry("dungeon/blocked.dgn",Dungeon.Replace(Maze(200,101),Maze(300,101),StringComparison.Ordinal)),
            Entry("list/map.lst","100 `map/100.map`\n101 `map/101.map`\n200 `map/200.map`\n201 `map/201.map`\n300 `map/300.map`\n"),
            Entry("map/100.map",Room),Entry("map/101.map",Room),Entry("map/200.map",Room+"[passive object]\n77 3 4 0\n[/passive object]\n"),
            Entry("map/201.map",Room),Entry("map/300.map",Room),Entry("list/monster.lst","51 `monster/local.mob`\n"),
            Entry("monster/local.mob","[name]\n`Local`\n"),Entry("list/aicharacter.lst","1 `aicharacter/local.aic`\n"));
        string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
        string directory=Path.Combine(Program.Work,"mainline-dungeon-preparation-cache");
        PvfResourceProvider Open()=>new(source,cacheDirectory:directory,sourceSha256:hash);
        (LocalMainlineDungeonCatalog Catalog,LocalQuestCatalog Quests,LocalCharacter Character) Prepare(PvfResourceProvider resources)
        {
            var quests=new LocalQuestCatalog(resources);quests.Prepare();
            var character=Character(new Quests());var state=character.Gameplay.Quests;
            character=character with {Gameplay=character.Gameplay with {Quests=state with
                {Active=state.Active.SetItem(101,state.Active[101] with {ObjectiveHash=quests.Get(101)!.Hash})}}};
            return (LocalMainlineDungeonCatalog.Prepare(resources,quests,[]),quests,character);
        }
        LocalDungeonDefinition CheckCatalog(LocalMainlineDungeonCatalog catalog,LocalCharacter character)
        {
            Check.True(catalog.Contains(20,14)&&catalog.Contains(20,15));
            var definition=catalog.Get(20,14,character,101,[101])!;
            Check.Equal((byte)1,definition.MazeIndex);Check.True(definition.QuestConnections.SetEquals([101]));
            Check.True(LocalDungeonNavigation.OrderedRooms(definition).Select(room=>room.MapId).SequenceEqual(new uint[]{200,201}));
            Check.Equal(51u,definition.Start.Monsters.Single().Code);Check.Equal((byte)23,definition.Start.Monsters.Single().Level);
            Check.Equal(77u,definition.Start.PassiveObjectCodes.Single());
            Check.Equal(new LocalDungeonResourceIssue(15,1,"Mainline map index entry is missing: 301"),catalog.Issues.Single());
            Check.Throws<InvalidDataException>(()=>catalog.Get(20,15,character,101,[101]));
            return definition;
        }

        string resourceHash;
        using(var cold=Open())
        {
            var prepared=Prepare(cold);resourceHash=CheckCatalog(prepared.Catalog,prepared.Character).ResourceHash;
            cold.FlushPreparationCache();
        }
        using(var warm=Open())
        {
            var prepared=Prepare(warm);
            Check.Equal(resourceHash,CheckCatalog(prepared.Catalog,prepared.Character).ResourceHash);
            Check.True(warm.PreparationCacheInfo is {Hits:2,Misses:0});
            var excluded=LocalMainlineDungeonCatalog.Prepare(warm,prepared.Quests,[14]);
            Check.True(!excluded.Contains(20,14)&&excluded.Contains(20,15));
            Check.Equal(1L,warm.PreparationCacheInfo.Misses);
            prepared.Quests.Prepare([100]);
            Check.Equal((byte)0,prepared.Catalog.Get(20,14,prepared.Character,101,[101])!.MazeIndex);
            Check.True(LocalMainlineDungeonCatalog.Prepare(warm,prepared.Quests,[]).Definitions.IsEmpty);
            Check.Equal(2L,warm.PreparationCacheInfo.Misses);
        }
        return Task.CompletedTask;
    }

    private static Task QuestOnlyPreparationCache()
    {
        string quest=LocalGameplayRulesTests.MeetNpc.Replace("normal","epic",StringComparison.Ordinal)
            .Replace("meet npc","clear map",StringComparison.Ordinal).Replace("100\n[/int data]","201\n[/int data]",StringComparison.Ordinal)
            +"[dungeon info]\n45 -1\n[/dungeon info]\n[pre required quest]\n100\n[/pre required quest]\n";
        string table="[difficulty]\n`10` 100\n[/difficulty]\n[exp reward table]\n100 -1\n200 -1\n[/exp reward table]\n";
        foreach(string name in new[]{"green","grey","epic green","epic grey"})table+=$"[{name} level penalty]\n10 20 50\n";
        table+="[gold reward table]\n"+string.Join(' ',Enumerable.Repeat(100,200))+"\n";
        string declaration=QuestOnlyDeclaration(45).Replace(" [","\n[",StringComparison.Ordinal)+"\n";
        string source=ResourceCacheTests.Write("quest-only-mainline-preparation",
            Entry("list/quest.lst","100 `n_quest/first.qst`\n101 `n_quest/branch.qst`\n"),
            Entry("n_quest/first.qst",LocalGameplayRulesTests.MeetNpc),Entry("n_quest/branch.qst",quest),Entry("n_quest/questparameter.etc",table),
            Entry("list/worldmap.lst","20 `worldmap/main.wmp`\n"),Entry("worldmap/main.wmp","[dungeon]\n45 [in progress] 101\n[/dungeon]\n"),
            Entry("list/dungeon.lst","45 `dungeon/main.dgn`\n"),
            Entry("dungeon/main.dgn","[minimum required level]\n21\n[basis level]\n23\n[maze info]\n"+declaration+Maze(200,101)),
            Entry("list/map.lst","200 `map/200.map`\n201 `map/201.map`\n"),Entry("map/200.map",Room),Entry("map/201.map",Room),
            Entry("list/monster.lst","51 `monster/local.mob`\n"),Entry("monster/local.mob","[name]\n`Local`\n"),
            Entry("list/aicharacter.lst","1 `aicharacter/local.aic`\n"));
        string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
        string directory=Path.Combine(Program.Work,"quest-only-mainline-preparation-cache");
        PvfResourceProvider Open()=>new(source,cacheDirectory:directory,sourceSha256:hash);
        string CheckCatalog(PvfResourceProvider resources)
        {
            var quests=new LocalQuestCatalog(resources);quests.Prepare();
            var catalog=LocalMainlineDungeonCatalog.Prepare(resources,quests,[]);var row=catalog.QuestOnlyMazes.Single();
            Check.True(catalog.Issues.IsEmpty);Check.Equal(45u,row.Dungeon);Check.Equal(0,row.Maze);Check.Equal(64,row.DeclarationHash.Length);
            Check.True(row.SelectorQuests.SequenceEqual(new ushort[]{101}));
            var actor=Character(new Quests());var state=actor.Gameplay.Quests;
            actor=actor with {Gameplay=actor.Gameplay with {Quests=state with
                {Active=state.Active.SetItem(101,state.Active[101] with {ObjectiveHash=quests.Get(101)!.Hash})}}};
            Check.Equal((byte)1,catalog.Get(20,45,actor,101,[101])!.MazeIndex);
            Check.True(catalog.Get(20,45,Character(new Quests(),false),0,[]) is null);
            return row.DeclarationHash;
        }
        string expected;
        using(var cold=Open()){expected=CheckCatalog(cold);cold.FlushPreparationCache();}
        using(var warm=Open())
        {Check.Equal(expected,CheckCatalog(warm));Check.True(warm.PreparationCacheInfo is {Hits:2,Misses:0});}
        return Task.CompletedTask;
    }

    private static (string Path,byte[] Body,int Type) Entry(string path,string text)=>(path,Encoding.ASCII.GetBytes(text),0);
}
