using System.Buffers.Binary;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class OculusPartyTests
{
    private static async Task CharacterBootstrap()
    {
        foreach(ushort first in new ushort[]{120,143})
        {
            await using var f=await Fixture.Create(network:true,gold:567,characterProjection:true,mySql:true);
            var socket=await f.Open();
            await LocalEntryTests.Send(socket,4,[0,0],1);
            await LocalEntryTests.ReadExpected(socket,1,4,1);await LocalEntryTests.ReadExpected(socket,0,1378,1);
            var batch=await BootstrapBatch(socket,first,10);
            var cleared=batch.Single(p=>p.Class==0&&p.Opcode==356);Check.True(cleared.Compressed);
            var flags=Compression.Expand(cleared.Body);
            Check.Equal(30004,flags.Length);Check.Equal(30000U,BinaryPrimitives.ReadUInt32LittleEndian(flags));
            Check.Equal((byte)1,flags[4+12167]);Check.Equal(1,flags.AsSpan(4).ToArray().Count(value=>value!=0));
            Check.Equal(1,batch.Count(p=>p.Class==0&&p.Opcode==19));
            Check.Equal(1,batch.Count(p=>p.Class==0&&p.Opcode==561));
            Check.True(batch.Count(p=>p.Class==0&&p.Opcode==13)>=3);
            Check.True(batch.Any(p=>p.Class==0&&p.Opcode==14));
            Check.Equal(1,batch.Count(p=>p.Class==0&&p.Opcode==105));
            Check.True(batch.Any(p=>p.Class==0&&p.Opcode==97));
            Check.Bytes([0],batch.Single(p=>p.Class==0&&p.Opcode==938).Body);
            Check.Equal(LocalEntryPhase.TownLoading,f.Account.Phase);
            Check.Equal((ushort)8,f.Account.Selected!.Town);Check.Equal((ushort)2,f.Account.Selected.Area);
            Check.Equal(new LocalTownPoint(81,1,990,328,5),f.Owner.Snapshot.Get<LocalChannelState>()!.Position);
            Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[12167]);
            Check.Equal((ushort)321,f.Account.Selected.Gameplay.Progression.Sp);
            var second=await BootstrapBatch(socket,120,20);Check.Equal(LocalEntryPhase.TownReady,f.Account.Phase);
            NoProfile(second);string stable=await f.ReadMySqlImageAsync();
            foreach(ushort retry in new ushort[]{120,143})
            {
                NoProfile(await BootstrapBatch(socket,retry,(ushort)(retry+100)));
                Check.Equal(stable,await f.ReadMySqlImageAsync());
            }
            await LocalEntryTests.Send(socket,12,GuideCreate,300);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,300)).Body);
            var party=await LocalEntryTests.ReadExpected(socket,0,9,300);
            Check.Equal(47,party.Body.Length);Check.Equal((byte)6,party.Body[26]);
            Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(party.Body.AsSpan(27,2)));
            Check.Equal(LocalOculusPhase.Recruiting,f.Party.Phase);
        }
        static void NoProfile(List<WirePacket> packets)
            =>Check.True(!packets.Any(p=>p.Class==0&&p.Opcode is 13 or 14 or 19 or 356 or 561 or 938 or 97 or 105));
    }

    private static async Task<List<WirePacket>> BootstrapBatch(Socket socket,ushort opcode,ushort sequence)
    {
        await LocalEntryTests.Send(socket,opcode,opcode==143?[0,0,0,0,0,0]:[],sequence);
        ushort barrier=checked((ushort)(sequence+1));
        await LocalEntryTests.Send(socket,1715,new byte[17],barrier);
        var packets=new List<WirePacket>();
        while(true)
        {
            var packet=await LocalEntryTests.Read(socket);
            if(packet.Class==1&&packet.Opcode==1715&&packet.Sequence==barrier)break;
            Check.Equal(packet.Compressed?(ushort)0:sequence,packet.Sequence);Check.True(packets.Count<40);packets.Add(packet);
        }
        return packets;
    }
}
