using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class EquipmentSelectionTransactionTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Selection MySQL preserves paid candidates through cold reads and atomically applies transfers with rollback and immediate replay",Storage);
        yield return("Selection MySQL applies the last paid candidate once across online luck ticks",()=>ApplyAfterLuck(mysql:true));
    }
    private static async Task SeedEquipment(QuestCinematicTests.Fixture f)
    {
        var items=EquipmentSelectionTests.Items;
        await f.Save(f.Account.Selected! with {Level=100});
        var ids=EquipmentSelectionTests.WearSlots.Select(slot=>900000u+slot)
            .Concat(new[]{EquipmentSelectionTests.TransferPants,EquipmentSelectionTests.Material,EquipmentSelectionTests.Coupon});
        var grants=ids.Select(id=>new LocalAssetGrant(items.Get(id)!,id==EquipmentSelectionTests.Material?100u:1u,
            new(id is EquipmentSelectionTests.Material or EquipmentSelectionTests.Coupon?0u:123456u,
                id is EquipmentSelectionTests.Material or EquipmentSelectionTests.Coupon?(ushort)0:(ushort)45))).ToImmutableArray();
        var seeded=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],grants,new(Gold:10000));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var worn=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>
            row.Template.TemplateId>=900000&&row.Template.TemplateId<=900025
                ?row with {Location=3,Slot=row.Template.WornSlot}:row));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,worn,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
    }

    private sealed record NativeLobbyBoot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalChannelState Channel):IModuleOutcome
    {
        public string Status=>"NativeLobbyBoot";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,Channel];
    }
    internal static async Task ApplyAfterLuck(bool mysql=false,bool nativeLobby=false)
    {
        await using var f=mysql?await QuestCinematicTests.Fixture.CreateMySql():await QuestCinematicTests.Fixture.Create("selection-luck");
        await SeedEquipment(f);
        if(nativeLobby)
        {
            var selected=f.Account.Selected!;
            await f.Save(selected with {Gameplay=selected.Gameplay with
                {Quests=selected.Gameplay.Quests with {Cleared=selected.Gameplay.Quests.Cleared.SetItem(12167,1)}}});
        }
        var clock=new LocalPartyDungeonCoordinatorTests.ManualClock();
        var rolls=new Queue<int>([0,200000,700000]);
        var moves=new LocalAssetsExecutor(f.AssetsStore,new FoundationExecutor(),EquipmentSelectionTests.Items);
        var craft=new LocalEquipmentCraftExecutor(f.AssetsStore,new EquipmentSelectionTests.Catalog(),
            EquipmentSelectionTests.Items,moves,rolls.Dequeue);
        await using var session=new GameSession(8,new LocalDungeonLuckExecutor(f.AssetsStore,
            new RaidPreyReturnOwnerFixture.LuckPolicy(),craft,clock));
        await f.Reconnect(session.Id);
        IModuleOutcome initial=nativeLobby?new NativeLobbyBoot(f.Account,f.Assets,
            new(LocalChannelKind.Oculus,true,new(81,1,500,330,5)){SelectionGeneration=7})
            :new LocalAssetsOutcome(LocalAssetsStatus.Projected,f.Account,f.Assets,Apply:true,ApplyAccount:true);
        await using(var reservation=await session.ReserveAsync())
            SessionCoordination.Commit([reservation],[new("SelectionTestSeed",initial)],()=>{});
        var character=f.Account.Selected!;
        var tick=new LocalDungeonLuckTickCommand(character.Id,0);
        Check.Equal("Started",(await session.SubmitAsync(tick)).Outcome!.Status);
        var draw=EquipmentSelectionTests.Command(f.Assets);
        Check.Equal("Crafted",(await session.SubmitAsync(draw)).Outcome!.Status);
        Check.Equal("Crafted",(await session.SubmitAsync(draw with {Sequence=2})).Outcome!.Status);
        var paid=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        for(int i=0;i<2;i++)
        {
            var cursor=session.Snapshot.Get<LocalDungeonLuckClock>()!;
            clock.Advance(TimeSpan.FromMinutes(1));
            Check.Equal("Accrued",(await session.SubmitAsync(tick with {ExpectedTimestamp=cursor.Timestamp})).Outcome!.Status);
        }
        var afterTicks=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(paid.Revision+2,afterTicks.Revision);
        var apply=EquipmentSelectionTests.Command(afterTicks,operation:1) with {Sequence=3};
        var result=(LocalEquipmentCraftOutcome)(await session.SubmitAsync(apply)).Outcome!;
        Check.True(result.Result?.Succeeded==true,result.Reason??"Selection apply did not succeed");
        var applied=await f.AssetsStore.ReadAssetsAsync(result.Account,default);
        Check.Equal((byte)41,EquipmentSelectionTests.Item(applied,EquipmentSelectionTests.Pants).Attributes.Selection!.First);
        Check.Equal(paid.Gold,applied.Gold);
        Check.Equal(EquipmentSelectionTests.Item(paid,EquipmentSelectionTests.Material).Count,
            EquipmentSelectionTests.Item(applied,EquipmentSelectionTests.Material).Count);
        Check.Equal(character.Gameplay.Progression.LuckPoints+2,result.Account.Selected!.Gameplay.Progression.LuckPoints);
        Check.Equal("Rejected",(await session.SubmitAsync(apply with {Sequence=4})).Outcome!.Status);
        Check.True(LocalItemRules.SameAssets(applied,await f.AssetsStore.ReadAssetsAsync(result.Account,default)));

        // Even the same instance back in its original slot must not revive an invalidated roll.
        Check.Equal("Crafted",(await session.SubmitAsync(draw with {Sequence=5})).Outcome!.Status);
        var unequip=new LocalAssetMove(6,3,16,EquipmentSelectionTests.Pants,1,0,30,0,0,uint.MaxValue,0,0);
        var equip=unequip with {Sequence=7,SourceList=0,SourceSlot=30,DestinationList=3,DestinationSlot=16};
        foreach(var move in new[]{unequip,equip})
        {
            var moved=(LocalAssetsOutcome)(await session.SubmitAsync(new LocalAssetsMoveCommand(move))).Outcome!;
            Check.True(moved.Result==LocalAssetsStatus.Moved,moved.Reason??"Equipment did not move");
        }
        var lastTick=session.Snapshot.Get<LocalDungeonLuckClock>()!;
        clock.Advance(TimeSpan.FromMinutes(1));
        Check.Equal("Accrued",(await session.SubmitAsync(tick with {ExpectedTimestamp=lastTick.Timestamp})).Outcome!.Status);
        var stale=(LocalEquipmentCraftOutcome)(await session.SubmitAsync(apply with {Sequence=8})).Outcome!;
        Check.Equal("Rejected",stale.Status);
        var unchanged=await f.AssetsStore.ReadAssetsAsync(stale.Account,default);
        Check.Equal((byte)41,EquipmentSelectionTests.Item(unchanged,EquipmentSelectionTests.Pants).Attributes.Selection!.First);
    }

    private static async Task Storage()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        await SeedEquipment(f);
        var items=EquipmentSelectionTests.Items;var catalog=new EquipmentSelectionTests.Catalog();

        var original=EquipmentSelectionTests.Item(f.Assets,EquipmentSelectionTests.Pants);
        var before=f.Assets;var request=EquipmentSelectionTests.Command(before,roll:200000);
        var plan=LocalEquipmentCraftRules.Plan(f.Account,before,request,catalog,items,200000);
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var ignored=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,plan.Assets,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var ignored=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,plan.Assets with {Gold=plan.Assets.Gold+1},catalog,items,default);});
        using(await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,plan.Assets,catalog,items,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        using(var write=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,plan.Assets,catalog,items,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}

        var cold=await f.ColdMySqlStoreAsync();var paid=await cold.ReadAssetsAsync(f.Account,default);
        Check.True(LocalItemRules.SameAssets(f.Assets,paid));Check.True(EquipmentSelectionTests.Item(paid,EquipmentSelectionTests.Pants).Attributes.Selection is null);
        Check.Equal(before.Gold-100,paid.Gold);Check.Equal(98u,EquipmentSelectionTests.Item(paid,EquipmentSelectionTests.Material).Count);
        var pending=EquipmentSelectionTests.Pending(new(f.Account,paid),plan);
        Check.Equal((byte)41,pending.Candidate!.First);
        var apply=EquipmentSelectionTests.Command(paid,operation:1) with {SelectionPending=pending};
        var applied=LocalEquipmentCraftRules.Plan(f.Account,paid,apply,catalog,items,0);
        string paidFacts=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_equipment_selection BEFORE UPDATE ON local_item_assets FOR EACH ROW BEGIN IF NEW.attributes_json<>OLD.attributes_json THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic selection rollback'; END IF; END");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
            {using var ignored=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,paid,applied.Assets,catalog,items,default);});
            Check.Equal(paidFacts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(paid,await cold.ReadAssetsAsync(f.Account,default)));
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_equipment_selection");}
        using(var write=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,paid,applied.Assets,catalog,items,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var selected=EquipmentSelectionTests.Item(await cold.ReadAssetsAsync(f.Account,default),EquipmentSelectionTests.Pants);
        Check.Equal(original.InstanceId,selected.InstanceId);Check.Equal((byte)41,selected.Attributes.Selection!.First);
        Check.Bytes(original.Raw119.ToArray(),selected.Raw119.ToArray());Check.Equal(paid.Gold,f.Assets.Gold);

        var target=EquipmentSelectionTests.Item(f.Assets,EquipmentSelectionTests.TransferPants);
        var transfer=EquipmentSelectionTests.Command(f.Assets,operation:3) with {SourceList=target.Location,SourceSlot=target.Slot};
        var transferPlan=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,transfer,catalog,items,0);
        using(var write=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,f.Assets,transferPlan.Assets,catalog,items,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var restored=await cold.ReadAssetsAsync(f.Account,default);
        Check.True(EquipmentSelectionTests.Item(restored,EquipmentSelectionTests.Pants).Attributes.Selection is null);
        var moved=EquipmentSelectionTests.Item(restored,EquipmentSelectionTests.TransferPants);
        Check.Equal(target.InstanceId,moved.InstanceId);Check.Equal((byte)141,moved.Attributes.Selection!.First);
        Check.Equal(EquipmentSelectionTests.TargetHash,moved.Attributes.Selection.SourceHash);

        int draws=0;var executor=new LocalEquipmentCraftExecutor(f.AssetsStore,catalog,items,new FoundationExecutor(),()=>{draws++;return 700000;});
        var reroll=EquipmentSelectionTests.Command(f.Assets) with {Sequence=2};
        var effect=await executor.ExecuteAsync(reroll,f.Context(),default);LocalEquipmentCraftOutcome outcome;
        using(var write=effect.Prepared??throw new InvalidOperationException("Selection reroll did not prepare"))
        {Check.True(write.Commit() is null);outcome=(LocalEquipmentCraftOutcome)write.Success.Outcome!;}
        f.Account=outcome.Account;f.Assets=outcome.Assets!;Check.Equal(1,draws);
        var context=f.Context();context=context with {Snapshot=context.Snapshot with
            {Modules=context.Snapshot.Modules!.Add(typeof(LocalEquipmentCraftReplay),outcome.Replay!)}};
        var replay=await executor.ExecuteAsync(reroll,context,default);
        Check.True(replay.Prepared is null);Check.Equal(1,draws);
        Check.Equal(outcome.Result,((LocalEquipmentCraftOutcome)replay.Outcome!).Result);
        var retired=f.Account;await f.Reconnect(Guid.NewGuid());restored=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal((byte)141,EquipmentSelectionTests.Item(restored,EquipmentSelectionTests.TransferPants).Attributes.Selection!.First);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{_=await cold.ReadAssetsAsync(retired,default);});
    }
}
