using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task CargoHint()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease);var before=await store.ReadAssetsAsync(account,default);
        var granted=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Stack,20,new(0,0))));
        account=granted.Account;before=granted.Assets;var source=before.Items.Single();
        // Native ordinary inventory slot2 is reserved but still reports template2
        // when the cargo sender looks up the same numeric source-container slot.
        var third=LocalAssetsRules.Plan(account,before,Move(source,2,2,3,destination:2));
        Check.Equal((ushort)2,third.Result.DestinationSlot);
        Check.Equal(3u,third.Next.Items.Single(x=>x.Location==2).Count);
        Check.True(LocalItemRules.SameQuantities(before,third.Next));
        await Throws<InvalidDataException>(()=>Task.Run(()=>LocalAssetsRules.Plan(account,before,Move(source,2,2,3,destination:999))));
        var split=LocalAssetsRules.Plan(account,before,Move(source,2,1,3,destination:1)).Next;
        using(var write=await store.PrepareAssetsAsync(account,before,split,default))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        var cargo=before.Items.Single(x=>x.Location==2);source=before.Items.Single(x=>x.Location==0);
        // The original sender writes the source container's destination-slot ID,
        // not the existing stack in the other container (wallet slot1 here).
        var merged=LocalAssetsRules.Plan(account,before,Move(source,2,1,7,destination:1)).Next;
        Assert(merged.Items.Single(x=>x.Location==2).Count==10&&merged.Items.Single(x=>x.Location==2).InstanceId==cargo.InstanceId,"Native cargo hint did not merge into retained target UID");
        Assert(LocalItemRules.SameQuantities(before,merged),"Native hint changed frozen quantity");
        using(var write=await store.PrepareAssetsAsync(account,before,merged,default))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        cargo=before.Items.Single(x=>x.Location==2);source=before.Items.Single(x=>x.Location==0);
        var withdrawn=LocalAssetsRules.Plan(account,before,Move(cargo,0,source.Slot,5)).Next;
        Assert(withdrawn.Items.Single(x=>x.Location==0).Count==15,"Zero destination hint did not merge into bag");
        var automatic=LocalAssetsRules.Plan(account,before,Move(cargo,0,ushort.MaxValue,5));
        Assert(automatic.Result.DestinationSlot==source.Slot&&automatic.Next.Items.Count(x=>x.Location==0)==1,"Automatic destination did not prefer compatible stack");
        await Throws<InvalidDataException>(()=>Task.Run(()=>LocalAssetsRules.Plan(account,before,Move(cargo,0,source.Slot,5,destination:999))));
        var incompatible=before with {Items=before.Items.Select(x=>x.InstanceId==source.InstanceId?x with {Attributes=x.Attributes with {Binding=1}}:x).ToImmutableArray()};
        var relocated=LocalAssetsRules.Plan(account,incompatible,Move(cargo,0,source.Slot,5));
        Assert(relocated.Result.DestinationSlot!=source.Slot && relocated.Next.Items.Single(x=>x.InstanceId==source.InstanceId)==incompatible.Items.Single(x=>x.InstanceId==source.InstanceId)
            && LocalItemRules.SameQuantities(incompatible,relocated.Next),"Incompatible target was merged or replaced instead of selecting a free slot");
        var wrongCount=Move(cargo,0,source.Slot,5,destination:Stack.TemplateId,destinationCount:99);
        await Throws<InvalidDataException>(()=>Task.Run(()=>LocalAssetsRules.Plan(account,before,wrongCount)));
        await using var db=await database.Factory.OpenAsync(default);
        await AssertCargoRows(db,before);
        await RejectCargoWrite(db,store,account,before,withdrawn);
    }

}
