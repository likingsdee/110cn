using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// 黑暗都市(291100308) 任务5964「越来越多的牺牲者」：15 只被拯救的奴隶是 U32 宽被动
// 对象 109022849，分布在 maze4 的 59594..59603 多张地图；与 5947 同一机制。
internal static partial class DungeonPassiveCombatTests
{
    private const uint Wide5964Code=109022849;
    private const ushort Quest5964=5964;
    private static LocalQuestDefinition Sacrifice5964=>Basis with {Id=Quest5964,Kind=LocalQuestKind.HuntEnemy,Subtype=-1,Grade="epic",
        Data=[291100308,-1,109022849,3,15],Parent=0,Hash=new('F',64),Children=[],DestinationDungeons=[291100308]};
    private static Task<Fixture> Create5964()
        =>Fixture.CreateOwned(async (database,lease)=>
    {
        var store=new MySqlStateStore(lease);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        using(var write=await store.PrepareCreateAsync(account,"PASSIVE5964",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var catalog=new Catalog([Sacrifice5964]);
        var assets=await store.ReadAssetsAsync(account,default);
        var accepted=LocalQuestsRules.Accept(account.Selected!,assets,Sacrifice5964,catalog);
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,accepted,assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,59601,[new(1,5,0)]){PassiveObjectCodes=[Wide5964Code,Wide5964Code]};
        var definition=new LocalDungeonDefinition(291100308,1,4,0,0,room)
            {Rooms=[room],ResourceHash=new('B',64),QuestConnections=ImmutableHashSet.Create(Quest5964)};
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[291100308U],definition)
            {RunId=Guid.NewGuid(),RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),Room=room,
                InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        return new Fixture{Database=database,Lease=lease,Store=store,Account=account,Assets=assets,Run=run,Catalog=catalog};
    });
    private static async Task Quest5964WideSacrifices()
    {
        Check.Equal(Quest5964,LocalDungeonCombatRules.WidePassiveQuest(Wide5964Code,291100308,59601));
        Check.Equal(Quest5964,LocalDungeonCombatRules.WidePassiveQuest(Wide5964Code,291100308,59600));
        Check.Equal((ushort)0,LocalDungeonCombatRules.WidePassiveQuest(Wide5964Code,291100309,59601));
        Check.Equal((ushort)0,LocalDungeonCombatRules.WidePassiveQuest(Wide5964Code&0xFFFF,291100308,59601));
        await using var f=await Create5964();
        Check.True(LocalDungeonCombatRules.SupportedWidePassive(f.Run,f.Run.Room!,Wide5964Code));
        Check.True(LocalDungeonCombatRules.PassiveBodyMatches(Report(Body(Wide5964Code))));
        Check.Equal(15U,f.Account.Selected!.Gameplay.Quests.Active[Quest5964].Remaining[0]);
        // 同房间两个放置：宽被动不再要求唯一，按正文摘要各计一次。
        foreach(byte tail in new byte[]{0x31,0x42})
        {
            var body=Body(Wide5964Code);body[73]=tail;
            var effect=await f.Execute(Report(body));
            Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"wide sacrifice write was not prepared");
            var prepared=effect.Prepared!;
            using(prepared)
            {
                var next=Outcome(prepared.Success);
                Check.True(prepared.Commit() is null);
                Check.Equal(LocalDungeonCombatStatus.Accepted,next.Result);
                Check.True(next.QuestChanged);Check.True(LocalDungeonCombatRules.IsWidePassiveWire(next));
                f.Adopt(next);
            }
        }
        Check.Equal(13U,f.Account.Selected!.Gameplay.Quests.Active[Quest5964].Remaining[0]);
        string key=LocalDungeonCombatRules.PassiveKey(f.Run,f.Run.Room!,Wide5964Code);
        Check.Equal(2,f.Assets.Receipts.Keys.Count(saved=>saved.StartsWith(key+":",StringComparison.Ordinal)));
        Check.True(LocalDungeonCombatRules.ReadCommittedPassiveDeath(f.Account,f.Assets,f.Run,f.Run.Room!,Wide5964Code) is not null);
    }
}
