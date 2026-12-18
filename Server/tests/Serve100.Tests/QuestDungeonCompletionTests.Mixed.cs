using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

// Mixed quest progression shares the isolated combat fixture.
internal static partial class QuestDungeonCompletionTests
{
    public static IEnumerable<(string,Func<Task>)> MixedCases()
    {
        yield return("Mixed mainline town predecessor keeps real claim source and child-connected terminal can claim before parent",()=>MixedFlow(false,true,true));
        yield return("Mixed mainline dungeon movie predecessor and terminal parent claim preserve rollback and replay",()=>MixedFlow(true,false,false));
        yield return("Mixed mainline movie claimed after town reconnect remains a permanent predecessor in a new run",()=>MixedFlow(true,true,true));
        yield return("Noire mainline medicine hand-in and child-connected parent claim preserve rollback and reconnect",NoireFlow);
    }
    private sealed class MixedCatalog(bool movie) : ILocalQuestCatalog
    {
        public LocalQuestDefinition Wrapper {get;}=Objective with {Id=movie?(ushort)3494:(ushort)3492,Grade="epic",Kind=LocalQuestKind.QuestClear,
            Subtype=2,Data=movie?[3817,3818]:[3510,3511],Children=movie?[3817,3818]:[3510,3511],Hash=new('B',64),DestinationDungeons=[163]};
        public LocalQuestDefinition First {get;}=Objective with {Id=movie?(ushort)3817:(ushort)3510,Grade="sub",Kind=movie?LocalQuestKind.Cinematic:LocalQuestKind.MeetNpc,
            Subtype=-1,Data=movie?[2123]:[563],Children=[],Parent=movie?(ushort)3494:(ushort)3492,Hash=new('C',64),DestinationDungeons=movie?[163]:[],
            Rewards=[],RewardRows=[],DungeonCinematicTarget=movie?new(2123,91597,new('F',64)):null};
        public LocalQuestDefinition Last {get;}=Objective with {Id=movie?(ushort)3818:(ushort)3511,Grade="sub",Data=movie?[91599]:[91577],Children=[],
            Parent=movie?(ushort)3494:(ushort)3492,Hash=new('D',64),DestinationDungeons=[163],Rewards=[],RewardRows=[]};
        public ImmutableArray<LocalQuestDefinition> All=>[Wrapper,First,Last];
        public LocalQuestDefinition? Get(ushort id)=>All.SingleOrDefault(q=>q.Id==id);
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;
    }
    private static LocalDungeonState MixedRun(Fixture f,MixedCatalog catalog)
    {
        bool movie=catalog.Wrapper.Id==3494;
        var start=new LocalDungeonRoom(0,0,movie?91597U:91571U,[]);
        var end=new LocalDungeonRoom(1,0,movie?91599U:91577U,[new(1,1,3)]);
        var definition=new LocalDungeonDefinition(163,1,movie?(byte)3:(byte)1,1,0,start)
            {Rooms=[start,end],ResourceHash=new('A',64),QuestConnections=[movie?(ushort)3494:(ushort)3511]};
        return new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,24,[163],definition)
            {RunId=Guid.NewGuid(),Room=start,RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),InitializedRooms=[(0,0)]};
    }
    private static async Task MixedFlow(bool movie,bool townFirst,bool separateLast)
    {
        var catalog=new MixedCatalog(movie);await using var f=await Fixture.Create(movie?townFirst?"mixmt":"mixmd":"mixnpc");f.Catalog=catalog;
        var clean=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {Quests=LocalQuestState.Empty}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,clean,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Run=LocalDungeonState.Empty;
        f.Adopt(Commit(await f.Execute(new LocalQuestAcceptCommand(catalog.Wrapper.Id))));
        var origin=MixedRun(f,catalog);
        if(movie)f.Run=origin;
        else Rejected(await f.Executor().ExecuteAsync(new LocalQuestAcceptCommand(catalog.First.Id),f.Context(run:origin),default));
        f.Adopt(Commit(await f.Execute(new LocalQuestAcceptCommand(catalog.First.Id))));
        Rejected(await f.Execute(new LocalQuestTriggerCommand(catalog.First.Id,0,1)));
        if(movie)
        {
            Rejected(await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(catalog.First.Id,0,0),f.Context(run:origin with {Room=origin.Definition!.Rooms[^1]}),default));
            Rejected(await f.Execute(new LocalQuestCompleteCommand(catalog.First.Id)));
            var discarded=await f.Execute(new LocalQuestTriggerCommand(catalog.First.Id,0,0));Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();
            Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[catalog.First.Id].Remaining[0]);
        }
        f.Adopt(Commit(await f.Execute(new LocalQuestTriggerCommand(catalog.First.Id,0,0))));
        if(movie&&townFirst)await f.Reconnect();
        f.Adopt(Commit(await f.Execute(new LocalQuestCompleteCommand(catalog.First.Id))));
        var firstClaim=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts["quest:"+catalog.First.Id].Result)!;
        Check.Equal(movie&&!townFirst?origin.RunId:Guid.Empty,firstClaim.DungeonRunId);
        f.Run=MixedRun(f,catalog);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonChildAcceptance(f.Account.Selected!,
            f.Assets with {Receipts=f.Assets.Receipts.Remove("quest:"+catalog.First.Id)},catalog.Last,catalog,f.Run,f.Account));
        var stale=new LocalGameplayRulesTests.QuestCatalog(catalog.Wrapper,catalog.First with {Hash=new('E',64)},catalog.Last);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonChildAcceptance(f.Account.Selected!,f.Assets,catalog.Last,stale,f.Run,f.Account));
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestAcceptCommand(catalog.Last.Id),
            f.Context(run:f.Run with {Definition=f.Run.Definition! with {QuestConnections=[]}}),default));
        if(movie)
        {
            string fact=f.Assets.Receipts.Keys.Single(k=>k.StartsWith("dungeon-cinematic:2123:",StringComparison.Ordinal));
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonChildAcceptance(f.Account.Selected!,
                f.Assets with {Receipts=f.Assets.Receipts.Remove(fact)},catalog.Last,catalog,f.Run,f.Account));
        }
        f.Adopt(Commit(await f.Execute(new LocalQuestAcceptCommand(catalog.Last.Id))));
        Rejected(await f.Execute(new LocalQuestCompleteCommand(catalog.Wrapper.Id)));
        f.LastRoom();await f.Kill();
        Guid terminalRun=f.Run.RunId;
        Check.Equal(0U,LocalQuestsRules.Remaining(f.Account.Selected!,f.Assets,catalog.Wrapper,catalog));
        if(separateLast)
        {
            await f.Reconnect();
            f.Adopt(Commit(await f.Execute(new LocalQuestCompleteCommand(catalog.Last.Id))));
            Check.Equal(terminalRun,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts["quest:"+catalog.Last.Id].Result)!.DungeonRunId);
        }
        var before=f.Assets;long revision=f.Account.Selected!.Revision;
        var abandoned=await f.Execute(new LocalQuestCompleteCommand(catalog.Wrapper.Id));Check.True(abandoned.Prepared is not null);abandoned.Prepared!.Dispose();
        await Sql(f.Database,"CREATE TRIGGER mixed_claim_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='mixed rollback'");
        try{Rejected(await f.Execute(new LocalQuestCompleteCommand(catalog.Wrapper.Id)),LocalGameplayStatus.PersistenceFailure);}
        finally{await Sql(f.Database,"DROP TRIGGER mixed_claim_failure");}
        await f.Reload();Check.Equal(revision,f.Account.Selected!.Revision);Check.True(LocalItemRules.SameAssets(before,f.Assets));
        f.Adopt(Commit(await f.Execute(new LocalQuestCompleteCommand(catalog.Wrapper.Id))));
        Check.True(catalog.All.All(q=>f.Account.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)!=0));
        Check.Equal(1,f.Assets.Items.Length);var instance=f.Assets.Items.Single().InstanceId;
        Check.Equal(terminalRun,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts["quest:"+catalog.Wrapper.Id].Result)!.DungeonRunId);
        await f.Reconnect();var replay=await f.Execute(new LocalQuestCompleteCommand(catalog.Wrapper.Id));
        Check.True(replay.Prepared is null);Check.Equal(LocalGameplayStatus.Completed,Outcome(replay).Result);
        Check.Equal(instance,Outcome(replay).Assets!.Items.Single().InstanceId);
    }
    // Register in the already-open shared actual-resource fixture after Prepare.
    internal static void MixedActualResources(ILocalQuestCatalog quests,LocalDungeonCatalog dungeons)
    {
        foreach(var ids in new (ushort Parent,ushort First,ushort Last,uint Map,uint Hint)[]{(3492,3510,3511,91577,3492),(3494,3817,3818,91599,3494),(3273,5149,5150,70154,3273)})
        {
            var parent=quests.Get(ids.Parent)!;var first=quests.Get(ids.First)!;var last=quests.Get(ids.Last)!;
            Check.True(parent.UnsupportedReason is null&&first.UnsupportedReason is null&&last.UnsupportedReason is null);
            Check.True(LocalQuestsRules.IsOrderedDungeonParent(parent,quests));
            var flags=parent.Required.SelectMany(group=>group).Append(ids.First).Distinct().ToArray();
            var c=TownRouteCatalogTests.Character(60,flags);
            c=c with {Gameplay=c.Gameplay with {Initialized=true,Quests=c.Gameplay.Quests with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty
                .Add(parent.Id,new(parent.Hash,[1],ImmutableHashSet<string>.Empty)).Add(last.Id,new(last.Hash,[1],ImmutableHashSet<string>.Empty))}}};
            int gate=ids.Parent==3273?5:24;uint dungeon=ids.Parent==3273?239U:163U;
            var definition=dungeons.GetForCharacter(gate,dungeon,c,ids.Hint,[parent.Id,last.Id])
                ??throw new InvalidDataException($"Mixed mainline {ids.Parent} resource maze was not admitted");
            Check.True(definition.QuestConnections.Contains(parent.Id)||definition.QuestConnections.Contains(last.Id));
            Check.True(definition.Rooms.Any(room=>LocalDungeonCombatRules.RoomMaps(room).Contains(ids.Map)));
            var run=new LocalDungeonState(Guid.NewGuid(),1,c.Id,LocalDungeonPhase.Ready,gate,[dungeon],definition);
            LocalQuestsRules.RequireDungeonObjective(parent,run,quests);LocalQuestsRules.RequireDungeonObjective(last,run,quests);
            if(ids.Parent==3494)
            {Check.Equal(91597U,first.DungeonCinematicTarget!.Map);Check.True(definition.Rooms.Any(room=>room.MapId==91597));}
            else Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(first,run,quests));
        }
    }
}
