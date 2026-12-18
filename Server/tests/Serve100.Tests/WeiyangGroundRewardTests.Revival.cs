using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class WeiyangGroundRewardTests
{
    private static async Task RevivalBudget(MySqlTestDatabase fixture,MySqlStateStore store,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        var wallet=LocalAssetMutations.PlanChange(account,assets,[],[],new(Coin:8-assets.Coin));
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,wallet,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        Check.Equal<int?>(100,LocalWeiyangRevivalRules.SharedLimit(run));Check.Equal<int?>(2,LocalWeiyangRevivalRules.PersonalLimit(run));
        var frozen=run.WeiyangEntry!.RunPlan;
        Check.Throws<InvalidDataException>(()=>LocalWeiyangRunPlanner.RequireFrozenSignature(frozen with {Resources=frozen.Resources with
            {Dungeon=frozen.Resources.Dungeon with {SourceCoinLimit=1}}}));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangRunPlanner.RequireFrozenSignature(frozen with {Resources=frozen.Resources with {RevivalBuffs=default}}));
        var executor=new LocalRevivalExecutor(store,new FoundationExecutor());
        CommandContext Context()=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)));
        async Task<LocalRevivalOutcome> Send(SessionCommand command)
        {
            var effect=await executor.ExecuteAsync(command,Context(),default);using var prepared=effect.Prepared;
            var actual=prepared is null?effect:prepared.Commit()??prepared.Success;
            var result=(LocalRevivalOutcome)actual.Outcome!;
            if(result.Apply){account=result.Account;assets=result.Assets!;run=result.Run;}
            return result;
        }
        var revive=new LocalCoinRevivalCommand(account.Selected!.Id);var death=new LocalPlayerDeathCommand(100,200,0);
        Check.Equal(LocalRevivalStatus.Dead,(await Send(death)).Result);
        var empty=LocalAssetMutations.PlanChange(account,assets,[],[],new(Coin:-assets.Coin));
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,empty,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        Check.Equal(LocalRevivalStatus.Rejected,(await Send(revive)).Result);Check.Equal(0L,assets.Coin);
        var refill=LocalAssetMutations.PlanChange(account,assets,[],[],new(Coin:8));
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,refill,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        Check.Equal(LocalRevivalStatus.Rejected,(await Send(new LocalCoinRevivalCommand(checked((ushort)(revive.Target+1))))).Result);
        await using(var db=await fixture.Factory.OpenAsync(default,dedicated:true))
        {using var sql=db.CreateCommand();sql.CommandText="CREATE TRIGGER reject_revive BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='revive rollback'";await sql.ExecuteNonQueryAsync();}
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>await Send(revive));
        Check.Equal(8L,assets.Coin);Check.Equal(0,LocalWeiyangRevivalRules.Used(account,assets,run));
        await using(var db=await fixture.Factory.OpenAsync(default,dedicated:true))
        {using var sql=db.CreateCommand();sql.CommandText="DROP TRIGGER reject_revive";await sql.ExecuteNonQueryAsync();}
        Check.Equal(LocalRevivalStatus.Revived,(await Send(revive)).Result);Check.Equal(7L,assets.Coin);
        Check.Equal(LocalRevivalStatus.Replay,(await Send(revive)).Result);Check.Equal(7L,assets.Coin);
        Check.Equal(LocalRevivalStatus.Dead,(await Send(death)).Result);
        Check.Equal(LocalRevivalStatus.Revived,(await Send(revive)).Result);Check.Equal(6L,assets.Coin);
        Check.Equal(2,LocalWeiyangRevivalRules.Used(account,assets,run));
        var blessed=account.Selected! with {Gameplay=account.Selected.Gameplay with {AlchemistBlessing=new(account.OwnerGuid,account.Epoch,run.RunId,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+120000)}};
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,blessed,assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        Check.True((await Send(death)).BlessedRevival);Check.Equal(6L,assets.Coin);Check.Equal(2,LocalWeiyangRevivalRules.Used(account,assets,run));
        Check.Equal(LocalRevivalStatus.Dead,(await Send(death)).Result);
        Check.Equal(LocalRevivalStatus.Rejected,(await Send(revive)).Result);Check.Equal(6L,assets.Coin);
        var cold=await store.ReadAssetsAsync(account,default);Check.Equal(2,LocalWeiyangRevivalRules.Used(account,cold,run));
    }
}
