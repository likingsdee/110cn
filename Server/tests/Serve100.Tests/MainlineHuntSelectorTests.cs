using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class MainlineHuntSelectorTests
{
    private const string Text = """
        [grade]
        `[epic]`
        [job]
        `[all]`
        [level]
        57 10000
        [type]
        `[hunt monster]`
        [sub type]
        -1
        [int data]
        159 -1 -5 53
        [/int data]
        [dungeon info]
        159 -1
        [/dungeon info]
        [pre required quest]
        3461
        [/pre required quest]
        """;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Mainline hunt selector minus5 retains exact ordinary difficulty and rejects other special selectors", ResourceContract);
        yield return ("Mainline hunt selector minus5 advances only matching ordinary monster deaths with frozen objective identity", DeathMatching);
        yield return ("Mainline events and quest drops distinguish actual difficulty from wildcard and normal-only rules", DifficultyMatching);
    }

    private sealed class Catalog(LocalQuestDefinition quest) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id)=>id==quest.Id?quest:null;
        public ImmutableArray<LocalQuestDefinition> All=>[quest];
        public uint ExperienceReward(LocalQuestDefinition definition,byte level)=>0;
    }
    private static LocalCharacter Active(LocalQuestDefinition q,uint remaining=53)
    {
        var c=TownRouteCatalogTests.Character(57,3461);
        return c with {Gameplay=c.Gameplay with {Initialized=true,Quests=c.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(q.Id,new(q.Hash,[remaining],ImmutableHashSet<string>.Empty))}}};
    }
    private static LocalQuestDungeonEvent Death(string key="death-one",int dungeon=159,int code=65314,int kind=1)=>
        new(key,dungeon,LocalQuestDungeonEventKind.MonsterKilled,code,kind);
    private static LocalCharacter Advance(LocalCharacter c,LocalQuestDefinition q,LocalQuestDungeonEvent evidence)=>
        LocalQuestsRules.AdvanceDungeon(c,new LocalAssetsSnapshot(Guid.NewGuid(),1,c.Id,0,[]),evidence,new Catalog(q));
    private static uint Remaining(LocalCharacter c)=>c.Gameplay.Quests.Active[3462].Remaining[0];

    private static Task ResourceContract()
    {
        var q=LocalQuestCatalog.Parse(3462,Text);
        Check.Equal(LocalQuestKind.HuntMonster,q.Kind);Check.True(q.Data.SequenceEqual(new[]{159,-1,-5,53}));
        Check.Equal((byte)57,q.MinimumLevel);Check.True(q.Required.Single().SequenceEqual(new ushort[]{3461}));
        foreach(int selector in new[]{-1,-2,-3,-4,-6,-11,0})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3462,Text.Replace("159 -1 -5 53",$"159 -1 {selector} 53",StringComparison.Ordinal)));
        foreach(int difficulty in new[]{-2,5,6})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3462,Text.Replace("159 -1 -5 53",$"159 {difficulty} -5 53",StringComparison.Ordinal)));
        // Hunt rows may pin a native difficulty (674/675 require 勇士 level 2); -1 stays "any".
        foreach(int difficulty in new[]{0,1,2,3,4})
            Check.Equal(difficulty,LocalQuestCatalog.Parse(3462,Text.Replace("159 -1 -5 53",$"159 {difficulty} -5 53",StringComparison.Ordinal)).Data[1]);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3462,Text.Replace("hunt monster","hunt enemy",StringComparison.Ordinal)
            .Replace("159 -1 -5 53","159 -1 -5 1 53",StringComparison.Ordinal)));
        var exact=LocalQuestCatalog.Parse(3462,Text.Replace("159 -1 -5 53","159 -1 65314 53",StringComparison.Ordinal));
        Check.Equal(65314,exact.Data[2]);
        return Task.CompletedTask;
    }

    private static Task DeathMatching()
    {
        var q=LocalQuestCatalog.Parse(3462,Text);var c=Active(q);
        foreach(int code in new[]{65314,69022,107000197})
            Check.Equal(52U,Remaining(Advance(c,q,Death(code:code))));
        foreach(var evidence in new[]{Death(dungeon:158),Death(kind:2),Death(kind:3),Death(code:0),Death(code:-5),
            Death() with {Kind=LocalQuestDungeonEventKind.RoomCleared},Death() with {Kind=LocalQuestDungeonEventKind.DungeonCleared}})
            Check.True(ReferenceEquals(c,Advance(c,q,evidence)));
        var advanced=Advance(c,q,Death());
        Check.True(ReferenceEquals(advanced,Advance(advanced,q,Death())),"One permanent source identity cannot count twice");
        Check.Equal(51U,Remaining(Advance(advanced,q,Death("death-two",code:69022))));
        var stale=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.SetItem(q.Id,
            c.Gameplay.Quests.Active[q.Id] with {ObjectiveHash="STALE-OWNER-HASH"})}}};
        Check.Throws<InvalidDataException>(()=>Advance(stale,q,Death()));
        Check.Throws<InvalidDataException>(()=>Advance(c,q with {Hash="CHANGED-RESOURCE"},Death()));
        var exact=LocalQuestCatalog.Parse(3462,Text.Replace("159 -1 -5 53","159 -1 65314 53",StringComparison.Ordinal));
        var exactCharacter=Active(exact);
        Check.Equal(52U,Remaining(Advance(exactCharacter,exact,Death(code:65314))));
        Check.True(ReferenceEquals(exactCharacter,Advance(exactCharacter,exact,Death(code:69022))));
        var absent=c with {Gameplay=c.Gameplay with {Quests=LocalQuestState.Empty}};
        Check.True(ReferenceEquals(absent,Advance(absent,q,Death())));
        return Task.CompletedTask;
    }

    private static Task DifficultyMatching()
    {
        var basis=LocalQuestCatalog.Parse(3462,Text);
        // Synthetic frozen definitions exercise the matching boundary without
        // expanding the resource parser's currently accepted difficulty rows.
        foreach(var kind in new[]{LocalQuestKind.HuntMonster,LocalQuestKind.HuntEnemy})
        foreach(int requested in new[]{-1,0,2})
        {
            var q=basis with {Kind=kind,Data=kind==LocalQuestKind.HuntMonster?[159,requested,65314,53]:[159,requested,65314,1,53]};
            var c=Active(q);
            foreach(int actual in new[]{0,2,4})
                Check.Equal(requested==-1||actual>=requested?52U:53U,Remaining(Advance(c,q,Death() with {Difficulty=actual})));
            foreach(int invalid in new[]{-1,5,255})Check.Throws<InvalidDataException>(()=>Advance(c,q,Death() with {Difficulty=invalid}));
        }
        foreach(int requested in new[]{-1,0,2})
        {
            var q=basis with {Kind=LocalQuestKind.ClearCondition,Subtype=6,Data=[159,requested]};
            var c=Active(q,1);
            foreach(int actual in new[]{0,2,4})
                Check.Equal(requested==-1||actual>=requested?0U:1U,Remaining(Advance(c,q,
                    new("clear",159,LocalQuestDungeonEventKind.DungeonCleared,Difficulty:actual))));
            var rooms=q with {Subtype=11,Data=[159,requested,2]};
            foreach(int actual in new[]{0,2,4})
                Check.Equal(requested==-1||actual>=requested?1U:2U,Remaining(Advance(Active(rooms,2),rooms,
                    new("room",159,LocalQuestDungeonEventKind.RoomCleared,Difficulty:actual))));
        }
        var wildcard=new LocalQuestDropRule(65314,1,159,-1,10164820,1,100,1);
        foreach(int actual in new[]{0,2,4})
        {
            Check.True(LocalQuestDrops.Matches(wildcard,159,65314,1,actual));
            Check.True(LocalQuestDrops.Matches(wildcard with {Difficulty=0},159,65314,1,actual));
            Check.Equal(actual>=2,LocalQuestDrops.Matches(wildcard with {Difficulty=2},159,65314,1,actual));
        }
        foreach(int invalid in new[]{-1,5,255})Check.True(!LocalQuestDrops.Matches(wildcard,159,65314,1,invalid));
        var seeking=basis with {Kind=LocalQuestKind.Seeking,Required=[],Data=[10164820,1],DropRules=[wildcard with {Difficulty=0}]};
        var collector=Active(seeking,1);var catalog=new Catalog(seeking);
        foreach(int valid in new[]{0,2,4})Check.True(LocalQuestDrops.HasSource(collector,catalog,159,65314,1,valid));
        foreach(int invalid in new[]{-1,5})Check.True(!LocalQuestDrops.HasSource(collector,catalog,159,65314,1,invalid));
        return Task.CompletedTask;
    }

    internal static void ActualResources(ILocalQuestCatalog catalog)
    {
        var q=catalog.Get(3462)!;
        Check.True(q.UnsupportedReason is null,q.UnsupportedReason ?? "Actual mainline3462 must prepare");
        Check.Equal(LocalQuestKind.HuntMonster,q.Kind);Check.Equal(-1,q.Subtype);
        Check.True(q.Data.SequenceEqual(new[]{159,-1,-5,53}));
        Check.True(q.DestinationDungeons.SequenceEqual(new[]{159}));
        Check.True(q.Required.Single().SequenceEqual(new ushort[]{3461}));
        Check.Equal((byte)57,q.MinimumLevel);
    }
}
