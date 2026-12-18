using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;
internal static partial class DungeonDropIntegrationTests
{
    private static LocalItemTemplate AmplificationWeapon=>Equipment with
        {TemplateId=121,Kind=LocalItemKind.Weapon,WornSlot=12,WornSlotIsNative=false,WeaponQualification=LocalWeaponQualification.None};
    private static Task AmplificationAcquisitionRules()
    {
        foreach(var template in new[]{Equipment,AmplificationWeapon})
        foreach(byte type in new byte[]{1,2,3,4,0x81,0x82,0x83,0x84})
        {
            const ushort value=1537;
            byte visible=type>0x80?(byte)0x80:type;ushort shown=type>0x80?(ushort)0:value;
            var raw=Core(9,template.TemplateId,345678901,45);raw[19]=visible;
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20),shown);
            var attrs=new LocalItemAttributes(345678901,45,AmplificationType:type,AmplificationValue:value){InitialAmplification=true};
            var item=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,attrs,raw.ToImmutableArray(),[]);
            LocalDungeonDropRules.ValidateReward(new(0,template,345678901,45){AmplificationType=type,AmplificationValue=value});
            Check.True(LocalItemRules.SupportedNew(item));Check.Equal(visible,attrs.VisibleAmplificationType);
            Check.Equal(shown,attrs.VisibleAmplificationValue);Check.Equal(type>0x80,attrs.HasUnidentifiedAmplification);
            Check.Equal(type<=4,LocalEquipmentCraftRules.Ordinary(item));
            Check.Equal(attrs,JsonSerializer.Deserialize<LocalItemAttributes>(JsonSerializer.Serialize(attrs))!);
            Check.True(!JsonSerializer.Serialize(attrs).Contains("VisibleAmplification",StringComparison.Ordinal));
            Check.True(!JsonSerializer.Serialize(attrs).Contains("HasUnidentified",StringComparison.Ordinal));
            Check.Equal(visible,LocalAssetsModule.ItemView(item).AmplificationType);
            Check.Equal(shown,LocalAssetsModule.EquipmentView(item with {Slot=template.WornSlot}).AmplificationValue);
            Check.True(!LocalItemRules.SupportedNew(item with {Raw119=item.Raw119.SetItem(70,1)}));
            Check.True(!LocalItemRules.SupportedNew(item with {Detail=[1]}));
            Check.True(!LocalItemRules.SupportedNew(item with {Attributes=attrs with {Reinforcement=7},Raw119=item.Raw119.SetItem(10,7)}));
            var wrong=item.Raw119.SetItem(19,type>0x80?type:(byte)0);
            Check.True(!LocalItemRules.SupportedNew(item with {Raw119=wrong}));
            if(type>0x80)
            {
                var assets=LocalItemRules.WithItems(new(Guid.NewGuid(),1,1,0,[]),[item]);
                LocalItemRules.Validate(item,assets);
                Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(item with {Raw119=wrong},assets));
                Check.True(!LocalItemRules.SupportedNew(item with {Attributes=attrs with {AmplificationValue=0}}));
            }
            if(template.Kind==LocalItemKind.Equipment)
            {
                var mythology=new LocalMythologyState(Hash,3,1,2,3);var mythRaw=raw.ToArray();mythology.Bytes().CopyTo(mythRaw,114);
                Check.True(LocalItemRules.SupportedNew(item with {Template=template with {MinimumLevel=100,MythologyHash=Hash,MythologyOptions=3},
                    Attributes=attrs with {Mythology=mythology},Raw119=mythRaw.ToImmutableArray()}));
            }
        }
        foreach(var (type,value) in new (byte,ushort)[]{(0,1),(1,0),(4,0),(5,1),(0x80,0),(0x80,9),(0x81,0),(0x85,1),(255,1)})
        {
            var reward=ItemReward with {AmplificationType=type,AmplificationValue=value};
            Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(reward));
            var raw=Core(9,120,345678901,45);raw[19]=type;BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20),value);
            Check.True(!LocalItemRules.SupportedNew(new(Guid.Empty,Equipment,1,0,9,
                new(345678901,45,AmplificationType:type,AmplificationValue:value){InitialAmplification=true},raw.ToImmutableArray(),[])));
        }
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(GoldReward with {AmplificationType=1,AmplificationValue=5}));
        var stack=Equipment with {Kind=LocalItemKind.Stackable,StackLimit=100,MaximumDurability=0,WornSlot=ushort.MaxValue,WornSlotIsNative=false};
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(new(0,stack){AmplificationType=1,AmplificationValue=5}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(ItemReward with {AmplificationType=1,AmplificationValue=5,Reinforcement=1}));
        Check.True(!JsonSerializer.Serialize(ItemReward).Contains("Amplification",StringComparison.Ordinal));
        Check.True(!JsonSerializer.Serialize(new LocalItemAttributes(1,45)).Contains("InitialAmplification",StringComparison.Ordinal));
        // Explicitly preserve old opaque states rather than assigning the new
        // acquisition meaning to a coincidentally matching high bit.
        var legacy=new LocalItemAttributes(123,44,4,5,0x83,12,42,1,4102444800);
        Check.Equal((byte)0x83,legacy.VisibleAmplificationType);Check.Equal((ushort)12,legacy.VisibleAmplificationValue);
        Check.True(!legacy.HasUnidentifiedAmplification);
        return Task.CompletedTask;
    }

    // Synthetic frozen results exercise the complete real server path. The
    // PVF generator is deliberately unchanged by this acquisition repair.
    private sealed class AmplificationDrops(LocalItemTemplate template,byte type) : ILocalDungeonDropCatalog
    {
        public string Hash=>new('E',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>[new(0,template,345678901,45){AmplificationType=type,AmplificationValue=1537}];
    }
    private static async Task AmplificationDropsTcp()
    {
        foreach(var template in new[]{Equipment,AmplificationWeapon})
        foreach(byte type in new byte[]{3,0x83})
        {
            byte visible=type>0x80?(byte)0x80:type;ushort shown=type>0x80?(ushort)0:(ushort)1537;
            await using var f=await Fixture.Create(dropCatalog:new AmplificationDrops(template,type));using var socket=await f.Open();
            await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"AMPLIFIED",2);
            await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
            byte[] notice=await Kill(socket,Death(402,id),20,10);
            var expected=Core(9,template.TemplateId,345678901,45);expected[19]=visible;
            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(20),shown);
            var ground=expected.ToArray();ground[0]=1;
            Check.Equal(135,notice.Length);Check.Bytes(ground,notice.AsSpan(8,119).ToArray());
            var drop=f.Run.GroundDrops[0x01920001];Check.Equal(type,drop.Reward.AmplificationType);Check.Equal((ushort)1537,drop.Reward.AmplificationValue);
            var frozen=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(f.Assets.Receipts[drop.DeathKey].Result)!;
            Check.Equal(drop,frozen.Drops.Single());Check.True(LocalItemRules.All(f.Assets).IsEmpty);
            string table=template.Kind==LocalItemKind.Weapon?"local_weapon_assets":"local_item_assets";
            long revision=f.Character.Revision;
            await Sql(f.Database,$"CREATE TRIGGER amplification_pickup_failure BEFORE INSERT ON {table} FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic amplification pickup'");
            await LocalEntryTests.Send(socket,43,ItemPickup,22);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,22)).Body);
            await Barrier(socket,23);Check.Equal(revision,f.Character.Revision);Check.Equal(drop,f.Run.GroundDrops[drop.ObjectKey]);
            Check.True(LocalItemRules.All(await f.Store.ReadAssetsAsync(f.Account,f.Token)).IsEmpty);
            await Sql(f.Database,"DROP TRIGGER amplification_pickup_failure");
            var picked=await Pickup(socket,ItemPickup,24,id,false,0,expectedItemCore:expected);
            Check.Bytes(expected,picked.Update.AsSpan(3,119).ToArray());var item=LocalItemRules.All(f.Assets).Single();var uid=item.InstanceId;
            Check.True(uid!=Guid.Empty);Check.True(item.Attributes.InitialAmplification);Check.Equal(type,item.Attributes.AmplificationType);Check.Equal((ushort)1537,item.Attributes.AmplificationValue);
            Check.Equal(visible,item.Raw119[19]);Check.Equal(shown,BinaryPrimitives.ReadUInt16LittleEndian(item.Raw119.AsSpan(20,2)));
            revision=f.Character.Revision;
            var replay=await Pickup(socket,ItemPickup,26,id,false,0,replay:true,expectedItemCore:expected);
            Check.Bytes(picked.Update,replay.Update);Check.Equal(revision,f.Character.Revision);Check.Equal(uid,LocalItemRules.All(f.Assets).Single().InstanceId);
            socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
            using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);var packets=await SelectTown(f,reconnect,id,40);
            var restored=LocalItemRules.All(f.Assets).Single();Check.Equal(uid,restored.InstanceId);Check.Equal(item.Attributes,restored.Attributes);
            Check.Bytes(item.Raw119.ToArray(),restored.Raw119.ToArray());Check.Equal(2,f.Assets.Receipts.Count);
            AssertBag(packets.First(p=>p.Opcode==13&&p.Body[0]==0).Body,0,true,expected);
            var wear=new LocalAssetMove(50,0,9,template.TemplateId,1,3,template.WornSlot,0,0,uint.MaxValue,0,0);
            if(type<=4)
            {
                var worn=LocalItemRules.All(LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,wear).Next).Single();
                Check.Equal((byte)3,worn.Location);Check.Equal(uid,worn.InstanceId);Check.Equal(item.Attributes,worn.Attributes);
            }
            else
            {
                Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,wear));
                var store=new LocalAssetMove(51,0,9,template.TemplateId,1,2,0,0,0,uint.MaxValue,0,0);
                var withCargo=f.Assets with {PersonalCargoCapacity=8};
                var moved=LocalAssetsRules.PlanContainerMove(f.Account,withCargo,store).Next;
                var stored=LocalItemRules.All(moved).Single();Check.Equal(uid,stored.InstanceId);Check.Equal(item.Attributes,stored.Attributes);
                Check.True(!LocalEquipmentCraftRules.Ordinary(restored));
            }
        }
    }
}
