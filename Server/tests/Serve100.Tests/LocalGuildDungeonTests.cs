using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalGuildDungeonTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Guild dungeon style exact graph reward reset and malformed resource rejection",ResourceRules);
        yield return("110CN guild conquest requires complete resource proof before exposing gate 37",ConquestAvailability);
        yield return("Guild purification prerequisite boundaries saturation and native count projection",Purification);
        yield return("Guild admission proof fences member run owner resources and full request",Admission);
        yield return("Guild clear requires permanent settlement proof and preserves exact credited progress",Clear);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual100 guild gate37 six complete mazes no fatigue fixed difficulty and prepared rewards",ActualResources);
    }
    private const string List="0 `0_test.etc`\n";
    private const string World="[dungeon]\n8500 -1 8504 -1\n[/dungeon]\n";
    private const string Style="""
        [weekly reward]
        [final dungeon]
        8504
        [/weekly reward]
        [dungeon]
        [dungeon index]
        8500
        [gauge limit]
        10000
        [gauge on clear]
        150
        [conquest gauge ratio]
        50
        [reward]
        [gauge ratio]
        99
        [item]
        490011649 1
        [contribute]
        20
        [/gauge ratio]
        [gauge ratio]
        100
        [item]
        490011649 1
        [contribute]
        20
        [/gauge ratio]
        [/reward]
        [/dungeon]
        [dungeon]
        [dungeon index]
        8504
        [gauge limit]
        10000
        [gauge on clear]
        75
        [conquest gauge ratio]
        100
        [required dungeon conquest]
        8500
        [/required dungeon conquest]
        [reward]
        [gauge ratio]
        100
        [item]
        490011649 1
        [contribute]
        20
        [/gauge ratio]
        [/reward]
        [/dungeon]
        [dungeon reset info]
        7 10
        [repeat clear bonus reward]
        10156320 1
        [level difference]
        10
        [delete item]
        10154439
        [party buff list]
        2 205 3 206 4 207
        """;
    private static Task ResourceRules()
    {
        var value=LocalGuildDungeonCatalog.Parse(List,Style,World);
        Check.Equal(2,value.Dungeons.Length);Check.Equal(8504U,value.FinalDungeon);
        Check.Equal(10156320U,value.RepeatRewardItem);Check.Equal(1U,value.RepeatRewardCount);
        Check.Equal(7U,value.ResetIntervalDays);Check.Equal((byte)10,value.ResetHour);
        Check.Equal((byte)10,value.LevelDifference);Check.Equal(10154439U,value.DeleteItem);
        Check.Equal((ushort)207,value.PartyBuffs[4]);Check.Equal(64,value.Hash.Length);
        Check.Equal(20U,value.Dungeons[0].Rewards[0].Contribution);
        Check.True(LocalGuildDungeonCatalog.Parse(List,Style+"\n",World).Hash!=value.Hash);
        foreach(string invalid in new[]{Style.Replace("150","0"),Style.Replace("490011649 1","490011649 0"),
            Style.Replace("8500\n[/required dungeon conquest]","8504\n[/required dungeon conquest]"),
            Style.Replace("99\n[item]","100\n[item]"),Style.Replace("7 10","7 24"),Style+"\n[dungeon]\n"})
            Check.Throws<InvalidDataException>(()=>LocalGuildDungeonCatalog.Parse(List,invalid,World));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonCatalog.Parse("1 `0_test.etc`",Style,World));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonCatalog.Parse("0 `../bad.etc`",Style,World));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonCatalog.Parse(List,Style,World.Replace("8504 -1","8504 123")));
        return Task.CompletedTask;
    }
    private static async Task ConquestAvailability()
    {
        const string nativeList="0 `0_2Way6Dungeon.etc`\n";
        var missing="[weekly reward]\n[final dungeon]\n8508\n[/weekly reward]\n"
            +string.Concat(new uint[]{8500,8503,8504,8505,8507,8508}.Select(id=>
                $"[dungeon]\n[dungeon index]\n{id}\n[gauge limit]\n10000\n[gauge on clear]\n50\n[conquest gauge ratio]\n50\n[/reward]\n[/dungeon]\n"));
        Check.True(LocalGuildDungeonCatalog.IsKnownClient110StyleWithoutConquestRewards(nativeList,missing));
        Check.True(!LocalGuildDungeonCatalog.IsKnownClient110StyleWithoutConquestRewards(List,missing));
        Check.True(!LocalGuildDungeonCatalog.IsKnownClient110StyleWithoutConquestRewards(nativeList,Style));
        Check.True(!LocalGuildDungeonCatalog.IsKnownClient110StyleWithoutConquestRewards(nativeList,missing+"[repeat clear bonus reward]\n1 1"));
        Check.True(!LocalGuildDungeonCatalog.IsKnownClient110StyleWithoutConquestRewards(nativeList,missing.Replace("8507","8506")));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonCatalog.Parse(nativeList,missing,World));

        using var source=new PvfResourceProvider("unloaded-guild-110.pvf",budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalGuildDungeonCatalog(source);
        Check.True(!catalog.SupportsConquest);
        Check.True(catalog.Definitions.IsEmpty);
        Check.True(catalog.Available(Character()).IsEmpty);
        Check.True(catalog.Get(8500,Character(),2,0) is null);
        Check.True(catalog.MinimumEntryLevel(8500,Character()) is null);
        Check.Throws<InvalidDataException>(()=>{_=catalog.Resources;});
        using var legacySource=new PvfResourceProvider("unloaded-guild-100.pvf");
        Check.True(new LocalGuildDungeonCatalog(legacySource).PrepareConquestAvailability());

        Guid owner=Guid.NewGuid();
        var character=Character();
        var account=new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount,owner,1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(owner,1,character.Id,character.Revision,[]);
        var store=new Client110BakalRaidTests.InMemoryBakalMailStore();
        store.Seed(account,assets);
        var executor=new LocalDungeonExecutor(store,new GuildGateRoutes(),new LocalDungeonCatalog(source,guildDungeons:catalog),
            new FoundationExecutor(),guildCatalog:catalog);
        var snapshot=new SessionSnapshot(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account));
        var effect=await executor.ExecuteAsync(new LocalDungeonSelectCommand(8500),new CommandContext(owner,snapshot),CancellationToken.None);
        Check.True(effect.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected,Reason:LocalGuildDungeonRules.UnavailableConquest});
        Check.True(effect.Prepared is null&&ReferenceEquals(store.CurrentAssets,assets));
    }
    private sealed class GuildGateRoutes:ILocalTownRoutes
    {
        public int? DungeonGate(ushort town,ushort area)=>town==8&&area==2?37:null;
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private static Task Purification()
    {
        var rules=LocalGuildDungeonCatalog.Parse(List,Style,World);var gauges=ImmutableDictionary<uint,uint>.Empty;
        Check.True(LocalGuildDungeonRules.Open(rules,gauges,8500));Check.True(!LocalGuildDungeonRules.Open(rules,gauges,8504));
        Check.True(!LocalGuildDungeonRules.Open(rules,gauges.SetItem(8500,4999),8504));
        Check.True(LocalGuildDungeonRules.Open(rules,gauges.SetItem(8500,5000),8504));
        Check.Equal(150U,LocalGuildDungeonRules.AddClear(rules,gauges,8500)[8500]);
        Check.Equal(10000U,LocalGuildDungeonRules.AddClear(rules,gauges.SetItem(8500,9999),8500)[8500]);
        var rule=rules.Dungeons[0];Check.Equal(33U,LocalGuildDungeonRules.ClientClearCount(rule,4999));
        Check.Equal(34U,LocalGuildDungeonRules.ClientClearCount(rule,5000));
        Check.Equal(67U,LocalGuildDungeonRules.ClientClearCount(rule,10000));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonRules.Open(rules,gauges.SetItem(8500,10001),8504));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonRules.AddClear(rules,gauges,1));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonRules.Open(rules,gauges.SetItem(1,1),8500));
        return Task.CompletedTask;
    }
    private static Task ActualResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var catalog=new LocalGuildDungeonCatalog(resources);var rules=catalog.Resources;
        var towns=new LocalTownRoutes(resources);var visitor=Character();
        Check.True(towns.AllowsTransition(visitor,new(38,0,1,1,0),new(8,1,1,1,0)));
        Check.True(towns.AllowsTransition(visitor,new(8,1,1,1,0),new(8,2,1,1,0)));
        Check.Equal(37,towns.DungeonGate(8,2));
        Check.True(rules.Dungeons.Select(d=>d.Id).Order().SequenceEqual(new uint[]{8500,8503,8504,8505,8507,8508}));
        Check.Equal(8508U,rules.FinalDungeon);Check.True(catalog.Definitions.Length>=6);
        foreach(var dungeon in catalog.Definitions)
        {
            Check.Equal((byte)50,dungeon.MinimumLevel);Check.Equal((byte)2,dungeon.Difficulty);
            Check.Equal((ushort)0,dungeon.EntryFatigueCost);Check.Equal((ushort)0,dungeon.RoomFatigueCost);
            Check.True(dungeon.Rooms.Length>0);Check.True(dungeon.ResourceHash.Length==64);
            Check.True(dungeon.Rooms.Any(r=>r.X==dungeon.BossX&&r.Y==dungeon.BossY));
        }
        Check.True(catalog.Definitions.Count(d=>d.Id==8500)==3);
        var character=Character();var selected=catalog.Get(8500,character,2,0)!;
        var prepared=catalog.Definitions.Single(d=>d.Id==8500&&d.MazeIndex==selected.MazeIndex);
        Check.True(LocalGuildDungeonRules.MatchesPrepared(prepared,selected));
        Check.True(selected.Rooms.SelectMany(r=>r.Monsters).All(m=>m.Level==character.Level));
        var altered=selected with {Rooms=selected.Rooms.SetItem(0,selected.Rooms[0] with {MapId=1})};
        Check.True(!LocalGuildDungeonRules.MatchesPrepared(prepared,altered));
        Check.True(!LocalGuildDungeonRules.MatchesPrepared(prepared,selected with {Rooms=selected.Rooms.Add(selected.Start)}));
        int other=selected.Rooms.IndexOf(selected.Rooms.First(r=>r.X!=selected.Start.X||r.Y!=selected.Start.Y));
        Check.True(!LocalGuildDungeonRules.MatchesPrepared(prepared,selected with {Rooms=selected.Rooms.SetItem(other,selected.Start)}));
        Check.True(catalog.Get(8500,character,0,0) is null);Check.True(catalog.Get(8500,character with{Gameplay=character.Gameplay with{Guild=null}},2,0) is null);
        var items=new LocalPvfItemTemplates(resources);items.Prepare([490011649,10156320]);
        var commerce=new LocalCommerceCatalog(resources);commerce.PrepareGiftBoxes([490011649,10156320],items);
        var gift=commerce.FindGiftBox(490011649)??throw new InvalidDataException(commerce.GiftBoxUnavailableReasons.GetValueOrDefault(490011649U));
        var template=items.Get(490011649)??throw new InvalidDataException("Actual guild gift template unavailable");
        Check.True(template.PvfGiftItem);Check.True(LocalItemRules.SameBoxSourceTemplate(template,gift.Template));
        Check.True(template.ResourceExpiration is null);Check.Equal(0U,template.RelativeLifetimeSeconds);
        Check.True(!template.DailyDeletion&&template.WeeklyDeletionDay is null&&!template.FatigueTimeMonthlyDeletion);
        var grant=LocalGuildDungeonProgressRules.Grants(rules.Dungeons[0].Rewards[0],items).Single();
        var standard=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow);
        Check.Equal(standard.Attributes,grant.Attributes);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var acquired=LocalAssetsRules.PlanGrant(account,new LocalAssetsSnapshot(account.OwnerGuid,1,character.Id,character.Revision,[]),grant);
        var source=acquired.Items.Single();Check.Equal(template,source.Template);Check.True(LocalItemRules.OrdinaryNew(source));
        var opened=LocalGiftBoxRules.Plan(account,acquired,source.Slot,[],gift,DateTimeOffset.UtcNow,random:_=>0);
        Check.True(opened.Rewards.Length>0);Check.True(!LocalItemRules.All(opened.Assets).Any(item=>item.Template.TemplateId==490011649));
        Check.True(LocalItemRules.All(opened.Assets).Any()||opened.Character.Gameplay.SpecialAssets.Items.Length>0);
        return Task.CompletedTask;
    }
    private static Task Clear()
    {
        var rules=LocalGuildDungeonCatalog.Parse(List,Style,World);var character=Character();var owner=Guid.NewGuid();
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var guild=new LocalGuildSnapshot(7,"Guild",1,[new(character.Id,character.Name,0,0,character.Level,1)]);
        var progress=LocalGuildProgressState.Empty(7);var snapshot=new LocalGuildDungeonSnapshot(guild,progress);
        var room=new LocalDungeonRoom(0,0,2,[]);var definition=new LocalDungeonDefinition(8500,50,0,0,0,room)
            {ResourceHash=new string('A',64),Rooms=[room],Difficulty=2,EntryFatigueCost=0,RoomFatigueCost=0};
        var loading=new LocalDungeonState(owner,1,character.Id,LocalDungeonPhase.Loading,37,[8500],definition,5){RunId=Guid.NewGuid()};
        var plan=LocalGuildDungeonProgressRules.CreateEntry(account,snapshot,rules,loading,new(8500,true,0){Difficulty=2});
        LocalGuildDungeonProgressRules.ValidateEntry(account,snapshot,plan);
        var entry=LocalGuildDungeonProgressRules.EntryReceipt(plan) with{Revision=1,Grants=[]};
        var assets=new LocalAssetsSnapshot(owner,1,1,1,[]){Receipts=ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(entry.Key,entry)};
        // A harmless synthetic boss room exercises the same proof entry point;
        // no diagnostic event or database grant is created by this rule test.
        var run=loading with{Phase=LocalDungeonPhase.Ready,Room=room,DungeonCleared=true,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var proof=LocalDungeonSettlementRules.Proof(account,assets,run,0,[1]);
        var settlement=new LocalRewardReceipt(LocalDungeonSettlementRules.EntryKey(run),System.Text.Json.JsonSerializer.Serialize(proof),
            System.Text.Json.JsonSerializer.Serialize(new LocalDungeonSettlementReceiptResult(0,0,[0,0,0,0]))){Revision=1,Grants=[]};
        assets=assets with{Receipts=assets.Receipts.Add(settlement.Key,settlement)};
        var clear=LocalGuildDungeonProgressRules.CreateClear(account,assets,run,snapshot,rules,202611,10);
        Check.Equal(150U,clear.Progress.DungeonGauges[8500]);Check.Equal(10U,clear.Progress.GuildPoints);
        Check.Equal(20U,clear.Progress.Members[1].MonthlyContribution);Check.Equal(1L,clear.Progress.Revision);
        Check.Equal(490011649U,clear.Clear.Reward.Item);LocalGuildDungeonProgressRules.ValidateClear(account,assets,snapshot,clear);
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.ValidateClear(account,assets,snapshot,clear with{Progress=clear.Progress with{GuildPoints=11}}));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.ValidateEntry(account,snapshot with{Progress=progress with{Revision=1}},plan));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.CreateClear(account,assets,run with{DungeonCleared=false},snapshot,rules,202611,10));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.CreateClear(account,assets,run,snapshot with{Guild=guild with{Members=[]}},rules,202611,10));
        var receipt=LocalGuildDungeonProgressRules.ClearReceipt(clear) with{Revision=1};
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.CreateClear(account,assets with{Receipts=assets.Receipts.Add(receipt.Key,receipt)},run,snapshot,rules,202611,10));
        return Task.CompletedTask;
    }
    private static LocalCharacter Character()=>new(1,0,"Member",0,75,0,1,new(ImmutableDictionary<string,long>.Empty),8,2,1,1,0,0,new string('A',64))
        {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Guild=new(7,"Guild",1,1),Progression=LocalProgressionState.Empty with {Hp=1}}};
    private static Task Admission()
    {
        var rules=LocalGuildDungeonCatalog.Parse(List,Style,World);var character=Character();var owner=Guid.NewGuid();
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var guild=new LocalGuildSnapshot(7,"Guild",1,[new(character.Id,character.Name,0,0,character.Level,1)]);
        var progress=LocalGuildProgressState.Empty(7);var snapshot=new LocalGuildDungeonSnapshot(guild,progress);
        var room=new LocalDungeonRoom(0,0,2,[]);var definition=new LocalDungeonDefinition(8500,50,0,0,0,room)
            {ResourceHash=new string('A',64),Rooms=[room],Difficulty=2,EntryFatigueCost=0,RoomFatigueCost=0};
        var run=new LocalDungeonState(owner,1,character.Id,LocalDungeonPhase.Loading,37,[8500],definition,5){RunId=Guid.NewGuid()};
        var request=new LocalDungeonEnterCommand(8500,true,0){Difficulty=2};
        var plan=LocalGuildDungeonProgressRules.CreateEntry(account,snapshot,rules,run,request);
        Check.Equal(run.RunId,plan.Entry.RunId);Check.Equal(7U,plan.Entry.GuildId);
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.CreateEntry(account,snapshot,rules,run with{Owner=Guid.NewGuid()},request));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.CreateEntry(account,snapshot,rules,run,request with{Difficulty=0}));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.CreateEntry(account,snapshot with{Guild=guild with{Members=[]}},rules,run,request));
        var assets=new LocalAssetsSnapshot(owner,1,1,1,[]);
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.ReadEntry(account,assets,run,rules));
        var receipt=LocalGuildDungeonProgressRules.EntryReceipt(plan) with{Revision=1};
        assets=assets with{Receipts=assets.Receipts.Add(receipt.Key,receipt)};
        Check.Equal(plan.Entry,LocalGuildDungeonProgressRules.ReadEntry(account,assets,run,rules));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.ReadEntry(account,assets,run with{RunId=Guid.NewGuid()},rules));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.ReadEntry(account,assets,run,rules with{Hash=new string('B',64)}));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.CreateClear(account,assets,run,snapshot,rules,202611,10));
        return Task.CompletedTask;
    }
}
