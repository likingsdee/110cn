using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    // Exact map177/map178 placement order and monster-team boundaries from quest12308.
    // Only level/experience and the surrounding non-boss route are synthetic here.
    private static LocalDungeonDefinition SkyTowerDefinition()
    {
        uint[] codes=[109011615,109011617,109011616,109011000,109011172,109011304,109011306,109011170,109011607];
        var layer=new LocalDungeonRoom(2,0,100001178,codes.Select((code,index)=>
            new LocalDungeonMonster(code,1,index==8?(byte)3:(byte)0,index>=4)).ToImmutableArray());
        var room=new LocalDungeonRoom(2,0,100001177,
            [new(109011616,1,0,false),new(109011615,1,0,false),new(109011617,1,0,false),new(109011000,1,0,false),new(1,1,0)])
            {CinematicLayer=layer};
        return new(100000326,1,5,2,0,room){Rooms=[room],QuestConnections=[12308],ResourceHash=new('A',64),DisableDrops=true};
    }
    private static LocalDungeonDefinition SkyTowerRoute()
    {
        var boss=SkyTowerDefinition();var start=new LocalDungeonRoom(2,1,100001170,[]);
        LocalDungeonRoom Ordinary(byte x,byte y,uint map,int count)=>new(x,y,map,
            Enumerable.Range(0,count).Select(index=>new LocalDungeonMonster(109011598U+(uint)(index%3),1,0)).ToImmutableArray());
        return boss with {Start=start,Rooms=[start,Ordinary(0,0,100001174,6),Ordinary(1,0,100001175,6),boss.Start,
            Ordinary(0,1,100001173,4),Ordinary(1,1,100001172,6)]};
    }
    private static Task SkyTowerActorRanges()
    {
        var definition=SkyTowerRoute();var owner=Guid.NewGuid();
        var run=new LocalDungeonState(owner,1,1,LocalDungeonPhase.Ready,185,[definition.Id],definition){ActorFirst=402,Room=definition.Start};
        var room=definition.Rooms.Single(r=>r.MapId==100001177);var layer=room.CinematicLayer!;
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        Check.Equal(first,LocalDungeonNavigation.SceneActorBase(run with {Room=room,InCinematicLayer=true}));
        Check.Equal(first,LocalDungeonNavigation.ActorBase(run with {Room=layer}));
        var later=definition.Rooms.Single(r=>r.MapId==100001173);
        Check.Equal(first+9,(int)LocalDungeonNavigation.ActorBase(run with {Room=later}));
        var allocated=new HashSet<ushort>();
        foreach(var candidate in LocalDungeonNavigation.OrderedRooms(definition))
        {
            var actual=candidate==room?layer:candidate;
            ushort offset=LocalDungeonNavigation.ActorBase(run with {Room=actual});
            for(int index=0;index<actual.Monsters.Length;index++)
                Check.True(allocated.Add(checked((ushort)(offset+index))),"Sky tower generated actor overlaps another room");
        }
        return Task.CompletedTask;
    }
    private static async Task ActualSkyTowerSettlement()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var dungeons=resources.ReadIndex("dungeon",1<<20).Entries;var maps=resources.ReadIndex("map",1<<20).Entries;
        var monsters=resources.ReadIndex("monster",1<<20).Entries;var aics=resources.ReadIndex("aicharacter",1<<20).Entries;
        var definition=LocalDungeonCatalog.ParseDefinition(100000326,resources.ReadText(dungeons[100000326],1<<20),
            id=>resources.ReadText(maps[id],1<<20),id=>monsters.ContainsKey(id),5,true,id=>aics.ContainsKey(id),
            new LocalMonsterObjectTypes(resources,monsters).Lookup)!;
        var boss=definition.Rooms.Single(room=>room.MapId==100001177);
        Check.True(definition.QuestConnections.SetEquals([12308]));Check.Equal(6,definition.Rooms.Length);
        Check.Equal(5,boss.Monsters.Length);Check.Equal(9,boss.CinematicLayer!.Monsters.Length);
        Check.Equal(109011607U,boss.CinematicLayer.Monsters[8].Code);
        Check.True(boss.CinematicLayer.Monsters[8] is {Type:3,BlocksRoom:true,Dummy:false});
        var questCatalog=new LocalQuestCatalog(resources);questCatalog.Prepare([12307,12308]);
        var actualQuest=questCatalog.Get(12308)!;
        Check.True(actualQuest is {UnsupportedReason:null,Kind:LocalQuestKind.ClearMap}&&actualQuest.Data.SequenceEqual([100001178]));
        var items=new LocalPvfItemTemplates(resources);items.Prepare(questCatalog.RewardTemplateIds);
        await SkyTowerSettlement(false,definition,questCatalog,items.Get);await SkyTowerSettlement(true,definition,questCatalog,items.Get);
    }
    private static async Task SkyTowerSettlement(bool baseCleanup,LocalDungeonDefinition? source=null,ILocalQuestCatalog? actualQuests=null,Func<uint,LocalItemTemplate?>? itemLookup=null)
    {
        var definition=source??SkyTowerDefinition();var room=definition.Rooms.Single(r=>r.MapId==100001177);var layer=room.CinematicLayer!;
        var quest12308=actualQuests?.Get(12308)??LocalQuestCatalog.Parse(12308,"""
            [grade]
            `[epic]`
            [job]
            `[all]`
            [level]
            1 10000
            [type]
            `[clear map]`
            [sub type]
            -1
            [int data]
            100001178
            [/int data]
            [dungeon info]
            100000326 -1
            [/dungeon info]
            """);
        var quests=actualQuests??new LocalGameplayRulesTests.QuestCatalog(quest12308);
        await using var f=await Seed("sky-tower-"+baseCleanup,room,dungeonId:definition.Id,quests:quests);
        byte actorLevel=Math.Max(f.Account.Selected!.Level,quest12308.MinimumLevel);
        var activeChar=f.Account.Selected with {Level=actorLevel,Gameplay=f.Account.Selected.Gameplay with
            {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12307,1),
                Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(12308,new(quest12308.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        using(var seedQuest=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,activeChar,f.Assets,default))
        {seedQuest.Commit();f.Account=seedQuest.ProposedAccount;f.Assets=seedQuest.ProposedAssets;}
        f.Run=f.Run with {Definition=definition,Room=room,Visited=[(2,0)],InitializedRooms=[(2,0)],Gate=185};
        LocalQuestsRules.RequireDungeonObjective(quest12308,f.Run,quests);
        var questExecutor=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),itemLookup??(_=>null),new FoundationExecutor(),delegatedCombat:true);
        ushort first=LocalDungeonNavigation.ActorBase(f.Run),boss=checked((ushort)(first+8));
        if(baseCleanup)
        {
            var removed=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,Report(first,ushort.MaxValue,7))).Outcome!;
            Check.True(removed.Result==LocalDungeonCombatStatus.Accepted,removed.Reason??removed.Status);
            Check.True(!f.Run.ClearedRooms.Contains((2,0))&&!f.Run.DungeonCleared);
        }
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
        f.Run=f.Run with {InCinematicLayer=true,Phase=LocalDungeonPhase.Loading,TransitionMode=1};
        var loaded=(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(new LocalDungeonLoadedCommand(),f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonStatus.Loaded,loaded.Result);Check.Equal(layer,f.Run.Room);Check.True(!f.Run.InCinematicLayer);
        Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)(await questExecutor.ExecuteAsync(new LocalQuestCompleteCommand(12308),f.Context,default)).Outcome!).Result);
        long revision=f.Assets.Revision;
        Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,Confirmation(boss,f.Account.Selected!.Id))).Result);
        Check.Equal(revision,f.Assets.Revision);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.CommittedCleanupBoss(f.Account,f.Assets,f.Run,layer,
            cleanupActor:checked((ushort)(first+4)),endingReport:Report(checked((ushort)(first+4)),ushort.MaxValue,0)));
        await Kill(f,boss);
        for(int index=baseCleanup?1:0;index<8;index++)
        {
            var outcome=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,Report(checked((ushort)(first+index)),ushort.MaxValue,0))).Outcome!;
            Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,outcome.Reason??outcome.Status);
            Check.True(outcome.ExperienceAward==0&&outcome.Drops.IsEmpty);
        }
        Check.True(f.Run.DungeonCleared);
        if(actorLevel<100)Check.Equal(80UL,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[12308].Remaining[0]);
        var claim12308=await questExecutor.ExecuteAsync(new LocalQuestCompleteCommand(12308),f.Context,default);
        Check.True(claim12308.Prepared is not null,(claim12308.Outcome as LocalGameplayOutcome)?.Reason??"Quest12308 in-dungeon claim rejected");
        using(var prepared=claim12308.Prepared!){Check.True(prepared.Commit() is null);f.Apply(prepared.Success);}
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[12308]);
        ulong questExperience=f.Account.Selected.Gameplay.Progression.Experience;
        f.Assets=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
        var firstReceipt=f.Assets.Receipts[LocalDungeonCombatRules.DeathKey(f.Run,room,first)];
        var original=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(firstReceipt.Input)!;
        Check.Equal(baseCleanup?room.MapId:layer.MapId,original.MapId);
        Check.Equal(baseCleanup?first:boss,original.CleanupBossActor);
        Check.Equal(original.CleanupBossActor,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,baseCleanup?room:layer,first).CleanupBossActor);
        var entered=await Execute(f,Confirmation(boss,f.Account.Selected!.Id));
        Check.True(entered.Result==LocalDungeonSettlementStatus.Entered,entered.Reason??entered.Status);
        var rewards=new CardRewards();var completed=await Execute(f,Play(),rewards:rewards);
        Check.True(completed.Result==LocalDungeonSettlementStatus.Completed,completed.Reason??completed.Status);
        bool ordinary=definition.UsesOrdinaryRewards&&!definition.DisableClearReward;
        if(ordinary)Check.Equal((f.Run.RunId,4U),rewards.Calls.Single());else Check.Equal(0,rewards.Calls.Count);
        Check.Equal(4U,LocalDungeonSettlementRules.RewardWeight(f.Account,f.Assets,f.Run));
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play(),rewards:rewards)).Result);
        Check.Equal(ordinary?1:0,rewards.Calls.Count);
        void Rejected(LocalAssetsSnapshot assets,LocalDungeonState? run=null)
            =>Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.RewardWeight(f.Account,assets,run??f.Run));
        var key=LocalDungeonCombatRules.DeathKey(f.Run,room,first);
        foreach(var input in new[]{original with {MapId=100001179},original with {Actor=checked((ushort)(first+1))}})
            Rejected(f.Assets with {Receipts=f.Assets.Receipts.SetItem(key,firstReceipt with {Input=JsonSerializer.Serialize(input)})});
        var changedBody=Convert.FromBase64String(original.Body);changedBody[4]=0;changedBody[5]=0;
        Rejected(f.Assets with {Receipts=f.Assets.Receipts.SetItem(key,firstReceipt with
            {Input=JsonSerializer.Serialize(original with {Body=Convert.ToBase64String(changedBody)})})});
        Rejected(f.Assets with {Receipts=f.Assets.Receipts.Remove(LocalDungeonCombatRules.DeathKey(f.Run,layer,boss))});
        Rejected(f.Assets,f.Run with {Room=layer with {MapId=100001179}});
        Check.Equal(questExperience,f.Account.Selected!.Gameplay.Progression.Experience);
    }
}
