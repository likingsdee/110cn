using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static Task WisdomEpisodeOwnership()
    {
        foreach(var (id,type,subtype,data,kind) in new (ushort,string,int,string,LocalQuestKind)[]{
            (12173,"meet npc",-1,"28",LocalQuestKind.MeetNpc),
            (12174,"clear map",-1,"100000482",LocalQuestKind.ClearMap),
            (12175,"meet npc",-1,"28",LocalQuestKind.MeetNpc),
            (12176,"clear map",-1,"100000656",LocalQuestKind.ClearMap),
            (12177,"reach the range",1,"78 0 1073 263 100 100",LocalQuestKind.ReachRange)})
        {
            string text=$"[grade]\n`[episode]`\n[job]\n`[all]`\n[level]\n96 10000\n[type]\n`[{type}]`\n[sub type]\n{subtype}\n[int data]\n{data}\n[/int data]\n";
            var quest=LocalQuestCatalog.Parse(id,text);Check.Equal(kind,quest.Kind);Check.Equal("episode",quest.Grade);
            // Ordinary episode objectives are supported outside the Wisdom IDs;
            // ownership and unsupported objectives remain independent refusals.
            foreach(ushort outside in new ushort[]{6229,12172,12178,14000})
                Check.Equal(kind,LocalQuestCatalog.Parse(outside,text).Kind);
            foreach(string flag in new[]{"[account quest]\n","[event]\n1\n","[creature kind]\n1\n","[expert job type]\n1\n"})
                Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(id,text+flag));
            Check.Equal(kind,LocalQuestCatalog.Parse(id,text+"[exposed by npc]\n0\n").Kind);
            var daily=LocalQuestCatalog.Parse(id,text.Replace("[episode]","[daily]",StringComparison.Ordinal));
            Check.Equal(kind,daily.Kind);Check.True(!LocalDailyQuestRules.Supported(daily),"Native daily grade is not the daily mission cycle");
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(id,text.Replace("[episode]","[unknown grade]",StringComparison.Ordinal)));
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(id,text.Replace($"`[{type}]`","`[unknown objective]`",StringComparison.Ordinal)));
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(id,text.Replace($"\n{data}\n","\n-1\n",StringComparison.Ordinal)));
        }
        return Task.CompletedTask;
    }
    private const string WisdomIntroductionQuest="""
        [grade]
        `[episode]`
        [job]
        `[all]`
        [level]
        96 10000
        [type]
        `[clear map]`
        [sub type]
        -1
        [int data]
        100000482
        [/int data]
        [dungeon info]
        100000195 -1
        [/dungeon info]
        [pre required quest]
        12173
        [/pre required quest]
        """;
    private static LocalCharacter WisdomIntroductionActor(LocalQuestDefinition quest)=>TownRouteCatalogTests.Character(100,12173) with
    {
        Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=LocalQuestState.Empty with
        {
            Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12173,1),
            Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(12174,new(quest.Hash,[1],ImmutableHashSet<string>.Empty))
        }}
    };
    private static Task WisdomIntroduction()
    {
        var quests=new Quests();var quest=LocalQuestCatalog.Parse(12174,WisdomIntroductionQuest);quests.Rows[12174]=quest;
        quests.Rows[12173]=quests.Rows[100] with {Id=12173};
        var ids=new HashSet<uint>();var connections=new HashSet<ushort>();
        LocalMainlineDungeonCatalog.IncludeWisdomIntroduction(quests,ids,connections);
        Check.True(ids.SetEquals([100000195])&&connections.SetEquals([12174]));
        const string world="[dungeon]\n100000195 [in progress] 12174\n[/dungeon]\n";
        const string dungeon="[minimum required level]\n96\n[basis level]\n135\n[disable drop item]\n[maze info]\n"
            +"[quest connection]\n0 12174 -1\n[size]\n3 1\n[greed]\n`BBFFEE`\n[map specification]\n"
            +"`map` 0 0 100000480 `map` 1 0 100000481 `boss` 2 0 100000482\n[/map specification]\n"
            +"[start map]\n0 0\n[/start map]\n[boss map]\n2 0\n[/boss map]\n";
        LocalMainlineDungeonCatalog Parse(string text,uint id=100000195)=>LocalMainlineDungeonCatalog.Parse(
            new Dictionary<int,string>{{17,world.Replace("100000195",id.ToString(),StringComparison.Ordinal)}},[id],connections,quests,_=>text,_=>Room,_=>true);
        var catalog=Parse(dungeon);var actor=WisdomIntroductionActor(quest);
        Check.True(catalog.Available(17,actor).SequenceEqual(new uint[]{100000195}),
            LocalQuestsRules.AcceptanceIssue(actor,quest,quests)??string.Join(";",catalog.Issues.Select(issue=>issue.Reason)));
        var definition=catalog.Get(17,100000195,actor,12174,[12174],0)!;
        Check.Equal(100000480U,definition.Start.MapId);Check.True(definition.DisableDrops);
        Check.True(catalog.Get(17,100000195,actor,12174,[12174],1) is null);
        foreach(var denied in new[]{actor with {Level=95},actor with {Gameplay=actor.Gameplay with {Initialized=false}},
            actor with {Gameplay=actor.Gameplay with {Quests=LocalQuestState.Empty}},
            actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty}}},
            actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=actor.Gameplay.Quests.Cleared.Add(12174,1)}}},
            actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Active=actor.Gameplay.Quests.Active.SetItem(12174,
                actor.Gameplay.Quests.Active[12174] with {ObjectiveHash="stale"})}}}})
        {
            Check.True(catalog.Available(17,denied).IsEmpty);
            Check.True(catalog.Get(17,100000195,denied,12174,[12174]) is null);
        }
        Check.True(catalog.Available(18,actor).IsEmpty);
        Check.Throws<InvalidDataException>(()=>catalog.Get(17,100000195,actor,12174,[]));
        foreach(string invalid in new[]{dungeon.Replace("[disable drop item]","",StringComparison.Ordinal),
            dungeon.Replace("135","136",StringComparison.Ordinal),dungeon.Replace("100000481","100000483",StringComparison.Ordinal)})
            Check.True(Parse(invalid).Definitions.IsEmpty);
        Check.True(Parse(dungeon,100000196).Definitions.IsEmpty,"Other high-level episodes are not opened");
        quests.Rows[12174]=quest with {Data=[100000483]};ids.Clear();connections.Clear();
        LocalMainlineDungeonCatalog.IncludeWisdomIntroduction(quests,ids,connections);Check.True(ids.Count==0&&connections.Count==0);
        return Task.CompletedTask;
    }
    private static Task WisdomIntroductionResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();var catalog=new LocalDungeonCatalog(resources,quests);
        var quest=quests.Get(12174)!;Check.True(quest.UnsupportedReason is null&&quest.Grade=="episode");
        var actor=WisdomIntroductionActor(quest);
        Check.True(catalog.AvailableForCharacter(17,actor).Contains(100000195));
        var definition=catalog.GetForCharacter(17,100000195,actor,12174,[12174],0)!;
        Check.True(definition is not null,"Native request dungeon100000195 quest12174 must select its prepared maze");
        Check.Equal(3,definition!.Rooms.Length);Check.Equal(22,definition.Rooms.Sum(room=>room.Monsters.Length));
        Check.True(definition.DisableDrops&&definition.Rooms.SelectMany(room=>room.Monsters).All(monster=>monster.Level==135));
        Check.True(definition.Rooms.Single(room=>room.MapId==100000482).Companions.Any(companion=>companion.Code==1511));
        Check.Equal(2450U,definition.StoryExperience!.BonusPercents[0]);
        var experience=new LocalDungeonExperienceCatalog(resources);experience.Prepare();
        Check.True(experience.Reward(definition,definition.Start.Monsters[0],96)>0);
        var owner=Guid.NewGuid();var assets=new LocalAssetsSnapshot(owner,1,actor.Id,actor.Revision,[]);
        var target=definition.Rooms.Single(room=>room.MapId==100000482);
        var run=new LocalDungeonState(owner,1,actor.Id,LocalDungeonPhase.Ready,17,[100000195],definition){Room=target,RunId=Guid.NewGuid()};
        Check.Equal(1U,LocalDungeonCombatRules.AdvanceRoom(actor,assets,run,definition.Start,quests).Gameplay.Quests.Active[12174].Remaining[0]);
        Check.Equal(0U,LocalDungeonCombatRules.AdvanceRoom(actor,assets,run,target,quests).Gameplay.Quests.Active[12174].Remaining[0]);
        // This episode disables ground drops; ordinary reward preparation is
        // unchanged from main and belongs to its resource integration suite.
        return Task.CompletedTask;
    }
    private static async Task WisdomSeriesResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var items=new LocalPvfItemTemplates(resources);var shared=new LocalOculusBossEquipmentCatalog(resources,items);
        var equipment=new LocalWisdomEquipmentCatalog(resources,items,shared);equipment.Prepare();
        var catalog=new LocalDungeonCatalog(resources,quests,wisdomEquipment:equipment);
        var actor=TownRouteCatalogTests.Character(100,12122) with {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,
            Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12122,1)}}};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
        var expected=new[]{LocalQuestKind.MeetNpc,LocalQuestKind.ClearMap,LocalQuestKind.MeetNpc,LocalQuestKind.ClearMap,LocalQuestKind.ReachRange};
        for(ushort id=12173;id<=12177;id++)
        {
            var quest=quests.Get(id)!;Check.True(quest.UnsupportedReason is null);Check.Equal(expected[id-12173],quest.Kind);
            Check.True(quest.Required.Length==1&&quest.Required[0].SequenceEqual(new ushort[]{id==12173?(ushort)12122:(ushort)(id-1)}));
            Check.True(LocalQuestsRules.AcceptanceIssue(actor,quest,quests) is null);
            actor=LocalQuestsRules.Accept(actor,assets,quest,quests);
            Check.True(!catalog.AvailableForCharacter(182,actor).Contains(LocalWisdomRules.Dungeon));
            if(id is 12174 or 12176)
            {
                int gate=id==12174?17:182;uint dungeon=id==12174?100000195U:100000197U;
                Check.True(catalog.AvailableForCharacter(gate,actor).Contains(dungeon));
                var definition=catalog.GetForCharacter(gate,dungeon,actor,id,[id],0);
                Check.True(definition is not null,"Episode maze must be prepared: "+id);
                Check.True(catalog.GetForCharacter(gate,dungeon,actor,id,[id],1) is null);
                var stale=actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with
                    {Active=actor.Gameplay.Quests.Active.SetItem(id,actor.Gameplay.Quests.Active[id] with {ObjectiveHash="stale"})}}};
                Check.True(!catalog.AvailableForCharacter(gate,stale).Contains(dungeon));
                if(id==12176)
                {
                    Check.True(LocalWisdomStory.Layer(definition,definition!.Rooms.Single(r=>r.X==2)));
                    Check.Equal(17,LocalWisdomStory.CombatRooms(definition).Sum(room=>room.Monsters.Length));
                    Check.True(definition.DisableDrops&&definition.EntryTicketCount==0);
                    await LocalDungeonSettlementTests.WisdomStoryFlow(definition,quests);
                }
            }
            else if(id==12177)
            {
                Check.True(quest.Data.SequenceEqual([78,0,1073,263,100,100]));
                var arrived=actor with {Town=78,Area=0,X=1073,Y=263};
                actor=LocalQuestTownRange.Advance(actor,arrived,[quest]);
                Check.True(LocalQuestTownRange.HasArrival(actor.Gameplay.Quests.Active[id],quest));
            }
            // The chain's next admission uses only the predecessor's completed
            // flag. Dungeon completion itself is transaction-tested above.
            actor=actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with
                {Active=actor.Gameplay.Quests.Active.Remove(id),Cleared=actor.Gameplay.Quests.Cleared.Add(id,1)}}};
        }
        Check.True(catalog.AvailableForCharacter(182,actor).Contains(LocalWisdomRules.Dungeon));
        Check.True(!catalog.AvailableForCharacter(182,actor).Contains(100000197));
        foreach(byte difficulty in new byte[]{0,1})
        {
            var ordinary=catalog.GetForCharacter(182,LocalWisdomRules.Dungeon,actor,0,[],difficulty)!;
            Check.True(ordinary is not null&&ordinary.WisdomReward is not null);
            Check.Equal(18U,ordinary!.EntryTicketCount);Check.Equal((ushort)8,ordinary.EntryFatigueCost);
        }
        // Validate the episode chain and unlock against real PVF here. The PR
        // does not replace main's global ordinary reward preparation policy.
    }
}
