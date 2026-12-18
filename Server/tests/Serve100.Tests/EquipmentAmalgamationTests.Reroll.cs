using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class EquipmentAmalgamationTests
{
    private const uint Petal=10316031,Box=15;

    internal static async Task MySqlReroll()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await Reroll(1,database);
    }

    private static async Task Reroll(byte mode,MySqlTestDatabase? database=null)
    {
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,1740);
        var handler=LocalEquipmentCraftModule.Routes().SingleOrDefault(route=>route.Key==key).Value;
        Check.True(handler is not null,"Native attribute conversion C1740 has no handler");
        var catalog=new Catalog();
        await using var f=await EquipmentCraftTests.Seed("reroll-"+mode,database:database);
        var added=LocalAssetMutations.PlanGrant(f.Account,f.Assets,
            new(catalog.Get(LocalAmalgamationCore.ScentTemplateId)!,1,new(0,0)),
            new(catalog.Get(Petal)!,9,new(0,0)),new(catalog.Get(Box)!,101,new(0,0)));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,added,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var initial=LocalItemRules.All(f.Assets);
        var target=initial.Single(row=>row.Template.TemplateId==EquipmentCraftTests.Weapon);
        var scent=initial.Single(row=>row.Template.TemplateId==LocalAmalgamationCore.ScentTemplateId);
        var fuse=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Amalgamation,0,target.Slot,target.Template.TemplateId,
            SourceSlot:scent.Slot){MaterialTemplateId=scent.Template.TemplateId};
        var fusion=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,fuse,catalog,catalog,0,1);
        using(var write=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,f.Assets,fusion.Assets,catalog,catalog,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}

        int draws=0;
        var executor=new LocalEquipmentCraftExecutor(f.AssetsStore,catalog,catalog,new FoundationExecutor(),()=>++draws%2);
        await using var owner=new GameSession(8,new Bootstrap(f,executor));
        await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("Boot"));
        var before=f.Assets;
        var rows=LocalItemRules.All(before);
        var weapon=rows.Single(row=>row.InstanceId==target.InstanceId);
        var petals=rows.Where(row=>row.Template.TemplateId==Petal).OrderBy(row=>row.Count).ToArray();
        Check.Equal(2,petals.Length);
        var box=rows.Single(row=>row.Template.TemplateId==Box);
        var chosen=mode==0?petals[0]:box;
        var wrong=mode==0?box:petals[0];
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask);
        async Task Send(ushort seq,ushort slot,ushort materialSlot,bool isNew=true)
        {
            byte[] body=new PacketWriter(5).U16(slot).U8(mode).U16(materialSlot).Bytes();
            frames.Clear();
            await handler!.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1740,seq,false,body,[]),
                context with {NativeRequestPosition=seq,NativeRequestIsNew=isNew},default);
            Check.True(frames.All(frame=>frame.Sequence==seq));
        }
        async Task Reject(ushort seq,ushort slot,ushort materialSlot,bool isNew=true)
        {
            await Send(seq,slot,materialSlot,isNew);
            var rejected=frames.Single();
            Check.Equal((ushort)1740,rejected.Opcode);
            Check.Equal(3,rejected.Body.Length);
            Check.Equal((byte)0,rejected.Body[0]);
        }
        await Reject(10,weapon.Slot,wrong.Slot);
        await Reject(11,rows.Single(row=>row.Template.TemplateId==EquipmentCraftTests.Armor).Slot,chosen.Slot);
        async Task Sql(string statement)
        {
            if(database is null)f.Sql(statement);
            else await f.ExecuteMySqlAsync(statement);
        }
        await Sql("CREATE TRIGGER fail_reroll BEFORE UPDATE ON local_item_assets "+(database is null
            ?"BEGIN SELECT RAISE(ABORT,'rollback reroll'); END"
            :"FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback reroll'"));
        try{await Reject(12,weapon.Slot,chosen.Slot);}
        finally{await Sql("DROP TRIGGER fail_reroll");}
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        draws=0;
        await Send(13,weapon.Slot,chosen.Slot);
        Check.True(frames.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,14),(1,1740)}));
        Check.Bytes([1],frames[1].Body);
        var delta=frames[0].Body;
        var rowCount=BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(1));
        var native=delta.AsSpan(3,rowCount*153).ToArray().Chunk(153)
            .Single(row=>BinaryPrimitives.ReadUInt16LittleEndian(row)==weapon.Slot);
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var saved=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        var changed=LocalItemRules.All(saved).Single(row=>row.InstanceId==weapon.InstanceId);
        var expected=weapon.Raw119.ToArray();expected[0x72]=3;expected[0x73]=7;
        Check.Bytes(expected,changed.Raw119.ToArray());
        Check.Equal(weapon.Attributes,changed.Attributes);
        Check.Bytes(native,LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(changed)));
        Check.Equal(before.Gold,saved.Gold);
        Check.Equal(before.Receipts.Count+1,saved.Receipts.Count);
        var paid=LocalItemRules.All(saved);
        if(mode==0)
        {
            Check.True(paid.All(row=>row.InstanceId!=chosen.InstanceId));
            Check.Equal(1u,paid.Single(row=>row.InstanceId==petals[1].InstanceId).Count);
        }
        else Check.Equal(100u,paid.Single(row=>row.InstanceId==chosen.InstanceId).Count);
        foreach(var untouched in rows.Where(row=>row.Template.TemplateId!=chosen.Template.TemplateId&&row.InstanceId!=weapon.InstanceId))
            Check.True(LocalItemRules.Same(untouched,paid.Single(row=>row.InstanceId==untouched.InstanceId)));
        Check.Equal(2,draws);
        await Send(13,weapon.Slot,chosen.Slot,isNew:false);
        Check.Bytes(delta,frames[0].Body);Check.Bytes([1],frames[1].Body);Check.Equal(2,draws);
        Check.True(LocalItemRules.SameAssets(saved,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        if(mode==0)
        {
            await Reject(14,weapon.Slot,petals[1].Slot);
            Check.Bytes([0,22,0],frames.Single().Body);
            Check.True(LocalItemRules.SameAssets(saved,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        }
        else
        {
            await Send(14,weapon.Slot,chosen.Slot);
            Check.Bytes([1],frames[1].Body);
            f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var again=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
            Check.Equal(99u,LocalItemRules.All(again).Single(row=>row.InstanceId==chosen.InstanceId).Count);
            Check.Equal(saved.Receipts.Count+1,again.Receipts.Count);
            await Reject(13,weapon.Slot,chosen.Slot,isNew:false);
            Check.True(LocalItemRules.SameAssets(again,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
            Check.Equal(4,draws);
        }
        await f.Reconnect(Guid.NewGuid());
        var restored=LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==weapon.InstanceId);
        Check.Bytes(native,LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(restored)));
    }
}
