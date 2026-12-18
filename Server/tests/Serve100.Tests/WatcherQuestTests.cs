using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class WatcherQuestTests
{
    internal const string UiText="""
        [grade]
        `[episode]`
        [difficulty]
        `G`
        [npc index]
        100000198
        [complete npc index]
        100000198
        [job]
        `[all]`
        [grow type]
        -1
        [level]
        96 10000
        [type]
        `[ui click]`
        [sub type]
        6
        [int data]
        2
        [/int data]
        [reward type]
        `[item]`
        [reward int data]
        0 0
        [/reward int data]
        [pre required quest]
        12122
        [/pre required quest]
        """;
    internal static string StoryText=>UiText.Replace("100000198","100000358",StringComparison.Ordinal)
        .Replace("[complete npc index]\n100000358","[complete npc index]\n-1",StringComparison.Ordinal)
        .Replace("96 10000","100 10000",StringComparison.Ordinal).Replace("[ui click]","[clear a dungeon]",StringComparison.Ordinal)
        .Replace("2\n[/int data]","100002576 -1\n[/int data]",StringComparison.Ordinal)
        .Replace("0 0\n[/reward int data]","490022949 1\n[/reward int data]",StringComparison.Ordinal)
        .Replace("12122","12196",StringComparison.Ordinal);

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Watcher quests bind only the source air-control UI and story dungeon",ResourcesAndWire);
        yield return("Watcher air-control UI callback preserves accepted progress commit disposal and reconnect",UiTransaction);
        yield return("Watcher story advances only on its authoritative dungeon clear evidence",StoryEvidence);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Watcher two introduction resources retain their source objectives and prerequisites",Actual);}

    private static Task ResourcesAndWire()
    {
        var ui=LocalQuestCatalog.Parse(12196,UiText);var story=LocalQuestCatalog.Parse(12483,StoryText);
        Check.Equal(LocalQuestKind.UiClick,ui.Kind);Check.Equal(14,(int)LocalQuestKind.UiClick);Check.Equal(LocalQuestKind.ClearCondition,story.Kind);
        Check.True(story.DestinationDungeons.SequenceEqual([100002576]));
        Check.True(story.DestinationRequirements.SequenceEqual(new LocalQuestDungeonRequirement[]{new(100002576,-1)}));
        var native=LocalQuestsPackets.ReadTrigger(Convert.FromHexString("2100A42F0000"));
        Check.Equal((ushort)12196,native.Id);Check.Equal((byte)0,native.Trigger);Check.Equal((byte)0,native.Increment);Check.True(!native.HasExplicitTrigger);
        foreach(var (id,text) in new (ushort,string)[]{(12195,UiText),(12484,StoryText),
            (12196,UiText.Replace("[ui click]","[meet npc]",StringComparison.Ordinal)),
            (12483,StoryText.Replace("[clear a dungeon]","[condition under clear]",StringComparison.Ordinal)),
            (12196,UiText.Replace("96 10000","95 10000",StringComparison.Ordinal)),
            (12196,UiText.Replace("2\n[/int data]","3\n[/int data]",StringComparison.Ordinal)),
            (12196,UiText.Replace("12122","12121",StringComparison.Ordinal)),
            (12483,StoryText.Replace("100002576 -1","100002511 -1",StringComparison.Ordinal)),
            (12483,StoryText+"\n[clear a dungeon sub int data]\n1\n[/clear a dungeon sub int data]\n")})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(id,text));
        return Task.CompletedTask;
    }
    private sealed class Catalog(params LocalQuestDefinition[] definitions):ILocalQuestCatalog
    {
        public ImmutableArray<LocalQuestDefinition> All=>definitions.ToImmutableArray();
        public LocalQuestDefinition? Get(ushort id)=>definitions.SingleOrDefault(q=>q.Id==id);
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;
    }
    private static async Task UiTransaction()
    {
        var ui=LocalQuestCatalog.Parse(12196,UiText);var catalog=new Catalog(ui,LocalQuestCatalog.Parse(12122,LocalGameplayRulesTests.MeetNpc));
        await using var f=await QuestCinematicTests.Fixture.Create("WATCHER-UI",catalog:catalog);
        var c=f.Account.Selected!;
        await f.Save(c with {Level=96,Gameplay=c.Gameplay with {Quests=LocalQuestState.Empty with
            {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12122,1)}}});
        await f.Reject(new LocalQuestTriggerCommand(ui.Id,0,0));
        await f.Apply(new LocalQuestAcceptCommand(ui.Id),LocalGameplayStatus.Accepted);
        Check.Equal(1u,f.Account.Selected!.Gameplay.Quests.Active[ui.Id].Remaining.Single());
        await f.Reject(new LocalQuestCompleteCommand(ui.Id));
        await f.Reject(new LocalQuestTriggerCommand(ui.Id,0,0){HasExplicitTrigger=true});
        await f.Reject(new LocalQuestTriggerCommand(ui.Id,1,0));
        await f.Reject(new LocalQuestTriggerCommand(ui.Id,0,1));
        await f.Reject(new LocalQuestTriggerCommand(ui.Id,0,0),account:f.Account with {Phase=LocalEntryPhase.TownLoading});
        var pending=f.Account.Selected!;var active=pending.Gameplay.Quests.Active[ui.Id];
        var stale=pending with {Gameplay=pending.Gameplay with {Quests=pending.Gameplay.Quests with
            {Active=pending.Gameplay.Quests.Active.SetItem(ui.Id,active with {ObjectiveHash=new('B',64)})}}};
        await f.Reject(new LocalQuestTriggerCommand(ui.Id,0,0),account:f.Account with {Selected=stale});
        var unproved=pending with {Gameplay=pending.Gameplay with {Quests=pending.Gameplay.Quests with
            {Active=pending.Gameplay.Quests.Active.SetItem(ui.Id,active with {Remaining=[0]})}}};
        await f.Reject(new LocalQuestCompleteCommand(ui.Id),account:f.Account with {Selected=unproved});
        string before=await f.ReadFactsAsync();
        var effect=await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(ui.Id,0,0),f.Context(),default);
        Check.True(effect.Prepared is not null);effect.Prepared!.Dispose();Check.Equal(before,await f.ReadFactsAsync());
        await f.Apply(new LocalQuestTriggerCommand(ui.Id,0,0),LocalGameplayStatus.Progressed);
        Check.Equal(0u,f.Account.Selected!.Gameplay.Quests.Active[ui.Id].Remaining.Single());
        string progressed=await f.ReadFactsAsync();
        await f.Apply(new LocalQuestTriggerCommand(ui.Id,0,0),LocalGameplayStatus.Progressed);Check.Equal(progressed,await f.ReadFactsAsync());
        await f.Reconnect(Guid.NewGuid());Check.Equal(0u,f.Account.Selected!.Gameplay.Quests.Active[ui.Id].Remaining.Single());
        await f.Apply(new LocalQuestCompleteCommand(ui.Id),LocalGameplayStatus.Completed);
        string claimed=await f.ReadFactsAsync();await f.Apply(new LocalQuestCompleteCommand(ui.Id),LocalGameplayStatus.Completed);
        await f.Reconnect(Guid.NewGuid());await f.Apply(new LocalQuestCompleteCommand(ui.Id),LocalGameplayStatus.Completed);
        Check.Equal(claimed,await f.ReadFactsAsync());
    }
    private static Task StoryEvidence()
    {
        var q=LocalQuestCatalog.Parse(12483,StoryText);var catalog=new Catalog(q,LocalQuestCatalog.Parse(12196,UiText));
        var c=TownRouteCatalogTests.Character(100,12196);c=c with {Gameplay=c.Gameplay with {Initialized=true}};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,c.Id,0,[]);c=LocalQuestsRules.Accept(c,assets,q,catalog);
        foreach(var wrong in new[]{new LocalQuestDungeonEvent("wrong-room",100002576,LocalQuestDungeonEventKind.RoomCleared,MapId:100003512),
            new("wrong-dungeon",100002511,LocalQuestDungeonEventKind.DungeonCleared)})
            Check.True(ReferenceEquals(c,LocalQuestsRules.AdvanceDungeon(c,assets,wrong,catalog)));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(c,assets,q,0,0,catalog));
        var fact=new LocalQuestDungeonEvent("watcher-story-clear",100002576,LocalQuestDungeonEventKind.DungeonCleared);
        var ready=LocalQuestsRules.AdvanceDungeon(c,assets,fact,catalog);Check.Equal(0u,LocalQuestsRules.Remaining(ready,assets,q,catalog));
        Check.True(ReferenceEquals(ready,LocalQuestsRules.AdvanceDungeon(ready,assets,fact,catalog)));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare([12196,12483]);
        var ui=catalog.Get(12196)!;var story=catalog.Get(12483)!;
        Check.True(ui.UnsupportedReason is null,ui.UnsupportedReason??"UI quest unsupported");
        Check.True(story.UnsupportedReason is null,story.UnsupportedReason??"Story quest unsupported");
        Check.Equal(LocalQuestKind.UiClick,ui.Kind);Check.Equal((byte)96,ui.MinimumLevel);Check.True(ui.Required.Single().SequenceEqual(new ushort[]{12122}));
        Check.Equal(LocalQuestKind.ClearCondition,story.Kind);Check.Equal((byte)100,story.MinimumLevel);
        Check.True(story.Required.Single().SequenceEqual(new ushort[]{12196}));Check.True(story.Data.SequenceEqual([100002576,-1]));
        Check.True(story.Rewards.SequenceEqual(new LocalQuestItemRequirement[]{new(490022949,1)}));
        return Task.CompletedTask;
    }
}
