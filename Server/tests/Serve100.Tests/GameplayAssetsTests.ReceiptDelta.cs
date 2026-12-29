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

    private sealed class ReceiptLookupCounter : IEqualityComparer<string>
    {
        public int Lookups { get; set; }
        public bool Equals(string? a,string? b)=>StringComparer.Ordinal.Equals(a,b);
        public int GetHashCode(string key)
        {
            Lookups++;
            return StringComparer.Ordinal.GetHashCode(key);
        }
    }

    private static Task CombatReceiptChecks()
    {
        static LocalRewardReceipt Maintenance(LocalGmMaintenanceKind kind)
        {
            var cmd=new LocalGmMaintenanceCommand("test",1,kind,Guid.NewGuid(),"synthetic");
            return new(LocalGmMaintenanceRules.ReceiptKey(cmd.OperationId),
                JsonSerializer.Serialize(new LocalGmMaintenanceAuditInput("test","1",cmd)),"ok");
        }

        var keys=new ReceiptLookupCounter();
        var oldGm=Maintenance(LocalGmMaintenanceKind.FillStorageCapacity);
        var oldStage=new LocalRewardReceipt(LocalMidsummer2021Rules.Stage2023ReceiptPrefix+"old","a","old");
        var history=Enumerable.Range(1,5000).ToImmutableDictionary(i=>"old:"+i,
            i=>new LocalRewardReceipt("old:"+i,"input","result",1),keys)
            .Add(oldGm.Key,oldGm).Add(oldStage.Key,oldStage);
        var before=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,1,[]){Receipts=history};
        var killed=LocalReceiptChanges.Add(before,new("dungeon-death:1","input","ok"));
        var ordinary=LocalReceiptChanges.Add(killed,new(LocalMidsummer2021Rules.Event2024ReceiptPrefix+"1","a","b"));
        var replay=LocalReceiptChanges.Add(LocalReceiptChanges.Add(ordinary,oldStage),oldGm);
        Check.Equal(2,LocalReceiptChanges.NewReceipts(before,replay).Length);
        Check.Throws<ArgumentException>(()=>LocalReceiptChanges.Add(ordinary,oldGm with {Result="rewritten"}));
        keys.Lookups=0;
        foreach(var row in new[]{before,killed,ordinary,replay})
        {
            Check.True(LocalAssetsRules.NewGmMaintenanceKind(before,row) is null);
            Check.True(!LocalMidsummer2021Rules.HasNewStage2023Receipt(before,row));
        }
        Check.Equal(0,keys.Lookups);

        var stage=LocalReceiptChanges.Add(ordinary,new(LocalMidsummer2021Rules.Stage2023ReceiptPrefix+"1","a","b"));
        var mixed=LocalReceiptChanges.Add(stage,Maintenance(LocalGmMaintenanceKind.FillTalismanRunes));
        var saved=LocalReceiptChanges.MapNewReceipts(before,mixed,r=>r with {Revision=2}) with {Revision=2};
        var untracked=mixed with {ReceiptDelta=null};
        Check.True(!LocalReceiptChanges.TryGet(before,untracked,out _));
        foreach(var row in new[]{mixed,saved,untracked})
        {
            Check.True(LocalAssetsRules.NewGmMaintenanceKind(before,row)==LocalGmMaintenanceKind.FillTalismanRunes);
            Check.True(LocalMidsummer2021Rules.HasNewStage2023Receipt(before,row));
        }
        var stale=mixed with {Receipts=mixed.Receipts.Remove("old:12")};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.NewGmMaintenanceKind(before,stale));
        Check.Throws<InvalidDataException>(()=>LocalMidsummer2021Rules.HasNewStage2023Receipt(before,stale));
        return Task.CompletedTask;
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
