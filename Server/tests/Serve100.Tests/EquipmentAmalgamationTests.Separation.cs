using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class EquipmentAmalgamationTests
{
    internal static async Task MySqlSeparation()
    {
        await using(var db=await MySqlTestDatabase.CreateAsync())await RoundTrip(true,db,true);
        await using(var db=await MySqlTestDatabase.CreateAsync())await RoundTrip(false,db,true);
    }
    private static async Task Separate(QuestCinematicTests.Fixture fixture,Catalog catalog,LocalItemAsset target,uint donorId,MySqlTestDatabase? database)
    {
        var executor=new LocalEquipmentCraftExecutor(fixture.AssetsStore,catalog,catalog,new FoundationExecutor());
        await using var owner=new GameSession(8,new Bootstrap(fixture,executor));
        await fixture.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("Boot"));
        var before=fixture.Assets;
        var command=new LocalEquipmentCraftCommand(30,LocalEquipmentCraftMethod.AmalgamationSeparate,0,target.Slot,target.Template.TemplateId);
        var decorated=LocalEquipmentCraftRules.WithAttributes(target,target.Attributes with
            {Reinforcement=11,AmplificationType=1,AmplificationValue=103,Enchantment=456});
        LocalAssetsSnapshot Replace(LocalItemAsset row)=>LocalItemRules.WithItems(before,LocalItemRules.All(before)
            .Select(old=>old.InstanceId==row.InstanceId?row:old));
        var decoratedPlan=LocalEquipmentCraftRules.Plan(fixture.Account,Replace(decorated),command,catalog,catalog,0,7);
        Check.True(LocalItemRules.Same(LocalAmalgamationCore.WithoutState(decorated),
            LocalItemRules.All(decoratedPlan.Assets).Single(row=>row.InstanceId==target.InstanceId)));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(fixture.Account,
            Replace(target with {Attributes=target.Attributes with {Locked=true}}),command,catalog,catalog,0,7));
        var malformed=new byte[7];BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(2),target.Template.TemplateId);
        Check.Throws<ProtocolException>(()=>LocalEquipmentSeparationPackets.Read(malformed));
        var handler=LocalEquipmentCraftModule.Routes().Single(route=>route.Key.Opcode==1739).Value;
        var frames=new List<WirePacket>();string diagnostic="";
        var context=new RouteContext(owner,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,detail)=>{diagnostic=detail??"";return ValueTask.CompletedTask;});
        async Task Send(ushort sequence,uint template)
        {
            frames.Clear();
            byte[] body=new byte[6];BinaryPrimitives.WriteUInt16LittleEndian(body,target.Slot);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),template);
            await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1739,sequence,false,body,[]),context,default);
        }
        await Send(20,target.Template.TemplateId+1);Check.Equal((byte)0,frames.Single().Body[0]);
        async Task Sql(string sql)
        {if(database is null)fixture.Sql(sql);else await fixture.ExecuteMySqlAsync(sql);}
        string targetTable=target.Template.Kind==LocalItemKind.Weapon?"local_weapon_assets":"local_item_assets";
        await Sql("CREATE TRIGGER fail_separation BEFORE UPDATE ON "+targetTable+" "+(database is null
            ?"BEGIN SELECT RAISE(ABORT,'rollback separation'); END"
            :"FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback separation'"));
        try
        {
            await Send(21,target.Template.TemplateId);Check.Equal((byte)0,frames.Single().Body[0]);
            Check.True(diagnostic.Contains("rolled back",StringComparison.Ordinal),diagnostic);
        }
        finally{await Sql("DROP TRIGGER fail_separation");}
        Check.True(LocalItemRules.SameAssets(before,await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default)));
        await Send(22,target.Template.TemplateId);
        Check.True(frames.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,14),(1,1739)}),diagnostic);
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var saved=await fixture.AssetsStore.ReadAssetsAsync(account,default);
        Check.Equal(before.Gold,saved.Gold);
        var rows=LocalItemRules.All(saved);
        var returned=rows.Single(row=>row.Template.TemplateId==donorId);
        Check.Equal(1u,returned.Count);
        if (!catalog.OzmaFilmOptions(donorId).IsEmpty)
        {
            Check.True(target.Raw119[114] is 1 or 2 or 3);
            Check.Equal(target.Raw119[114],returned.Raw119[114]);
            Check.Bytes(target.Raw119.AsSpan(114,5).ToArray(), LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(returned))[114..119]);
        }
        var changed=rows.Single(row=>row.InstanceId==target.InstanceId);
        Check.True(LocalItemRules.Same(LocalAmalgamationCore.WithoutState(target),changed));
        byte[] ack=new byte[13];ack[0]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(1),target.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(3),target.Template.TemplateId);
        BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(7),returned.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(9),donorId);
        Check.Bytes(ack,frames[1].Body);
        await Send(22,target.Template.TemplateId);Check.Bytes(ack,frames.Last().Body);
        Check.True(LocalItemRules.SameAssets(saved,await fixture.AssetsStore.ReadAssetsAsync(account,default)));
        await Send(23,target.Template.TemplateId);Check.Equal((byte)0,frames.Single().Body[0]);
        await fixture.Reconnect(Guid.NewGuid());
        Check.True(LocalItemRules.Same(changed,LocalItemRules.All(fixture.Assets).Single(row=>row.InstanceId==target.InstanceId)));
        Check.True(LocalItemRules.Same(returned,LocalItemRules.All(fixture.Assets).Single(row=>row.InstanceId==returned.InstanceId)));
    }
}
