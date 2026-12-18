using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static async Task WeiyangIntroductionResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var index=resources.ReadIndex("quest",1048576);
        foreach(ushort id in new ushort[]{8717,8718,8719,8720,8721})
        {
            var intro=quests.Get(id)!;
            Check.True(!intro.HasUnsupportedEligibility,$"Existing Weiyang introduction {id} must keep its character-owned eligibility");
            string text=resources.ReadText(index.Entries[id],1048576);
            Check.Equal(intro.Hash,LocalQuestCatalog.Parse(id,text).Hash);
            foreach(string restricted in new[]{text+"\n[event]\n1\n",text+"\n[account quest]\n1\n[/account quest]\n",
                text+"\n[creature kind]\n1\n",text+"\n[expert job type]\n1\n"})
                Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(id,restricted));
        }
        string storyText=resources.ReadText(index.Entries[8720],1048576);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8722,storyText));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8720,storyText.Replace("400000708","400000709",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8720,storyText.Replace("8719","8718",StringComparison.Ordinal)));
        var quest=quests.Get(8720)!;
        Check.True(quest is {UnsupportedReason:null,Kind:LocalQuestKind.ClearMap,Grade:"side",MinimumLevel:100});
        Check.True(quest.Data.SequenceEqual([400000708])&&quest.DestinationDungeons.SequenceEqual([400000186]));
        var actor=TownRouteCatalogTests.Character(100,8719) with {Town=125,Area=1};
        actor=actor with {Gameplay=actor.Gameplay with {Initialized=true}};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
        actor=LocalQuestsRules.Accept(actor,assets,quest,quests);
        var catalog=new LocalDungeonCatalog(resources,quests);
        Check.True(catalog.AvailableForCharacter(246,actor).Contains(400000186),"Accepted side quest8720 must grant its native gate246 story dungeon400000186");
        var definition=catalog.GetForCharacter(246,400000186,actor,8720,[8720],1);
        Check.True(definition is not null,"Native fixed-difficulty story maze must prepare");
        Check.Equal((byte)1,definition!.Difficulty);Check.Equal(400000710U,definition.Start.MapId);
        Check.True(!definition.UsesOrdinaryRewards&&definition.AllowsOrdinaryMonsterDrops,
            "Weiyang story keeps native monster drops independently of clear rewards");
        Check.Equal(9,definition.Rooms.Length);
        var boss=definition.Rooms.Single(r=>r.X==6&&r.Y==1);
        Check.Equal(400000709U,boss.MapId);Check.Equal(400000708U,boss.CinematicLayer!.MapId);
        Check.True(LocalWeiyangStory.Layer(definition,boss));
        Check.True(!LocalWisdomStory.Layer(definition,boss),"Weiyang's empty base and movie terminal must retain their own owner");
        Check.True(boss.CinematicLayer.CinematicDestroys.Single() is {Index:0,Movie:400000065,TriggerIndex:null});
        Check.True(catalog.GetForCharacter(246,400000186,actor,8720,[8720],0) is null);
        Check.True(!catalog.AvailableForCharacter(245,actor).Contains(400000186));
        foreach(var denied in new[]{actor with {Level=99},actor with {Gameplay=actor.Gameplay with {Initialized=false}},
            actor with {Gameplay=actor.Gameplay with {Quests=LocalQuestState.Empty}},
            actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty}}},
            actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Active=actor.Gameplay.Quests.Active.SetItem(8720,
                actor.Gameplay.Quests.Active[8720] with {ObjectiveHash="stale"})}}}})
            Check.True(!catalog.AvailableForCharacter(246,denied).Contains(400000186));
        Check.True(!catalog.AvailableForCharacter(246,actor).Contains(400000187),"Story admission must not grant compass dungeon admission");
        var run=new LocalDungeonState(assets.Owner,1,actor.Id,LocalDungeonPhase.Ready,246,[400000186],definition)
            {Room=definition.Start,RunId=Guid.NewGuid()};
        Check.Equal(1U,LocalDungeonCombatRules.AdvanceRoom(actor,assets,run,definition.Start,quests).Gameplay.Quests.Active[8720].Remaining[0]);
        Check.Equal(1U,LocalDungeonCombatRules.AdvanceRoom(actor,assets,run with {Room=boss},boss,quests).Gameplay.Quests.Active[8720].Remaining[0]);
        var target=boss.CinematicLayer;
        Check.Equal(0U,LocalDungeonCombatRules.AdvanceRoom(actor,assets,run with {Room=target,InCinematicLayer=true},target,quests).Gameplay.Quests.Active[8720].Remaining[0]);
        await LocalDungeonSettlementTests.WeiyangStoryFlow(definition,quests,false,firstRooms:true);
        await LocalDungeonSettlementTests.WeiyangStoryFlow(definition,quests,false);
        await LocalDungeonSettlementTests.WeiyangStoryFlow(definition,quests,true);
    }
}
