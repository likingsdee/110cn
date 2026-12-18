using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static Task StormCardGoldRules()
    {
        var room=new LocalDungeonRoom(0,0,1,[]);
        var free=new LocalDungeonCardRewardPlan("SyntheticFreeGold/v1",new('C',64),37,[PaidItem()]);
        var paid=PaidPlan();
        LocalDungeonState Run(uint dungeon)=>new(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,182,[dungeon],
            new(dungeon,96,0,0,0,room){Difficulty=4});
        foreach(uint dungeon in LocalStormLaneRules.AllIds)
        {
            var run=Run(dungeon);var scaledFree=LocalStormLaneCardRewards.Apply(run,free)!;
            var scaledPaid=LocalStormLaneCardRewards.Apply(run,paid)!;
            Check.Equal(1850U,scaledFree.Gold);Check.Equal(350U,scaledPaid.Gold);Check.Equal(20U,scaledPaid.Cost);
            Check.Equal(JsonSerializer.Serialize(free),JsonSerializer.Serialize(scaledFree with {Gold=free.Gold,ResourceHash=free.ResourceHash}));
            Check.Equal(JsonSerializer.Serialize(paid),JsonSerializer.Serialize(scaledPaid with {Gold=paid.Gold,ResourceHash=paid.ResourceHash}));
            Check.True(scaledFree.ResourceHash.Length==64&&scaledFree.ResourceHash.All(Uri.IsHexDigit)&&scaledFree.ResourceHash!=free.ResourceHash);
            Check.True(scaledPaid.ResourceHash.Length==64&&scaledPaid.ResourceHash.All(Uri.IsHexDigit)&&scaledPaid.ResourceHash!=paid.ResourceHash);
            Check.Equal(scaledFree.ResourceHash,LocalStormLaneCardRewards.Apply(run,free)!.ResourceHash);
        }
        foreach(uint outside in new uint[]{0,3,100000004,100000007,100000151,100000196,100000002})
        {
            var run=Run(outside);
            Check.True(ReferenceEquals(free,LocalStormLaneCardRewards.Apply(run,free)));
            Check.True(ReferenceEquals(paid,LocalStormLaneCardRewards.Apply(run,paid)));
        }
        var storm=Run(100000003);var zero=new LocalDungeonCardRewardPlan(LocalDungeonSettlementRules.ZeroGoldFreePolicy,new('C',64),0);
        var noGold=PaidPlan(gold:0);
        Check.True(ReferenceEquals(zero,LocalStormLaneCardRewards.Apply(storm,zero)));
        Check.True(ReferenceEquals(noGold,LocalStormLaneCardRewards.Apply(storm,noGold)));
        Check.True(LocalStormLaneCardRewards.Apply(storm,(LocalDungeonCardRewardPlan?)null) is null);
        Check.True(LocalStormLaneCardRewards.Apply(storm,(LocalDungeonPaidCardRewardPlan?)null) is null);
        uint maximum=uint.MaxValue/50;
        Check.Equal(maximum*50,LocalStormLaneCardRewards.Apply(storm,free with {Gold=maximum})!.Gold);
        Check.Equal(maximum*50,LocalStormLaneCardRewards.Apply(storm,paid with {Gold=maximum})!.Gold);
        Check.Throws<InvalidDataException>(()=>LocalStormLaneCardRewards.Apply(storm,free with {Gold=maximum+1}));
        Check.Throws<InvalidDataException>(()=>LocalStormLaneCardRewards.Apply(storm,paid with {Gold=maximum+1}));
        Check.Throws<InvalidDataException>(()=>LocalStormLaneCardRewards.Apply(storm,free with {ResourceHash="invalid"}));
        Check.Throws<InvalidDataException>(()=>LocalStormLaneCardRewards.Apply(storm,paid with {ResourceHash="invalid"}));
        return Task.CompletedTask;
    }
    private static async Task<Fixture> StormCardFixture(string name,uint dungeon=100000003)
    {
        var f=await Seed(name,dungeonId:dungeon);
        try
        {
            f.Run=f.Run with {Gate=182,RequestedDungeon=dungeon,
                Definition=f.Run.Definition! with {Difficulty=4}};
            var admission=new LocalStormLaneEntryInput(LocalStormLaneRules.Policy,f.Run.CharacterId,f.Run.RunId,
                dungeon,dungeon,f.Run.Seed,f.Run.Definition.ResourceHash);
            await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:100),
                new(LocalStormLaneRules.EntryKey(f.Run.RunId),JsonSerializer.Serialize(admission),"admitted")));
            await Kill(f,402);await Kill(f,403);
            Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss())).Result);
            return f;
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static async Task StormCardGoldTransactions()
    {
        await using var f=await StormCardFixture("storm-card-gold");
        var free=new CardRewards();var paid=new PaidRewards();
        var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor(),free,paid);
        async Task<LocalDungeonSettlementOutcome> Run(SessionCommand command)
            =>(LocalDungeonSettlementOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
        long revision=f.Assets.Revision;
        await Sql(f,"CREATE TRIGGER abort_storm_cards BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='storm card result rollback'");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Run(Play())).Result);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(100L,f.Assets.Gold);
        Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(f.Run)));
        await Sql(f,"DROP TRIGGER abort_storm_cards");
        paid.Reward=PaidPlan(999,999);
        var completed=await Run(Play());Check.Equal(LocalDungeonSettlementStatus.Completed,completed.Result);
        var frozen=completed.Receipt!;
        Check.Equal(1850U,frozen.FreeCardReward!.Gold);Check.Equal(350U,frozen.PaidCardReward!.Gold);
        Check.Equal(20U,frozen.PaidCardReward.Cost);Check.Equal("SyntheticFreeGold/v1",frozen.FreeCardReward.Policy);
        Check.Equal("SyntheticPaidCard/v1",frozen.PaidCardReward.Policy);
        Check.Equal(1,free.Calls.Count);Check.Equal(1,paid.Calls.Count);
        Check.Equal(1,frozen.PaidCardReward.Items.Length);Check.Equal(811U,frozen.PaidCardReward.Items[0].Template.TemplateId);
        string resultJson=f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result;
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Run(Play())).Result);
        Check.Equal(resultJson,f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result);
        await Run(new LocalDungeonCardLayoutCommand());
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Run(Free())).Result);Check.Equal(1950L,f.Assets.Gold);
        long beforeClaim=f.Assets.Revision;
        await Sql(f,"CREATE TRIGGER abort_storm_paid BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='storm paid card rollback'");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Run(Paid())).Result);
        Check.Equal(beforeClaim,f.Assets.Revision);Check.Equal(1950L,f.Assets.Gold);
        await Sql(f,"DROP TRIGGER abort_storm_paid");
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Run(Paid())).Result);Check.Equal(2280L,f.Assets.Gold);
        Check.Equal(1,LocalItemRules.All(f.Assets).Count());
        string freeReceipt=JsonSerializer.Serialize(f.Assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)]);
        string paidReceipt=JsonSerializer.Serialize(f.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(f.Run)]);
        revision=f.Assets.Revision;
        await Run(Free());await Run(Paid());Check.Equal(revision,f.Assets.Revision);Check.Equal(2280L,f.Assets.Gold);
        var cold=await f.ColdStoreAsync();f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);f.Settlement=null;
        var replacementFree=new CardRewards(999);var replacementPaid=new PaidRewards(PaidPlan(999,999));
        executor=new(cold,cold,new FoundationExecutor(),replacementFree,replacementPaid);
        await Run(Play());await Run(Free());await Run(Paid());
        Check.Equal(revision,f.Assets.Revision);Check.Equal(2280L,f.Assets.Gold);
        Check.Equal(0,replacementFree.Calls.Count);Check.Equal(0,replacementPaid.Calls.Count);
        Check.Equal(resultJson,f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result);
        Check.Equal(freeReceipt,JsonSerializer.Serialize(f.Assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)]));
        Check.Equal(paidReceipt,JsonSerializer.Serialize(f.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(f.Run)]));
    }
    private static async Task StormCardGoldLegacy()
    {
        await using var f=await StormCardFixture("storm-card-legacy",100000139);
        var entry=LocalDungeonSettlementRules.ReadEntry(f.Account,f.Assets,f.Run);
        var original=new LocalDungeonSettlementReceiptResult(entry.ElapsedMilliseconds,23,entry.MonsterExperienceTotals,
            FreeCardReward:new("SyntheticFreeGold/v1",new('C',64),37),PaidCardReward:PaidPlan());
        string saved=JsonSerializer.Serialize(original);
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(),
            new(LocalDungeonSettlementRules.ResultKey(f.Run),
                JsonSerializer.Serialize(entry with {Body=Convert.ToBase64String(Play().CompleteBody.AsSpan())}),saved)));
        var free=new CardRewards(999);var paid=new PaidRewards(PaidPlan(999,999));
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play(),rewards:free,paidRewards:paid)).Result);
        await Execute(f,new LocalDungeonCardLayoutCommand());await Execute(f,Free());await Execute(f,Paid());
        Check.Equal(124L,f.Assets.Gold);Check.Equal(0,free.Calls.Count);Check.Equal(0,paid.Calls.Count);
        Check.Equal(saved,f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result);
        Check.Equal(37U,JsonSerializer.Deserialize<LocalDungeonFreeCardReceiptResult>(f.Assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)].Result)!.Gold);
        Check.Equal(7U,JsonSerializer.Deserialize<LocalDungeonPaidCardReceiptResult>(f.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(f.Run)].Result)!.Gold);
    }
}
