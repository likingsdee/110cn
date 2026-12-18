using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RuneEquipmentTests
{
    private static LocalSpecialAsset SortItem(LocalSpecialAsset row,byte rarity,byte level)
        =>row with {Template=row.Template with {MinimumLevel=level,
            Rune=row.Template.Rune is {} talisman?talisman with {Rarity=rarity}:null,
            RuneStone=row.Template.RuneStone is {} rune?rune with {Rarity=rarity}:null}};

    internal static LocalSpecialAsset[] SortItems()
    {
        var bag=new[]{SortItem(Item(30,100400002),2,100),SortItem(Item(10,100400003),3,90),
            SortItem(Item(20,100400004),3,95) with {Attributes=Item().Attributes with {ExpiresAt=2_000_000_000}},
            Item(1,100400005) with {Attributes=Item().Attributes with {Locked=true}},
            SortItem(Stone(110,10605201,5),3,100),SortItem(Stone(90,10605202,3),0,95),
            SortItem(Stone(100,10605203,1),2,95),Stone(81,10605204,4) with {Attributes=Stone().Attributes with {Locked=true}}};
        return [..bag,..Enumerable.Range(0,3).Select(n=>Item(id:(uint)(100400010+n),skill:(uint)(20+n)) with {Location=3,Slot=(ushort)(34+n)}),
            ..Enumerable.Range(0,9).Select(n=>Stone((ushort)(320+n),(uint)(10605210+n),(byte)(n%3+1),(uint)(30+n)))];
    }

    private static Task RuneSortRules()
    {
        foreach(var (category,order,expected) in new (uint,uint,uint[])[]{
            (19,0,[100400003,100400004,100400002]),(19,1,[100400003,100400004,100400002]),(19,2,[100400002,100400004,100400003]),
            (18,0,[10605202,10605203,10605201]),(18,1,[10605201,10605203,10605202]),(18,2,[10605201,10605202,10605203]),
            (18,8,[10605203,10605202,10605201])})
        {
            var rows=SortItems();var account=Account(rows);var character=account.Selected!;
            var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]);
            var request=new LocalInventorySortCommand(category,order){List=46};
            var sorted=LocalInventorySortRules.PlanSpecial(account,assets,request);
            ushort first=category==19?(ushort)0:(ushort)80;
            var moved=sorted.Gameplay.SpecialAssets.Items.Where(r=>r.Location==46&&r.Slot>=first&&r.Slot<first+80&&!r.Attributes.Locked).OrderBy(r=>r.Slot).ToArray();
            Check.True(expected.SequenceEqual(moved.Select(r=>r.Template.TemplateId)));
            Check.True(new ushort[]{first,(ushort)(first+2),(ushort)(first+3)}.SequenceEqual(moved.Select(r=>r.Slot)));
            foreach(var row in rows)
            {
                var after=sorted.Gameplay.SpecialAssets.Items.Single(r=>r.InstanceId==row.InstanceId);
                bool selected=row.Location==46&&(category==19?row.Template.Kind==LocalSpecialItemKind.RuneTotem:row.Template.Kind==LocalSpecialItemKind.RuneStone&&row.Slot<320);
                Check.True(LocalSpecialAssetsRules.Same(selected&&!row.Attributes.Locked?row with {Slot=after.Slot}:row,after));
            }
            var next=account with {Selected=sorted,Characters=[sorted]};
            Check.True(ReferenceEquals(sorted,LocalInventorySortRules.PlanSpecial(next,assets,request)));
            Check.Equal(0,LocalInventorySortRules.MetadataSources(account,assets,request).Count());
        }
        foreach(var request in new[]{new LocalInventorySortCommand(19,3){List=46},new(18,4){List=46},new(20,0){List=46},new(18,0){List=1}})
        {
            var account=Account(SortItems());var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,1,account.Selected!.Revision,[]);
            Check.Throws<InvalidDataException>(()=>LocalInventorySortRules.PlanSpecial(account,assets,request));
        }
        foreach(var category in new uint[]{18,19})
        {
            var empty=Account();var assets=new LocalAssetsSnapshot(empty.OwnerGuid,empty.Epoch,1,empty.Selected!.Revision,[]);
            Check.True(ReferenceEquals(empty.Selected,LocalInventorySortRules.PlanSpecial(empty,assets,new(category,0){List=46})));
        }
        var legacy=Account(Stone(0));var legacyAssets=new LocalAssetsSnapshot(legacy.OwnerGuid,legacy.Epoch,1,legacy.Selected!.Revision,[]);
        Check.Throws<InvalidDataException>(()=>LocalInventorySortRules.PlanSpecial(legacy,legacyAssets,new(19,0){List=46}));
        Check.Equal(new LocalInventorySortRequest(46,18,2),LocalInventorySortPackets.Read(Convert.FromHexString("06000000102E18122002")));
        Check.Bytes(Convert.FromHexString("0104000000082E1000"),LocalInventorySortPackets.Accepted(46));
        return Task.CompletedTask;
    }
}
