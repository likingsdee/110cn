using System.Net;
using System.Net.Sockets;
using Serve100.Protocol;
using static Serve100.Tests.LocalPartyTcpTests;

namespace Serve100.Tests;

internal static partial class RaidRecruitTcpTests
{
    private static async Task NativeRaidRelay(byte raidType)
    {
        await using var source=new SharedTcpSource(raidType,combatDungeons:true);
        await using var f=await Fixture.Create(raidType,sharedTcp:source,forceRelay:true);
        var peers=await ReadyParty(f,4);
        var token=f.Token;
        var tcp=new List<TcpClient>();
        var udp=new List<UdpClient>();
        var keys=new List<uint>();
        try
        {
            async Task RegisterUdp(Peer peer,UdpClient datagrams,ushort sequence)
            {
                ushort port=checked((ushort)((IPEndPoint)datagrams.Client.LocalEndPoint!).Port);
                byte[] c2=new PacketWriter().U8(0).Raw([127,0,0,1]).Raw([127,0,0,1]).U8((byte)(port>>8))
                    .U8((byte)port).U32(1500).Block([]).Bytes();
                await peer.Send(2,c2,sequence);
                Check.Bytes([1],(await peer.Wait(p=>p.Class==1&&p.Opcode==2&&p.Sequence==sequence)).Packet.Body);
            }
            for(int i=0;i<peers.Length;i++)
            {
                var login=(await peers[i].Wait(p=>p.Class==1&&p.Opcode==1)).Packet;
                var (key,endpoint)=ReadRelayLogin(login.Body);
                Check.True(endpoint.Port!=f.Server.GameChannelPort(f.Channel),"Login must publish the native relay listener");
                var socket=new TcpClient();tcp.Add(socket);keys.Add(key);
                await socket.ConnectAsync(endpoint,token);
                await socket.GetStream().WriteAsync(RelayFrame(key,key,[]),token);
                var session=f.Owner(PartyAccounts[i]);
                await f.Until(()=>f.Server.IsNativePartyTcpRegistered(key,session.Id));
                var datagrams=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));udp.Add(datagrams);
                await RegisterUdp(peers[i],datagrams,90);
            }
            await PrepareSharedTcp(f,peers,split:true);
            await SharedTcpStart(peers[0],100,true);
            int[] marks=peers.Select(peer=>peer.Mark).ToArray();
            await SharedTcpEnter(f,peers[0],101,110);await ReadSharedTcpScenes(peers[..2],marks[..2],101);
            await SharedTcpEnter(f,peers[2],102,110);await ReadSharedTcpScenes(peers[2..],marks[2..],102);
            for(int i=0;i<peers.Length;i++)await SharedTcpLoad(peers[i],120);
            var legs=new IPEndPoint[2];
            for(int i=0;i<legs.Length;i++)
            {
                int other=1-i;
                var notice=peers[i].History().Last(item=>item.Packet.Class==0&&item.Packet.Opcode==11&&item.Packet.Body.Length==45);
                legs[i]=ReadRelayRow(notice.Packet.Body,other,f.Uid(PartyAccounts[other]),keys[other]);
                Check.Equal(IPAddress.Loopback,legs[i].Address);
                Check.True(legs[i].Port!=((IPEndPoint)udp[other].Client.LocalEndPoint!).Port);
            }
            Check.True(legs[0]!=legs[1]);
            var learned=udp[0].ReceiveAsync(token).AsTask();
            while(!learned.IsCompleted)
            {
                await udp[0].SendAsync(new byte[]{1},legs[0],token);
                await udp[1].SendAsync(new byte[]{2},legs[1],token);
                await Task.WhenAny(learned,Task.Delay(10,token));
            }
            var fromPeer=await learned;Check.Equal(legs[0],fromPeer.RemoteEndPoint);Check.Bytes([2],fromPeer.Buffer);
            // A sender in the second party shares this public IP but owns a different registered port.
            await udp[2].SendAsync(new byte[]{3},legs[0],token);
            await udp[0].SendAsync(new byte[]{4},legs[0],token);
            UdpReceiveResult delivered;
            do {delivered=await udp[1].ReceiveAsync(token);}while(delivered.Buffer.AsSpan().SequenceEqual(new byte[]{1}));
            Check.Bytes([4],delivered.Buffer);Check.Equal(legs[1],delivered.RemoteEndPoint);

