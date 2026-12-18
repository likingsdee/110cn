using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task CargoQuickSlotRules(LocalAccountSnapshot account)
    {
        var template=Stack with {FirstBagSlot=65,LastBagSlot=120,StackLimit=10};
        LocalItemAsset Item(byte list,ushort slot,uint count,LocalItemTemplate? kind=null)=>
            new(Guid.NewGuid(),kind??template,count,list,slot,new(0,0),new byte[119].ToImmutableArray(),[]);
        foreach(byte vault in new byte[]{2,12})
        foreach(ushort quick in new ushort[]{3,4,5,6,7,8})
        {
            var source=Item(vault,0,3);
            var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[])
                {Items=[source],PersonalCargoCapacity=8,AccountCargoCapacity=8};
            var direct=LocalAssetsRules.Plan(account,empty,Move(source,0,quick,3));
            Check.Equal(quick,direct.Result.DestinationSlot);
            Check.Equal(source.InstanceId,direct.Next.Items.Single().InstanceId);
            Check.Equal(quick,direct.Next.Items.Single().Slot);
            // Full ordinary bag must not hide compatible quick-bar capacity.
            var existing=Item(0,quick,7);
            var bag=Enumerable.Range(65,56).Select(n=>Item(0,(ushort)n,10)).ToArray();
            var full=empty with {Items=[source,existing,..bag]};
            foreach(ushort destination in new ushort[]{quick,ushort.MaxValue})
            {
                var merged=LocalAssetsRules.Plan(account,full,Move(source,0,destination,3));
                Check.Equal(quick,merged.Result.DestinationSlot);
                Check.Equal(3u,merged.Result.Count);
                Check.Equal(10u,merged.Next.Items.Single(x=>x.InstanceId==existing.InstanceId).Count);
                Check.True(LocalItemRules.SameQuantities(full,merged.Next));
                Check.True(bag.All(x=>merged.Next.Items.Contains(x)));
            }
            // Occupied-slot fallback also finds an existing quick-bar stack.
            var obstacle=bag[0] with {Template=template with {TemplateId=999}};
            var occupied=full with {Items=[source,existing,obstacle,..bag.Skip(1)]};
            Check.Equal(quick,LocalAssetsRules.Plan(account,occupied,Move(source,0,65,3)).Result.DestinationSlot);
            // A full bag cannot borrow unused quick slots for automatic spill.
            var overflow=full with {Items=[source with {Count=4},existing,..bag]};
            foreach(ushort destination in new ushort[]{quick,ushort.MaxValue})
                await Throws<InvalidDataException>(()=>Task.Run(()=>LocalAssetsRules.Plan(account,overflow,Move(overflow.Items[0],0,destination,4))));
            Check.Equal(7u,overflow.Items[1].Count);
            Check.Equal(4u,overflow.Items[0].Count);
            var noStack=empty with {Items=[source,..bag]};
            await Throws<InvalidDataException>(()=>Task.Run(()=>LocalAssetsRules.Plan(account,noStack,Move(source,0,ushort.MaxValue,3))));
            // Explicitly selecting a free quick slot remains valid when bag is full.
            Check.Equal(quick,LocalAssetsRules.Plan(account,noStack,Move(source,0,quick,3)).Result.DestinationSlot);
        }
        // Native quick positions accept ordinary categories, including weapons.
        foreach(byte vault in new byte[]{2,12})
        foreach(var category in new[]{Weapon,Weapon with {Kind=LocalItemKind.Equipment,WornSlot=16,WornSlotIsNative=true},
            template with {FirstBagSlot=121,LastBagSlot=176},
            template with {FirstBagSlot=233,LastBagSlot=288},
            template with {FirstBagSlot=177,LastBagSlot=232}})
        {
            var source=Item(vault,0,1,category) with {Attributes=new(category.Kind==LocalItemKind.Stackable?0u:1u,0)};
            var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[])
                {Items=[source],PersonalCargoCapacity=8,AccountCargoCapacity=8};
            var ordinary=LocalAssetsRules.Plan(account,before,Move(source,0,category.FirstBagSlot,1));
            Check.Equal(category.FirstBagSlot,ordinary.Result.DestinationSlot);
            Check.True(LocalItemRules.SameQuantities(before,ordinary.Next));
            foreach(ushort quick in Enumerable.Range(3,6).Select(n=>(ushort)n))
            {
                var moved=LocalAssetsRules.Plan(account,before,Move(source,0,quick,1)).Next;
                Check.True(LocalItemRules.Same(source with {Location=0,Slot=quick},LocalItemRules.All(moved).Single()));
                Check.True(LocalItemRules.SameQuantities(before,moved));
            }
            Check.Equal(source,before.Items.Single());
        }
    }
}
