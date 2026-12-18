using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class DungeonDropIntegrationTests
{
    private static async Task GeneratedObjectEquipmentTcp()
    {
        foreach(int source in new[]{0,1,2})
        {
        bool passive=source==0;
        byte upgrade=passive?(byte)7:(byte)0;
        var room=new LocalDungeonRoom(0,0,100,[new(101,5,0)]){PassiveObjectCodes=[13099]};
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=Hash};
        var generation=LocalDungeonEquipmentGenerationParameters.Parse("[drop upgrade rarity]\n`[rare]` 7 1 `[/rare]`\n[/drop upgrade rarity]\n[damaged equipment ratio]\n50\n",Hash);
        var candidate=new LocalDungeonDropCandidate(120,5,1,2,1,Hash,Equipment){CanRandomUpgrade=true};
        var catalog=passive?DungeonDropResourceTests.ObjectGenerationCatalog(definition,[candidate],generation)
            :DungeonDropResourceTests.IndependentGenerationCatalog(definition,Equipment,generation,externalList:source==2);
        await using var f=await Fixture.Create(definition:definition,dropCatalog:catalog);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"OBJGENERATED",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        byte[] notice;
        if(passive)
        {
            await LocalEntryTests.Send(socket,39,Death(13099,ushort.MaxValue),20);
            notice=(await LocalEntryTests.ReadExpected(socket,0,38,20)).Body;
        }
        else notice=await Kill(socket,Death(402,id),20,10);
        Check.Equal(135,notice.Length);Check.Equal(upgrade,notice[18]);
        uint quality=BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(14));
        if(passive)Check.Equal(0x5aa7U,quality);
        ushort durability=BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(19));
        Check.True(durability is >=23 and <=45);
        var drop=f.Run.GroundDrops[passive?0x332B0001U:0x01920001U];Check.Equal(upgrade,drop.Reward.Reinforcement);
        Check.Equal(durability,drop.Reward.Durability);Check.Equal(quality,drop.Reward.QualitySeed);
        var receipt=f.Assets.Receipts[drop.DeathKey];
        if(passive)
        {
            var result=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(receipt.Result)!;
            Check.Equal(catalog.Hash,result.DropRuleHash);Check.Equal(drop,result.Drops.Single());
        }
        else
        {
            var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!;
            Check.Equal(catalog.Hash,result.DropRuleHash);Check.Equal(drop,result.Drops.Single());
        }
        byte[] pickup=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pickup,drop.ObjectKey);
        byte[] core=Core(9,120,quality,durability);core[10]=upgrade;
        var update=await Pickup(socket,pickup,22,id,false,0,expectedItemCore:core);
        Check.Bytes(core,update.Update.AsSpan(3,119).ToArray());var item=f.Assets.Items.Single();var uid=item.InstanceId;
        Check.True(uid!=Guid.Empty);Check.Equal(upgrade,item.Attributes.Reinforcement);Check.Equal(quality,item.Attributes.QualitySeed);Check.Equal(durability,item.Attributes.Durability);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,40);
        var restored=f.Assets.Items.Single();Check.Equal(uid,restored.InstanceId);Check.Equal(item.Attributes,restored.Attributes);
        Check.Bytes(item.Raw119.ToArray(),restored.Raw119.ToArray());Check.Equal(2,f.Assets.Receipts.Count);
        }
    }
}
