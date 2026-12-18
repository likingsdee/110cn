using System.Buffers.Binary;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private static async Task BuffRegistrationTcp()
    {
        await using var seed=await LocalGmGameTests.NewMySql();
        Check.Equal(LocalGmStatus.Granted,(await seed.Gm(new LocalGmCommand("//item 120",Guid.NewGuid().ToString("N")))).Result);
        Check.Equal(LocalGmStatus.Granted,(await seed.Gm(new LocalGmCommand("//item 120",Guid.NewGuid().ToString("N")))).Result);
        await seed.EntryStore.ReleaseOwnerAsync(seed.Account.OwnerGuid,default);
        // The seed owns the same database and writer lease until the TCP fixture stops.
        await using var f=await Fixture.StartMySql(seed.Database!,seed.Lease!,buffRegistration:true);
        var native=new BuffRegistrationTests.NativeView();Guid registered;
        using(var socket=await f.Open())
        {
            await LocalEntryTests.List(socket);await SelectTown(f,socket,1,3);await Restore(socket,5,0);
            registered=LocalItemRules.All(f.Assets).Single(s=>s.Slot==9).InstanceId;
            await Register(socket,12,12,0,9,10,true);Check.Equal(registered,f.Character.Gameplay.BuffRegistration!.Items[12]);
            long revision=f.Character.Revision;await Register(socket,12,12,0,9,11,true);Check.Equal(revision,f.Character.Revision);
            await Move(socket,9,11,12);Check.Equal(((byte)0,(ushort)11),native.Items[12]);
            // An identical template taking the former source slot must not steal
            // the original instance's registration.
            await Move(socket,10,9,13);Check.Equal(((byte)0,(ushort)11),native.Items[12]);
            Check.Equal(registered,f.Character.Gameplay.BuffRegistration!.Items[12]);
            await f.ExecuteMySqlAsync("CREATE TRIGGER buff_wire_fail BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='registration rollback'");
            await Register(socket,12,12,0,9,14,false);Check.Equal(registered,f.Character.Gameplay.BuffRegistration!.Items[12]);
            await f.ExecuteMySqlAsync("DROP TRIGGER buff_wire_fail");
            await Register(socket,12,13,0,11,15,false);Check.Equal(registered,f.Character.Gameplay.BuffRegistration!.Items[12]);
            await Register(socket,0,38,49,ushort.MaxValue,16,true);Check.Equal((ushort)0,native.Skill);
            await Register(socket,12,38,49,ushort.MaxValue,17,true);Check.Equal((ushort)12,native.Skill);
            await Register(socket,12,12,49,ushort.MaxValue,18,true);Check.True(!native.Items.ContainsKey(12));
            await Register(socket,12,12,0,11,19,true);
            await Back(socket,20);ushort second=await LocalEntryTests.Create(socket,"BUFFOTHER",21,2,"GmTest");
            await EnterOther(socket,1,second,22);await Restore(socket,24,0);
            Check.True(native.Items.Count==0&&f.Character.Gameplay.BuffRegistration is null);
            await Back(socket,25);await SelectTown(f,socket,1,26);await Restore(socket,28,12);
            Check.Equal(((byte)0,(ushort)11),native.Items[12]);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var socket=await f.Open())
        {
            await LocalEntryTests.List(socket);await SelectTown(f,socket,1,40);await Restore(socket,42,12);
            Check.Equal(registered,f.Character.Gameplay.BuffRegistration!.Items[12]);Check.Equal(((byte)0,(ushort)11),native.Items[12]);
            await Barrier(socket,43);
        }
        async Task Restore(Socket socket,ushort sequence,ushort skill)
        {
            var clear=await LocalEntryTests.ReadExpected(socket,0,1361,sequence);Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(clear.Body));native.Apply(1361,clear.Body);
            if(skill!=0){var selected=await LocalEntryTests.ReadExpected(socket,0,1361,sequence);Check.Equal(skill,BinaryPrimitives.ReadUInt16LittleEndian(selected.Body));native.Apply(1361,selected.Body);}
            Check.Equal(skill,native.Skill);
        }
        async Task Register(Socket socket,ushort skill,byte part,byte list,ushort slot,ushort sequence,bool success)
        {
            byte[] body=[(byte)skill,(byte)(skill>>8),part,list,(byte)slot,(byte)(slot>>8)];
            await LocalEntryTests.Send(socket,1421,body,sequence);
            Check.Bytes(success?[1]:[0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1421,sequence)).Body);
            await Restore(socket,sequence,f.Character.Gameplay.BuffRegistration?.Skill??0);
            if(!success)await LocalEntryTests.ReadExpected(socket,0,488,sequence);
        }
        async Task Move(Socket socket,ushort source,ushort destination,ushort sequence)
        {
            var body=new PacketWriter(28).U8(0).U16(source).U32(120).U32(1).U8(0).U16(destination).U32(0).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
            await LocalEntryTests.Send(socket,19,body,sequence);
            Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,1,19,sequence)).Body[0]);
            var packets=await Until(socket,sequence,1360);
            Check.True(packets.Any(p=>p.Opcode==13));
            var actor=packets.Single(p=>p.Opcode==2&&p.Body[0]==1);
            // The native actor consumer clears its old BUFF context before
            // applying this field. N1360 cannot repair a zeroed selection.
            native.Skill=LocalEntryTests.WalkActor(actor.Body,1).BuffSkill;
            Check.Equal(f.Character.Gameplay.BuffRegistration!.Skill,native.Skill);
            native.Items.Clear();native.Apply(1360,packets[^1].Body);
            Check.Equal(f.Character.Gameplay.BuffRegistration.Skill,native.Skill);
        }
        static async Task Back(Socket socket,ushort sequence)
        {await LocalEntryTests.Send(socket,7,[],sequence);await LocalEntryTests.ReadExpected(socket,1,7,sequence);await LocalEntryTests.ReadExpected(socket,0,2,sequence);}
        async Task EnterOther(Socket socket,ushort index,ushort id,ushort sequence)
        {
            await LocalEntryTests.Send(socket,4,[(byte)index,(byte)(index>>8)],sequence);await LocalEntryTests.ReadExpected(socket,1,4,sequence);await LocalEntryTests.ReadExpected(socket,0,1378,sequence);
            await LocalEntryTests.Send(socket,120,[],++sequence);await LocalEntryTests.ReadExpected(socket,1,120,sequence);await Until(socket,sequence,19);await LocalEntryTests.ReadExpected(socket,0,1141,sequence);
            await LocalEntryTests.Send(socket,120,[],++sequence);await LocalEntryTests.ReadExpected(socket,1,120,sequence);await LocalEntryTests.ReadExpected(socket,0,2,sequence);Check.Equal(id,f.Character.Id);
        }
    }
}
