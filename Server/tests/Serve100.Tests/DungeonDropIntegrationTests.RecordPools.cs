using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class DungeonDropIntegrationTests
{
    private static async Task IndependentRecordPoolsTcp()
    {
        foreach(byte difficulty in new byte[]{0,4})
        {
            var definition=new DungeonCatalog().Get(2,3,1)! with {Difficulty=difficulty};
            LocalItemTemplate Material(uint item)=>new(item,LocalItemKind.Stackable,121,176,ushort.MaxValue,99,0,1,ushort.MaxValue,Hash);
            var first=Material(6101);var basis=Material(6102);var replacement=Material(6103);
            const string head="0 101 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 ";
            var independent=LocalIndependentDropCatalog.Parse("[independent drop]\n"+head+"1\n[list]\n6101 1\n[/list]\n"
                +head+"5\n[list]\n6102 1\n[/list]\n[replace list]\n[dungeon condition]\n1 3 1 2\n6103 1\n[/replace list]\n[/independent drop]",
                [first,basis,replacement]);
            const string rarity="1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
            string ground="[drop prob count]\n1\n[drop prob]\n1 5 0 0 0 0 0\n[basis of rarity dicision]\n"
                +string.Join('\n',Enumerable.Repeat(rarity,4))+"\n[party member drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat("1",20))
                +"\n[dungeon difficulty drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat("1",25))
                +"\n[monster type drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat("1",20))+"\n[item drop ref table]\n5 0 1\n";
            var catalog=LocalDungeonDropCatalog.Parse("[gold drop ref table]\n5 10 0\n",ground,
                [new(Equipment.TemplateId,5,1,0,1,Hash,Equipment)],[definition],independentDrops:independent);
            await using var f=await Fixture.Create(definition:definition,dropCatalog:catalog);using var socket=await f.Open();
            await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"OWNPOOL"+difficulty,2);
            await SelectTown(f,socket,id,3);await Enter(f,socket,id,6,difficulty:difficulty);Check.Equal(difficulty,f.Run.Definition!.Difficulty);
            byte[] death=Death(402,id);long revision=f.Character.Revision;
            await SealFailure(f,true);await LocalEntryTests.Send(socket,39,death,20);
            Check.Bytes([0,0x92,1],(await LocalEntryTests.ReadExpected(socket,1,39,20)).Body);await Barrier(socket,21);
            Check.Equal(revision,f.Character.Revision);Check.True(f.Run.GroundDrops.IsEmpty&&f.Assets.Receipts.IsEmpty);await SealFailure(f,false);
            byte[] notice=await Kill(socket,death,22,10);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(2)));
            uint second=difficulty==4?6103U:6102U;
            Check.True(f.Run.GroundDrops.OrderBy(pair=>pair.Key).Select(pair=>pair.Value.Reward.Template!.TemplateId).SequenceEqual(new uint[]{6101,second}));
            var committed=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,402);
            Check.Equal(2,committed.Drops.Length);Check.Equal(catalog.Hash,committed.DropRuleHash);
            revision=f.Character.Revision;await LocalEntryTests.Send(socket,39,death,24);
            Check.Bytes(Convert.FromHexString("920100000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,24)).Body);
            Check.Equal(2,f.Run.GroundDrops.Count);await Barrier(socket,25);Check.Equal(revision,f.Character.Revision);
            for(int row=0;row<2;row++)
            {
                byte[] pickup=ItemPickup.ToArray();pickup[0]=(byte)(row+1);ushort seq=(ushort)(30+row*4);
                if(row==0)
                {
                    await SealFailure(f,true);await LocalEntryTests.Send(socket,43,pickup,seq);
                    Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,seq)).Body);await Barrier(socket,(ushort)(seq+1));
                    Check.True(LocalItemRules.All(f.Assets).IsEmpty);Check.Equal(2,f.Run.GroundDrops.Count);await SealFailure(f,false);seq+=2;
                }
                await LocalEntryTests.Send(socket,43,pickup,seq);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,seq)).Body);
                foreach(ushort opcode in new ushort[]{39,14,13})await LocalEntryTests.ReadExpected(socket,0,opcode,seq);
            }
            var items=LocalItemRules.All(f.Assets);Check.Equal(2,items.Length);Check.True(items.Select(item=>item.Template.TemplateId).Order().SequenceEqual(new uint[]{6101,second}));
            Check.True(f.Run.GroundDrops.IsEmpty);var uids=items.Select(item=>item.InstanceId).Order().ToArray();revision=f.Character.Revision;
            await LocalEntryTests.Send(socket,43,ItemPickup,40);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,40)).Body);
            foreach(ushort opcode in new ushort[]{14,13})await LocalEntryTests.ReadExpected(socket,0,opcode,40);
            Check.Equal(revision,f.Character.Revision);
            socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
            using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,50);
            Check.True(LocalItemRules.All(f.Assets).Select(item=>item.InstanceId).Order().SequenceEqual(uids));Check.Equal(3,f.Assets.Receipts.Count);
        }
    }
}
