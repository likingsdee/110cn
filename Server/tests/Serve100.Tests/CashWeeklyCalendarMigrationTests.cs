using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class CashWeeklyCalendarMigrationTests
{
    internal const uint Sku=700591,Restriction=940;
    internal static DateTimeOffset At(int day,int hour=6,int minute=0,int second=0)
        =>new(2026,10,day,hour,minute,second,TimeSpan.FromHours(8));
    internal sealed class Catalog:ILocalCommerceCatalog
    {
        public IReadOnlyDictionary<uint,uint> CashPurchaseLimits=>new Dictionary<uint,uint>{{Restriction,2}};
        public IReadOnlyDictionary<uint,LocalCashPurchasePolicy> CashPurchasePolicies=>new Dictionary<uint,LocalCashPurchasePolicy>
            {{Restriction,new(2,LocalCashPurchasePeriod.Weekly)}};
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>commodity==Sku
            ?new(commodity,10,1,5){AccountRestriction=Restriction,AccountLimit=2}
            :throw new InvalidDataException("Unknown synthetic weekly migration product");
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter character,uint npc)=>throw new InvalidDataException();
        public uint SalePrice(uint template)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw new InvalidDataException();
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Weekly imported MySQL counter retains count until old end then Monday buckets and cold history",CommerceIntegrationTests.WeeklyImportedCounterBridge);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weekly native Monday calendar finite Thursday bridge future month qualification and independent851",CalendarWindowAnd851);
    }
    internal static void Assert851(LocalAssetsSnapshot assets,DateTimeOffset now,long reset,uint remaining,
        LocalCashPurchasePeriod period=LocalCashPurchasePeriod.Weekly)
    {
        var limits=new Dictionary<uint,uint>{{Restriction,2}};
        var policies=new Dictionary<uint,LocalCashPurchasePolicy>{{Restriction,new(2,period)}};
        byte[] actual=LocalCommerceModule.CashLimitsPacket(assets,limits,now,policies:policies);
        // Independent native N851 layout: U32 count, then U32 restriction/reset/remaining.
        byte[] expected=new byte[16];BinaryPrimitives.WriteUInt32LittleEndian(expected,1);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(4),Restriction);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(8),checked((uint)reset));
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(12),remaining);Check.Bytes(expected,actual);
    }
    private static Task CalendarWindowAnd851()
    {
        long monday12=At(12).ToUnixTimeSeconds(),monday19=At(19).ToUnixTimeSeconds(),monday26=At(26).ToUnixTimeSeconds();
        long thursday15=At(15).ToUnixTimeSeconds(),thursday22=At(22).ToUnixTimeSeconds();
        var assets=new LocalAssetsSnapshot(Guid.Empty,0,1,0,[]);
        foreach(var row in new[]{(Now:At(19,5,59,59),Start:monday12,Reset:monday19),
            (Now:At(19),Start:monday19,Reset:monday26),(Now:At(22),Start:monday19,Reset:monday26)})
        {
            var window=LocalCashPurchaseLimits.Resolve(LocalCashPurchasePeriod.Weekly,row.Now,null);
            Check.Equal(row.Start,window.Start);Check.Equal(row.Reset,window.Reset);Check.Equal(0u,window.Used);Check.True(!window.Future);
            Assert851(assets,row.Now,row.Reset,2);
            Check.Equal(row.Start,LocalCashPurchaseLimits.WeekStart(row.Now.ToUniversalTime()));
        }
        var old=new LocalCashPurchaseCount(thursday15,1);
        var historical=assets with {CashPurchases=ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty.Add(Restriction,old)};
        foreach(var now in new[]{At(15),At(17),At(19),At(22,5,59,59)})
        {
            var window=LocalCashPurchaseLimits.Resolve(LocalCashPurchasePeriod.Weekly,now,old);
            Check.Equal(thursday15,window.Start);Check.Equal(thursday22,window.Reset);Check.Equal(1u,window.Used);Check.True(!window.Future);
            Assert851(historical,now,thursday22,1);
        }
        var ended=LocalCashPurchaseLimits.Resolve(LocalCashPurchasePeriod.Weekly,At(22),old);
        Check.Equal(monday19,ended.Start);Check.Equal(monday26,ended.Reset);Check.Equal(0u,ended.Used);Check.True(!ended.Future);
        Assert851(historical,At(22),monday26,2);
        foreach(long malformed in new[]{thursday15-1,thursday15+1,At(16).ToUnixTimeSeconds()})
        {
            var window=LocalCashPurchaseLimits.Resolve(LocalCashPurchasePeriod.Weekly,At(19),new(malformed,1));
            Check.Equal(monday19,window.Start);Check.Equal(monday26,window.Reset);Check.Equal(0u,window.Used);Check.True(!window.Future);
        }
        foreach(long future in new[]{thursday22,monday26})
        {
            var row=new LocalCashPurchaseCount(future,1);
            var window=LocalCashPurchaseLimits.Resolve(LocalCashPurchasePeriod.Weekly,At(19),row);Check.True(window.Future);
            Assert851(assets with {CashPurchases=historical.CashPurchases.SetItem(Restriction,row)},At(19),monday26,0);
        }
        var monday=LocalCashPurchaseLimits.Resolve(LocalCashPurchasePeriod.Weekly,At(22),new(monday19,1));
        Check.Equal(monday19,monday.Start);Check.Equal(monday26,monday.Reset);Check.Equal(1u,monday.Used);Check.True(!monday.Future);
        // October 1 itself is Thursday 06:00: a monthly counter must never take the weekly bridge.
        long month=At(1).ToUnixTimeSeconds(),nextMonth=new DateTimeOffset(2026,11,1,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        var monthly=LocalCashPurchaseLimits.Resolve(LocalCashPurchasePeriod.Monthly,At(19),new(month,1));
        Check.Equal(month,monthly.Start);Check.Equal(nextMonth,monthly.Reset);Check.Equal(1u,monthly.Used);Check.True(!monthly.Future);
        Assert851(assets with {CashPurchases=historical.CashPurchases.SetItem(Restriction,new(month,1))},At(19),nextMonth,1,LocalCashPurchasePeriod.Monthly);
        Check.Equal(At(19).ToUnixTimeSeconds(),LocalCashPurchaseLimits.DayStart(At(19)));
        Check.Throws<InvalidDataException>(()=>LocalCashPurchaseLimits.Resolve((LocalCashPurchasePeriod)99,At(19),old));
        return Task.CompletedTask;
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task WeeklyImportedCounterBridge()
    {
        const uint sku=CashWeeklyCalendarMigrationTests.Sku,restriction=CashWeeklyCalendarMigrationTests.Restriction;
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        long oldHistory=CashWeeklyCalendarMigrationTests.At(8).ToUnixTimeSeconds();
        long legacy=CashWeeklyCalendarMigrationTests.At(15).ToUnixTimeSeconds(),oldEnd=CashWeeklyCalendarMigrationTests.At(22).ToUnixTimeSeconds();
        long monday19=CashWeeklyCalendarMigrationTests.At(19).ToUnixTimeSeconds(),monday26=CashWeeklyCalendarMigrationTests.At(26).ToUnixTimeSeconds();
        // Only this test-owned, offline database receives a historical imported counter.
        using(var db=Open(path))using(var command=db.CreateCommand())
        {
            command.CommandText="INSERT INTO local_cash_purchases(account,restriction_id,period_start,count) VALUES('local',@id,@history,2),('local',@id,@legacy,1)";
            command.Parameters.AddWithValue("@id",(long)restriction);command.Parameters.AddWithValue("@history",oldHistory);
            command.Parameters.AddWithValue("@legacy",legacy);Check.Equal(2,command.ExecuteNonQuery());
        }
        var catalog=new CashWeeklyCalendarMigrationTests.Catalog();var now=CashWeeklyCalendarMigrationTests.At(19);
        var store=(await path.OpenStoreAsync());
        await using(var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalEntryExecutor(store,new Characters()),clock:()=>now)))
        {
            await Enter(owner);var original=await store.ReadAssetsAsync(Account(owner),default);
            Check.Equal(new LocalCashPurchaseCount(legacy,1),original.CashPurchases[restriction]);
            CashWeeklyCalendarMigrationTests.Assert851(original,now,oldEnd,1);
            var bought=await Run(owner,new LocalCashBuyCommand(2800,sku));Check.Equal(LocalCommerceStatus.CashBought,bought.Result);
            Check.Equal(45L,bought.Assets!.Cera);Check.Equal(1u,bought.Assets.Items.Single().Count);
            Check.Equal(new LocalCashPurchaseCount(legacy,2),bought.Assets.CashPurchases[restriction]);
            CashWeeklyCalendarMigrationTests.Assert851(bought.Assets,now,oldEnd,0);
            string facts=CashCartFacts(path);Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,new LocalCashBuyCommand(2800,sku))).Result);
            Check.Equal(facts,CashCartFacts(path));Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(2801,sku))).Result);
            Check.Equal(facts,CashCartFacts(path));await owner.SubmitAsync(new LocalExitCommand(0));
        }
        now=CashWeeklyCalendarMigrationTests.At(22,5,59,59);var coldStore=(await path.RestartStoreAsync());await coldStore.InitializeLocalEntryAsync(default);
        await using(var cold=new GameSession(8,new LocalCommerceExecutor(coldStore,catalog,new Items(),new LocalEntryExecutor(coldStore,new Characters()),clock:()=>now)))
        {
            await Enter(cold);var saved=await coldStore.ReadAssetsAsync(Account(cold),default);
            Check.Equal(new LocalCashPurchaseCount(legacy,2),saved.CashPurchases[restriction]);Check.Equal(45L,saved.Cera);
            CashWeeklyCalendarMigrationTests.Assert851(saved,now,oldEnd,0);
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(cold,new LocalCashBuyCommand(2802,sku))).Result);
            now=CashWeeklyCalendarMigrationTests.At(22);CashWeeklyCalendarMigrationTests.Assert851(saved,now,monday26,2);
            var monday=await Run(cold,new LocalCashBuyCommand(2803,sku));Check.Equal(LocalCommerceStatus.CashBought,monday.Result);
            Check.Equal(new LocalCashPurchaseCount(monday19,1),monday.Assets!.CashPurchases[restriction]);Check.Equal(40L,monday.Assets.Cera);
            Check.Equal(2u,monday.Assets.Items.Single().Count);CashWeeklyCalendarMigrationTests.Assert851(monday.Assets,now,monday26,1);
            now=CashWeeklyCalendarMigrationTests.At(26);var following=await Run(cold,new LocalCashBuyCommand(2804,sku));
            Check.Equal(LocalCommerceStatus.CashBought,following.Result);Check.Equal(35L,following.Assets!.Cera);Check.Equal(3u,following.Assets.Items.Single().Count);
            Check.Equal(new LocalCashPurchaseCount(monday26,1),following.Assets.CashPurchases[restriction]);await cold.SubmitAsync(new LocalExitCommand(0));
        }
        var finalStore=(await path.RestartStoreAsync());await finalStore.InitializeLocalEntryAsync(default);
        await using var final=new GameSession(8,new LocalCommerceExecutor(finalStore,catalog,new Items(),new LocalEntryExecutor(finalStore,new Characters()),clock:()=>now));
        await Enter(final);var restored=await finalStore.ReadAssetsAsync(Account(final),default);
        Check.Equal(35L,restored.Cera);Check.Equal(3u,restored.Items.Single().Count);Check.Equal(new LocalCashPurchaseCount(monday26,1),restored.CashPurchases[restriction]);
        using(var db=Open(path))using(var command=db.CreateCommand())
        {
            command.CommandText="SELECT period_start,count FROM local_cash_purchases WHERE restriction_id=@id ORDER BY period_start";
            command.Parameters.AddWithValue("@id",(long)restriction);using var reader=command.ExecuteReader();
            foreach(var row in new[]{(Start:oldHistory,Count:2L),(Start:legacy,Count:2L),(Start:monday19,Count:1L),(Start:monday26,Count:1L)})
            {Check.True(reader.Read());Check.Equal(row.Start,reader.GetInt64(0));Check.Equal(row.Count,reader.GetInt64(1));}
            Check.True(!reader.Read());
        }
    }
}
