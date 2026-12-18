using System.Net.Sockets;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private static async Task SkillCommandLocksTcp()
    {
        await using var f=await Fixture.CreateMySql(duelChannels:true);ushort id;
        byte[] normal=Configuration(12),duel=Configuration(10),empty=Configuration();
        // The first half contains native options as well as skill-specific bits;
        // preserve it byte-for-byte instead of synthesizing only the lock list.
        normal[42]=0x5a;duel[43]=0xa5;
        normal[0]=1;normal[1]=0;normal[2]=normal[3]=0;
        duel[0]=2;duel[1]=0;duel[2]=duel[3]=0;
        using(var socket=await f.Open())
        {
            await LocalEntryTests.List(socket);id=await LocalEntryTests.Create(socket,"LOCKWIRE",2);
            var initial=await SelectTown(f,socket,id,3);AssertRestore(initial,empty);
            await Save(socket,normal,10);Check.Bytes(normal,f.Character.Gameplay.CommandLocks!.Value.ToArray());
            string facts=await f.ReadCharacterFactsAsync();await Save(socket,normal,12);Check.Equal(facts,await f.ReadCharacterFactsAsync());
            await f.ExecuteMySqlAsync("CREATE TRIGGER lock_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NEW.gameplay_json<>OLD.gameplay_json THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='lock failure'; END IF; END");
            await Save(socket,empty,14);Check.Equal(facts,await f.ReadCharacterFactsAsync());
            await f.ExecuteMySqlAsync("DROP TRIGGER lock_failure");
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        await f.ExecuteMySqlAsync("UPDATE local_entry_characters SET level=50");
        using(var socket=await f.Open(251))
        {
            await EnterDuel(socket,20,normal);
            await Save(socket,duel,22,true);
            Check.Bytes(normal,f.Character.Gameplay.CommandLocks!.Value.ToArray());
            Check.Bytes(duel,f.Character.Gameplay.DuelSkills!.CommandLocks!.Value.ToArray());
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var socket=await f.Open(252))
        {
            await EnterDuel(socket,30,duel);
            await Save(socket,empty,32,true);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var socket=await f.Open())
        {
            await LocalEntryTests.List(socket);AssertRestore(await SelectTown(f,socket,id,40),normal);
            Check.Bytes(empty,f.Character.Gameplay.DuelSkills!.CommandLocks!.Value.ToArray());
            await Save(socket,empty,44);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var socket=await f.Open())
        {
            await LocalEntryTests.List(socket);AssertRestore(await SelectTown(f,socket,id,50),empty);
        }
        async Task Save(Socket socket,byte[] configuration,ushort sequence,bool inDuel=false)
        {
            byte[] request=new byte[516];request[1]=2;configuration.CopyTo(request,4);
            await LocalEntryTests.Send(socket,439,request,sequence);
            // C439 has no ACK. A later processed heartbeat proves silence and
            // commit ordering, without interpreting a timeout as successful save.
            await Barrier(socket,checked((ushort)(sequence+1)));
            if(inDuel)await LocalEntryTests.ReadExpected(socket,0,2,checked((ushort)(sequence+1)));
        }
        async Task EnterDuel(Socket socket,ushort sequence,byte[] expected)
        {
            await LocalEntryTests.Send(socket,4,[0,0],sequence);await LocalEntryTests.ReadExpected(socket,1,4,sequence);
            await LocalEntryTests.ReadExpected(socket,0,1378,sequence);
            sequence++;await LocalEntryTests.Send(socket,120,[],sequence);await LocalEntryTests.ReadExpected(socket,1,120,sequence);
            var packets=await Until(socket,sequence,41);
            foreach(ushort op in new ushort[]{561,21,356,376,19})
                packets.Add(await LocalEntryTests.ReadExpected(socket,0,op,op==356?(ushort)0:sequence));
            AssertRestore(packets,expected);
            await LocalEntryTests.Send(socket,120,[],++sequence);
            await LocalEntryTests.ReadExpected(socket,1,120,sequence);
            await LocalEntryTests.ReadExpected(socket,0,2,sequence);
            if(LocalSkillsPackets.HasAttackTypeOverride(expected))
            {
                byte[] body=new byte[516];body[1]=2;expected.CopyTo(body,4);
                Check.Bytes(body,(await LocalEntryTests.ReadExpected(socket,0,376,sequence)).Body);
            }
        }
        static void AssertRestore(List<WirePacket> packets,byte[] configuration)
        {
            byte[] expected=new byte[516];expected[1]=2;configuration.CopyTo(expected,4);
            var restored=packets.Single(p=>p.Opcode==376&&p.Body.Length==516);
            Check.Bytes(expected,restored.Body);
            Check.Equal((ushort)376,LauncherCompatibility.ReceiveView(restored).NativeOpcode);
            Check.True(packets.FindIndex(p=>p==restored)<packets.FindIndex(p=>p.Opcode==19));
        }
        static byte[] Configuration(ushort skill=ushort.MaxValue)
        {
            var bytes=Enumerable.Repeat((byte)255,512).ToArray();bytes[186]=bytes[187]=0;
            bytes[256]=(byte)skill;bytes[257]=(byte)(skill>>8);return bytes;
        }
    }
}
