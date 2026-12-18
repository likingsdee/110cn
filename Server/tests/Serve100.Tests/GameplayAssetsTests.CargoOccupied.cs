using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task CargoOccupiedDrag()
    {
        var account=CargoRuleAccount();
        var template=Stack with {FirstBagSlot=65,LastBagSlot=120,StackLimit=10};
        LocalItemAsset Item(byte list,ushort slot,uint count,LocalItemTemplate? kind=null)=>
            new(Guid.NewGuid(),kind??template,count,list,slot,new(0,0),new byte[119].ToImmutableArray(),[]);
        foreach(var (from,to) in new (byte,byte)[]{(0,2),(2,0),(0,12),(12,0),(2,12),(12,2)})
        {
            ushort first=to==0?(ushort)65:(ushort)0,occupied=to==0?(ushort)66:(ushort)2;
            var source=Item(from,from==0?(ushort)70:(ushort)6,8);
            var obstacle=Item(to,occupied,1,template with {TemplateId=999});
            // A locked unrelated destination must remain untouched, not be
            // treated as the item being moved or as a source-side swap.
            obstacle=obstacle with {Attributes=obstacle.Attributes with {Locked=true}};
            var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[])
                {Items=[source,obstacle],PersonalCargoCapacity=8,AccountCargoCapacity=8};
            // Native bag slot2 is a reserved source-container hint, including
            // when the actual cargo slot2 contains an unrelated locked item.
            var request=Move(source,to,occupied,3,destination:from==0?2u:0u);
            var plan=LocalAssetsRules.Plan(account,before,request);
            Check.Equal(first,plan.Result.DestinationSlot);Check.Equal(3u,plan.Result.Count);
            Check.Equal(obstacle,plan.Next.Items.Single(x=>x.InstanceId==obstacle.InstanceId));
            Check.Equal(5u,plan.Next.Items.Single(x=>x.InstanceId==source.InstanceId).Count);
            Check.True(LocalItemRules.SameQuantities(before,plan.Next));
            var existing=Item(to,checked((ushort)(first+3)),9);
            var mergedBefore=before with {Items=[source,obstacle,existing]};
            var merged=LocalAssetsRules.Plan(account,mergedBefore,request);
            Check.Equal(existing.Slot,merged.Result.DestinationSlot);Check.Equal(1u,merged.Result.Count);
            Check.Equal(10u,merged.Next.Items.Single(x=>x.InstanceId==existing.InstanceId).Count);
            Check.Equal(2u,merged.Next.Items.Single(x=>x.Location==to&&x.Slot==first).Count);
            Check.Equal(obstacle,merged.Next.Items.Single(x=>x.InstanceId==obstacle.InstanceId));
            Check.True(LocalItemRules.SameQuantities(mergedBefore,merged.Next));
            await Throws<InvalidDataException>(()=>Task.Run(()=>LocalAssetsRules.Plan(account,before,request with {DestinationTemplate=555})));
            await Throws<InvalidDataException>(()=>Task.Run(()=>LocalAssetsRules.Plan(account,before,request with {Count=9})));
        }
        // Full destination: preserve every item and UID rather than swapping
        // the obstacle back into the newly emptied source position.
        var bag=Item(0,70,1);var occupiedVault=Item(12,0,1,template with {TemplateId=999});
        var full=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[])
            {Items=[bag,occupiedVault],AccountCargoCapacity=1};
        await Throws<InvalidDataException>(()=>Task.Run(()=>LocalAssetsRules.Plan(account,full,Move(bag,12,0,1))));
        Check.Equal(bag,full.Items[0]);Check.Equal(occupiedVault,full.Items[1]);
        // Count1 equipment also needs a free destination; it must not merge.
        var weapon=Item(0,9,1,Weapon) with {Attributes=new(78,45)};
        var fullWeapon=full with {Items=[weapon,occupiedVault],AccountCargoCapacity=2};
        var weaponPlan=LocalAssetsRules.Plan(account,fullWeapon,Move(weapon,12,0,1));
        Check.Equal((ushort)1,weaponPlan.Result.DestinationSlot);
        Check.Equal(weapon.InstanceId,LocalItemRules.All(weaponPlan.Next).Single(x=>x.Location==12&&x.Slot==1).InstanceId);
        Check.Equal(occupiedVault,weaponPlan.Next.Items.Single(x=>x.Slot==0));
    }
}
