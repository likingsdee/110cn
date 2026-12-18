using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    // Synthetic ordinary weapon; actual nine PVF definitions are verified by IndependentDropTests.
    private sealed class QualifiedWeaponDropsCatalog : ILocalDungeonDropCatalog
    {
        public static readonly LocalItemTemplate Template=LocalPvfItemTemplates.Parse(900055,true,
            "[equipment type]\n`[weapon]` 24\n[minimum level]\n1\n[durability]\n48\n"
            +"[usable job]\n`[swordman]`\n[/usable job]\n[required skill]\n33\n",DungeonDropIntegrationTests.Hash,
            [new(3,0,"[required skill]"),new(0,33)]);
        private readonly LocalIndependentDropCatalog _catalog=LocalIndependentDropCatalog.Parse("[independent drop]\n"
            +"0 101 900055 100000000 100000000 100000000 100000000 100000000 1 1 1 1 1 0 0 -1 2\n[/independent drop]",[Template]);
        public string Hash=>_catalog.Hash;
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)=>_catalog.Roll(run,actor,monster);
    }
    private static async Task QualifiedWeaponDrops()
    {
        var catalog=new QualifiedWeaponDropsCatalog();
        await using var f=await Fixture.Create(dropCatalog:catalog);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"SKILLDROP",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        byte[] death=Death(402,id),notice=await Kill(socket,death,20,10);
        var drop=f.Run.GroundDrops[0x01920001];var reward=drop.Reward;
        Check.Equal(QualifiedWeaponDropsCatalog.Template,reward.Template);
        AssertGroundNotice(notice,402,id,0x01920001,1,reward);Check.True(f.Assets.Weapons.IsEmpty);
        var deathReceipt=f.Assets.Receipts[drop.DeathKey];
        var frozen=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(deathReceipt.Result)!;
        Check.Equal(catalog.Hash,frozen.DropRuleHash);Check.Equal(drop,frozen.Drops.Single());
        long revision=f.Character.Revision;
        await Sql(f.Database,"CREATE TRIGGER qualified_pickup_failure BEFORE INSERT ON local_weapon_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic qualified weapon pickup'");
        await LocalEntryTests.Send(socket,43,ItemPickup,22);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,22)).Body);
        await Barrier(socket,23);Check.Equal(revision,f.Character.Revision);Check.Equal(drop,f.Run.GroundDrops[drop.ObjectKey]);
        Check.True((await f.Store.ReadAssetsAsync(f.Account,f.Token)).Weapons.IsEmpty);
        await Sql(f.Database,"DROP TRIGGER qualified_pickup_failure");
        byte[] core=Core(9,900055,reward.QualitySeed,48);
        await PickOrdinaryGroundItem(socket,id,24,core,false);var item=f.Assets.Weapons.Single();var uid=item.Weapon.InstanceId;
        Check.True(uid!=Guid.Empty);Check.Equal(QualifiedWeaponDropsCatalog.Template.WeaponQualification,item.Weapon.Qualification);
        Check.Equal(uid,f.Assets.Receipts[LocalDungeonDropRules.PickupKey(f.Run,f.Run.Room!,drop.ObjectKey)].Grants.Single().InstanceId);
        revision=f.Character.Revision;
        await PickOrdinaryGroundItem(socket,id,26,core,true);Check.Equal(revision,f.Character.Revision);Check.Equal(uid,f.Assets.Weapons.Single().Weapon.InstanceId);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,40);
        var restored=f.Assets.Weapons.Single();Check.Equal(item.Weapon,restored.Weapon);Check.Bytes(item.Raw119.ToArray(),restored.Raw119.ToArray());
        Check.Equal(2,f.Assets.Receipts.Count);Check.True(f.Assets.Items.IsEmpty);
        Check.True(restored.Weapon.Qualification.Allows(0,[new(33,1,102)]));
        Check.True(!restored.Weapon.Qualification.Allows(0,[]));
        Check.True(!restored.Weapon.Qualification.Allows(9,[new(33,1,102)]));
    }
}
