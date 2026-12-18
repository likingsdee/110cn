using Serve100.Game;

namespace Serve100.Tests;

internal static partial class SpecialChannelTownUseTests
{
    private static async Task CargoTransfersMySql()
    {
        await using var fixture=await Fixture.Create(54);
        var f=fixture.F;
        await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cargo_capacity=16 WHERE account='local'");
        f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        var template=new LocalItemTemplate(99010,LocalItemKind.Equipment,9,64,21,1,0,1,ushort.MaxValue,new('A',64))
            {WornSlotIsNative=true};
        var seed=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(template,1,new(123,0)));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seed,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var original=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==99010);
        var saved=LocalTownRules.Point(f.Account.Selected!);
        var executor=new LocalAssetsExecutor(f.AssetsStore,new FoundationExecutor());
        ushort sequence=200;
        foreach(byte list in new byte[]{2,12})
        {
            var deposit=new LocalAssetMove(sequence++,0,original.Slot,99010,1,list,7,0,0,uint.MaxValue,0,0);
            await Execute(new LocalAssetsMoveCommand(deposit),LocalAssetsStatus.Moved);
            var revision=f.Assets.Revision;
            await Execute(new LocalAssetsMoveCommand(deposit),LocalAssetsStatus.Replayed);
            Check.Equal(revision,f.Assets.Revision);
            await Execute(new LocalInventorySortCommand(20,0){List=list},LocalAssetsStatus.Sorted);
            Check.True(LocalItemRules.Same(original with {Location=list,Slot=0},Item()));
            var withdraw=deposit with {Sequence=sequence++,SourceList=list,SourceSlot=0,DestinationList=0,DestinationSlot=original.Slot};
            var before=f.Assets;
            await f.ExecuteMySqlAsync("CREATE TRIGGER fail_channel_cargo BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='channel cargo rollback'");
            await f.ExecuteMySqlAsync("CREATE TRIGGER fail_channel_cargo_update BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='channel cargo rollback'");
            await Execute(new LocalAssetsMoveCommand(withdraw),LocalAssetsStatus.PersistenceFailure);
            Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
            await f.ExecuteMySqlAsync("DROP TRIGGER fail_channel_cargo");
            await f.ExecuteMySqlAsync("DROP TRIGGER fail_channel_cargo_update");
            await Execute(new LocalAssetsMoveCommand(withdraw),LocalAssetsStatus.Moved);
            Check.True(LocalItemRules.Same(original,Item()));
            Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);
            Check.Equal(saved,LocalTownRules.Point(f.Account.Selected!));
        }
        var denied=new LocalAssetMove(sequence++,0,original.Slot,99010,1,12,0,0,0,uint.MaxValue,0,0);
        fixture.Channel=fixture.Channel with {PendingPlacement=true};
        await Execute(new LocalAssetsMoveCommand(denied),LocalAssetsStatus.Rejected);
        fixture.Channel=fixture.Channel with {PendingPlacement=false,Position=fixture.Channel.Position! with {Area=1}};
        await Execute(new LocalAssetsMoveCommand(denied),LocalAssetsStatus.Rejected);
        var cold=await f.ColdMySqlStoreAsync();
        var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(LocalEntryPhase.Selected,restored.Phase);
        Check.Equal(saved,LocalTownRules.Point(restored.Selected!));
        Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(restored,default)));

        LocalItemAsset Item()=>LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==original.InstanceId);
        async Task Execute(SessionCommand command,LocalAssetsStatus expected)
        {
            var effect=await executor.ExecuteAsync(command,fixture.Context(),default);
            using var prepared=effect.Prepared;
            var final=prepared is null?effect:prepared.Commit()??prepared.Success;
            var result=(LocalAssetsOutcome)final.Outcome!;
            Check.True(result.Result==expected,$"Expected {expected}, got {result.Result}: {result.Reason}");
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;}
        }
    }
}
