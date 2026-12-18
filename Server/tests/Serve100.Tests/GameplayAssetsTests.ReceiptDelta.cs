using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task ReceiptDeltaProof()
    {
        var history=Enumerable.Range(1,5000).ToImmutableDictionary(i=>"old:"+i,
            i=>new LocalRewardReceipt("old:"+i,"frozen input","original result",1));
        var before=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,1,[]){Receipts=history};
        var first=LocalReceiptChanges.Add(before,new("current:a","a","a result"));
        var next=LocalReceiptChanges.Add(first,new("current:b","b","b result"));
        Check.True(LocalReceiptChanges.TryGet(before,next,out var added));
        Check.Equal(2,added.Length);Check.Equal(5000,before.Receipts.Count);
        Check.True(ReferenceEquals(history,next.ReceiptDelta!.Base));
        Check.True(ReferenceEquals(next.Receipts,next.ReceiptDelta.Result));
        foreach(var tampered in new[]{next with {Receipts=next.Receipts.Remove("old:12")},
            next with {Receipts=next.Receipts.SetItem("old:12",history["old:12"] with {Result="rewritten"})}})
        {
            Check.True(!LocalReceiptChanges.TryGet(before,tampered,out _));
            await Throws<InvalidDataException>(()=>Task.Run(()=>LocalReceiptChanges.NewReceipts(before,tampered)));
        }
        var unknown=next with {Receipts=next.Receipts.Add("wrong-key",new("other-key","x","y"))};
        await Throws<InvalidDataException>(()=>Task.Run(()=>LocalReceiptChanges.NewReceipts(before,unknown)));
        var actual=LocalReceiptChanges.MapNewReceipts(before,next,receipt=>receipt with {Revision=2}) with {Revision=2};
        Check.Equal(2,LocalReceiptChanges.NewReceipts(before,actual).Length);
        Check.True(ReferenceEquals(history["old:12"],actual.Receipts["old:12"]));
        var subsequent=LocalReceiptChanges.Add(actual,new("current:c","c","c result"));
        Check.True(ReferenceEquals(actual.Receipts,subsequent.ReceiptDelta!.Base));
        Check.Equal(1,subsequent.ReceiptDelta.Additions.Length);
        await Throws<InvalidDataException>(()=>Task.Run(()=>LocalReceiptChanges.MapNewReceipts(before,next,
            receipt=>receipt with {Input="changed"})));
    }

    private static async Task PickupReceiptPartitions()
    {
        var id=Guid.NewGuid();var second=Guid.NewGuid();
        var actual=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,2,[]){Items=[
            new(id,Stack,100,0,57,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]),
            new(second,Stack,20,0,58,new(0,0),ImmutableArray.CreateRange(new byte[119]),[])]};
        var first=new LocalRewardReceipt("dungeon-pickup:a","a","one"){PlannedGrants=[new(Guid.Empty,110,0,57,70)]};
        var next=new LocalRewardReceipt("dungeon-pickup:b","b","two"){PlannedGrants=[new(Guid.Empty,110,0,57,30),new(Guid.Empty,110,0,58,20)]};
        ImmutableArray<LocalAssetGrantResult> complete=[new(id,110,0,57,100),new(second,110,0,58,20)];
        var a=first with {Grants=LocalReceiptChanges.MaterializedGrants(first,actual,complete),PlannedGrants=default,Revision=2};
        var b=next with {Grants=LocalReceiptChanges.MaterializedGrants(next,actual,complete),PlannedGrants=default,Revision=2};
        Check.Equal(id,a.Grants.Single().InstanceId);Check.Equal(70U,a.Grants.Single().Granted);
        Check.Equal(id,b.Grants[0].InstanceId);Check.Equal(second,b.Grants[1].InstanceId);
        actual=actual with {Receipts=ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(a.Key,a).Add(b.Key,b)};
        LocalReceiptChanges.ValidatePickupGrantTotals([first,next],actual,complete);
        var duplicated=actual with {Receipts=actual.Receipts.SetItem(b.Key,b with {Grants=complete})};
        await Throws<InvalidDataException>(()=>Task.Run(()=>LocalReceiptChanges.ValidatePickupGrantTotals([first,next],duplicated,complete)));
        var mismatched=first with {PlannedGrants=[new(Guid.NewGuid(),110,0,57,70)]};
        await Throws<InvalidDataException>(()=>Task.Run(()=>LocalReceiptChanges.MaterializedGrants(mismatched,actual,complete)));
        Check.True(!JsonSerializer.Serialize(first).Contains("PlannedGrants",StringComparison.Ordinal));
    }
}
