using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    // Independent grammar vectors of the frozen placeholder fields, not raw PVF replay.
    private static string QuestOnlyDeclaration(uint id)=>id switch
    {
        45=>"[size] 3 4 [greed] `BBFFMM AAAAKK JJNNOO CCCCCC` [start map] 1 3 0 3 [/start map] [boss map] 0 0 [/boss map] [map specification] `boss` 0 0 9310 [/map specification] [hit count] 50 50 50 50 50",
        233=>"[size] 2 1 [greed] `BBEE` [map specification] `map` 0 0 17244 `boss` 1 0 17245 [/map specification] [start map] 0 0 [/start map] [boss map] 1 0 [/boss map] [escape hell] 1 [anton dungeon] [designate dungeon difficulty] 2 [monsterapc diff table] `Dungeon/Anton_Normal/Table/MonsterApcDifficultyBonus_normal.tbl` [no giveup panalty] [recommend equipment] 0 0 0 0 12 6 0 0 0 0 [/recommend equipment] [recommend party] `>` 1 `>` 1 `>` 1 `>` 1 `>` 1 [/recommend party] [prohibit practice] 1 [raid normal dungeon]",
        517=>"[clear condition] [destroy object] 10601 1 [/clear condition] [size] 4 2 [greed] `BBMMAAAA AADDFFEE` [map specification] `map` 1 0 15347 `map` 1 1 15348 `map` 2 1 15350 `boss` 3 1 15351 [/map specification] [start map] 0 0 [/start map] [boss map] 3 1 [/boss map]",
        _=>throw new ArgumentOutOfRangeException(nameof(id))
    };
    private static Task QuestOnlyPlaceholders()
    {
        foreach(uint id in new uint[]{45,233,517})
        {
            var quests=new Quests();quests.Rows[101]=quests.Rows[101] with {DestinationDungeons=[checked((int)id)]};
            string declaration=QuestOnlyDeclaration(id).Replace(" [","\n[",StringComparison.Ordinal)+"\n";
            var reads=new HashSet<uint>();
            LocalMainlineDungeonCatalog Parse(string? world=null,string? changed=null,bool task=true,uint? dungeon=null,bool otherWorldOrdinary=false)
            {
                reads.Clear();uint target=dungeon??id;
                string script="[minimum required level]\n21\n[basis level]\n23\n[maze info]\n"+(changed??declaration)+(task?Maze(200,101):"");
                var worlds=new Dictionary<int,string>{{20,world??$"[dungeon]\n{target} [in progress] 101\n[/dungeon]\n"}};
                if(otherWorldOrdinary)worlds.Add(21,$"[dungeon]\n{target} -1\n[/dungeon]\n");
                return LocalMainlineDungeonCatalog.Parse(worlds,[target],
                    new HashSet<ushort>{101},quests,_=>script,map=>{reads.Add(map);if(map is 17244 or 17245)throw new InvalidDataException("Mainline map index entry is missing: "+map);return Room;},_=>true);
            }
            var catalog=Parse();var actor=Character(quests);
            Check.True(catalog.Issues.IsEmpty);var skipped=catalog.QuestOnlyMazes.Single();
            Check.Equal(id,skipped.Dungeon);Check.Equal(0,skipped.Maze);Check.Equal(64,skipped.DeclarationHash.Length);
            Check.True(skipped.SelectorQuests.SequenceEqual(new ushort[]{101}));
            Check.True(reads.SetEquals(new uint[]{200,201}),"The unselected legacy maze must not open its maps");
            Check.Equal((byte)1,catalog.Get(20,id,actor,101,[101])!.MazeIndex);
            Check.True(catalog.Available(20,actor).Contains(id));
            Check.True(catalog.Available(20,Character(quests,false)).IsEmpty);
            var done=actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with
                {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty,Cleared=actor.Gameplay.Quests.Cleared.Add(101,1)}}};
            Check.True(catalog.Available(20,done).IsEmpty);
            var stale=actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with
                {Active=actor.Gameplay.Quests.Active.SetItem(101,actor.Gameplay.Quests.Active[101] with {ObjectiveHash=new('F',64)})}}};
            Check.True(catalog.Available(20,stale).IsEmpty);
            Check.True(catalog.Available(20,actor with {Level=20}).IsEmpty);
            var ordinary=Parse($"[dungeon]\n{id} [in progress] 101 {id} -1\n[/dungeon]\n");
            Check.True(ordinary.QuestOnlyMazes.IsEmpty&&ordinary.Issues.Any(issue=>issue.Maze==0));
            var changed=Parse(changed:declaration+"[new qualification]\n1\n");
            Check.True(changed.QuestOnlyMazes.IsEmpty&&changed.Issues.Any(issue=>issue.Maze==0));
            var otherWorld=Parse(otherWorldOrdinary:true);
            Check.True(otherWorld.QuestOnlyMazes.IsEmpty&&otherWorld.Issues.Any(issue=>issue.Maze==0));
            var noTasks=Parse(task:false);
            Check.True(noTasks.QuestOnlyMazes.IsEmpty&&noTasks.Issues.Any(issue=>issue.Maze==0));
            var unknown=Parse(dungeon:46);
            Check.True(unknown.QuestOnlyMazes.IsEmpty&&unknown.Issues.Any(issue=>issue.Maze==0));
        }
        return Task.CompletedTask;
    }
}
