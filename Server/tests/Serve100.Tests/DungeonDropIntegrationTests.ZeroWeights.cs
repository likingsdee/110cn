using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class DungeonDropIntegrationTests
{
    private static async Task ZeroWeightPoolsTcp()
    {
        var definition=new DungeonCatalog().Get(2,3,1)!;
        var card=new LocalItemTemplate(10154434,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,Hash)
            {MonsterCard=true,WeaponQualification=LocalWeaponQualification.None};
        var independent=LocalIndependentDropCatalog.Parse("[independent drop]\n"
            +"0 101 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 1\n[list]\n999 0\n[/list]\n[/independent drop]",[]);
        var cards=LocalIndependentCardDropCatalog.Parse("[independent drop]\n"
            +"0 101 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 4\n[list]\n998 0\n[/list]\n"
            +$"0 102 {card.TemplateId} 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 3\n[/independent drop]",[card]);
        const string rarity="1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
        string ground="[drop prob count]\n1\n[drop prob]\n1 5 0 0 0 0 0\n[basis of rarity dicision]\n"
            +string.Join('\n',Enumerable.Repeat(rarity,4))+"\n[party member drop bonusrate]\n"
            +string.Join(' ',Enumerable.Repeat("1",20))+"\n[dungeon difficulty drop bonusrate]\n"
            +string.Join(' ',Enumerable.Repeat("1",25))+"\n[monster type drop bonusrate]\n"
            +string.Join(' ',Enumerable.Repeat("1",20))+"\n[item drop ref table]\n5 0 1\n";
        var catalog=LocalDungeonDropCatalog.Parse("[gold drop ref table]\n5 10 0\n",ground,
            [new(Equipment.TemplateId,5,1,0,1,Hash,Equipment)],[definition],
            independentDrops:independent,independentCards:cards);
        await using var f=await Fixture.Create(definition:definition,dropCatalog:catalog);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"ZEROLISTS",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);byte[] death=Death(402,id);long revision=f.Character.Revision;
        await SealFailure(f,true);await LocalEntryTests.Send(socket,39,death,20);
        Check.Bytes([0,0x92,1],(await LocalEntryTests.ReadExpected(socket,1,39,20)).Body);await Barrier(socket,21);
        Check.Equal(revision,f.Character.Revision);Check.True(f.Run.DeadActors.IsEmpty&&f.Assets.Receipts.IsEmpty);await SealFailure(f,false);
        Check.Bytes(Convert.FromHexString("920100000000FF00"),await Kill(socket,death,22,10));await Barrier(socket,23);
        Check.True(f.Run.GroundDrops.IsEmpty);Check.Equal(1,f.Run.NextGroundSlot);
        var committed=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,402);
        Check.True(committed.Drops.IsEmpty);Check.Equal(catalog.Hash,committed.DropRuleHash);
        revision=f.Character.Revision;
        await LocalEntryTests.Send(socket,39,death,24);
        Check.Bytes(Convert.FromHexString("920100000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,24)).Body);
        await Barrier(socket,25);Check.Equal(revision,f.Character.Revision);Check.Equal(10UL,f.Character.Gameplay.Progression.Experience);
        AssertSealGround(await Kill(socket,Death(403,id),26,20),403,id,0x01930001,1,card.TemplateId,0,1);
        Check.Equal(1,f.Run.GroundDrops.Count);
        await PickupSeal(socket,GoldPickup,28,id,card.FirstBagSlot,card.TemplateId,1);
        var item=f.Assets.Items.Single();Guid uid=item.InstanceId;Check.True(uid!=Guid.Empty);Check.Equal(card.TemplateId,item.Template.TemplateId);
        Check.True(f.Run.GroundDrops.IsEmpty);Check.Equal(0L,f.Assets.Gold);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,40);
        Check.Equal(uid,f.Assets.Items.Single().InstanceId);Check.Equal(20UL,f.Character.Gameplay.Progression.Experience);
        Check.Equal(3,f.Assets.Receipts.Count);
    }
}
