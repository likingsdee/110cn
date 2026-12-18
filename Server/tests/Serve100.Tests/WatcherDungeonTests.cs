using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class WatcherDungeonTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Watcher normal admission requires level100 cleared12483 and gate182",ActualAdmission);}

    private static Task ActualAdmission()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        // The composed catalog also requires its existing Sky quest definitions.
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var catalog=new LocalDungeonCatalog(resources,quests);
        var actor=TownRouteCatalogTests.Character(100,12483);
        actor=actor with {Gameplay=actor.Gameplay with {Initialized=true}};
        const uint dungeon=100002511;
        // This fixture supplies the cleared prerequisite fact; it does not replay that quest's owner.
        Check.True(catalog.AvailableForCharacter(182,actor).Contains(dungeon),
            "Watcher100002511 must be selectable at gate182 for initialized level100 with cleared12483");
        var definition=catalog.GetForCharacter(182,dungeon,actor,0,[],0);
        Check.True(definition is not null,"Qualified Watcher normal entry must resolve its prepared dungeon");
        Check.Equal(dungeon,definition!.Id);Check.Equal((byte)100,definition.MinimumLevel);
        Check.Equal((byte)135,definition.BasisLevel);Check.Equal((byte)0,definition.Difficulty);
        foreach(var denied in new[]{actor with {Level=99},
            actor with {Gameplay=actor.Gameplay with {Quests=LocalQuestState.Empty}},
            actor with {Gameplay=actor.Gameplay with {Initialized=false}}})
        {
            Check.True(!catalog.AvailableForCharacter(182,denied).Contains(dungeon));
            Check.True(catalog.GetForCharacter(182,dungeon,denied,0,[],0) is null);
        }
        Check.True(!catalog.AvailableForCharacter(2,actor).Contains(dungeon));
        Check.True(catalog.GetForCharacter(2,dungeon,actor,0,[],0) is null);
        Check.True(catalog.GetForCharacter(182,dungeon,actor,0,[],byte.MaxValue) is null);
        return Task.CompletedTask;
    }
}
