using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// 全蚀市场(291100293) 任务5947「变成怪物的奴隶们」：10 只被拯救的奴隶是 U32
// 宽被动对象 109034854，分布在 maze2 的 292105331..292105339 多张地图；客户端用
// 零行 owner=FFFF 上报。缺失宽被动白名单时 op39 被拒「Wide passive object has no
// supported unique scene source」，任务永远 0/10。
internal static partial class DungeonPassiveCombatTests
{
    private const uint Wide5947Code=109034854;
    private const ushort Quest5947=5947;
    private static LocalQuestDefinition Slave5947=>Basis with {Id=Quest5947,Kind=LocalQuestKind.HuntEnemy,Subtype=-1,Grade="epic",
        Data=[291100293,-1,109034854,3,10],Parent=0,Hash=new('E',64),Children=[],DestinationDungeons=[291100293]};
    private static Task<Fixture> Create5947(bool duplicate=false)
        =>Fixture.CreateOwned(async (database,lease)=>
    {
        var store=new MySqlStateStore(lease);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        using(var write=await store.PrepareCreateAsync(account,"PASSIVE5947",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var catalog=new Catalog([Slave5947]);
        var assets=await store.ReadAssetsAsync(account,default);
        var accepted=LocalQuestsRules.Accept(account.Selected!,assets,Slave5947,catalog);
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,accepted,assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,292105333,[new(1,5,0)]){PassiveObjectCodes=duplicate?[Wide5947Code,Wide5947Code]:[Wide5947Code]};
        var definition=new LocalDungeonDefinition(291100293,1,2,0,0,room)
            {Rooms=[room],ResourceHash=new('A',64),QuestConnections=ImmutableHashSet.Create(Quest5947)};
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[291100293U],definition)
            {RunId=Guid.NewGuid(),RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),Room=room,
                InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        return new Fixture{Database=database,Lease=lease,Store=store,Account=account,Assets=assets,Run=run,Catalog=catalog};
    });
    // 全蚀市场同一房间可能放两个 109034854：宽被动不能要求唯一，重复放置用正文摘要
    // 各提交一条收据并各计 1（否则房间里有两只奴隶时计数永远不涨）。
    private static async Task Quest5947WideSlavesDuplicateRoom()
    {
        await using var f=await Create5947(duplicate:true);
        var room=f.Run.Room!;
        Check.Equal(2,room.PassiveObjectCodes.Count(c=>c==Wide5947Code));
        Check.True(LocalDungeonCombatRules.SupportedWidePassive(f.Run,room,Wide5947Code));
        Check.True(LocalDungeonCombatRules.RepeatedQuestPassive(f.Run,room,Wide5947Code));
        foreach(byte tail in new byte[]{0x11,0x22})
        {
            var body=Body(Wide5947Code);body[73]=tail;
            var effect=await f.Execute(Report(body));
            Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"duplicate wide slave write was not prepared");
            var prepared=effect.Prepared!;
            using(prepared)
            {
                var next=Outcome(prepared.Success);
                Check.True(prepared.Commit() is null);
                Check.Equal(LocalDungeonCombatStatus.Accepted,next.Result);
                Check.True(next.QuestChanged);
                f.Adopt(next);
            }
        }
        Check.Equal(8U,f.Account.Selected!.Gameplay.Quests.Active[Quest5947].Remaining[0]);
        string key=LocalDungeonCombatRules.PassiveKey(f.Run,room,Wide5947Code);
        Check.Equal(2,f.Assets.Receipts.Keys.Count(saved=>saved.StartsWith(key+":",StringComparison.Ordinal)));
        Check.True(LocalDungeonCombatRules.ReadCommittedPassiveDeath(f.Account,f.Assets,f.Run,room,Wide5947Code) is not null);
    }    private static async Task Quest5947WideSlaves()
    {
        // 同一副本的多张地图都放同一只宽被动；别的副本或截断低 16 位不得命中。
        Check.Equal(Quest5947,LocalDungeonCombatRules.WidePassiveQuest(Wide5947Code,291100293,292105333));
        Check.Equal(Quest5947,LocalDungeonCombatRules.WidePassiveQuest(Wide5947Code,291100293,292105339));
        Check.Equal((ushort)0,LocalDungeonCombatRules.WidePassiveQuest(Wide5947Code,291100294,292105333));
        Check.Equal((ushort)0,LocalDungeonCombatRules.WidePassiveQuest(Wide5947Code&0xFFFF,291100293,292105333));
        await using var f=await Create5947();
        Check.True(LocalDungeonCombatRules.SupportedWidePassive(f.Run,f.Run.Room!,Wide5947Code));
        Check.True(LocalDungeonCombatRules.PassiveBodyMatches(Report(Body(Wide5947Code))));
        Check.Equal(10U,f.Account.Selected!.Gameplay.Quests.Active[Quest5947].Remaining[0]);
        var effect=await f.Execute(Report(Body(Wide5947Code)));
        Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"wide slave write was not prepared");
        var prepared=effect.Prepared!;
        using(prepared)
        {
            var next=Outcome(prepared.Success);
            Check.True(prepared.Commit() is null);
            Check.Equal(LocalDungeonCombatStatus.Accepted,next.Result);
            Check.Equal(LocalDungeonCombatRules.PassiveVersion,next.ProvenanceVersion);
            Check.Equal(0U,next.ExperienceAward);Check.True(next.QuestChanged);
            Check.Equal(9U,next.Account.Selected!.Gameplay.Quests.Active[Quest5947].Remaining[0]);
            // U32 宽被动没有 U16 actor：Host 必须跳过 N38，否则会把 actor0 当实例发死亡
            // 通知，协议拒绝后客户端断线（实测「网络连接中断(-1)」）。
            Check.True(LocalDungeonCombatRules.IsWidePassiveWire(next));
            Check.True(next.Run.DeadPassiveObjects.Contains(((byte)0,(byte)0,Wide5947Code)));
            f.Adopt(next);
        }
        var key=LocalDungeonCombatRules.PassiveKey(f.Run,f.Run.Room!,Wide5947Code);
        Check.True(f.Account.Selected!.Gameplay.Quests.Active[Quest5947].Receipts.Contains(key));
        Check.True(LocalDungeonCombatRules.ReadCommittedPassiveDeath(f.Account,f.Assets,f.Run,f.Run.Room!,Wide5947Code) is not null);
        var replay=await f.Execute(Report(Body(Wide5947Code)));
        Check.True(replay.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Replay,Outcome(replay).Result);
    }
}
