using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static Task QuantityChangedRows()
    {
        var detail=Enumerable.Repeat((byte)0x5a,8192).ToImmutableArray();
        var rows=Enumerable.Range(0,192).Select(i=>new LocalItemAsset(Guid.NewGuid(),Stack,8,2,(ushort)i,
            new(0,0),new byte[119].ToImmutableArray(),detail)).ToImmutableArray();
        var before=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,1,[]){Items=rows};
        var after=before with {Items=rows.SetItem(0,rows[0] with {Location=0,Slot=65})};
        Check.True(LocalItemRules.SameQuantities(before,after));
        long start=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<3;i++)Check.True(LocalItemRules.SameQuantities(before,after));
        long allocated=GC.GetAllocatedBytesForCurrentThread()-start;
        Console.WriteLine($"MOVE_QUANTITY_COST items={rows.Length} detailBytes={detail.Length} iterations=3 allocatedBytes={allocated}");
        Check.True(allocated<1_000_000,"Moving one row serialized unchanged inventory detail.");
        foreach(var changed in new[]{after.Items[0] with {Count=7},after.Items[0] with {Attributes=new(0,0,Locked:true)},
            after.Items[0] with {Template=Stack with {ResourceHash=new string('B',64)}},
            after.Items[0] with {Raw119=after.Items[0].Raw119.SetItem(50,1)},
            after.Items[0] with {Detail=detail.SetItem(0,1)}})
            Check.True(!LocalItemRules.SameQuantities(before,after with {Items=after.Items.SetItem(0,changed)}));
        var a=rows[0];var b=rows[1];
        var pair=before with {Items=[a,b]};
        Check.True(LocalItemRules.SameQuantities(pair,pair with {Items=[a with {Count=3},b with {Count=13}]}));
        Check.True(LocalItemRules.SameQuantities(pair,pair with {Items=[a with {Count=16}]}));
        Check.True(!LocalItemRules.SameQuantities(pair,pair with {Items=[a with {Count=15}]}));
        // A repeated UID must not let one unchanged occurrence hide another's quantity or frozen-byte change.
        var duplicates=before with {Items=[a,a with {Slot=1,Count=4}]};
        Check.True(LocalItemRules.SameQuantities(duplicates,duplicates with {Items=[a,a with {Slot=2,Count=4}]}));
        Check.True(!LocalItemRules.SameQuantities(duplicates,duplicates with {Items=[a,a with {Slot=2,Count=5}]}));
        Check.True(!LocalItemRules.SameQuantities(duplicates,duplicates with {Items=[a,a with {Slot=2,Count=4,Detail=detail.SetItem(0,1)}]}));
        // Preserve the old JSON shape and failure behavior when byte arrays are
        // default rather than empty, even though Same() treats their spans alike.
        static (bool? Value,Type? Error) Observe(Func<bool> compare)
        {try{return(compare(),null);}catch(Exception error){return(null,error.GetType());}}
        static bool Legacy(LocalAssetsSnapshot left,LocalAssetsSnapshot right)
        {
            static Dictionary<string,long> Totals(LocalAssetsSnapshot assets)=>LocalItemRules.All(assets)
                .GroupBy(row=>JsonSerializer.Serialize(new {row.Template,row.Attributes,
                    Raw119=row.Template.Kind==LocalItemKind.Stackable?row.Raw119.Skip(10).ToImmutableArray():row.Raw119,row.Detail}))
                .ToDictionary(group=>group.Key,group=>group.Sum(row=>(long)row.Count));
            var first=Totals(left);var second=Totals(right);
            return first.Count==second.Count&&first.All(pair=>second.TryGetValue(pair.Key,out long count)&&pair.Value==count);
        }
        foreach(var (first,second) in new (LocalItemAsset,LocalItemAsset)[]
        {
            (a with {Detail=default},a with {Detail=[]}),
            (a with {Raw119=default},a with {Raw119=[]}),
            (a with {Detail=default},a with {Detail=default}),
            (a with {Template=Stack with {WeaponQualification=new(false,default)}},
                a with {Template=Stack with {WeaponQualification=new(false,default)}})
        })
        {
            var left=before with {Items=[first]};var right=before with {Items=[second]};
            Check.Equal(Observe(()=>Legacy(left,right)),Observe(()=>LocalItemRules.SameQuantities(left,right)));
        }
        return Task.CompletedTask;
    }
}
