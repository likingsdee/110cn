using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class DungeonDropTests
{
    private static LocalItemTemplate WisdomWeeklyCommon=>new(490020105,LocalItemKind.Stackable,121,176,
        ushort.MaxValue,600,0,1,ushort.MaxValue,new('B',64))
        {PvfGiftItem=true,WeeklyDeletionDay=4,AccountCommonInventory=true};

    private static Task WisdomWeeklyCommonPolicy()
    {
        var now=new DateTimeOffset(2026,10,24,12,0,0,TimeSpan.FromHours(8));
        var room=new LocalDungeonRoom(0,0,100000222,[new(109010632,135,3)]);
        var definition=new LocalDungeonDefinition(LocalWisdomRules.Dungeon,96,0,0,0,room){Rooms=[room]};
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,350,[LocalWisdomRules.Dungeon],definition)
            {RunId=Guid.NewGuid(),Room=room,ActorFirst=402};
        var drops=LocalDungeonDropRules.Freeze(run,room,402,1,[TimedReward(WisdomWeeklyCommon)],now);
        long deadline=new DateTimeOffset(2026,10,29,6,0,0,now.Offset).ToUnixTimeSeconds();
        Check.Equal(deadline,drops.Single().Reward.ExpiresAt!.Value);
        LocalDungeonDropRules.ValidateDrops(run,room,402,1,drops);
        var later=LocalDungeonDropRules.Freeze(run,room,402,1,[drops.Single().Reward],now.AddDays(1));
        Check.Equal(deadline,later.Single().Reward.ExpiresAt!.Value);
        foreach(var denied in new[]{WisdomWeeklyCommon with{TemplateId=490020106},WisdomWeeklyCommon with{WeeklyDeletionDay=5},
            WisdomWeeklyCommon with{RelativeLifetimeSeconds=60},WisdomWeeklyCommon with{DailyDeletion=true},
            WisdomWeeklyCommon with{ResourceExpiration=deadline},WisdomWeeklyCommon with{PvfGiftItem=false},
            WisdomWeeklyCommon with{AccountAfterFirstTrade=true}})
            Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(TimedReward(denied)));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateDrops(run,room,402,1,
            [drops.Single() with{Reward=drops.Single().Reward with{ExpiresAt=null}}]));
        return Task.CompletedTask;
    }

    private static async Task WisdomWeeklyCommonPickup()
    {
        var now=new DateTimeOffset(2026,10,24,12,0,0,TimeSpan.FromHours(8));var clock=new DropClock(now);
        await using var f=await Fixture.Create([TimedReward(WisdomWeeklyCommon)],clock:clock);
        var drop=f.Run.GroundDrops.Values.Single();long deadline=drop.Reward.ExpiresAt!.Value;
        var command=Pickup(drop.ObjectKey);long beforeAccountRevision=f.Account.AssetRevision;
        var rolledBack=await f.Execute(command);Check.True(rolledBack.Prepared is not null);rolledBack.Prepared!.Dispose();
        Check.True(!LocalItemRules.All(await f.Store.ReadAssetsAsync(f.Account,default)).Any(row=>row.Template.TemplateId==490020105));
        Check.True(f.Run.GroundDrops.ContainsKey(drop.ObjectKey));
        await f.Commit(command);var item=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==490020105);
        Check.Equal((byte)45,item.Location);Check.True(item.Slot<50);Check.Equal(1U,item.Count);
        Check.Equal(deadline,item.Attributes.ExpiresAt!.Value);
        Check.Equal((int)deadline,BinaryPrimitives.ReadInt32LittleEndian(item.Raw119.AsSpan(56,4)));
        Check.True(f.Account.AssetRevision>beforeAccountRevision);
        long committed=f.Account.AssetRevision;
        var replay=await f.Execute(command);Check.True(replay.Prepared is null);
        Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)replay.Outcome!).Result);
        Check.Equal(committed,f.Account.AssetRevision);
        var cold=await f.ColdStoreAsync();var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var saved=await cold.ReadAssetsAsync(account,default);var restored=LocalItemRules.All(saved).Single(row=>row.Template.TemplateId==490020105);
        Check.Equal(item.InstanceId,restored.InstanceId);Check.Equal(item.Template,restored.Template);
        Check.Equal(deadline,restored.Attributes.ExpiresAt!.Value);Check.Equal((byte)45,restored.Location);
        Check.Equal(committed,account.AssetRevision);
    }
}
