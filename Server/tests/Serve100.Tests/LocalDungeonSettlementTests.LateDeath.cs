using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task LateSettlementDeath()
    {
        var paid=new PaidRewards();var free=new CardRewards();
        await using var f=await PaidRewardFixture("late-death",paid,free,100000);
        var account=f.Account;var assets=f.Assets;var run=f.Run;var settlement=f.Settlement;
        string frozen=assets.Receipts[LocalDungeonSettlementRules.ResultKey(run)].Result;
        var executor=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
        foreach(ushort related in new ushort[]{0,account.Selected!.Id,0})
        {
            var effect=await executor.ExecuteAsync(new LocalPlayerDeathCommand(291,1110,related),f.Context,default);
            Check.True(effect.Prepared is null);
            Check.Equal(LocalRevivalStatus.Ignored,((LocalRevivalOutcome)effect.Outcome!).Result);
            f.Apply(effect);Check.True(ReferenceEquals(run,f.Run));
            await PaidUnchanged(f,account,assets,settlement);
        }
        Check.Equal(LocalRevivalStatus.Rejected,((LocalRevivalOutcome)(await executor.ExecuteAsync(
            new LocalPlayerDeathCommand(291,1110,ushort.MaxValue),f.Context,default)).Outcome!).Result);
        Check.Equal(LocalRevivalStatus.Rejected,((LocalRevivalOutcome)(await executor.ExecuteAsync(
            new LocalCoinRevivalCommand(account.Selected!.Id),f.Context,default)).Outcome!).Result);
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),rewards:free,paidRewards:paid)).Result);
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),rewards:free,paidRewards:paid)).Result);
        Check.Equal(frozen,f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(run)].Result);
        Check.Equal(1,paid.Calls.Count);Check.Equal(1,free.Calls.Count);
        Check.True(f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(run)));
        Check.True(f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.PaidCardKey(run)));

        await using var forged=await Seed("late-death-forged-settlement");
        forged.Run=forged.Run with {DungeonCleared=true};
        forged.Settlement=new(forged.Account.OwnerGuid,forged.Account.Epoch,forged.Account.Selected!.Id,forged.Run.RunId,403,true);
        var forgedAssets=forged.Assets;
        var refused=await new LocalRevivalExecutor(forged.Store,new FoundationExecutor()).ExecuteAsync(
            new LocalPlayerDeathCommand(291,1110,0),forged.Context,default);
        Check.True(refused.Prepared is null);
        Check.Equal(LocalRevivalStatus.Rejected,((LocalRevivalOutcome)refused.Outcome!).Result);
        Check.True(LocalItemRules.SameAssets(forgedAssets,await forged.Store.ReadAssetsAsync(forged.Account,default)));
        using(var replacement=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default))replacement.Commit();
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await executor.ExecuteAsync(
            new LocalPlayerDeathCommand(291,1110,0),f.Context,default));
    }
}
