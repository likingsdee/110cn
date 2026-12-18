using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task GhentSpecialCredits()
    {
        await using var f=await Seed("ghent-credits");var clock=new SpecialClock();var special=new SpecialCards();var gold=new CardRewards(37);
        long day=LocalProgressionRules.DayKey(clock.Now);
        for(int round=0;round<6;round++)
        {await StartSpecialRound(f,round,gold,special,clock);await Execute(f,Free(),rewards:gold,specialRewards:special,timeProvider:clock);}
        await StartSpecialRound(f,6,gold,special,clock); // Frozen empty card must remain empty after the allowance.
        Check.Equal((byte)0,(await SpecialCount(f,special,clock)).Remaining);
        var before=f.Assets;var operation=Guid.NewGuid();
        var credit=LocalDungeonSpecialRewardCredits.Prepare(before,day,6,6,operation,"Explicit independent testing allowance");
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,before,[],[],new(),credit));
        credit=credit with {Revision=f.Assets.Revision};
        Check.Equal(before.Revision+1,f.Assets.Revision);Check.Equal(before.Gold,f.Assets.Gold);
        Check.Equal(JsonSerializer.Serialize(before.Items),JsonSerializer.Serialize(f.Assets.Items));
        foreach(var (key,receipt) in before.Receipts)Check.True(LocalItemRules.SameReceipt(receipt,f.Assets.Receipts[key]));
        Check.Equal((byte)6,(await SpecialCount(f,special,clock)).Remaining);
        await Execute(f,Free(),rewards:gold,specialRewards:special,timeProvider:clock);
        Check.Equal((byte)6,LocalDungeonSpecialRewardRules.Used(f.Assets,day));
        Check.Equal(132U,LocalItemRules.All(f.Assets).Single(item=>item.Template.TemplateId==10313056).Count);
        await StartSpecialRound(f,7,gold,special,clock);
        var result=LocalDungeonSettlementRules.ReadResult(f.Assets,f.Run,LocalDungeonSettlementRules.ReadEntry(f.Account,f.Assets,f.Run));
        Check.Equal((byte)12,result.SpecialReward!.Limit);Check.Equal((byte)7,result.SpecialReward.Ordinal);
        await Execute(f,Free(),rewards:gold,specialRewards:special,timeProvider:clock);
        long revision=f.Assets.Revision;
        await Execute(f,Free(true),rewards:gold,specialRewards:special,timeProvider:clock);
        Check.Equal(revision,f.Assets.Revision);Check.Equal((byte)5,(await SpecialCount(f,special,clock)).Remaining);
        var cold=await f.ColdStoreAsync();f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        Check.True(LocalItemRules.SameReceipt(credit,f.Assets.Receipts[credit.Key]));
        Check.Equal((byte)5,(await SpecialCount(f,special,clock)).Remaining);
        credit=LocalDungeonSpecialRewardCredits.Prepare(f.Assets,day,6,1,Guid.NewGuid(),"Second explicit allowance");
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(),credit));
        Check.Equal((byte)6,(await SpecialCount(f,special,clock)).Remaining);
        clock.Now=clock.Now.AddDays(1);Check.Equal((byte)6,(await SpecialCount(f,special,clock)).Remaining);
        Check.Equal((byte)0,LocalDungeonSpecialRewardRules.Used(f.Assets,LocalProgressionRules.DayKey(clock.Now)));
        Check.Equal((byte)13,LocalDungeonSpecialRewardCredits.Limit(f.Assets,day,6));
    }

    private static async Task GhentSpecialCreditFailures()
    {
        await using var f=await Seed("ghent-credit-failures");var clock=new SpecialClock();long day=LocalProgressionRules.DayKey(clock.Now);
        var before=f.Assets;var operation=Guid.NewGuid();
        var credit=LocalDungeonSpecialRewardCredits.Prepare(before,day,6,6,operation,"Explicit failure verification");
        var planned=LocalAssetMutations.PlanChange(f.Account,before,[],[],new(),credit);
        await Sql(f,"CREATE TRIGGER credit_rollback BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='credit rollback'");
        bool failed=false;
        try{await SaveAssets(f,planned);}catch(LocalEntryPersistenceException){failed=true;}
        Check.True(failed);Check.Equal(before.Revision,f.Assets.Revision);
        var actual=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
        Check.Equal((byte)6,LocalDungeonSpecialRewardCredits.Limit(actual,day,6));Check.True(!actual.Receipts.ContainsKey(credit.Key));
        await Sql(f,"DROP TRIGGER credit_rollback");
        var cause=new IOException("Synthetic credit COMMIT result lost");
        using(var write=await new UnknownStore(f.Store,cause).PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,planned,default))
        {try{write.Commit();throw new InvalidDataException("Unknown credit COMMIT swallowed");}catch(IOException error){Check.True(ReferenceEquals(cause,error));}}
        var cold=await f.ColdStoreAsync();f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        credit=credit with {Revision=f.Assets.Revision};
        Check.Equal(before.Revision+1,f.Assets.Revision);Check.Equal((byte)12,LocalDungeonSpecialRewardCredits.Limit(f.Assets,day,6));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardCredits.Prepare(f.Assets,day,6,6,operation,"Explicit failure verification"));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardCredits.Prepare(f.Assets,day,6,21,Guid.NewGuid(),"Over cap"));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardCredits.Prepare(f.Assets,day,6,0,Guid.NewGuid(),"No change"));
        var input=JsonSerializer.Deserialize<LocalDungeonSpecialCreditInput>(credit.Input)!;
        var result=JsonSerializer.Deserialize<LocalDungeonSpecialCreditResult>(credit.Result)!;
        foreach(var bad in new[]{credit with {Input="{}"},credit with {Revision=credit.Revision+1},
            credit with {Input=JsonSerializer.Serialize(input with {CharacterId=(ushort)(input.CharacterId+1)})},
            credit with {Input=JsonSerializer.Serialize(input with {UsedBefore=1})},
            credit with {Result=JsonSerializer.Serialize(result with {RemainingAfter=13})},
            credit with {Input=credit.Input+" "}})
            Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardCredits.Limit(f.Assets with {Receipts=f.Assets.Receipts.SetItem(credit.Key,bad)},day,6));
        var second=LocalDungeonSpecialRewardCredits.Prepare(f.Assets,day,6,1,Guid.NewGuid(),"Second receipt");
        second=second with {Revision=f.Assets.Revision+1};
        var gap=f.Assets with {Revision=second.Revision,Receipts=f.Assets.Receipts.Remove(credit.Key).Add(second.Key,second)};
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardCredits.Limit(gap,day,6));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardCredits.Limit(f.Assets,day,5));
    }
}
