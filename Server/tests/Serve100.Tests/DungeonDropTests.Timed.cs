using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class DungeonDropTests
{
    private static LocalItemTemplate TimedTemplate=>new(6001,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,1,new('B',64))
        {PvfGiftItem=true};
    private static LocalDungeonDropReward TimedReward(LocalItemTemplate template)=>new(0,template)
        {StackCount=1,PvfDungeonReward=true};
    private sealed class DropClock(DateTimeOffset now):TimeProvider
    {
        public DateTimeOffset Now {get;set;}=now;
        public override DateTimeOffset GetUtcNow()=>Now;
    }
    private static async Task TimedDeadlines()
    {
        var now=new DateTimeOffset(2026,10,24,12,0,0,TimeSpan.FromHours(8));
        var clock=new DropClock(now);await using var f=await Fixture.Create([Gold],clock:clock);
        long absolute=now.AddDays(5).ToUnixTimeSeconds();
        var sources=new (LocalItemTemplate Template,DateTimeOffset Expected)[]{
            (TimedTemplate with {RelativeLifetimeSeconds=259200},now.AddDays(3)),
            (TimedTemplate with {RelativeLifetimeSeconds=1209600},now.AddDays(14)),
            (TimedTemplate with {ResourceExpiration=absolute},now.AddDays(5)),
            (TimedTemplate with {ResourceExpiration=absolute,RelativeLifetimeSeconds=259200},now.AddDays(3)),
            (TimedTemplate with {DailyDeletion=true},new(2026,10,25,6,0,0,now.Offset)),
            (TimedTemplate with {WeeklyDeletionDay=4},new(2026,10,29,6,0,0,now.Offset)),
            (TimedTemplate with {FatigueTimeMonthlyDeletion=true},new(2026,11,1,6,0,0,now.Offset))};
        foreach(var (template,expected) in sources)
        {
            var drops=LocalDungeonDropRules.Freeze(f.Run,f.Run.Room!,402,f.Account.Selected!.Id,[TimedReward(template)],now);
            Check.Equal(expected.ToUnixTimeSeconds(),drops.Single().Reward.ExpiresAt!.Value);
            LocalDungeonDropRules.ValidateDrops(f.Run,f.Run.Room!,402,f.Account.Selected.Id,drops);
            var missing=drops.Single() with {Reward=drops.Single().Reward with {ExpiresAt=null}};
            Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateDrops(f.Run,f.Run.Room!,402,f.Account.Selected.Id,[missing]));
            var later=LocalDungeonDropRules.Freeze(f.Run,f.Run.Room!,402,f.Account.Selected.Id,[drops.Single().Reward],now.AddHours(1));
            Check.Equal(drops.Single().Reward.ExpiresAt,later.Single().Reward.ExpiresAt);
        }
        var expired=TimedReward(TimedTemplate with {ResourceExpiration=now.ToUnixTimeSeconds()});
        var nearCapacity=f.Run with {NextGroundSlot=ushort.MaxValue-1};
        var retained=LocalDungeonDropRules.Freeze(nearCapacity,f.Run.Room!,402,f.Account.Selected!.Id,[expired,Gold],now);
        Check.Equal(1,retained.Length);Check.Equal(Gold,retained[0].Reward);
        Check.Equal(LocalDungeonDropRules.ObjectKey(402,0),retained[0].ObjectKey);
        Check.Equal((ushort)(ushort.MaxValue-1),retained[0].SceneSlot);
        Check.True(LocalDungeonDropRules.Freeze(f.Run,f.Run.Room!,402,f.Account.Selected.Id,[expired],now).IsEmpty);
        foreach(var invalid in new[]{TimedReward(TimedTemplate) with {ExpiresAt=absolute},
            TimedReward(TimedTemplate with {RelativeLifetimeSeconds=1}) with {ExpiresAt=(long)int.MaxValue+1},
            TimedReward(TimedTemplate with {ResourceExpiration=absolute}) with {ExpiresAt=absolute+1},
            TimedReward(TimedTemplate with {RelativeLifetimeSeconds=1,AccountCommonInventory=true}),
            Equipment with {Template=Weapon with {RelativeLifetimeSeconds=1}},
            Gold with {ExpiresAt=absolute}})
            Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(invalid));
    }
    private static async Task TimedPickup()
    {
        var now=new DateTimeOffset(2026,10,24,12,0,0,TimeSpan.FromHours(8));var clock=new DropClock(now);
        var reward=TimedReward(TimedTemplate with {RelativeLifetimeSeconds=60});
        await using var f=await Fixture.Create([reward,reward],clock:clock);
        var drops=f.Run.GroundDrops.Values.OrderBy(d=>d.ObjectKey).ToArray();long deadline=now.AddSeconds(60).ToUnixTimeSeconds();
        Check.True(drops.All(d=>d.Reward.ExpiresAt==deadline));
        var death=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(f.Assets.Receipts[drops[0].DeathKey].Result)!;
        Check.True(death.Drops.All(d=>d.Reward.ExpiresAt==deadline));
        Check.Equal((int)deadline,Serve100.Host.LocalDungeonDropsModule.Wire(drops[0]).ExpiresAt!.Value);
        var command=Pickup(drops[0].ObjectKey);clock.Now=now.AddSeconds(20);
        // Disposing an actual prepared transaction must not publish an item or
        // spend the death qualification; retry keeps the same fixed deadline.
        var rolledBack=await f.Execute(command);Check.True(rolledBack.Prepared is not null);rolledBack.Prepared!.Dispose();
        Check.True((await f.Store.ReadAssetsAsync(f.Account,default)).Items.IsEmpty);
        Check.Equal(2,f.Run.GroundDrops.Count);clock.Now=now.AddSeconds(30);await f.Commit(command);
        var item=f.Assets.Items.Single();var uid=item.InstanceId;
        Check.Equal(deadline,item.Attributes.ExpiresAt!.Value);
        Check.Equal((int)deadline,BinaryPrimitives.ReadInt32LittleEndian(item.Raw119.AsSpan().Slice(56)));
        clock.Now=now.AddMinutes(2);var revision=f.Assets.Revision;
        Rejected(await f.Execute(Pickup(drops[1].ObjectKey)));
        var replay=await f.Execute(command);Check.True(replay.Prepared is null);
        Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)replay.Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(uid,f.Assets.Items.Single().InstanceId);
        var reopened=await f.ColdStoreAsync();
        var account=await reopened.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var durable=await reopened.ReadAssetsAsync(account,default);var restored=durable.Items.Single();
        Check.Equal(uid,restored.InstanceId);Check.Equal(deadline,restored.Attributes.ExpiresAt!.Value);
        Check.Bytes(item.Raw119.ToArray(),restored.Raw119.ToArray());Check.Equal(reward.Template,restored.Template);
        Check.Equal(2,durable.Receipts.Count);Check.Equal(1U,restored.Count);
        await f.IssueSource([reward],403);await f.Commit(Pickup(f.Run.GroundDrops.Keys.Single()));
        Check.Equal(2,f.Assets.Items.Length);
        Check.Equal(deadline,f.Assets.Items.Single(x=>x.InstanceId==uid).Attributes.ExpiresAt!.Value);
        var fresh=f.Assets.Items.Single(x=>x.InstanceId!=uid);
        Check.Equal(now.AddMinutes(3).ToUnixTimeSeconds(),fresh.Attributes.ExpiresAt!.Value);
        Check.Equal(1U,fresh.Count);
    }
}
