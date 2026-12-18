using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static Task OperationHopeIntroduction()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);
        quests.Prepare([6045,6170,6171,6172,6173,6174,6175,6176,6177,6178,6179]);
        var intro=quests.Get(6170)!;
        Check.True(intro.Kind==LocalQuestKind.MeetNpc, intro.UnsupportedReason??"Missing Hope introduction");
        var towns=new LocalTownRoutes(resources);
        var gate=new LocalTownPoint(54,4,100,200,5);
        Check.Equal(77,towns.DungeonGate(gate.Town,gate.Area)!.Value);
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        foreach(var phases in new ushort[][] { [5936,6045], [5936,6045,6352], [5936,6045,6352,6356] })
        {
            var actor=TownRouteCatalogTests.Character(95,phases);
            actor=actor with {Gameplay=actor.Gameplay with {Initialized=true},Town=54,Area=1,X=381,Y=496};
            Check.True(LocalQuestsRules.AcceptanceIssue(actor with {Level=94},intro,quests) is not null);
            var noPre=actor with {Gameplay=actor.Gameplay with {Quests=LocalQuestState.Empty}};
            Check.True(LocalQuestsRules.AcceptanceIssue(noPre,intro,quests) is not null);
            var accepted=LocalQuestsRules.Accept(actor,assets,intro,quests,towns);
            Check.Equal(1u,LocalQuestsRules.Remaining(accepted,assets,intro,quests));
            var remoteMet=LocalQuestsRules.Trigger(accepted with {Town=38,Area=1,X=450,Y=234},assets,intro,0,0,quests,towns:towns);
            Check.Equal(0u,LocalQuestsRules.Remaining(remoteMet,assets,intro,quests));
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(accepted,assets,intro,0,1,quests,towns:towns));
            var met=LocalQuestsRules.Trigger(accepted,assets,intro,0,0,quests,towns:towns);
            Check.Equal(0u,LocalQuestsRules.Remaining(met,assets,intro,quests));
            Check.True(ReferenceEquals(met,LocalQuestsRules.Trigger(met,assets,intro,0,0,quests,towns:towns)));
            Check.True(!met.Gameplay.Quests.Cleared.ContainsKey(6170));
            Check.True(!towns.AllowsPosition(met,gate));
            var completed=LocalQuestsRules.MarkCompleted(met,intro);
            Check.True(towns.AllowsPosition(completed,gate));
            Check.True(LocalQuestsRules.AcceptanceIssue(completed,intro,quests) is not null);
            foreach(ushort mission in Enumerable.Range(6171,9).Select(value=>(ushort)value))
                Check.True(LocalQuestsRules.AcceptanceIssue(completed,quests.Get(mission)!,quests) is not null);
        }
        return Task.CompletedTask;
    }
}
