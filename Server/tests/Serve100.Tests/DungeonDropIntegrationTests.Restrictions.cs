using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class DungeonDropIntegrationTests
{
    private sealed class RestrictionWorld(ILocalAwakeningMaterialDropCatalog actual):ILocalAwakeningMaterialDropCatalog
    {
        public string Hash=>actual.Hash;public int Calls {get;private set;}
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        {Calls++;return actual.Roll(run,actor,monster);}
    }
    private static async Task ResourceRestrictionTcp()
    {
        foreach(string names in new[]{"`item`","`gold`","`item` `gold`"})
        {
            bool noItems=names.Contains("item",StringComparison.Ordinal),noGold=names.Contains("gold",StringComparison.Ordinal);
            var room=new LocalDungeonRoom(0,0,100,[new(101,5,0),new(102,5,0)]);
            var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=Hash};
            var catalog=DungeonDropResourceTests.RestrictionCatalog(definition,"[drop restriction]\n"+names+"\n");
            var world=new RestrictionWorld(LocalAwakeningMaterialDropCatalog.Parse("[world drop]\n5 0 3051 100000 -1\n[/world drop]",
                [SealTemplate(3051),SealTemplate(3052)],[definition]));
            await using var f=await Fixture.Create(definition:definition,dropCatalog:catalog,materials:world);using var socket=await f.Open();
            await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"DROPFLAGS",2);
            await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);byte[] death=Death(402,id);long revision=f.Character.Revision;
            await SealFailure(f,true);await LocalEntryTests.Send(socket,39,death,20);
            Check.Bytes([0,0x92,1],(await LocalEntryTests.ReadExpected(socket,1,39,20)).Body);await Barrier(socket,21);
            Check.Equal(revision,f.Character.Revision);Check.True(f.Run.DeadActors.IsEmpty&&f.Run.GroundDrops.IsEmpty&&f.Assets.Receipts.IsEmpty);await SealFailure(f,false);
            await Kill(socket,death,22,10);await Barrier(socket,23);
            Check.Equal(10UL,f.Character.Gameplay.Progression.Experience);Check.Equal(0L,f.Assets.Gold);
            Check.Equal(noItems?0:2,world.Calls);
            Check.Equal(!noGold,f.Run.GroundDrops.Values.Any(drop=>drop.Reward.IsGold));
            Check.Equal(!noItems,f.Run.GroundDrops.Values.Any(drop=>!drop.Reward.IsGold));
            var receipt=f.Assets.Receipts[LocalDungeonCombatRules.DeathKey(f.Run,room,402)];
            var result=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,402);
            Check.Equal(noItems,result.MaterialPolicy is null);
            Check.Equal(result.Drops.Length,JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!.Drops.Length);
            revision=f.Character.Revision;
            await LocalEntryTests.Send(socket,39,death,24);Check.Bytes(Convert.FromHexString("920100000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,24)).Body);
            await Barrier(socket,25);Check.Equal(revision,f.Character.Revision);Check.Equal(noItems?0:2,world.Calls);
            socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
            using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,40);
            Check.Equal(1,f.Assets.Receipts.Count);Check.Equal(10UL,f.Character.Gameplay.Progression.Experience);
            Check.True(f.Assets.Items.IsEmpty&&f.Assets.Weapons.IsEmpty);Check.Equal(0L,f.Assets.Gold);
        }
    }
}
