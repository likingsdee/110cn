using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalGuildDungeonRebaseTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Guild frozen C46 rebases concurrent progress across equal reward tiers and preserves complete personal grant and receipt proof",Rebase);
        yield return("Guild frozen C46 refuses changed rewards malformed input and rewritten qualification without changing its retained plan",Reject);
    }
    private static Task Rebase()
    {
        var f=Fixture();var current=f.Clear.Before with{Revision=9,GuildPoints=777,PublicFunds=99,LegacyGoldFund=1001,Experience=321,
            MemberCapacity=500,PurchasedContents=ImmutableHashSet.Create(16U),
            DungeonGauges=f.Clear.Before.DungeonGauges.SetItem(8500,10000),
            Members=ImmutableDictionary<ushort,LocalGuildMemberProgress>.Empty.Add(1,new(11,202611))};
        string original=JsonSerializer.Serialize(f.Planned);
        var next=LocalGuildDungeonProgressRules.RebaseClear(f.Account,f.Before,new(f.Clear.Guild,current),f.Clear,f.Planned);
        Check.Equal(10L,next.Plan.Progress.Revision);Check.Equal(787U,next.Plan.Progress.GuildPoints);
        Check.Equal(99U,next.Plan.Progress.PublicFunds);Check.Equal(1001U,next.Plan.Progress.LegacyGoldFund);Check.Equal(321UL,next.Plan.Progress.Experience);
        Check.Equal((ushort)500,next.Plan.Progress.MemberCapacity);Check.True(next.Plan.Progress.PurchasedContents.SetEquals(new uint[]{16}));
        Check.Equal(31U,next.Plan.Progress.Members[1].MonthlyContribution);Check.Equal(10000U,next.Plan.Progress.DungeonGauges[8500]);
        Check.Equal((byte)99,f.Clear.Clear.Reward.MaximumGaugePercent);Check.Equal((byte)100,next.Plan.Clear.Reward.MaximumGaugePercent);
        LocalGuildDungeonProgressRules.ValidateClear(f.Account,f.Before,new(f.Clear.Guild,current),next.Plan);
        Check.True(LocalItemRules.SameAssets(f.Planned,next.Assets with{Receipts=f.Planned.Receipts}));
        Check.Equal(f.Before.Items.Single().InstanceId,next.Assets.Items.Single().InstanceId);Check.Equal(4U,next.Assets.Items.Single().Count);
        Check.True(ReferenceEquals(f.Planned.Items.Single().Template,next.Assets.Items.Single().Template));
        Check.Equal(JsonSerializer.Serialize(f.Result.GuildReward!.Template),JsonSerializer.Serialize(next.Result.GuildReward!.Template));
        Check.Equal(JsonSerializer.Serialize(f.Result),JsonSerializer.Serialize(next.Result with{GuildReward=f.Result.GuildReward}));
        Check.True(LocalReceiptChanges.TryGet(f.Before,next.Assets,out var additions));Check.Equal(2,additions.Length);
        string resultKey=LocalDungeonSettlementRules.ResultKey(f.Clear.Run);
        Check.Equal(f.Planned.Receipts[resultKey].Input,next.Assets.Receipts[resultKey].Input);
        Check.Equal(JsonSerializer.Serialize(next.Plan.Clear),next.Assets.Receipts[LocalGuildDungeonProgressRules.ClearKey(f.Clear.Run.RunId)].Input);
        Check.Equal(JsonSerializer.Serialize(next.Result),next.Assets.Receipts[resultKey].Result);
        foreach(var prior in f.Before.Receipts)Check.Equal(prior.Value,next.Assets.Receipts[prior.Key]);
        Check.Equal(original,JsonSerializer.Serialize(f.Planned));
        // Another rollback/retry uses the current credit while keeping the
        // exact same personal recipe and complete C46 input.
        var again=LocalGuildDungeonProgressRules.RebaseClear(f.Account,f.Before,new(f.Clear.Guild,current with{Revision=10,LegacyGoldFund=2001}),next.Plan,next.Assets);
        Check.Equal(2001U,again.Plan.Progress.LegacyGoldFund);Check.Equal(11L,again.Plan.Progress.Revision);
        Check.Equal(next.Assets.Receipts[resultKey].Input,again.Assets.Receipts[resultKey].Input);
        Check.True(LocalItemRules.SameAssets(next.Assets,again.Assets with{Receipts=next.Assets.Receipts}));
        return Task.CompletedTask;
    }
    private static Task Reject()
    {
        var f=Fixture(changedTier:true);string original=JsonSerializer.Serialize(f.Planned);
        var current=new LocalGuildDungeonSnapshot(f.Clear.Guild,f.Clear.Before with{Revision=5,DungeonGauges=f.Clear.Before.DungeonGauges.SetItem(8500,10000)});
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.RebaseClear(f.Account,f.Before,current,f.Clear,f.Planned));
        Check.Equal(original,JsonSerializer.Serialize(f.Planned));
        f=Fixture();current=new(f.Clear.Guild,f.Clear.Before with{Revision=5});
        string resultKey=LocalDungeonSettlementRules.ResultKey(f.Clear.Run);
        var invalid=f.Planned with{Receipts=f.Planned.Receipts.SetItem(resultKey,f.Planned.Receipts[resultKey] with
            {Result=JsonSerializer.Serialize(f.Result with{RankPoint=6})})};
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.RebaseClear(f.Account,f.Before,current,f.Clear,invalid));
        string clearKey=LocalGuildDungeonProgressRules.ClearKey(f.Clear.Run.RunId);
        invalid=f.Planned with{Receipts=f.Planned.Receipts.SetItem(clearKey,f.Planned.Receipts[clearKey] with{Input="{}"})};
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.RebaseClear(f.Account,f.Before,current,f.Clear,invalid));
        Check.Throws<InvalidDataException>(()=>LocalGuildDungeonProgressRules.RebaseClear(f.Account,f.Before,current,
            f.Clear with{Progress=f.Clear.Progress with{GuildPoints=999}},f.Planned));
        return Task.CompletedTask;
    }
    private sealed record Data(LocalAccountSnapshot Account,LocalAssetsSnapshot Before,LocalGuildDungeonClearPlan Clear,
        LocalAssetsSnapshot Planned,LocalDungeonSettlementReceiptResult Result);
    private static Data Fixture(bool changedTier=false)
    {
        var rules=new LocalGuildDungeonResources(new('D',64),8500,[new(8500,10000,150,50,[],
            [new(99,500,1,20),new(100,500,changedTier?2U:1U,20)])],501,1,7,10,10,502,ImmutableDictionary<byte,ushort>.Empty);
        var character=new LocalCharacter(1,0,"Member",0,75,0,1,new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",100000)),
            8,2,1,1,0,0,new('A',64))
            {Gameplay=LocalGameplayProfile.Empty with{Initialized=true,Guild=new(7,"Guild",1,1),Progression=LocalProgressionState.Empty with{Hp=1}}};
        var owner=Guid.NewGuid();var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var guild=new LocalGuildSnapshot(7,"Guild",1,[new(1,"Member",0,0,75,1)]);
        var progress=LocalGuildProgressState.Empty(7) with{Revision=4,GuildPoints=100,PublicFunds=7,LegacyGoldFund=9,Experience=123,
            DungeonGauges=ImmutableDictionary<uint,uint>.Empty.Add(8500,9875)};
        var room=new LocalDungeonRoom(0,0,2,[]);var definition=new LocalDungeonDefinition(8500,50,0,0,0,room)
            {ResourceHash=new('A',64),Rooms=[room],Difficulty=2,EntryFatigueCost=0,RoomFatigueCost=0};
        var loading=new LocalDungeonState(owner,1,1,LocalDungeonPhase.Loading,37,[8500],definition,5){RunId=Guid.NewGuid()};
        var admission=LocalGuildDungeonProgressRules.CreateEntry(account,new(guild,progress),rules,loading,new(8500,true,0){Difficulty=2});
        var template=new LocalItemTemplate(500,LocalItemKind.Stackable,121,176,ushort.MaxValue,9999,0,1,ushort.MaxValue,new('C',64))
            {PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None};
        var item=new LocalItemAsset(Guid.NewGuid(),template,3,0,121,new(0,0),new byte[119].ToImmutableArray(),[]);
        var entry=LocalGuildDungeonProgressRules.EntryReceipt(admission) with{Revision=1};
        var before=new LocalAssetsSnapshot(owner,1,1,1,[]){Items=[item],Receipts=ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(entry.Key,entry)};
        var run=loading with{Phase=LocalDungeonPhase.Ready,Room=room,DungeonCleared=true,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var proof=LocalDungeonSettlementRules.Proof(account,before,run,0,[1]);
        var boss=new LocalRewardReceipt(LocalDungeonSettlementRules.EntryKey(run),JsonSerializer.Serialize(proof),
            JsonSerializer.Serialize(new LocalDungeonSettlementReceiptResult(0,0,[0,0,0,0]))){Revision=1};
        before=before with{Receipts=before.Receipts.Add(boss.Key,boss)};
        var clear=LocalGuildDungeonProgressRules.CreateClear(account,before,run,new(guild,progress),rules,202611,10);
        var result=new LocalDungeonSettlementReceiptResult(0,5,[0,0,0,0]){GuildReward=new(clear.Clear,template)};
        var body=new byte[42];body[10]=5;
        var receipt=new LocalRewardReceipt(LocalDungeonSettlementRules.ResultKey(run),JsonSerializer.Serialize(proof with{Body=Convert.ToBase64String(body)}),JsonSerializer.Serialize(result));
        var planned=LocalAssetMutations.PlanChange(account,before,[],LocalGuildDungeonProgressRules.Grants(result.GuildReward),new(),receipt);
        planned=LocalReceiptChanges.Add(planned,LocalGuildDungeonProgressRules.ClearReceipt(clear));
        return new(account,before,clear,planned,result);
    }
}