            async Task Forward(int sender,int target,byte marker)
            {
                byte[] frame=RelayFrame(keys[sender],keys[target],[marker]);
                await tcp[sender].GetStream().WriteAsync(frame,token);
            }
            async Task Expect(int sender,int target,byte marker)
            {
                byte[] frame=RelayFrame(keys[sender],keys[target],[marker]);
                var received=new byte[frame.Length];
                await tcp[target].GetStream().ReadExactlyAsync(received,token);Check.Bytes(frame,received);
            }
            await Forward(0,2,5);await Forward(0,1,6);await Expect(0,1,6);
            await Forward(3,2,7);await Expect(3,2,7);
            var burst=Enumerable.Range(0,256).SelectMany(i=>RelayFrame(keys[0],keys[1],[(byte)i])).ToArray();
            var burstReply=new byte[burst.Length];
            var timer=System.Diagnostics.Stopwatch.StartNew();
            await tcp[0].GetStream().WriteAsync(burst,token);
            await tcp[1].GetStream().ReadExactlyAsync(burstReply,token);
            timer.Stop();
            Check.Bytes(burst,burstReply);
            Console.WriteLine($"Raid {raidType} native TCP loopback relayed 256 ordered frames in {timer.Elapsed.TotalMilliseconds:F1} ms");

            int mark=peers[0].Mark;await peers[0].Send(42,[],140);
            await peers[0].Wait(p=>p.Class==0&&p.Opcode==24,mark);
            await Forward(0,1,8);
            await udp[0].SendAsync(new byte[]{9},legs[0],token);
            using(var revoked=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                revoked.CancelAfter(TimeSpan.FromMilliseconds(300));
                await Check.ThrowsAsync<OperationCanceledException>(async()=>await tcp[1].GetStream().ReadExactlyAsync(new byte[1],revoked.Token));
            }
            using(var revoked=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                revoked.CancelAfter(TimeSpan.FromMilliseconds(300));
                await Check.ThrowsAsync<OperationCanceledException>(async()=>await udp[1].ReceiveAsync(revoked.Token));
            }
            var old=f.Owner(PartyAccounts[0]);
            peers[0].Disconnect();
            await f.Until(()=>!f.Server.IsNativePartyTcpRegistered(keys[0],old.Id));
            var replacement=await f.OpenReady(PartyAccounts[0]);
            var (fresh,relay)=ReadRelayLogin((await replacement.Wait(p=>p.Class==1&&p.Opcode==1)).Packet.Body);
            Check.True(fresh!=keys[0]);
            await RegisterUdp(replacement,udp[0],91);
            using var replacementTcp=new TcpClient();
            await replacementTcp.ConnectAsync(relay,token);
            await replacementTcp.GetStream().WriteAsync(RelayFrame(fresh,fresh,[]),token);
            await f.Until(()=>f.Server.IsNativePartyTcpRegistered(fresh,f.Owner(PartyAccounts[0]).Id));
            await tcp[1].GetStream().WriteAsync(RelayFrame(keys[1],fresh,[10]),token);
            using var unjoined=CancellationTokenSource.CreateLinkedTokenSource(token);
            unjoined.CancelAfter(TimeSpan.FromMilliseconds(300));
            await Check.ThrowsAsync<OperationCanceledException>(async()=>await replacementTcp.GetStream().ReadExactlyAsync(new byte[1],unjoined.Token));
            Check.True(!token.IsCancellationRequested);
        }
        finally
        {
            foreach(var socket in tcp)socket.Dispose();
            foreach(var socket in udp)socket.Dispose();
        }
    }
}
