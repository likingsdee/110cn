using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static Task StoryGateSelections()
    {
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data/Pvf/Script.pvf");
        using var resources=new PvfResourceProvider(pvf,Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pvf))!,"Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);
        quests.Prepare();
        var catalog=new LocalDungeonCatalog(resources,quests);
        foreach(var (gate,dungeon,id,previous,hint,map) in new (int,uint,ushort,ushort,uint,uint)[]
            {(100,100000005,6069,0,6069,100000155),(100,100000005,6070,6069,6070,100000156),
             (100,100000005,6071,6070,6071,100000157),(191,100000556,12376,12375,12376,100002027),
             (162,400001383,12430,12392,0,400004001)})
        {
            var quest=quests.Get(id)!;
            var actor=TownRouteCatalogTests.Character(100,previous==0?[]:[previous]);
            actor=actor with {Gameplay=actor.Gameplay with {Initialized=true}};
            var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
            Check.True(!catalog.AvailableForCharacter(gate,actor).Contains(dungeon));
            actor=LocalQuestsRules.Accept(actor,assets,quest,quests);
            Check.True(catalog.AvailableForCharacter(gate,actor).Contains(dungeon),$"Gate {gate} must grant dungeon {dungeon} for accepted quest {id}");
            Check.True(!catalog.AvailableForCharacter(gate==100?191:100,actor).Contains(dungeon));
            var eligible=actor.Gameplay.Quests.Active.Keys.Where(q=>actor.Gameplay.Quests.Cleared.GetValueOrDefault(q)==0
                &&quests.Get(q) is {} task&&catalog.IsQuestDestination(gate,dungeon,task)
                &&LocalQuestsRules.IsCurrentDungeonCandidate(actor,task,quests)).Order().ToImmutableArray();
            Check.True(eligible.SequenceEqual([id]),$"The entry request must resolve active quest {id}");
            var definition=catalog.GetForCharacter(gate,dungeon,actor,hint,eligible,0);
            Check.True(definition is not null && definition.QuestConnections.SetEquals([id]));
            var boss=definition!.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY);
            Check.Equal(map,boss.MapId);
            Check.True(catalog.GetForCharacter(gate,dungeon,actor,hint,eligible,1) is null);
            var run=new LocalDungeonState(assets.Owner,1,actor.Id,LocalDungeonPhase.Ready,gate,[dungeon],definition){Room=boss,RunId=Guid.NewGuid()};
            Check.Equal(0U,LocalDungeonCombatRules.AdvanceRoom(actor,assets,run,boss,quests).Gameplay.Quests.Active[id].Remaining[0]);
            var state=actor.Gameplay.Quests;
            var stale=actor with {Gameplay=actor.Gameplay with {Quests=state with {Active=state.Active.SetItem(id,state.Active[id] with {ObjectiveHash="stale"})}}};
            Check.True(!catalog.AvailableForCharacter(gate,stale).Contains(dungeon));
            Check.True(catalog.GetForCharacter(gate,dungeon,stale,hint,eligible,0) is null);
            var completed=LocalQuestsRules.MarkCompleted(actor,quest);
            Check.True(!catalog.AvailableForCharacter(gate,completed).Contains(dungeon));
            Check.True(!catalog.AvailableForCharacter(100,actor).Any(target=>target is 337 or 100002473));
        }
        return Task.CompletedTask;
    }
}
