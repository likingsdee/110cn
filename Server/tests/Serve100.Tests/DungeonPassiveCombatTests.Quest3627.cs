using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// 时空之门516 maze2 map91734「精灵之泉A」is a U32 wide passive object the client
// reports with the FFFF owner key. It is the ordered parent 3627's first hunt
// child 3682, while the maze QuestConnections only name the parent 3627.
internal static partial class DungeonPassiveCombatTests
{
    private const uint Wide3627Code=109000551;
    private const ushort Quest3627=3627,Quest3682=3682,Quest3627Terminal=3683;
    private static LocalQuestDefinition Parent3627=>Basis with {Id=Quest3627,Kind=LocalQuestKind.QuestClear,Subtype=2,
        Data=[3682,3683],Children=[3682,3683],Hash=new('B',64),DestinationDungeons=[516]};
    private static LocalQuestDefinition Passive3682=>Basis with {Id=Quest3682,Kind=LocalQuestKind.HuntEnemy,Subtype=-1,
        Data=[516,-1,109000551,3,1],Parent=Quest3627,Hash=new('C',64),Children=[],DestinationDungeons=[516]};
    private static LocalQuestDefinition Terminal3627=>Basis with {Id=Quest3627Terminal,Kind=LocalQuestKind.ClearMap,Data=[91736],
        Parent=Quest3627,Hash=new('D',64),Children=[],DestinationDungeons=[516]};
    private static Task<Fixture> Create3627()
        =>Fixture.CreateOwned(async (database,lease)=>
    {
        var store=new MySqlStateStore(lease);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        using(var write=await store.PrepareCreateAsync(account,"PASSIVE3627",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var catalog=new Catalog([Parent3627,Passive3682,Terminal3627]);
        var assets=await store.ReadAssetsAsync(account,default);
        var accepted=LocalQuestsRules.Accept(account.Selected!,assets,Parent3627,catalog);
        accepted=LocalQuestsRules.Accept(accepted,assets,Passive3682,catalog);
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,accepted,assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,91734,[new(1,5,0)]){PassiveObjectCodes=[Wide3627Code]};
        var definition=new LocalDungeonDefinition(516,1,2,0,0,room)
            {Rooms=[room],ResourceHash=new('A',64),QuestConnections=ImmutableHashSet.Create(Quest3627)};
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[516U],definition)
            {RunId=Guid.NewGuid(),RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),Room=room,
                InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        return new Fixture{Database=database,Lease=lease,Store=store,Account=account,Assets=assets,Run=run,Catalog=catalog};
    });
    private static async Task Quest3627WidePassive()
    {
        // The mapping is exact over dungeon, maze map and U32 object code; it names
        // the ordered first child, never the parent, and cannot be abused by the
        // truncated U16 low word or a neighbouring dungeon/map.
        Check.Equal(Quest3682,LocalDungeonCombatRules.WidePassiveQuest(Wide3627Code,516,91734));
        Check.Equal((ushort)0,LocalDungeonCombatRules.WidePassiveQuest(Wide3627Code,516,91735));
        Check.Equal((ushort)0,LocalDungeonCombatRules.WidePassiveQuest(Wide3627Code,517,91734));
        Check.Equal((ushort)0,LocalDungeonCombatRules.WidePassiveQuest(Wide3627Code&0xFFFF,516,91734));
        await using var f=await Create3627();var child=f.Catalog.Get(Quest3682)!;var parent=f.Catalog.Get(Quest3627)!;
        Check.True(LocalQuestsRules.IsOrderedPassiveFirstChild(child,f.Catalog));
        Check.True(LocalDungeonCombatRules.SupportedWidePassive(f.Run,f.Run.Room!,Wide3627Code));
        Check.True(LocalDungeonCombatRules.PassiveBodyMatches(Report(Body(Wide3627Code))));
        long revision=f.Account.Selected!.Revision;
        Ignored(f,await f.Execute(Report(Body(0))),actorZero:true);
        foreach(uint invalid in new uint[]{Wide3627Code&0xFFFF,65535,Wide3627Code-1,Wide3627Code+1,80458,uint.MaxValue})
            Rejected(await f.Execute(Report(Body(invalid))));
        Rejected(await f.Execute(Report(Body(Wide3627Code,owner:f.Account.Selected!.Id))));
        Rejected(await f.Execute(Report(Body(Wide3627Code,count:1))));
        foreach(var run in new[]
        {
            f.Run with {Definition=f.Run.Definition! with {QuestConnections=ImmutableHashSet<ushort>.Empty}},
            f.Run with {Definition=f.Run.Definition! with {QuestConnections=ImmutableHashSet.Create((ushort)3626)}},
            f.Run with {Definition=f.Run.Definition! with {Id=515U}},
            f.Run with {Room=f.Run.Room! with {MapId=91735U}},
            f.Run with {Room=f.Run.Room! with {PassiveObjectCodes=[Wide3627Code,Wide3627Code]}}
        })Rejected(await f.Executor().ExecuteAsync(Report(Body(Wide3627Code)),f.Context(run:run),default));
        var durable=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(revision,durable.Selected!.Revision);
        var unchangedAssets=await f.Store.ReadAssetsAsync(durable,default);
        Check.True(unchangedAssets.Receipts.IsEmpty);Check.True(LocalItemRules.SameAssets(f.Assets,unchangedAssets));
        var effect=await f.Execute(Report(Body(Wide3627Code)));
        Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Wide passive write was not prepared");
        using(effect.Prepared!)
        {
            var next=Outcome(effect.Prepared!.Success);
            Check.True(effect.Prepared.Commit() is null);
            Check.Equal(LocalDungeonCombatStatus.Accepted,next.Result);
            Check.Equal((uint?)Wide3627Code,next.PassiveObjectCode);
            Check.Equal((ushort)0,next.Actor);
            Check.Equal(LocalDungeonCombatRules.PassiveVersion,next.ProvenanceVersion);
            Check.Equal(0U,next.ExperienceAward);Check.True(next.QuestChanged);
            Check.Equal(0U,next.Account.Selected!.Gameplay.Quests.Active[Quest3682].Remaining[0]);
            Check.Equal(2U,LocalQuestsRules.Remaining(next.Account.Selected!,next.Assets!,parent,f.Catalog));
            Check.True(next.Run.DeadPassiveObjects.Contains(((byte)0,(byte)0,Wide3627Code)));
            Check.True(next.Run.DeadActors.IsEmpty&&next.Run.ClearedRooms.IsEmpty&&!next.Run.DungeonCleared);
            f.Adopt(next);
        }
        Check.Equal(revision+1,f.Account.Selected.Revision);
        string key=LocalDungeonCombatRules.PassiveKey(f.Run,f.Run.Room!,Wide3627Code);
        Check.True(f.Assets.Receipts.ContainsKey(key));
        Check.True(LocalDungeonCombatRules.ReadCommittedPassiveDeath(f.Account,f.Assets,f.Run,f.Run.Room!,Wide3627Code) is not null);
        var replay=await f.Execute(Report(Body(Wide3627Code)));
        Check.True(replay.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Replay,Outcome(replay).Result);
        Check.Equal((uint?)Wide3627Code,Outcome(replay).PassiveObjectCode);
        // The client acknowledges each wide passive destruction with op33 trigger
        // 0x40 in the dungeon. Progress is owned by the passive death receipt, so
        // the confirmation must not write another progression fact.
        var quests=new LocalQuestsExecutor(f.Store,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        var confirmed=await quests.ExecuteAsync(new LocalQuestTriggerCommand(Quest3682,0x40,0){HasExplicitTrigger=true},f.Context(),default);
        Check.True(confirmed.Prepared is null);Check.Equal("Progressed",((LocalGameplayOutcome)confirmed.Outcome!).Status);
        var confirmedDurable=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(revision+1,confirmedDurable.Selected!.Revision);
        // The town confirmation accepts this wide source for the ordered child:
        // code allow-list plus the exact map mapping, not only standalone quests.
        var cold=await f.ColdStoreAsync();f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);Guid runId=f.Run.RunId;f.Run=LocalDungeonState.Empty;
        Check.Equal(runId,LocalQuestsRules.RequireCompletedTownPassive(f.Account.Selected!,f.Assets,child,f.Catalog,f.Account));
        var claimExecutor=new LocalQuestsExecutor(cold,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        var claim=await claimExecutor.ExecuteAsync(new LocalQuestCompleteCommand(Quest3682),f.Context(account:f.Account,assets:f.Assets),default);
        Check.True(claim.Prepared is not null);
        using(claim.Prepared!)
        {
            Check.True(claim.Prepared!.Commit() is null);var completed=(LocalGameplayOutcome)claim.Prepared.Success.Outcome!;
            f.Account=completed.Account;f.Assets=completed.Assets!;
        }
        Check.True(!f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(Quest3682));
        Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[Quest3682]);
        Check.Equal(runId,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts["quest:"+Quest3682].Result)!.DungeonRunId);
    }
}
