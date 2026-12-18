using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private const uint MemoryDaily=LocalDungeonSpecialRewardRules.MemoryLand;
    private static async Task MemorySpecialDaily()
    {
        await using var f=await Seed("memory-special-daily");var clock=new SpecialClock();
        var special=new SpecialCards {Dungeon=MemoryDaily};var gold=new CardRewards(37);
        long day=LocalProgressionRules.DayKey(clock.Now);
        for(int round=0;round<4;round++)
        {
            await StartSpecialRound(f,round,gold,special,clock);
            var result=LocalDungeonSettlementRules.ReadResult(f.Assets,f.Run,LocalDungeonSettlementRules.ReadEntry(f.Account,f.Assets,f.Run));
            Check.Equal(round<3?(byte)(round+1):(byte)0,result.SpecialReward!.Ordinal);
            Check.Equal(MemoryDaily,LocalDungeonSpecialRewardRules.Dungeon(result.SpecialReward));
            Check.Equal((byte)3,result.SpecialReward.Limit);
            Check.Equal((byte)Math.Max(0,3-round),(await SpecialCount(f,special,clock)).Rows.Single(r=>r.Dungeon==MemoryDaily).Remaining);
            Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),rewards:gold,specialRewards:special,timeProvider:clock)).Result);
            Check.Equal((byte)Math.Min(round+1,3),LocalDungeonSpecialRewardRules.Used(f.Assets,day,MemoryDaily));
            Check.Equal((byte)0,LocalDungeonSpecialRewardRules.Used(f.Assets,day));
            long revision=f.Assets.Revision;string receipts=JsonSerializer.Serialize(f.Assets.Receipts);
            await Execute(f,Free(true),rewards:gold,specialRewards:special,timeProvider:clock);
            Check.Equal(revision,f.Assets.Revision);Check.Equal(receipts,JsonSerializer.Serialize(f.Assets.Receipts));
        }
        Check.Equal(148L,f.Assets.Gold);
        Check.Equal(30U,LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==10313057).Count);
        Check.Equal(33U,LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==490023244).Count);
        var cold=await f.ColdStoreAsync();f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal((byte)0,(await SpecialCount(f,special,clock)).Rows.Single(r=>r.Dungeon==MemoryDaily).Remaining);
        // Ghent entitlement and receipts remain independent even on this same character/day.
        await StartSpecialRound(f,4,gold,new SpecialCards(),clock);
        await Execute(f,Free(),rewards:gold,specialRewards:special,timeProvider:clock);
        Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(f.Assets,day));
        Check.Equal((byte)3,LocalDungeonSpecialRewardRules.Used(f.Assets,day,MemoryDaily));
        var counts=await SpecialCount(f,special,clock);
        Check.Equal((byte)5,counts.Rows.Single(r=>r.Dungeon==LocalDungeonSpecialRewardRules.Ghent).Remaining);
        Check.Equal((byte)0,counts.Rows.Single(r=>r.Dungeon==MemoryDaily).Remaining);
        var memoryKey=LocalDungeonSpecialRewardRules.Key(day,1,MemoryDaily);
        var ghentKey=LocalDungeonSpecialRewardRules.Key(day,1);
        var bad=f.Assets with {Receipts=f.Assets.Receipts.SetItem(memoryKey,f.Assets.Receipts[ghentKey] with {Key=memoryKey})};
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(bad,day,MemoryDaily));
        clock.Now=DateTimeOffset.Parse("2026-10-16T21:59:59Z");
        Check.Equal((byte)0,(await SpecialCount(f,special,clock)).Rows.Single(r=>r.Dungeon==MemoryDaily).Remaining);
        clock.Now=clock.Now.AddSeconds(1);
        Check.Equal(day+1,LocalProgressionRules.DayKey(clock.Now));
        Check.Equal((byte)3,(await SpecialCount(f,special,clock)).Rows.Single(r=>r.Dungeon==MemoryDaily).Remaining);
        await StartSpecialRound(f,5,gold,special,clock);
        await Execute(f,Free(),rewards:gold,specialRewards:special,timeProvider:clock);
        Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(f.Assets,day+1,MemoryDaily));
        Check.Equal((byte)3,LocalDungeonSpecialRewardRules.Used(f.Assets,day,MemoryDaily));
        Check.Equal(40U,LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==10313057).Count);
    }
    private static async Task MemorySpecialFailures()
    {
        var clock=new SpecialClock();long day=LocalProgressionRules.DayKey(clock.Now);
        var special=new SpecialCards {Dungeon=MemoryDaily};var gold=new CardRewards(37);
        foreach(bool full in new[]{false,true})
        {
            await using var f=await Seed("memory-special-failure-"+full);await StartSpecialRound(f,0,gold,special,clock);
            if(full)
            {
                int capacity=LocalItemRules.BagLastSlot(SpecialMaterial(70000),f.Assets)-121+1;
                await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],Enumerable.Range(0,capacity)
                    .Select(i=>LocalGiftBoxRules.Grant(SpecialMaterial((uint)(70000+i)),1,clock.Now)).ToImmutableArray(),new()));
            }
            else await Sql(f,"CREATE TRIGGER memory_claim_rollback BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='memory rollback'");
            var before=f.Assets;
            Check.Equal(full?LocalDungeonSettlementStatus.Rejected:LocalDungeonSettlementStatus.PersistenceFailure,
                (await Execute(f,Free(),rewards:gold,specialRewards:special,timeProvider:clock)).Result);
            Check.Equal(before.Revision,f.Assets.Revision);Check.Equal(before.Gold,f.Assets.Gold);
            var cold=await f.ColdStoreAsync();var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            var saved=await cold.ReadAssetsAsync(account,default);
            Check.Equal((byte)0,LocalDungeonSpecialRewardRules.Used(saved,day,MemoryDaily));
            Check.True(!saved.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(f.Run)));
            if(!full)
            {
                await Sql(f,"DROP TRIGGER memory_claim_rollback");
                await Execute(f,Free(),rewards:gold,specialRewards:special,timeProvider:clock);
                Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(f.Assets,day,MemoryDaily));
            }
        }
        await using var unknown=await Seed("memory-special-unknown");await StartSpecialRound(unknown,0,gold,special,clock);
        var cause=new IOException("Synthetic Memory Land claim lost after actual COMMIT");
        var executor=new LocalDungeonSettlementExecutor(unknown.Store,new UnknownStore(unknown.Store,cause),new FoundationExecutor(),gold,null,special,clock);
        var effect=await executor.ExecuteAsync(Free(),unknown.Context,default);
        using(var prepared=effect.Prepared!)
        {try{prepared.Commit();throw new InvalidDataException("Unknown Memory Land COMMIT was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
        var restored=await unknown.ColdStoreAsync();
        unknown.Account=await restored.ReadLocalEntryAsync(unknown.Account.OwnerGuid,unknown.Account.Epoch,default);
        unknown.Assets=await restored.ReadAssetsAsync(unknown.Account,default);
        long revision=unknown.Assets.Revision;
        Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(unknown.Assets,day,MemoryDaily));
        await Execute(unknown,Free(),rewards:gold,specialRewards:special,timeProvider:clock);
        Check.Equal(revision,unknown.Assets.Revision);Check.Equal(37L,unknown.Assets.Gold);
        Check.True(unknown.Assets.Receipts[LocalDungeonSpecialRewardRules.Key(day,1,MemoryDaily)].Grants.All(g=>g.InstanceId!=Guid.Empty));
    }
    private static Task MemorySpecialWire()
    {
        Check.Bytes(Convert.FromHexString("000000001B000000BCC7D2E4D6AEB5D8B5D8CFC2B3C7BDB1C0F8BBB9CAA332B4CEA1A300000000"),
            LocalDungeonSpecialRewardPackets.RemainingMessage(MemoryDaily,2));
        Check.Bytes(Convert.FromHexString("000000001B000000BCC7D2E4D6AEB5D8B5D8CFC2B3C7BDB1C0F8BBB9CAA330B4CEA1A300000000"),
            LocalDungeonSpecialRewardPackets.RemainingMessage(MemoryDaily,0));
        Check.Throws<ProtocolException>(()=>LocalDungeonSpecialRewardPackets.RemainingMessage(100000182,2));
        Check.Bytes(Convert.FromHexString("0202E1F50506B1E1F50503"),LocalDungeonSpecialRewardPackets.Remaining([(100000002,6),(MemoryDaily,3)]));
        Check.Bytes(Convert.FromHexString("0202E1F50500B1E1F50502"),LocalDungeonSpecialRewardPackets.Remaining([(100000002,0),(MemoryDaily,2)]));
        Check.Throws<ProtocolException>(()=>LocalDungeonSpecialRewardPackets.Remaining([(MemoryDaily,3),(MemoryDaily,2)]));
        Check.Throws<ProtocolException>(()=>LocalDungeonSpecialRewardPackets.Remaining([(100000182,3)]));
        return Task.CompletedTask;
    }
}
