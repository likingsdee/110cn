using System.Net.Sockets;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private static async Task AttackTypePersistenceTcp()
    {
        await using var f=await Fixture.CreateMySql();ushort id;
        byte[] configuration=Enumerable.Repeat((byte)255,512).ToArray();
        configuration[186]=configuration[187]=0;
        using(var socket=await f.Open())
        {
            await LocalEntryTests.List(socket);id=await LocalEntryTests.Create(socket,"ATTACKTYPE",2);
            await SelectTown(f,socket,id,3);
            ushort sequence=10;
            foreach(byte mode in new byte[]{1,2,0})
            {
                configuration[0]=mode;configuration[1]=0;
                configuration[2]=configuration[3]=0;
                byte[] request=new byte[516];request[1]=2;configuration.CopyTo(request,4);
                await LocalEntryTests.Send(socket,439,request,sequence++);await Barrier(socket,sequence++);
                Check.Bytes(configuration,f.Character.Gameplay.CommandLocks!.Value.ToArray());
                await LocalEntryTests.Send(socket,7,[],sequence);
                await LocalEntryTests.ReadExpected(socket,1,7,sequence);
                await LocalEntryTests.ReadExpected(socket,0,2,sequence++);
                await SelectTown(f,socket,id,sequence);sequence+=3;
                Check.Bytes(configuration,f.Character.Gameplay.CommandLocks!.Value.ToArray());
                // Repeated ready sync does not reapply a stale projection or
                // create another write. A later heartbeat also proves silence.
                string ready=await f.ReadCharacterFactsAsync();
                await LocalEntryTests.Send(socket,120,[],sequence);
                await LocalEntryTests.ReadExpected(socket,1,120,sequence++);
                await Barrier(socket,sequence++);Check.Equal(ready,await f.ReadCharacterFactsAsync());
            }
            // Keep a non-default second style through a cold owner reconnect.
            configuration[2]=2;
            byte[] final=new byte[516];final[1]=2;configuration.CopyTo(final,4);
            await LocalEntryTests.Send(socket,439,final,sequence++);await Barrier(socket,sequence);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var reconnect=await f.Open())
        {
            await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,60);
            Check.Bytes(configuration,f.Character.Gameplay.CommandLocks!.Value.ToArray());
            await Barrier(reconnect,64);
        }
        byte[] vector=new byte[512];
        Check.True(!LocalSkillsPackets.HasAttackTypeOverride(vector));
        vector[0]=1;Check.True(LocalSkillsPackets.HasAttackTypeOverride(vector));
        vector[0]=2;Check.True(LocalSkillsPackets.HasAttackTypeOverride(vector));
        vector[0]=0;vector[2]=2;Check.True(LocalSkillsPackets.HasAttackTypeOverride(vector));
        vector[2]=0;vector[0]=3;Check.True(!LocalSkillsPackets.HasAttackTypeOverride(vector));
        Array.Fill(vector,(byte)255);Check.True(!LocalSkillsPackets.HasAttackTypeOverride(vector));
        Check.Throws<ProtocolException>(()=>LocalSkillsPackets.HasAttackTypeOverride(new byte[511]));
    }
}
