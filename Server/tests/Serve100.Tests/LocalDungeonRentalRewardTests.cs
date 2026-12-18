using MySqlConnector;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private sealed class RentalClearCatalog:ILocalWeaponRentalCatalog
    {
        public uint MaximumPoints=>400;
        public uint GoldPerPoint=>100000;
        public uint DungeonClearPoints=>1;
        public IReadOnlySet<uint> ExcludedDungeons=>new HashSet<uint>{18};
        public LocalWeaponRentalOffer Resolve(byte job,byte level,uint template)=>throw new NotSupportedException();
        public LocalItemTemplate? Template(uint id)=>null;
    }
    private static async Task RentalClearRewards()
    {
        foreach(uint balance in new uint[]{0,399,400})
        {
            await using var f=await Seed("rental-clear-"+balance);
            await Sql(f,$"INSERT INTO local_rental_balance(account,points) VALUES('local',{balance})");
            f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
            var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor(),rental:new RentalClearCatalog());
            var early=(LocalDungeonSettlementOutcome)f.Apply(await executor.ExecuteAsync(Play(),f.Context,default)).Outcome!;
            Check.Equal(LocalDungeonSettlementStatus.Rejected,early.Result);Check.Equal(balance,f.Assets.RentalPoints);
            await Kill(f,402);await Kill(f,403);await Execute(f,Boss());
            var result=(LocalDungeonSettlementOutcome)f.Apply(await executor.ExecuteAsync(Play(),f.Context,default)).Outcome!;
            Check.Equal(LocalDungeonSettlementStatus.Completed,result.Result);
            Check.Equal(Math.Min(400u,balance+1),f.Assets.RentalPoints);
            Check.Equal(balance==400?0u:1u,result.Receipt!.RentalPointsAward);
            var revision=f.Assets.Revision;
            var replay=(LocalDungeonSettlementOutcome)f.Apply(await executor.ExecuteAsync(Play(),f.Context,default)).Outcome!;
            Check.Equal(LocalDungeonSettlementStatus.ResultReplay,replay.Result);Check.Equal(revision,f.Assets.Revision);
            Check.Equal(f.Assets.RentalPoints,(await f.Store.ReadAssetsAsync(f.Account,default)).RentalPoints);
        }
        foreach(bool restricted in new[]{false,true})
        {
            await using var f=await Seed("rental-clear-exclusion");
            f.Run=f.Run with {Definition=f.Run.Definition! with {Id=restricted?3u:18u,DisableClearReward=restricted}};
            await Kill(f,402);await Kill(f,403);await Execute(f,Boss());
            var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor(),rental:new RentalClearCatalog());
            var result=(LocalDungeonSettlementOutcome)f.Apply(await executor.ExecuteAsync(Play(),f.Context,default)).Outcome!;
            Check.Equal(LocalDungeonSettlementStatus.Completed,result.Result);Check.Equal(0u,f.Assets.RentalPoints);
        }
        await using var failure=await Seed("rental-clear-rollback");await Kill(failure,402);await Kill(failure,403);await Execute(failure,Boss());
        {
            await Sql(failure,"CREATE TRIGGER fail_rental_clear BEFORE INSERT ON local_rental_balance FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rental clear rollback'");
            var executor=new LocalDungeonSettlementExecutor(failure.Store,failure.Store,new FoundationExecutor(),rental:new RentalClearCatalog());
            var before=failure.Assets;
            try
            {
                var effect=await executor.ExecuteAsync(Play(),failure.Context,default);
                var result=(LocalDungeonSettlementOutcome)failure.Apply(effect).Outcome!;
                Check.True(result.Result!=LocalDungeonSettlementStatus.Completed);
            }
            catch(MySqlException){}
            var cold=await failure.Store.ReadAssetsAsync(failure.Account,default);
            Check.Equal(before.Revision,cold.Revision);Check.Equal(0u,cold.RentalPoints);
            Check.True(!cold.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(failure.Run)));
            await Sql(failure,"DROP TRIGGER fail_rental_clear");
            var retry=(LocalDungeonSettlementOutcome)failure.Apply(await executor.ExecuteAsync(Play(),failure.Context,default)).Outcome!;
            Check.Equal(LocalDungeonSettlementStatus.Completed,retry.Result);Check.Equal(1u,failure.Assets.RentalPoints);
        }
        await using var unknown=await Seed("rental-clear-unknown");await Kill(unknown,402);await Kill(unknown,403);await Execute(unknown,Boss());
        var cause=new IOException("Synthetic clear result lost after COMMIT");
        var uncertain=new LocalDungeonSettlementExecutor(unknown.Store,new UnknownStore(unknown.Store,cause),new FoundationExecutor(),rental:new RentalClearCatalog());
        var prepared=await uncertain.ExecuteAsync(Play(),unknown.Context,default);
        using(var write=prepared.Prepared!)
        {try{write.Commit();throw new InvalidDataException("Unknown COMMIT was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
        unknown.Account=await unknown.Store.ReadLocalEntryAsync(unknown.Account.OwnerGuid,unknown.Account.Epoch,default);
        unknown.Assets=await unknown.Store.ReadAssetsAsync(unknown.Account,default);Check.Equal(1u,unknown.Assets.RentalPoints);
        var recovered=new LocalDungeonSettlementExecutor(unknown.Store,unknown.Store,new FoundationExecutor(),rental:new RentalClearCatalog());
        var repeated=(LocalDungeonSettlementOutcome)unknown.Apply(await recovered.ExecuteAsync(Play(),unknown.Context,default)).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,repeated.Result);Check.Equal(1u,unknown.Assets.RentalPoints);
    }
}
